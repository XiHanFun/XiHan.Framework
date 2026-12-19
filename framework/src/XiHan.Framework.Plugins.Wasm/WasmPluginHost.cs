// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wasmtime;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.Hosting;
using XiHan.Framework.Plugins.Wasm.Instances;
using XiHan.Framework.Plugins.Wasm.Runtime;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Error = XiHan.Framework.Primitives.Error;

namespace XiHan.Framework.Plugins.Wasm;

/// <summary>
/// Wasm 插件宿主（<c>isolation: wasm</c>，RFC-0018，Experimental）
/// </summary>
/// <remarks>
/// 按目录发现插件、编译并握手、把声明的操作与订阅接进宿主、健康轮询与崩溃重建，并把每个插件作为健康条目上报。通常由 <see cref="WasmPluginsFeature"/> 装配；也可按 <see cref="IPluginHost"/> 在运行期加载与卸载，插件贡献的中间件随加载成组登记进管道、随卸载按归属撤回（ADR-0088）
/// </remarks>
[ApiLevel(Stability.Experimental, "5.0")]
public sealed partial class WasmPluginHost : IPluginHost, IHealthContributor, IAsyncDisposable
{
    /// <summary>
    /// 健康条目名前缀
    /// </summary>
    public const string HealthPrefix = PluginHealth.EntryPrefix;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly WasmPluginOptions _options;

    /// <summary>
    /// 插件名册
    /// </summary>
    /// <remarks>
    /// 运行时进出宿主、目录、权限码与代理操作的登记与撤回、事件投递与健康条目都经它；加载卸载锁与登记锁在它里面，中间件的登记与撤回作为追加项在登记锁内进行（ADR-0085、ADR-0088、ADR-0260）
    /// </remarks>
    private readonly PluginRoster<WasmPluginRuntime> _roster = new();

    /// <summary>
    /// 插件共享的宿主环境
    /// </summary>
    private readonly WasmHostContext _context;

    /// <summary>
    /// epoch 计时循环：按间隔递增引擎 epoch，让各实例的截止时间生效
    /// </summary>
    /// <remarks>
    /// 按真实时间计时，不用注入的时钟：截止时间由引擎按 epoch 判定，假时钟不推进时调用就永远不超时。释放时先等它退出，引擎才能安全释放
    /// </remarks>
    private readonly BackgroundLoop _ticker;

    /// <summary>
    /// 已释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 日志工厂
    /// </summary>
    /// <remarks>
    /// 附着到容器后换成宿主的
    /// </remarks>
    private ILoggerFactory _loggerFactory;

    /// <summary>
    /// 日志
    /// </summary>
    private ILogger _logger;

    /// <summary>
    /// 宿主的订阅表
    /// </summary>
    /// <remarks>
    /// 附着时取得；没有消息运行时为空
    /// </remarks>
    private MessageSubscriptions? _subscriptions;

    /// <summary>
    /// 插件中间件登记到的管道
    /// </summary>
    /// <remarks>
    /// 由特性在配置阶段提供；运行期加载经它成组登记插件贡献的中间件，卸载经它按归属撤回（ADR-0088）
    /// </remarks>
    private PipelineBuilder? _pipeline;

