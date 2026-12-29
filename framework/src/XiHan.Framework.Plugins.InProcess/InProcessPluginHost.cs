// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Plugins.InProcess;

/// <summary>
/// 进程内插件宿主
/// </summary>
/// <remarks>
/// 每个插件拥有自己的可收集加载上下文与服务容器；失败以 <see cref="Result"/> 返回，不影响宿主。
/// 宿主不向插件下发绑定（插件读整个宿主配置），但在加载插件代码之前按与进程外、Wasm 宿主相同的规则核对清单声明的绑定：必需的没有能用的内容、来源声明的类型与清单不同即加载失败（<see cref="BindingRules"/>，<c>spec/plugin/lifecycle.md</c> §2，ADR-0292）。
/// 绑定按构造时给的 Service Binding 根目录解析，插件经 <see cref="PluginContext.ServiceBindingRoot"/> 拿到同一个值：应用经 <see cref="AppBuilder.UseServiceBindingRoot"/> 指定了根目录时把同一个值交给构造函数，宿主核对的、插件读到的与内核读的才是同一个目录（ADR-0301）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class InProcessPluginHost : IPluginHost, IAsyncDisposable
{
    /// <summary>
    /// 宿主配置
    /// </summary>
    /// <remarks>
    /// 以只读视图传给每个插件的 <see cref="PluginContext"/>
    /// </remarks>
    private readonly IConfiguration _configuration;

    /// <summary>
    /// 解析绑定所用的 Service Binding 根目录
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 即取环境变量 <c>SERVICE_BINDING_ROOT</c>；原样交给每个插件的 <see cref="PluginContext"/>
    /// </remarks>
    private readonly string? _serviceBindingRoot;

    /// <summary>
    /// 宿主日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 已加载插件，按清单 ID 索引
    /// </summary>
    /// <remarks>
    /// 读写都在 <see cref="_gate"/> 内进行
    /// </remarks>
    private readonly Dictionary<string, LoadedPlugin> _plugins = new(StringComparer.Ordinal);

    /// <summary>
    /// 串行化加载、卸载与释放的互斥量，保证同一清单 ID 不会被并发加载两次
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 创建插件宿主
    /// </summary>
    /// <remarks>
    /// 进程内插件按清单中的类型名实例化，需要运行期反射与动态代码
    /// </remarks>
    /// <param name="configuration">宿主配置（只读视图传给插件）</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="serviceBindingRoot">Service Binding 根目录：加载前核对的绑定按它与 <paramref name="configuration"/> 解析，插件经 <see cref="PluginContext.ServiceBindingRoot"/> 拿到同一个值。应用经 <see cref="AppBuilder.UseServiceBindingRoot"/> 指定了根目录时传同一个值；<see langword="null"/> 时取环境变量 <c>SERVICE_BINDING_ROOT</c></param>
    [RequiresUnreferencedCode("In-process plugins load assemblies and instantiate entry types by the names in the manifest; trimmed types may not be found.")]
    [RequiresDynamicCode("In-process plugins instantiate entry types by the names in the manifest, which requires runtime reflection.")]
    public InProcessPluginHost(IConfiguration configuration, ILoggerFactory loggerFactory, string? serviceBindingRoot = null)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger<InProcessPluginHost>();
        _serviceBindingRoot = serviceBindingRoot;
    }

    /// <inheritdoc />
    public IReadOnlyList<PluginStatus> Plugins
    {
        get
        {
            // 同步等待互斥量：属性访问不能异步，且临界区只是复制一份状态快照
            _gate.Wait();
            try
            {
                return _plugins.Values.Select(static p => p.Status).ToList();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "构造函数已声明 RequiresUnreferencedCode。")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "构造函数已声明 RequiresDynamicCode。")]
    public async Task<Result<PluginStatus>> LoadAsync(PluginSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        // 清单、权限与程序集文件的校验不涉及共享状态，放在互斥量之外完成，缩短临界区
        var manifestPath = Path.Combine(source.Directory, ManifestReader.FileName);
        var read = ManifestReader.ReadFile(manifestPath);
        // 清单读不出：来源无效，原因随错误带出
        if (!read.TryGetValue(out var manifest))
        {
            return new Error(PluginErrors.InvalidSource, PluginMessages.ManifestInvalid, MessageArguments.Of(("directory", source.Directory), ("reason", read.Error!.Message)), read.Error);
        }

        // 不是插件清单，或隔离级别不是进程内：不归本宿主加载
        if (manifest.Kind != ManifestKind.Plugin || manifest.Isolation != PluginIsolation.InProcess)
        {
            return new Error(PluginErrors.InvalidSource, PluginMessages.NotInProcess, MessageArguments.Of(("id", manifest.Id), ("kind", manifest.Kind.ToString()), ("isolation", manifest.Isolation?.ToString())));
        }

        // 只有 Wasm 插件能贡献中间件：进程内插件拿到的 PluginContext.Pipeline 恒为空，清单里写的中间件不会生效，
        // 照常加载会让作者以为它生效了。与隔离级别不符同属清单不合格，在加载任何代码之前拒绝，不静默忽略
        if (manifest.Contributes.Pipeline.Count > 0)
        {
            return new Error(PluginErrors.InvalidSource, PluginMessages.PipelineUnsupported, MessageArguments.Of(("id", manifest.Id), ("middleware", string.Join(", ", manifest.Contributes.Pipeline.Select(static p => p.Middleware)))));
        }

        // 权限在加载任何代码之前判定：清单声明了而宿主未授予的权限，一项也不能少
        var missing = source.Permissions.Missing(manifest);
        if (missing.Count > 0)
        {
            return Error.Denied(PluginErrors.PermissionDenied, PluginMessages.PermissionsNotGranted, MessageArguments.Of(("id", manifest.Id), ("permissions", string.Join(", ", missing))));
        }

        // 进程内插件必须写明程序集名与入口类型
        if (string.IsNullOrWhiteSpace(manifest.Package) || string.IsNullOrWhiteSpace(manifest.Entry))
        {
            return new Error(PluginErrors.InvalidSource, PluginMessages.EntryRequired, MessageArguments.Of(("id", manifest.Id)));
        }

        var assemblyPath = Path.Combine(source.Directory, manifest.Package + ".dll");
        // 插件目录里没有清单指明的程序集
        if (!File.Exists(assemblyPath))
        {
            return Error.NotFound(PluginErrors.NotFound, PluginMessages.AssemblyMissing, MessageArguments.Of(("path", assemblyPath)));
        }

        // 绑定同样在加载任何代码之前核对：插件带着缺的或错了类型的连接启动，比加载失败更难查
        if (manifest.Bindings.Count > 0 && FindBindingViolation(manifest) is { } rejected)
        {
            return rejected;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 重复检查必须在互斥量内，否则两个并发加载可能都通过检查
            if (_plugins.ContainsKey(manifest.Id))
            {
                return Error.Conflict(PluginErrors.AlreadyLoaded, PluginMessages.AlreadyLoaded, MessageArguments.Of(("id", manifest.Id)));
            }

            var loaded = await ActivateAsync(manifest, source, assemblyPath, cancellationToken).ConfigureAwait(false);
            // 激活失败：错误原样交回，插件没有登记
            if (!loaded.TryGetValue(out var plugin))
            {
                return loaded.Error!;
            }

            // 激活成功才登记，之后才能查询与卸载
            _plugins[manifest.Id] = plugin;
            LogPluginState(_logger, manifest.Id, plugin.State);
            return plugin.Status;
        }
        finally
        {
            // 成败都放行下一个加载或卸载
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result> UnloadAsync(string manifestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifestId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 先从表里移除再停止：停止期间即使有人查询，也不会再看到这个插件
            if (!_plugins.Remove(manifestId, out var plugin))
            {
                return Error.NotFound(PluginErrors.NotFound, PluginMessages.NotLoaded, MessageArguments.Of(("id", manifestId)));
            }

            await plugin.ShutdownAsync(_logger, cancellationToken).ConfigureAwait(false);
            LogPluginState(_logger, manifestId, plugin.State);
            return Result.Success();
        }
        finally
        {
            // 成败都放行下一个加载或卸载
            _gate.Release();
        }
    }

    /// <summary>
    /// 停止并卸载全部插件
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 逐个停止：一个插件停止或释放出错只记日志，不中断其余插件
            foreach (var plugin in _plugins.Values.ToList())
            {
                await plugin.ShutdownAsync(_logger, CancellationToken.None).ConfigureAwait(false);
            }

            _plugins.Clear();
        }
        finally
        {
            // 全部停完后连互斥量一起释放，宿主从此不能再用
            _gate.Release();
            _gate.Dispose();
        }
    }

    /// <summary>
    /// 在独立加载上下文里加载程序集、实例化入口类型、配置并启动插件
    /// </summary>
    /// <remarks>
    /// 任一步失败都释放已建的容器并卸载上下文，以 <see cref="Result{T}"/> 返回错误。调用方取消时同样释放，再把取消异常原样向上传播；插件自己抛出的取消异常（例如它的请求超时）不是调用方取消，按失败返回
    /// </remarks>
    /// <param name="manifest">插件清单，已核对过隔离级别、权限与绑定</param>
    /// <param name="source">插件来源（目录与宿主的授予）</param>
    /// <param name="assemblyPath">插件主程序集的路径</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已启动的插件；失败时是说明原因的错误</returns>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "构造函数已声明 RequiresUnreferencedCode。")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "构造函数已声明 RequiresUnreferencedCode。")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "构造函数已声明 RequiresDynamicCode。")]
    private async Task<Result<LoadedPlugin>> ActivateAsync(Manifest manifest, PluginSource source, string assemblyPath, CancellationToken cancellationToken)
    {
        var context = new PluginLoadContext(manifest.Id, assemblyPath);
        ServiceProvider? provider = null;
        try
        {
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            var entryType = assembly.GetType(manifest.Entry!, throwOnError: false);
            // 程序集里没有清单写的入口类型
            if (entryType is null)
            {
                context.Unload();
                return Error.NotFound(PluginErrors.NotFound, PluginMessages.EntryNotFound, MessageArguments.Of(("entry", manifest.Entry), ("package", manifest.Package)));
            }

            // 入口类型没有实现 IPlugin
            if (Activator.CreateInstance(entryType) is not IPlugin plugin)
            {
                context.Unload();
                return new Error(PluginErrors.InvalidEntry, PluginMessages.EntryNotPlugin, MessageArguments.Of(("entry", manifest.Entry)));
            }

            // 以文件清单为准：入口类型自带的清单 ID 必须与之一致，防止程序集被放进错误的目录
            if (!string.Equals(plugin.Manifest.Id, manifest.Id, StringComparison.Ordinal))
            {
                context.Unload();
                return new Error(PluginErrors.InvalidEntry, PluginMessages.EntryManifestMismatch, MessageArguments.Of(("actual", plugin.Manifest.Id), ("expected", manifest.Id)));
            }

            // 插件拥有独立的服务容器，不能解析宿主服务；管道暂不开放给插件
            var services = new ServiceCollection();
            // 插件拿到宿主核对绑定时用的同一个根目录：它自己解析出的与核对过的是同一套来源
            plugin.Configure(new PluginContext(manifest, services, _configuration, source.Permissions, pipeline: null, _serviceBindingRoot));
            provider = services.BuildServiceProvider();

            // 等插件启动完成才算加载成功
            await plugin.StartAsync(provider, cancellationToken).ConfigureAwait(false);
            return new LoadedPlugin(manifest, plugin, provider, context);
        }
        catch (Exception exception)
        {
            // 失败与取消都没有登记这个插件，之后没有人会再释放它：先在这里放掉
            var releaseFailure = await ReleaseAsync(provider, context).ConfigureAwait(false);
            if (releaseFailure is not null)
            {
                // 释放也出错：只记日志，返回的仍是最初的原因
                LogPluginFailed(_logger, releaseFailure, manifest.Id);
            }

            // 调用方取消：不是插件的失败，原样抛出
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            // 入口、配置或启动抛出：记日志，转成错误返回
            LogPluginFailed(_logger, exception, manifest.Id);
            return Error.Unexpected(PluginErrors.LoadFailed, PluginMessages.LoadFailed, MessageArguments.Of(("id", manifest.Id), ("reason", exception.Message)), exception is FrameworkException framework ? framework.ToError() : null);
        }
    }

    /// <summary>
    /// 释放插件的容器并卸载它的加载上下文
    /// </summary>
    /// <remarks>
    /// 容器里的对象是插件的代码，释放时可能抛出：上下文照样卸载，异常交回调用方决定怎么报告
    /// </remarks>
    /// <param name="provider">插件私有的服务容器；<see langword="null"/> 表示还没有建</param>
    /// <param name="context">插件的加载上下文</param>
    /// <returns>释放容器时抛出的异常；顺利释放为 <see langword="null"/></returns>
    private static async Task<Exception?> ReleaseAsync(ServiceProvider? provider, PluginLoadContext context)
    {
        try
        {
            // 先释放容器再卸载上下文：容器里对象的类型来自这个上下文
            if (provider is not null)
            {
                await provider.DisposeAsync().ConfigureAwait(false);
            }

            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>
    /// 核对清单声明的绑定
    /// </summary>
    /// <remarks>
    /// 解析与插件自己经 <see cref="BindingResolver.Resolve(IConfiguration, string?)"/> 读到的相同（构造时给的根目录，没给时取环境变量，ADR-0301）；按清单的顺序报第一处不合的，与进程外、Wasm 宿主的 <c>reason</c> 相同。读不出时原因只写异常类型（消息带着挂载路径，完整异常进日志），绑定目录超过大小或条目数的上限时原因是内核的消息（只带绑定名、文件名与上限）。都合格时为 <see langword="null"/>
    /// </remarks>
    /// <param name="manifest">插件清单</param>
    /// <returns>第一处不合的错误；都合格或没有声明绑定时为 <see langword="null"/></returns>
    private Error? FindBindingViolation(Manifest manifest)
    {
        IReadOnlyDictionary<string, BindingValue> resolved;
        try
        {
            resolved = BindingResolver.Resolve(_configuration, _serviceBindingRoot);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 绑定的来源读不出：不加载插件
            LogPluginFailed(_logger, exception, manifest.Id);
            return Error.Unexpected(PluginErrors.LoadFailed, PluginMessages.LoadFailed, MessageArguments.Of(("id", manifest.Id), ("reason", exception.GetType().FullName)));
        }
        catch (FrameworkException exception)
        {
            // 内核判定绑定内容不合格：不加载插件，原因用内核的消息
            LogPluginFailed(_logger, exception, manifest.Id);
            return Error.Unexpected(PluginErrors.LoadFailed, PluginMessages.LoadFailed, MessageArguments.Of(("id", manifest.Id), ("reason", exception.Message)), exception.ToError());
        }

        // 按清单顺序逐项核对，遇到第一处不合就拒绝加载
        foreach (var binding in manifest.Bindings)
        {
            if (BindingRules.FindViolation(binding, resolved.TryGetValue(binding.Name, out var value) ? value : null).TryGetValue(out var reason))
            {
                LogBindingRejected(_logger, manifest.Id, reason);
                return Error.Unexpected(PluginErrors.LoadFailed, PluginMessages.LoadFailed, MessageArguments.Of(("id", manifest.Id), ("reason", reason)));
            }
        }

        return null;
    }

    /// <summary>
    /// 记录清单声明的绑定不合、插件不加载
    /// </summary>
    /// <remarks>
    /// <c>reason</c> 是 <see cref="BindingRules.FindViolation"/> 给出的固定文本，只带绑定名与类型名
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="reason">哪个绑定怎么不合</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Plugin {PluginId} is not loaded: {Reason}.")]
    private static partial void LogBindingRejected(ILogger logger, string pluginId, string reason);

    /// <summary>
    /// 记录插件进入某个生命周期状态
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="state">进入的状态</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Plugin {PluginId} entered {State}.")]
    private static partial void LogPluginState(ILogger logger, string pluginId, LifecycleState state);

    /// <summary>
    /// 记录插件加载或启动期间的未处理异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="pluginId">插件 ID</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Plugin {PluginId} failed.")]
    private static partial void LogPluginFailed(ILogger logger, Exception exception, string pluginId);

    /// <summary>
    /// 一个已加载插件的运行时句柄：实例、专属服务容器与加载上下文，以及当前状态
    /// </summary>
    /// <param name="manifest">插件清单</param>
    /// <param name="plugin">插件入口类型的实例</param>
    /// <param name="provider">插件私有的服务容器</param>
    /// <param name="context">插件的加载上下文</param>
    private sealed class LoadedPlugin(Manifest manifest, IPlugin plugin, ServiceProvider provider, PluginLoadContext context)
    {
        /// <summary>
        /// 当前生命周期状态
        /// </summary>
        /// <remarks>
        /// 加载成功即为 <see cref="LifecycleState.Ready"/>
        /// </remarks>
        public LifecycleState State { get; private set; } = LifecycleState.Ready;

        /// <summary>
        /// 停止或释放失败时的错误
        /// </summary>
        /// <remarks>
        /// 正常情况下为 <c>null</c>
        /// </remarks>
        public Error? Error { get; private set; }

        /// <summary>
        /// 对外暴露的状态快照
        /// </summary>
        public PluginStatus Status => new(manifest, State, Error);

        /// <summary>
        /// 停止插件并释放其容器与加载上下文
        /// </summary>
        /// <remarks>
        /// 停止与释放容器抛出的异常记日志并记为 <see cref="LifecycleState.Failed"/>，不向外抛出。调用方取消停止时同样释放，再把取消异常原样抛出；插件自己抛出的取消异常不是调用方取消，按停止失败处理
        /// </remarks>
        /// <param name="logger">宿主日志</param>
        /// <param name="cancellationToken">取消令牌</param>
        public async Task ShutdownAsync(ILogger logger, CancellationToken cancellationToken)
        {
            // 先进入 Draining 再调停止逻辑：成功到 Stopped，抛出到 Failed
            State = LifecycleState.Draining;
            try
            {
                await plugin.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // 停止逻辑抛出：记下原因并进入 Failed，卸载照常继续
                Fail(logger, exception);
            }
            finally
            {
                // 无论停止成功与否都释放容器并卸载上下文，可收集上下文随之允许被 GC 回收
                if (await ReleaseAsync(provider, context).ConfigureAwait(false) is { } exception)
                {
                    Fail(logger, exception);
                }
            }

            // 停止与释放都没有出错
            if (State == LifecycleState.Draining)
            {
                State = LifecycleState.Stopped;
            }
        }

        /// <summary>
        /// 记下停止或释放抛出的异常，进入 <see cref="LifecycleState.Failed"/>
        /// </summary>
        /// <remarks>
        /// 停止与释放都出错时，状态里留的是先发生的那一个，日志里两个都有
        /// </remarks>
        /// <param name="logger">宿主日志</param>
        /// <param name="exception">异常</param>
        private void Fail(ILogger logger, Exception exception)
        {
            LogPluginFailed(logger, exception, manifest.Id);
            Error ??= Error.Unexpected(PluginErrors.LoadFailed, PluginMessages.StopFailed, details: MessageArguments.Of(("id", manifest.Id), ("reason", exception.Message)));
            State = LifecycleState.Failed;
        }
    }
}