    /// <summary>
    /// 创建宿主：建一个启用 epoch 中断的引擎并开始计时
    /// </summary>
    /// <param name="options">选项</param>
    /// <param name="configuration">宿主配置</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="defaultLocale">宿主默认区域</param>
    /// <param name="serviceBindingRoot">Service Binding 根目录：下发给插件的绑定按它与 <paramref name="configuration"/> 解析，与内核解析绑定的来源相同（ADR-0268）。经 <see cref="WasmPluginsFeature"/> 装配时取应用的 <see cref="FeatureContext.ServiceBindingRoot"/>；<see langword="null"/> 时取环境变量 <c>SERVICE_BINDING_ROOT</c></param>
    /// <exception cref="FrameworkException">宿主进程强制用户态影子栈（CET），Wasm 陷阱会终止进程；宿主可执行项目须设置 <c>CETCompat=false</c></exception>
    public WasmPluginHost(WasmPluginOptions options, IConfiguration configuration, TimeProvider clock, ILoggerFactory loggerFactory, string defaultLocale = "en-US", string? serviceBindingRoot = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(clock);
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultLocale);
        _logger = loggerFactory.CreateLogger<WasmPluginHost>();
        // 影子栈强制时第一次陷阱就会让进程 fail-fast，建引擎前就拒绝
        ShadowStackGuard.EnsureTrapsAreSafe();
        var engine = new Engine(new Config().WithEpochInterruption(true).WithMaximumStackSize(options.StackLimitBytes));
        _context = new WasmHostContext(
            engine,
            options,
            configuration,
            serviceBindingRoot,
            clock,
            int.Parse(FrameworkInfo.SpecVersion, System.Globalization.CultureInfo.InvariantCulture),
            defaultLocale,
            Assembly.GetEntryAssembly()?.GetName().Name ?? string.Empty,
            options.ResolveWorkDirectory());
        _ticker = BackgroundLoop.Periodic("plugins.wasm.epoch", options.EpochInterval, _ => { engine.IncrementEpoch(); return ValueTask.CompletedTask; }, TimeProvider.System, loggerFactory);
        _ticker.Start();
    }

    /// <inheritdoc />
    public IReadOnlyList<PluginStatus> Plugins => _roster.Statuses;

    /// <summary>
    /// 查找一个插件的诊断快照
    /// </summary>
    /// <remarks>
    /// 未加载时无值
    /// </remarks>
    /// <param name="manifestId">插件的清单 ID</param>
    /// <returns>诊断快照；没有加载这个插件时无值</returns>
    public Maybe<WasmPluginStatus> FindStatus(string manifestId)
    {
        ArgumentNullException.ThrowIfNull(manifestId);
        return _roster.TryFind(manifestId, out var runtime) ? runtime.Describe() : Maybe.None<WasmPluginStatus>();
    }

    /// <summary>
    /// 指定代理操作的登记表
    /// </summary>
    /// <param name="registry">宿主的操作登记表</param>
    internal void UseRegistry(OperationRegistry registry) => _roster.UseRegistry(registry);

    /// <summary>
    /// 指定插件中间件的管道
    /// </summary>
    /// <param name="pipeline">宿主的管道</param>
    internal void UsePipeline(PipelineBuilder pipeline) => _pipeline = pipeline;

    /// <summary>
    /// 把插件清单贡献的中间件登记进管道并声明相对次序
    /// </summary>
    /// <remarks>
    /// 每个贡献项一个实例，以 <c>&lt;清单 ID&gt;:&lt;中间件名&gt;</c> 为名登记在所在阶段末尾，归属为清单 ID（<c>spec/plugin/wasm.md</c> §6）。<c>before</c> / <c>after</c> 的每一项先按本插件的中间件名解析，否则原样作为管道里的中间件名（另一个插件的 <c>&lt;清单 ID&gt;:&lt;中间件名&gt;</c>，或只登记一次的宿主中间件类型全名）。配置阶段直接登记，目标在构建管道时解析；运行期加载时在 <see cref="PipelineBuilder.UseOwned"/> 里登记、立即核对。约束只声明在本插件的中间件上，按归属撤回时一并撤掉
    /// </remarks>
    /// <param name="pipeline">要登记到的管道</param>
    /// <param name="runtime">贡献中间件的插件</param>
    internal static void AddMiddleware(PipelineBuilder pipeline, WasmPluginRuntime runtime)
    {
        var contributions = runtime.Manifest.Contributes.Pipeline;
        var own = contributions.Select(static c => c.Middleware).ToHashSet(StringComparer.Ordinal);
        string Name(string middleware) => $"{runtime.Manifest.Id}:{middleware}";
        // 引用先当作本插件的中间件名，不是就原样当作管道里的名字
        string Target(string reference) => own.Contains(reference) ? Name(reference) : reference;

        foreach (var contribution in contributions)
        {
            pipeline.UseNamedInstance(Name(contribution.Middleware), new WasmMiddleware(runtime, contribution.Middleware, contribution.Stage), contribution.Stage, Placement.End, runtime.Manifest.Id);
        }

        // 约束在本插件的中间件都登记之后声明：互相引用的两项不论清单里谁先谁后都能找到对方
        foreach (var contribution in contributions)
        {
            foreach (var later in contribution.Before)
            {
                pipeline.Before(Name(contribution.Middleware), Target(later));
            }

            foreach (var earlier in contribution.After)
            {
                pipeline.After(Name(contribution.Middleware), Target(earlier));
            }
        }
    }

    /// <summary>
    /// 同步发现一个插件目录（配置阶段使用）
    /// </summary>
    /// <remarks>
    /// 读清单、按选项授予权限与映射、编译并握手。失败的插件仍登记在宿主里以 Failed 上报：发现时被拒的（清单、权限、模块文件不合格）可描述、是健康条目，清单读不出来的只作为健康条目 <c>plugins.&lt;目录名&gt;</c>（<c>lifecycle.md</c> §1）；附着到容器时逐个记日志
    /// </remarks>
    /// <param name="directory">插件目录</param>
    /// <returns>已握手的运行时；失败时是说明原因的错误</returns>
    internal Result<WasmPluginRuntime> Discover(string directory)
        => DiscoverAsync(directory, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc />
    /// <remarks>
    /// 消息目录、代理操作、声明的权限码与贡献的中间件一次登记、全进或全不进（ADR-0085、ADR-0088、ADR-0252）：中间件在 <see cref="PipelineBuilder.UseOwned"/> 里成组登记并立即核对，约束目标未登记、有歧义、跨阶段（<c>KERNEL_PIPELINE_003</c>）或成环（<c>KERNEL_PIPELINE_001</c>）时整个插件登记失败、已登记的目录、操作与权限码撤回、管道不变。登记成功之后开始的调用经过插件的中间件。登记之后启动失败（组装 <c>Configure</c> 请求、<c>xihan_configure</c>、<c>xihan_start</c>）返回给调用方，插件保持 Failed 并按退避重建，直到卸载；退避期间的调用是 <c>PLUGINS_UNAVAILABLE_001</c>（<c>spec/plugin/wasm.md</c> §5，ADR-0337）。实例化与握手失败（发现阶段）不重试
    /// </remarks>
    public async Task<Result<PluginStatus>> LoadAsync(PluginSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var manifest = PluginManifests.Read(source.Directory, PluginIsolation.Wasm);
        // 清单读不出，或不是 Wasm 插件：只返回错误，不进名册
        if (!manifest.TryGetValue(out var read))
        {
            return manifest.Error!;
        }

        var discovered = await DiscoverAsync(source, read, _options.MountsFor(read.Id), keepRejected: false, cancellationToken).ConfigureAwait(false);
        // 检查没通过或握手失败：把原因返回给调用方
        if (!discovered.TryGetValue(out var runtime))
        {
            return discovered.Error!;
        }

        // 操作先进、中间件后进，都在名册的登记锁里：中间件进不去时目录、操作与权限码一并撤回
        var registered = _roster.Register(runtime, UseMiddleware);
        if (registered.IsFailure)
        {
            await runtime.StopAsync("unload", cancellationToken).ConfigureAwait(false);
            _roster.Remove(runtime);
            return registered.Error!;
        }

        WarnUncovered(runtime);
        var started = await runtime.StartAsync(cancellationToken).ConfigureAwait(false);
        if (started.IsFailure)
        {
            // 失败返回给调用方，插件保持 Failed 并按重启策略重建，直到卸载（wasm.md §5、lifecycle.md §6）
            runtime.ScheduleRestart();
            return started.Error!;
        }

        return runtime.Status;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 先按归属（清单 ID）撤回插件贡献的中间件、登记的代理操作、权限码与消息目录，再停止并丢弃实例（<c>plugin/invocation.md</c> §1、<c>plugin/wasm.md</c> §6，ADR-0085、ADR-0088、ADR-0252）：撤回之后开始的调用不再经过它的中间件，按 ID 调用它的操作返回 <c>KERNEL_NOTFOUND_001</c>；撤回之前已经进入管道的调用照常完成，或在插件停止后以 <c>PLUGINS_UNAVAILABLE_001</c> 结束。卸载完成后可以直接 <see cref="LoadAsync"/> 同一个插件。别的中间件以次序约束引用了它的中间件时卸载被拒（<c>KERNEL_PIPELINE_003</c>），什么都不撤、插件照常服务。订阅在配置阶段接进容器，不随卸载撤回
    /// </remarks>
    public async Task<Result> UnloadAsync(string manifestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifestId);
        // 先撤回再停止实例，新的调用立刻不再经过它的中间件、得到操作未登记
        // 中间件最先撤：别的中间件以次序约束引用了它时撤不了，这时名册什么都不改、运行时照常服务
        var withdrawn = await _roster.WithdrawAsync(manifestId, RemoveMiddleware, cancellationToken).ConfigureAwait(false);
        if (!withdrawn.TryGetValue(out var runtime))
        {
            return withdrawn.Error!;
        }

        await runtime.StopAsync("unload", cancellationToken).ConfigureAwait(false);
        // 撤回之前已经进入管道的调用可能还在等运行时的锁：等它们按不可用离开再释放
        await runtime.DrainAsync().ConfigureAwait(false);
        runtime.Dispose();
        return Result.Success();
    }

    /// <summary>
    /// 附着到已构建的宿主容器
    /// </summary>
    /// <remarks>
    /// 换用宿主日志与时钟、开放回调、记录发现阶段失败的插件、启动 <c>onStartup</c> 的插件。启动失败的记日志并按重启策略在后台重建（<c>spec/plugin/wasm.md</c> §5，ADR-0337），发现阶段失败的（被拒、实例化或握手失败）不重试
    /// </remarks>
    /// <param name="services">服务提供者</param>
    /// <param name="cancellationToken">取消令牌</param>
    internal async Task AttachAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // 换用容器里的时钟、消息目录、订阅表与日志；配置阶段拿不到它们
        ArgumentNullException.ThrowIfNull(services);
        // 在开放任何调用之前换钟：截止时间由 Resilience 阶段按容器的时钟落为定时取消，调用预算与回调计时必须用同一个时钟
        _context.Clock = services.GetService<TimeProvider>() ?? _context.Clock;
        // 目录登记表在这里才建立：配置阶段注册的插件目录与同名目录冲突时这里抛出，宿主启动失败
        _roster.UseCatalogs(services.GetRequiredService<MessageCatalogRegistry>());
        _subscriptions = services.GetService<MessageSubscriptions>();
        _loggerFactory = services.GetRequiredService<ILoggerFactory>();
        _logger = _loggerFactory.CreateLogger<WasmPluginHost>();
        foreach (var runtime in _roster.Runtimes)
        {
            runtime.Logger = _loggerFactory.CreateLogger<WasmPluginRuntime>();
        }

        _context.Services = services;
        // 配置阶段还没有宿主日志：清单读不出来、发现时被拒与握手失败的插件在这里补记
        foreach (var (directory, error) in _roster.Unreadable)
        {
            LogDiscoveryFailed(_logger, directory, error.Code, error.Message);
        }

        foreach (var runtime in _roster.Runtimes)
        {
            // 没有握手结果：发现时被拒，或实例化、握手失败；只记日志，不重试
            if (runtime.Handshake is null)
            {
                LogDiscoveryFailed(_logger, runtime.Manifest.Id, runtime.Error?.Code ?? string.Empty, runtime.Error?.Message ?? string.Empty);
                // 错误里只有陷阱种类：原文另记一条，排错要看它
                if (runtime.FailureDetail is { } detail)
                {
                    LogDiscoveryDetail(_logger, runtime.Manifest.Id, detail);
                }

                continue;
            }

            // 懒激活的不在这里启动，等首次调用或事件
            if (runtime.IsLazy)
            {
                continue;
            }

            var started = await runtime.StartAsync(cancellationToken).ConfigureAwait(false);
            // 一个插件启动失败不拖垮宿主：记日志，后台按重启策略重建
            if (started.IsFailure)
            {
                LogStartFailed(_logger, runtime.Manifest.Id, started.Error!.Code, started.Error.Message);
                runtime.ScheduleRestart();
            }
        }
    }

    /// <summary>
    /// 停止全部插件（与登记相反的顺序）
    /// </summary>
    /// <param name="cancellationToken">停止时限用完时触发：还没停的插件不再请它收尾，但照样逐个停掉</param>
    internal async Task StopAllAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in Enumerable.Reverse(_roster.Runtimes))
        {
            await runtime.StopAsync("shutdown", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 把一条消息投递给订阅了该主题与类型的插件
    /// </summary>
    /// <remarks>
    /// 第一个失败即为结果
    /// </remarks>
    /// <param name="delivery">收到的投递</param>
    /// <param name="context">调用上下文</param>
    /// <returns>订阅了它的插件全部处理成功为成功；没有插件订阅也是成功</returns>
    internal ValueTask<Result> DeliverAsync(MessageDelivery delivery, InvocationContext context)
        => _roster.DeliverAsync(delivery, context);

    /// <inheritdoc />
    public IReadOnlyList<ContributorStatus> Check() => _roster.Check();

    /// <summary>
    /// 停止全部插件、停止 epoch 计时并释放引擎
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        // 重复释放：什么都不做
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAllAsync(CancellationToken.None).ConfigureAwait(false);
        // 等进行中的调用都离开，再释放各插件的锁与模块
        foreach (var runtime in _roster.Runtimes)
        {
            await runtime.DrainAsync().ConfigureAwait(false);
            runtime.Dispose();
        }

        // 计时器可能正在调用引擎：先停它再释放引擎
        await _ticker.DisposeAsync().ConfigureAwait(false);
        _context.Engine.Dispose();
        _roster.Dispose();
    }

    /// <summary>
    /// 按目录发现：读清单、按选项取授予与映射
    /// </summary>
    /// <param name="directory">插件目录</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已握手的运行时；失败时是说明原因的错误</returns>
    private async Task<Result<WasmPluginRuntime>> DiscoverAsync(string directory, CancellationToken cancellationToken)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var file = PluginManifests.ReadFile(full);
        if (!file.TryGetValue(out var read))
        {
            // 没有清单 ID：只能按目录名上报
            _roster.AddUnreadable(full, file.Error!);
            return file.Error!;
        }

        var source = new PluginSource(full, _options.GrantsFor(read.Id));
        var mounts = _options.MountsFor(read.Id);
        var kind = PluginManifests.CheckKind(read, PluginIsolation.Wasm);
        // 不是 Wasm 插件：以被拒登记，健康条目里能看到原因
        if (kind.IsFailure)
        {
            return await RejectAsync(source, read, mounts, kind.Error!, cancellationToken).ConfigureAwait(false);
        }

        return await DiscoverAsync(source, read, mounts, keepRejected: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 校验权限（<c>capability:</c> 须授予、<c>fs.*</c> 须映射、<c>net.outbound:</c> 永不授予）与模块文件
    /// </summary>
    /// <remarks>
    /// 登记运行时并探测启动。<paramref name="keepRejected"/> 为真（按目录发现）时被拒的插件以 Failed 登记，否则（运行期加载）只把错误返回给调用方
    /// </remarks>
    /// <param name="source">插件来源（目录与宿主的授予）</param>
    /// <param name="manifest">插件清单，已核对过隔离级别</param>
    /// <param name="mounts">文件系统映射：客体路径到宿主目录</param>
    /// <param name="keepRejected">被拒时是否仍以 Failed 登记</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已握手的运行时；失败时是说明原因的错误</returns>
    private async Task<Result<WasmPluginRuntime>> DiscoverAsync(PluginSource source, Manifest manifest, IReadOnlyDictionary<string, string> mounts, bool keepRejected, CancellationToken cancellationToken)
    {
        var rejected = Preflight(source, manifest, mounts, out var modulePath);
        // 检查没通过：按目录发现的登记下来供查看，运行期加载的只返回原因
        if (rejected is not null)
        {
            return keepRejected ? await RejectAsync(source, manifest, mounts, rejected, cancellationToken).ConfigureAwait(false) : rejected;
        }

        var added = await _roster.AddAsync(manifest.Id, () => new WasmPluginRuntime(manifest, source.Directory, modulePath!, source.Permissions, mounts, _context, _loggerFactory.CreateLogger<WasmPluginRuntime>()), cancellationToken).ConfigureAwait(false);
        // 同一清单 ID 已在名册里：返回冲突
        if (!added.TryGetValue(out var runtime))
        {
            return added.Error!;
        }

        // 实例化或握手失败的留在名册里，状态是 Failed
        var discovered = await runtime.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        return discovered.IsSuccess ? runtime : discovered.Error!;
    }

    /// <summary>
    /// 实例化任何模块之前的检查：权限、入口与模块文件
    /// </summary>
    /// <remarks>
    /// 通过时返回空并给出模块文件的绝对路径
    /// </remarks>
    /// <param name="source">插件来源（目录与宿主的授予）</param>
    /// <param name="manifest">插件清单</param>
    /// <param name="mounts">文件系统映射：客体路径到宿主目录</param>
    /// <param name="modulePath">模块文件的绝对路径；权限或入口不合格时为 <see langword="null"/></param>
    /// <returns>第一处不合的错误；都通过为 <see langword="null"/></returns>
    private static Error? Preflight(PluginSource source, Manifest manifest, IReadOnlyDictionary<string, string> mounts, out string? modulePath)
    {
        modulePath = null;
        // Wasm 插件的权限按种类判定（capability 看授予、fs 看映射）；授予与入口的核对两个宿主相同
        var checkedEntry = PluginPreflight.Check(source, manifest, permission => IsGranted(permission, source.Permissions, mounts));
        // 权限没有全部授予，或清单没写出合法的入口
        if (!checkedEntry.TryGetValue(out var entry))
        {
            return checkedEntry.Error;
        }

        modulePath = Path.GetFullPath(Path.Combine(source.Directory, entry));
        return File.Exists(modulePath) ? null : PluginPreflight.EntryMissing(modulePath);
    }

    /// <summary>
    /// 以发现时被拒登记：不建实例，插件停在 Failed（<c>lifecycle.md</c> §1）
    /// </summary>
    /// <remarks>
    /// 返回拒绝的原因；同一清单 ID 已登记时返回冲突
    /// </remarks>
    /// <param name="source">插件来源（目录与宿主的授予）</param>
    /// <param name="manifest">插件清单</param>
    /// <param name="mounts">文件系统映射：客体路径到宿主目录</param>
    /// <param name="error">拒绝的原因</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>总是失败：拒绝的原因，或清单 ID 冲突</returns>
    private async Task<Result<WasmPluginRuntime>> RejectAsync(PluginSource source, Manifest manifest, IReadOnlyDictionary<string, string> mounts, Error error, CancellationToken cancellationToken)
    {
        var added = await _roster.AddAsync(
            manifest.Id,
            () =>
            {
                // 不会实例化，模块路径留空
                var runtime = new WasmPluginRuntime(manifest, source.Directory, string.Empty, source.Permissions, mounts, _context, _loggerFactory.CreateLogger<WasmPluginRuntime>());
                runtime.Reject(error);
                return runtime;
            },
            cancellationToken).ConfigureAwait(false);
        return added.IsSuccess ? error : added.Error!;
    }

    /// <summary>
    /// 一项清单权限是否被授予
    /// </summary>
    /// <remarks>
    /// <c>capability:</c> 看宿主授予，<c>fs.read:</c> / <c>fs.write:</c> 看是否映射，其余（含 <c>net.outbound:</c>）不授予
    /// </remarks>
    /// <param name="permission">清单里的权限</param>
    /// <param name="granted">宿主授予的权限</param>
    /// <param name="mounts">文件系统映射：客体路径到宿主目录</param>
    /// <returns>已授予为真</returns>
    private static bool IsGranted(string permission, PluginPermissions granted, IReadOnlyDictionary<string, string> mounts)
    {
        // 能力权限看宿主的授予
        if (permission.StartsWith("capability:", StringComparison.Ordinal))
        {
            return granted.IsGranted(permission);
        }

        // 读目录看宿主有没有映射这个客体路径
        if (permission.StartsWith("fs.read:", StringComparison.Ordinal))
        {
            return mounts.ContainsKey(permission["fs.read:".Length..]);
        }

        // 写目录同样看映射；别的权限都不授予
        return permission.StartsWith("fs.write:", StringComparison.Ordinal) && mounts.ContainsKey(permission["fs.write:".Length..]);
    }

    /// <summary>
    /// 把运行时清单贡献的中间件成组登记进管道
    /// </summary>
    /// <remarks>
    /// 由名册在登记锁内、目录、权限码与代理操作登记成功之后调用。没有贡献中间件时什么都不做；登记被拒时管道不变，返回内核的错误（<c>KERNEL_PIPELINE_003</c> / <c>KERNEL_PIPELINE_001</c>），名册随即撤回刚登记的目录、操作与权限码
    /// </remarks>
    /// <param name="runtime">刚登记的插件</param>
    /// <returns>登记的结果；失败时管道不变</returns>
    private Result UseMiddleware(WasmPluginRuntime runtime)
    {
        // 没有管道，或插件没贡献中间件：没有可登记的
        if (_pipeline is null || runtime.Manifest.Contributes.Pipeline.Count == 0)
        {
            return Result.Success();
        }

        try
        {
            // 成组登记并立即排序核对：运行期没有「之后构建管道时再报」的机会，约束不成立就整组不进
            _pipeline.UseOwned(runtime.Manifest.Id, pipeline => AddMiddleware(pipeline, runtime));
            return Result.Success();
        }
        catch (FrameworkException exception)
        {
            // 次序约束不成立：转成失败返回，由名册撤回整个插件
            return exception.ToError();
        }
    }

    /// <summary>
    /// 把运行时贡献的中间件按归属撤出管道
    /// </summary>
    /// <remarks>
    /// 卸载时由名册在加载卸载锁与登记锁内、把运行时移出名册之前调用。别的中间件以次序约束引用了它的中间件时撤不了（<c>KERNEL_PIPELINE_003</c>），这时管道不变，名册什么都不改、运行时照常服务
    /// </remarks>
    /// <param name="runtime">要卸载的插件</param>
    /// <returns>撤出的结果；失败时管道不变</returns>
    private Result RemoveMiddleware(WasmPluginRuntime runtime)
    {
        // 没有管道：从没登记过中间件
        if (_pipeline is null)
        {
            return Result.Success();
        }

        try
        {
            _pipeline.RemoveOwnedBy(runtime.Manifest.Id);
            return Result.Success();
        }
        catch (FrameworkException exception)
        {
            // 还有别的中间件引用着它：转成失败返回，卸载随之被拒
            return exception.ToError();
        }
    }

    /// <summary>
    /// 运行期才登记的插件：握手里宿主没订阅的（主题，方式）记一条警告
    /// </summary>
    /// <remarks>
    /// 宿主只在配置阶段向消息代理订阅（ADR-0363）：配置阶段发现的插件订阅的与应用经 <see cref="WasmPluginSubscriptions"/> 预先登记的，别的这个插件收不到
    /// </remarks>
    /// <param name="runtime">刚登记的插件</param>
    private void WarnUncovered(WasmPluginRuntime runtime)
    {
        // 还没握手成功：没有声明可核对
        if (runtime.Handshake is not { } handshake)
        {
            return;
        }

        var uncovered = PluginSubscription.Uncovered(handshake, _subscriptions, typeof(WasmPluginEventHandler));
        // 有收不到消息的订阅：插件照常服务，只记警告
        if (uncovered.Count > 0)
        {
            LogLateSubscriptions(_logger, runtime.Manifest.Id, uncovered.Count, string.Join(", ", uncovered.Select(static s => $"{s.Topic} ({PluginSubscriptionModes.ToProto(s.Mode)})")));
        }
    }

    /// <summary>
    /// 记录运行期才登记的插件里宿主没订阅的主题
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="subscriptions">宿主没订阅的条数</param>
    /// <param name="topics">这些主题与订阅方式，逗号分隔</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Wasm plugin {PluginId} was registered after startup; {Subscriptions} of its subscriptions are not subscribed by the host and receive no messages: {Topics}. Subscribe them while configuring with AddWasmPluginSubscription.")]
    private static partial void LogLateSubscriptions(ILogger logger, string pluginId, int subscriptions, string topics);

    /// <summary>
    /// 记录发现阶段失败的插件（宿主继续运行）
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="plugin">插件的清单 ID；清单读不出来的是插件目录</param>
    /// <param name="code">错误码</param>
    /// <param name="message">错误消息</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Wasm plugin {Plugin} failed during discovery: {Code} {Message}")]
    private static partial void LogDiscoveryFailed(ILogger logger, string plugin, string code, string message);

    /// <summary>
    /// 记录发现阶段失败的原文
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="plugin">插件 ID</param>
    /// <param name="detail">运行时给出的原文，可能带模块内部的函数名</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The WebAssembly runtime reported for plugin {Plugin}: {Detail}")]
    private static partial void LogDiscoveryDetail(ILogger logger, string plugin, string detail);

    /// <summary>
    /// 记录插件启动失败（宿主继续运行）
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="code">错误码</param>
    /// <param name="message">错误消息</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Wasm plugin {PluginId} failed to start: {Code} {Message}")]
    private static partial void LogStartFailed(ILogger logger, string pluginId, string code, string message);
}
