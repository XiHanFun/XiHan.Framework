// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Wasmtime;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.Hosting;
using XiHan.Framework.Plugins.Protocol.Mapping;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Plugins.Wasm.Instances;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Error = XiHan.Framework.Primitives.Error;
using LifecycleState = XiHan.Framework.Primitives.LifecycleState;

namespace XiHan.Framework.Plugins.Wasm.Runtime;

/// <summary>
/// 一个 Wasm 插件的运行时
/// </summary>
/// <remarks>
/// 模块编译、实例化与握手、配置与启动、串行调用、健康轮询、启动阶段失败与陷阱之后的退避重建、停止（<c>spec/plugin/wasm.md</c> §5），以及经它的操作调用、事件投递与中间件钩子
/// </remarks>
internal sealed partial class WasmPluginRuntime : IPluginRuntime, IPluginCarrier, IDisposable
{
    /// <summary>
    /// 宿主环境
    /// </summary>
    private readonly WasmHostContext _host;

    /// <summary>
    /// 串行化实例的生命周期（实例化、配置、启动、停止、重建）
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 串行化对实例的调用：线性内存不是线程安全的
    /// </summary>
    private readonly SemaphoreSlim _calls = new(1, 1);

    /// <summary>
    /// 显式停止后取消：终止退避中的重建与健康轮询
    /// </summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>
    /// 定时取消能表示的最长时长
    /// </summary>
    /// <remarks>
    /// <see cref="CancellationTokenSource"/> 的延迟上限是 <see cref="uint.MaxValue"/> 减一毫秒（约 49.7 天）
    /// </remarks>
    private static readonly TimeSpan _maxTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1.0);

    /// <summary>
    /// 排过队的调用轮到之后至少能执行多久
    /// </summary>
    /// <remarks>
    /// 中断之后实例要重建。繁忙时轮到的调用往往只剩一点时间，照剩余时间中断会把正常的插件一次次打断，直到用完重建次数（ADR-0401）
    /// </remarks>
    private static readonly TimeSpan _minimumRun = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 宿主导入函数
    /// </summary>
    private readonly WasmHostFunctions _functions;

    /// <summary>
    /// 替换 WASI 睡眠与时钟的实现
    /// </summary>
    private readonly WasiClockShims _shims;

    /// <summary>
    /// 已编译的模块
    /// </summary>
    /// <remarks>
    /// 首次发现时装载
    /// </remarks>
    private WasmModule? _module;

    /// <summary>
    /// 当前实例
    /// </summary>
    /// <remarks>
    /// 没有时为空
    /// </remarks>
    private WasmInstance? _instance;

    /// <summary>
    /// 当前实例的监视（健康轮询）
    /// </summary>
    /// <remarks>
    /// 停止时取消
    /// </remarks>
    private CancellationTokenSource? _monitor;

    /// <summary>
    /// 首次成功握手的结果
    /// </summary>
    /// <remarks>
    /// 重建后核对
    /// </remarks>
    private HandshakeInfo? _handshake;

    /// <summary>
    /// 状态、错误与退避重建
    /// </summary>
    /// <remarks>
    /// 与进程外运行时共用的组件（ADR-0260）；「重新起来」做什么由本类经 <see cref="IPluginCarrier"/> 给出
    /// </remarks>
    private readonly PluginLifecycle _lifecycle;

    /// <summary>
    /// 实例序号，拼进实例 ID
    /// </summary>
    private int _instanceNo;

    /// <summary>
    /// 已显式停止，不再启动也不再重建
    /// </summary>
    private volatile bool _stopping;

    /// <summary>
    /// 已释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 进行中的调用数
    /// </summary>
    /// <remarks>
    /// 操作、事件、中间件钩子与健康轮询进入时加一、离开时减一（<see cref="TryEnter"/> / <see cref="Exit"/>）。卸载时撤回之前已经进入管道的调用可能还在等调用锁，释放前要等它们离开（<see cref="DrainAsync"/>）
    /// </remarks>
    private int _active;

    /// <summary>
    /// 停止之后进行中的调用归零的信号
    /// </summary>
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 创建运行时
    /// </summary>
    /// <param name="manifest">插件清单</param>
    /// <param name="directory">插件目录</param>
    /// <param name="modulePath">模块文件的绝对路径；发现时被拒的插件为空串</param>
    /// <param name="permissions">宿主授予的权限</param>
    /// <param name="mounts">文件系统映射：客体路径到宿主目录</param>
    /// <param name="host">各插件共用的宿主环境</param>
    /// <param name="logger">日志</param>
    public WasmPluginRuntime(Manifest manifest, string directory, string modulePath, PluginPermissions permissions, IReadOnlyDictionary<string, string> mounts, WasmHostContext host, ILogger logger)
    {
        Manifest = manifest;
        Directory = directory;
        ModulePath = modulePath;
        Permissions = permissions;
        Mounts = mounts;
        _host = host;
        Logger = logger;
        // 日志器经属性取：发现阶段的运行时在附着到宿主容器后才换成宿主日志，客体日志要跟着换
        _functions = new WasmHostFunctions(manifest, permissions, host, () => Logger);
        _shims = new WasiClockShims(_functions, host);
        // 时钟每次现取：宿主附着到容器后会换成容器里的时钟
        _lifecycle = new PluginLifecycle(manifest, this, host.Options.RestartLimit, host.Options.RestartWindow, () => _host.Clock, _lifetime.Token);
    }

    /// <summary>
    /// 清单
    /// </summary>
    public Manifest Manifest { get; }

    /// <summary>
    /// 插件目录
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// 模块文件绝对路径
    /// </summary>
    public string ModulePath { get; }

    /// <summary>
    /// 授予的权限
    /// </summary>
    public PluginPermissions Permissions { get; }

    /// <summary>
    /// 文件系统映射：客体路径 → 宿主目录
    /// </summary>
    public IReadOnlyDictionary<string, string> Mounts { get; }

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 宿主附着到容器后换成真正的日志工厂产出的实例
    /// </remarks>
    public ILogger Logger { get; set; }

    /// <summary>
    /// 最近一次实例化失败或调用崩溃的原文
    /// </summary>
    /// <remarks>
    /// 错误会返回给调用方，里面只有陷阱种类；发现阶段还没有宿主日志，原文留在这里由宿主附着之后补记。没有失败过时为 <see langword="null"/>
    /// </remarks>
    public string? FailureDetail { get; private set; }

    /// <summary>
    /// 是否在发现时被拒
    /// </summary>
    /// <remarks>
    /// 清单、权限或模块文件不合格，没有实例可建：停在 Failed，不启动也不重建（<c>lifecycle.md</c> §1）
    /// </remarks>
    public bool IsRejected { get; private set; }

    /// <summary>
    /// 是否懒激活
    /// </summary>
    public bool IsLazy => !Manifest.Activation.Contains("onStartup", StringComparer.Ordinal);

    /// <summary>
    /// 首次成功握手的结果
    /// </summary>
    public HandshakeInfo? Handshake => _handshake;

    /// <summary>
    /// 当前状态
    /// </summary>
    public LifecycleState State => _lifecycle.State;

    /// <summary>
    /// 当前错误
    /// </summary>
    public Error? Error => _lifecycle.Error;

    /// <summary>
    /// 对外的状态快照
    /// </summary>
    /// <remarks>
    /// 带上握手声明的订阅，应用据此核对插件订阅的主题（ADR-0363）
    /// </remarks>
    public PluginStatus Status => _lifecycle.Status with { Subscriptions = PluginSubscription.ToStatus(_handshake) };

    /// <summary>
    /// 实例存在且处于可服务状态
    /// </summary>
    public bool IsServing => _instance is not null && State is LifecycleState.Started or LifecycleState.Ready or LifecycleState.Degraded;

    /// <summary>
    /// 诊断快照
    /// </summary>
    /// <returns>此刻的诊断快照</returns>
    public WasmPluginStatus Describe() => new()
    {
        Status = Status,
        AbiVersion = _instance?.AbiVersion,
        ProtocolVersion = _handshake?.ProtocolVersion,
        Restarts = _lifecycle.Restarts,
        Lazy = IsLazy,
    };

    /// <summary>
    /// 以发现时被拒登记：进入 Failed，之后不启动也不重建
    /// </summary>
    /// <param name="error">拒绝的原因</param>
    public void Reject(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        // 当作已经停止：之后的启动与重建都被挡在外面
        IsRejected = true;
        _stopping = true;
        _lifecycle.Fail(error);
    }

    /// <summary>
    /// 启动阶段失败后按重启策略在后台重建
    /// </summary>
    /// <remarks>
    /// 组装 <c>Configure</c> 请求、<c>xihan_configure</c>、<c>xihan_start</c> 失败与崩溃一样按退避重建实例并计入次数上限，退避期间的调用按不可用失败（<c>spec/plugin/wasm.md</c> §5，ADR-0337）。发现时被拒、已显式停止或已有重建在退避中时什么都不做
    /// </remarks>
    public void ScheduleRestart()
    {
        // 不带调用方的异步流：与崩溃之后的重建一样，回调流的标记与调用方的上下文不能漏进后台的重建
        using (ExecutionContext.SuppressFlow())
        {
            _lifecycle.ScheduleRestart();
        }
    }

    /// <summary>
    /// 探测启动
    /// </summary>
    /// <remarks>
    /// 编译模块、实例化并握手；懒激活的插件随即丢弃实例，其余保持实例等待 <see cref="StartAsync"/>
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>握手结果；失败时是说明原因的错误</returns>
    public async Task<Result<HandshakeInfo>> DiscoverAsync(CancellationToken cancellationToken)
    {
        // 与启动、停止、重建互斥，同一时刻只有一方操作实例
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var launched = await InstantiateAndHandshakeAsync(cancellationToken).ConfigureAwait(false);
            // 没实例化起来或握手不合格：实例已丢弃，状态已记为 Failed
            if (!launched.TryGetValue(out var info))
            {
                return launched.Error!;
            }

            if (IsLazy)
            {
                // 懒激活只为取得声明：实例化在毫秒级，首次调用时再建
                await DropInstanceAsync().ConfigureAwait(false);
                _lifecycle.Enter(LifecycleState.Resolved, null);
            }

            return info;
        }
        finally
        {
            // 成败都让出互斥量
            _gate.Release();
        }
    }

    /// <summary>
    /// 启动（<c>onStartup</c> 的插件）
    /// </summary>
    /// <remarks>
    /// 懒激活的插件什么都不做
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已可服务，或是懒激活的插件为成功；失败时是说明原因的错误</returns>
    public Task<Result> StartAsync(CancellationToken cancellationToken)
        => IsLazy ? Task.FromResult(Result.Success()) : EnsureRunningAsync(cancellationToken);

    /// <summary>
    /// 显式停止：不再重建，调用 <c>xihan_stop</c> 后丢弃实例
    /// </summary>
    /// <remarks>
    /// 开始之后一定做完，不因取消抛出：调用方这时往往已经把插件移出名册，半途放弃会留下没人释放的实例。取消只表示不再请插件收尾，直接丢弃
    /// </remarks>
    /// <param name="reason">停止的原因，随 <c>xihan_stop</c> 告诉插件</param>
    /// <param name="cancellationToken">触发后不再调用 <c>xihan_stop</c></param>
    public async Task StopAsync(string reason, CancellationToken cancellationToken)
    {
        // 已经释放：没有实例可停
        if (_disposed)
        {
            return;
        }

        // 先置停止标志并取消退避中的重建与健康轮询，再排队拿锁
        _stopping = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        // 等锁不带取消令牌：排在前面的启动每一步都有时限，等得到；不等就丢不掉它建起的实例
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // 已经配置或启动过的实例：先进入 Draining，再请插件自行收尾
            if (_instance is { } instance && State is LifecycleState.Configured or LifecycleState.Started or LifecycleState.Ready or LifecycleState.Degraded)
            {
                _lifecycle.Enter(LifecycleState.Draining, null);
                try
                {
                    var stopped = await CallAsync<StopResponse>(instance, "xihan_stop", new StopRequest { GraceSeconds = (uint)Math.Ceiling(_host.Options.CallTimeout.TotalSeconds), Reason = reason }, _host.Options.CallTimeout, null, null, cancellationToken).ConfigureAwait(false);
                    // Stop 调用失败只记日志，照样丢弃实例
                    if (stopped.IsFailure)
                    {
                        LogStopFailed(Logger, Manifest.Id, stopped.Error!.Code);
                    }
                }
                catch (OperationCanceledException)
                {
                    // 停止时限用完，没轮到这次调用：不再请它收尾，照样丢弃实例
                    LogStopFailed(Logger, Manifest.Id, KernelErrors.Cancelled);
                }
            }

            // 丢弃要等调用锁，正在运行的调用先做完
            await DropInstanceAsync().ConfigureAwait(false);
            _lifecycle.Enter(LifecycleState.Stopped, null);
        }
        finally
        {
            // 成败都让出互斥量
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result<object>> InvokeAsync(string operation, ReadOnlyMemory<byte> payload, InvocationContext context)
    {
        // 已经停止：不碰锁与实例，直接答不可用
        if (!TryEnter())
        {
            return _lifecycle.Unavailable();
        }

        try
        {
            var acquired = await AcquireAsync(context.CancellationToken).ConfigureAwait(false);
            // 没有可服务的实例：返回启动失败的原因或不可用
            if (!acquired.TryGetValue(out var instance))
            {
                return acquired.Error!;
            }

            var request = new InvokeRequest { Operation = operation, Payload = ByteString.CopyFrom(payload.Span), Metadata = PluginMetadata.FromContext(context) };
            var response = await CallAsync<InvokeResponse>(instance, "xihan_invoke", request, Timeout(context), context.Deadline, PluginMetadata.TenantOf(context), context.CancellationToken).ConfigureAwait(false);
            // 调用没完成（陷阱、超时、实例已换掉等）：把原因返回给这次调用
            if (!response.TryGetValue(out var invoked))
            {
                return response.Error!;
            }

            // 插件写下的取消原样返回，不按时钟判断是不是超时：截止令牌是谁触发的只有 Resilience 阶段的 DeadlineMiddleware 知道，
            // 由它统一归因（RFC-0004）；按时钟判断时，定时器早于时钟读数到达截止时间会报成取消，晚于时会在调用方取消时报成超时
            return invoked.Status is { Ok: true }
                ? Result.Success<object>(new PluginPayload(invoked.Payload.Memory))
                : PluginErrorMapper.FromStatus(invoked.Status, Manifest.Id, operation).Error!;
        }
        finally
        {
            // 成败都离开：停止的一方在等进行中的调用归零
            Exit();
        }
    }

    /// <summary>
    /// 把一条消息投递给插件
    /// </summary>
    /// <param name="delivery">收到的投递</param>
    /// <param name="context">调用上下文</param>
    /// <returns>插件确认为成功；失败时是宿主或插件给出的错误</returns>
    public async ValueTask<Result> DeliverAsync(MessageDelivery delivery, InvocationContext context)
    {
        // 已经停止：这次投递失败
        if (!TryEnter())
        {
            return _lifecycle.Unavailable();
        }

        try
        {
            var acquired = await AcquireAsync(context.CancellationToken).ConfigureAwait(false);
            // 没有可服务的实例：这次投递失败
            if (!acquired.TryGetValue(out var instance))
            {
                return acquired.Error!;
            }

            // 带上投递的订阅方式，插件据此只交给以这种方式订阅的处理器（ADR-0226）
            var request = new HandleEventRequest { Envelope = PluginEnvelopeMapper.ToProto(delivery.Topic, delivery.Envelope), Metadata = PluginMetadata.FromContext(context), Attempt = (uint)delivery.Attempt, Mode = PluginSubscriptionModes.ToProto(delivery.Mode) };
            var response = await CallAsync<HandleEventResponse>(instance, "xihan_handle_event", request, Timeout(context), context.Deadline, PluginMetadata.TenantOf(context), context.CancellationToken).ConfigureAwait(false);
            // 同上：取消交给 DeadlineMiddleware 归因
            return response.TryGetValue(out var handled) ? PluginErrorMapper.FromStatus(handled.Status, Manifest.Id, "event") : Result.Failure(response.Error!);
        }
        finally
        {
            // 成败都离开：停止的一方在等进行中的调用归零
            Exit();
        }
    }

    /// <summary>
    /// 中间件钩子的一个阶段（<c>before</c> / <c>after</c>）
    /// </summary>
    /// <param name="middleware">清单里的中间件名</param>
    /// <param name="stage">所在的管道阶段</param>
    /// <param name="phase">进入下游之前为 <c>before</c>，之后为 <c>after</c></param>
    /// <param name="context">调用上下文</param>
    /// <param name="outcome">下游的结果；<c>before</c> 阶段为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>插件的决定；失败时是宿主或插件给出的错误</returns>
    public async ValueTask<Result<MiddlewareResponse>> MiddlewareAsync(string middleware, PipelineStage stage, string phase, InvocationContext context, Result? outcome, CancellationToken cancellationToken)
    {
        // 已经停止：钩子答不可用，由中间件关闭调用
        if (!TryEnter())
        {
            return _lifecycle.Unavailable();
        }

        try
        {
            var acquired = await AcquireAsync(cancellationToken).ConfigureAwait(false);
            // 没有可服务的实例：返回启动失败的原因或不可用
            if (!acquired.TryGetValue(out var instance))
            {
                return acquired.Error!;
            }

            var request = new MiddlewareRequest
            {
                Middleware = middleware,
                Stage = stage.ToManifestName(),
                Phase = phase,
                Metadata = PluginMetadata.FromContext(context),
                Operation = context.FindOperation().TryGetValue(out var descriptor) ? descriptor.Id : string.Empty,
            };
            // 只有 after 阶段带下游的结果
            if (outcome is { } downstream)
            {
                request.Outcome = PluginErrorMapper.ToStatus(downstream);
            }

            return await CallAsync<MiddlewareResponse>(instance, "xihan_middleware", request, _host.Options.MiddlewareTimeout, null, PluginMetadata.TenantOf(context), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 成败都离开：停止的一方在等进行中的调用归零
            Exit();
        }
    }

    /// <summary>
    /// 等停止之前进入的调用都离开
    /// </summary>
    /// <remarks>
    /// 在 <see cref="StopAsync"/> 之后、<see cref="Dispose"/> 之前调用：卸载时撤回之前已经进入管道的调用（在途的操作、中间件钩子）可能还在等调用锁或生命周期锁，释放了它们会撞上已释放的对象（ADR-0088）。停止时实例已经丢弃，它们拿到锁后只会按不可用返回，很快离开
    /// </remarks>
    public Task DrainAsync()
    {
        // _stopping 已为真：此后进来的调用都在 TryEnter 里直接离开；此刻没有进行中的调用就不用等
        if (Volatile.Read(ref _active) == 0)
        {
            _idle.TrySetResult();
        }

        return _idle.Task;
    }

    /// <summary>
    /// 登记一个进行中的调用
    /// </summary>
    /// <remarks>
    /// 停止之后返回假并不登记，调用方直接按不可用返回、不碰调用锁与实例。先加一再看停止标志：与 <see cref="DrainAsync"/> 先置停止标志再看计数配对，两边至少有一边看到对方
    /// </remarks>
    /// <returns>已登记、可以继续为真；已经停止为假</returns>
    private bool TryEnter()
    {
        Interlocked.Increment(ref _active);
        // 没在停止：登记有效，离开时由调用方配对 Exit
        if (!_stopping)
        {
            return true;
        }

        // 已经停止：撤回刚才的登记
        Exit();
        return false;
    }

    /// <summary>
    /// 一个进行中的调用离开
    /// </summary>
    /// <remarks>
    /// 停止之后最后一个离开的调用放行等在 <see cref="DrainAsync"/> 上的释放
    /// </remarks>
    private void Exit()
    {
        // 停止之后最后一个离开的：放行等着释放的一方
        if (Interlocked.Decrement(ref _active) == 0 && _stopping)
        {
            _idle.TrySetResult();
        }
    }

    /// <summary>
    /// 释放同步原语与模块
    /// </summary>
    /// <remarks>
    /// 调用前应已 <see cref="StopAsync"/>
    /// </remarks>
    public void Dispose()
    {
        // 重复释放：什么都不做
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DropInstanceCore();
        _module?.Dispose();
        _lifetime.Dispose();
        _functions.Pump.Dispose();
        _calls.Dispose();
        _gate.Dispose();
    }

    /// <summary>
    /// 取可服务的实例
    /// </summary>
    /// <remarks>
    /// 没有在运行就按需启动（懒激活、停止后的首次调用）；退避中的重建不被绕过，重建次数用完之后不再重建，直到卸载再加载（<c>lifecycle.md</c> §6）
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>可服务的实例；没有时是说明原因的错误</returns>
    private async Task<Result<WasmInstance>> AcquireAsync(CancellationToken cancellationToken)
    {
        // 实例只读一次：停止、卸载与崩溃处理随时可能把它置空，先判在服务再读第二次可能拿到空，
        // 而 CallAsync 在调用锁里核对的是「仍是同一个实例」，空对空会被当成同一个
        if (Serving() is { } serving)
        {
            return serving;
        }

        // 先读退避标志再读用完标志，与生命周期组件置标志的次序相反，不会两个都读成假
        if (_stopping || _lifecycle.IsRestartPending || _lifecycle.IsRestartLimitReached)
        {
            return _lifecycle.Unavailable();
        }

        // 还没有实例在服务：按需启动，同时到来的调用在互斥量上排队
        var running = await EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
        // 按需启动没成功：把原因返回给这次调用
        if (running.IsFailure)
        {
            return running.Error!;
        }

        // 启动之后再看一眼：这期间可能又崩溃或被停止
        return Serving() is { } started ? started : _lifecycle.Unavailable();
    }

    /// <summary>
    /// 可服务的当前实例
    /// </summary>
    /// <remarks>
    /// 实例为空或状态不在服务中时为空
    /// </remarks>
    /// <returns>当前实例；不在服务中时为 <see langword="null"/></returns>
    private WasmInstance? Serving()
    {
        var instance = _instance;
        return instance is not null && State is LifecycleState.Started or LifecycleState.Ready or LifecycleState.Degraded ? instance : null;
    }

    /// <summary>
    /// 保证实例存在并已 <c>Start</c>：必要时实例化、握手、配置、启动并开始健康轮询
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已可服务为成功；失败时是说明原因的错误</returns>
    private async Task<Result> EnsureRunningAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 拿到锁后再判一次：崩溃处理可能刚在锁内把实例丢掉并排了退避重建，等锁的调用不能抢在退避前重建
            if (_stopping || _lifecycle.IsRestartPending)
            {
                return _lifecycle.Unavailable();
            }

            // 等锁期间别的调用已经启动好了
            if (IsServing)
            {
                return Result.Success();
            }

            // 拿到锁后再判一次用完：排在锁上的调用可能在次数用完之前就过了 AcquireAsync 的判断，这时不能再重建实例
            if (_lifecycle.IsRestartLimitReached)
            {
                return _lifecycle.Unavailable();
            }

            // 没有实例才重新实例化并握手；发现阶段留着的实例直接往下配置
            if (_instance is null)
            {
                var launched = await InstantiateAndHandshakeAsync(cancellationToken).ConfigureAwait(false);
                // 没实例化起来或握手不合格：状态已记为 Failed
                if (launched.IsFailure)
                {
                    return launched.Error!;
                }
            }

            var instance = _instance!;
            // 请求在调用之前组装：工作目录备不出来、绑定读不出来（挂载的目录读失败）与配置这一步失败同样处理，丢弃实例、记为 Failed，由宿主排的退避重建再试（懒激活的首次调用是下一次调用再试）
            var request = BuildConfigure();
            if (!request.TryGetValue(out var configure))
            {
                await DropInstanceAsync().ConfigureAwait(false);
                _lifecycle.Fail(request.Error!);
                return request.Error!;
            }

            var configured = await StepAsync<ConfigureResponse>(instance, "xihan_configure", configure, static r => r.Status, "configure", cancellationToken).ConfigureAwait(false);
            // 配置没成功：实例已丢弃，状态已记为 Failed
            if (configured.IsFailure)
            {
                return configured;
            }

            // Resolved → Configured，接着启动
            _lifecycle.Enter(LifecycleState.Configured, null);
            var started = await StepAsync<StartResponse>(instance, "xihan_start", new StartRequest(), static r => r.Status, "start", cancellationToken).ConfigureAwait(false);
            // 启动没成功：实例已丢弃，状态已记为 Failed
            if (started.IsFailure)
            {
                return started;
            }

            // Configured → Ready：可以服务，开始健康轮询
            _lifecycle.Enter(LifecycleState.Ready, null);
            LogStarted(Logger, Manifest.Id, instance.AbiVersion, _handshake?.Sdk ?? string.Empty);
            StartMonitoring(instance);
            return Result.Success();
        }
        finally
        {
            // 成败都让出互斥量
            _gate.Release();
        }
    }

    /// <summary>
    /// 编译（首次）、实例化并握手
    /// </summary>
    /// <remarks>
    /// 成功后实例保持、状态为 Resolved
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>握手结果；失败时是说明原因的错误</returns>
    private async Task<Result<HandshakeInfo>> InstantiateAndHandshakeAsync(CancellationToken cancellationToken)
    {
        // 模块只编译一次，之后重建实例都用这份编译结果
        if (_module is null)
        {
            var loaded = WasmModule.Load(_host.Engine, ModulePath, Manifest.Id);
            // 文件读不出、编译不过或不合 ABI：没有模块可用
            if (!loaded.TryGetValue(out var module))
            {
                _lifecycle.Fail(loaded.Error!);
                return loaded.Error!;
            }

            var consistency = CheckDeclarations(module);
            // 清单与模块的导出对不上：释放刚编译的模块
            if (consistency.IsFailure)
            {
                module.Dispose();
                _lifecycle.Fail(consistency.Error!);
                return consistency.Error!;
            }

            _module = module;
        }

        WasmInstance instance;
        try
        {
            instance = await Task.Run(() => new WasmInstance(_host.Engine, _module, _functions, BuildWasi(), _host.Options.MemoryLimitBytes, _host.Options.MaxTableElements, _shims, _host.Options.EpochInterval, _host.Options.CallTimeout), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is WasmtimeException or InvalidOperationException)
        {
            // 链接不上宿主的导入，或初始化时陷入陷阱：记为 Failed。错误里只写陷阱种类或异常类型，原文只进日志
            FailureDetail = exception.Message;
            LogInstantiationFailed(Logger, Manifest.Id, exception);
            var trap = exception is TrapException trapped ? trapped.Type.ToString() : exception.GetType().FullName;
            var error = Error.Unexpected(PluginErrors.Crashed, PluginMessages.ModuleTrapped, details: MessageArguments.Of(("id", Manifest.Id), ("trap", trap)));
            _lifecycle.Fail(error);
            return error;
        }

        // 宿主不支持这个 ABI 版本：丢弃实例，记为 Failed
        if (!PluginProtocol.SupportedVersions.Contains(instance.AbiVersion))
        {
            instance.Dispose();
            var error = new Error(PluginErrors.InvalidModule, PluginMessages.ModuleInvalid, MessageArguments.Of(("id", Manifest.Id), ("reason", $"ABI version {instance.AbiVersion} is not supported")));
            _lifecycle.Fail(error);
            return error;
        }

        // 实例先就位再调用：调用时核对的就是它是不是当前实例
        _instance = instance;
        Result<HandshakeResponse> handshake;
        try
        {
            handshake = await CallAsync<HandshakeResponse>(instance, "xihan_handshake", BuildHandshake(), _host.Options.CallTimeout, null, null, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // 握手之前就被取消：实例不能留着，下一次启动看到已有实例会跳过握手直接配置
            await DropInstanceAsync().ConfigureAwait(false);
            throw;
        }

        // 握手调用失败：丢弃实例，记为 Failed
        if (!handshake.TryGetValue(out var response))
        {
            await DropInstanceAsync().ConfigureAwait(false);
            _lifecycle.Fail(handshake.Error!);
            return handshake.Error!;
        }

        var validated = HandshakeValidator.Validate(Manifest, response, _host.Primitives, PluginIsolation.Wasm);
        // 这个载体承载不了流式操作：按握手不合格处理
        if (validated.TryGetValue(out var info) && info.Operations.Any(static o => o.Streaming))
        {
            validated = new Error(PluginErrors.HandshakeMismatch, PluginMessages.HandshakeMismatch, MessageArguments.Of(("id", Manifest.Id), ("reason", "streaming operations are not supported by the Wasm carrier")));
        }

        // 握手内容不合格：丢弃实例，记为 Failed
        if (!validated.TryGetValue(out info))
        {
            await DropInstanceAsync().ConfigureAwait(false);
            _lifecycle.Fail(validated.Error!);
            return validated.Error!;
        }

        // 操作与订阅按首次握手登记：重建之后的声明必须与首次相同
        if (_handshake is { } previous && !previous.IsSameAs(info))
        {
            await DropInstanceAsync().ConfigureAwait(false);
            var error = new Error(PluginErrors.HandshakeMismatch, PluginMessages.HandshakeMismatch, MessageArguments.Of(("id", Manifest.Id), ("reason", "the declarations changed since the plugin was first loaded")));
            _lifecycle.Fail(error);
            return error;
        }

        // 声明了订阅却没有导出事件入口：消息送不进去
        if (info.Subscriptions.Count > 0 && !_module.HasEventHandler)
        {
            await DropInstanceAsync().ConfigureAwait(false);
            var error = new Error(PluginErrors.InvalidModule, PluginMessages.ModuleInvalid, MessageArguments.Of(("id", Manifest.Id), ("reason", "the module declares subscriptions but does not export 'xihan_handle_event'")));
            _lifecycle.Fail(error);
            return error;
        }

        // 声明只留首次握手的；状态进入 Resolved
        _handshake ??= info;
        _lifecycle.Enter(LifecycleState.Resolved, null);
        LogHandshake(Logger, Manifest.Id, info.ProtocolVersion, info.Operations.Count, info.Subscriptions.Count);
        // 有暴露面没生效：多半是名字写错了，不提醒的话操作就悄悄不对外发布
        if (info.IgnoredExposures.Count > 0)
        {
            LogIgnoredExposures(Logger, Manifest.Id, string.Join(", ", info.IgnoredExposures));
        }

        return info;
    }

    /// <summary>
    /// 清单与模块导出的一致性
    /// </summary>
    /// <remarks>
    /// 贡献了中间件必须导出 <c>xihan_middleware</c>，中间件阶段不得是 <c>handle</c>
    /// </remarks>
    /// <param name="module">已校验过 ABI 的模块</param>
    /// <returns>一致为成功；否则是说明原因的错误</returns>
    private Result CheckDeclarations(WasmModule module)
    {
        // 贡献了中间件却没有导出钩子：调不到它
        if (Manifest.Contributes.Pipeline.Count > 0 && !module.HasMiddleware)
        {
            return new Error(PluginErrors.InvalidModule, PluginMessages.ModuleInvalid, MessageArguments.Of(("id", Manifest.Id), ("reason", "the manifest contributes middleware but the module does not export 'xihan_middleware'")));
        }

        foreach (var contribution in Manifest.Contributes.Pipeline)
        {
            // handle 阶段执行的是操作本身，不接受插件的中间件
            if (contribution.Stage == PipelineStage.Handle)
            {
                return new Error(PluginErrors.InvalidModule, PluginMessages.ModuleInvalid, MessageArguments.Of(("id", Manifest.Id), ("reason", $"middleware '{contribution.Middleware}' must not be contributed to the handle stage")));
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 执行一个生命周期调用（配置 / 启动）：失败丢弃实例并记为 Failed
    /// </summary>
    /// <remarks>
    /// 中途被取消时同样丢弃实例，但不算插件失败：状态回到 Resolved，取消照常抛给调用方
    /// </remarks>
    /// <typeparam name="TResponse">响应的类型</typeparam>
    /// <param name="instance">要调用的实例</param>
    /// <param name="export">导出函数名</param>
    /// <param name="request">请求</param>
    /// <param name="status">从响应里取状态</param>
    /// <param name="phase">阶段名，写进错误</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；失败时实例已丢弃、状态已是 Failed</returns>
    private async Task<Result> StepAsync<TResponse>(WasmInstance instance, string export, IMessage request, Func<TResponse, Status?> status, string phase, CancellationToken cancellationToken)
        where TResponse : IMessage<TResponse>, new()
    {
        Result<TResponse> called;
        try
        {
            called = await CallAsync<TResponse>(instance, export, request, _host.Options.CallTimeout, null, null, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // 停在半途的实例不能接着用：留着它，下一次启动会再配置一遍；丢掉后从实例化、握手重新走起
            await DropInstanceAsync().ConfigureAwait(false);
            _lifecycle.Enter(LifecycleState.Resolved, null);
            throw;
        }

        Error error;
        // 调用完成了，再看插件报的是成功还是失败
        if (called.TryGetValue(out var response))
        {
            var result = PluginErrorMapper.FromStatus(status(response), Manifest.Id, phase);
            // 插件答成功：可以进入下一步
            if (result.IsSuccess)
            {
                return result;
            }

            // 插件报失败：它给的错误作为原因带上
            error = Error.Unexpected(PluginErrors.Unexpected, PluginMessages.ProcessFailed, MessageArguments.Of(("id", Manifest.Id), ("phase", phase), ("reason", result.Error!.Code)), result.Error);
        }
        else
        {
            // 调用本身失败（陷阱、超时等）：用调用的错误
            error = called.Error!;
        }

        // 失败一律丢弃实例并记为 Failed
        await DropInstanceAsync().ConfigureAwait(false);
        _lifecycle.Fail(error);
        return error;
    }

    /// <summary>
    /// 串行地做一次调用并解码响应
    /// </summary>
    /// <remarks>
    /// 陷阱、超时与无响应都让实例失效（在途的崩溃处理由 <see cref="HandleCrashAsync"/> 负责）。排队时间计入时限（<c>wasm.md</c> §5）：还没轮到就到截止时间的不进客体、实例留着，轮到时扣掉已经用去的时间（ADR-0401）。
    /// <paramref name="tenant"/> 是宿主随这次调用交给插件的租户，期间的回调与发布只能带它（ADR-0195）
    /// </remarks>
    /// <typeparam name="TResponse">响应的类型</typeparam>
    /// <param name="instance">要调用的实例</param>
    /// <param name="export">导出函数名</param>
    /// <param name="request">请求</param>
    /// <param name="timeout">这次调用的时限，从进入这里算起</param>
    /// <param name="deadline">调用上下文的截止时间；没有时为 <see langword="null"/></param>
    /// <param name="tenant">随这次调用交给插件的租户；没有时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>解码后的响应；失败时是说明原因的错误</returns>
    private async Task<Result<TResponse>> CallAsync<TResponse>(WasmInstance instance, string export, IMessage request, TimeSpan timeout, DateTimeOffset? deadline, string? tenant, CancellationToken cancellationToken)
        where TResponse : IMessage<TResponse>, new()
    {
        var encoded = PluginJsonCodec.Encode(request);
        // 当前调用的截止时间：调用上下文的截止时间（操作与事件），或从进入这里算起的时限；排队、客体的执行与期间的导入回调都受它约束（wasm.md §4、§5）
        var budget = _host.Clock.GetUtcNow() + timeout;
        if (deadline is { } limit && limit < budget)
        {
            budget = limit;
        }

        WasmCallOutcome outcome;
        var reentrant = _functions.Pump.IsReentrant;
        // 再入时要调的已经不是当前实例：不能进入
        if (reentrant && !ReferenceEquals(_instance, instance))
        {
            return _lifecycle.Unavailable();
        }

        // 插件自己的回调引发的再入（回调 → 宿主管道 → 本插件的中间件、操作或订阅）：调用锁由外层调用持有，
        // 等它会死锁，所以回到执行线程上、在导入函数返回前同步完成，受外层调用的截止时间约束；外层已结束时走普通路径
        if (!reentrant || !_functions.Pump.TryRunNested(() => instance.CallNested(export, encoded), out outcome))
        {
            // 前面的调用占着实例，到截止时间还没轮到：不再等
            if (!await WaitForTurnAsync(budget, cancellationToken).ConfigureAwait(false))
            {
                return ExpiredBeforeStart();
            }

            try
            {
                // 等锁期间实例已经丢弃或换掉：不能再调用
                if (!ReferenceEquals(_instance, instance))
                {
                    return _lifecycle.Unavailable();
                }

                // Wasm 执行是同步的 CPU 工作：放到线程池，不占用调用方的异步链
                outcome = await Task.Run(() => RunOuterCall(instance, export, encoded, timeout, budget, tenant, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // 成败都放行下一个调用
                _calls.Release();
            }
        }

        switch (outcome.Status)
        {
            case WasmCallStatus.Success:
                var decoded = PluginJsonCodec.Decode<TResponse>(outcome.Response);
                // 响应解析不出：实例不再可信，后台按崩溃重建
                if (decoded is null)
                {
                    var invalid = Error.Unexpected(PluginErrors.Unexpected, PluginMessages.ProcessFailed, details: MessageArguments.Of(("id", Manifest.Id), ("phase", export), ("reason", "the response is not a valid JSON message")));
                    Background(() => HandleCrashAsync(instance, invalid));
                    return invalid;
                }

                return decoded;
            case WasmCallStatus.Exhausted:
                // 内存给不出来，或响应越界：只让这次调用失败，实例留着
                return Error.Unavailable(PluginErrors.ResourceExhausted, PluginMessages.SandboxExhausted, MessageArguments.Of(("id", Manifest.Id), ("reason", outcome.Detail)));
            case WasmCallStatus.Expired:
                // 客体没有运行过，状态没有问题：只让这次调用失败，实例留着
                return ExpiredBeforeStart();
            case WasmCallStatus.Timeout:
                // 中断后客体状态不可信：按崩溃重建，调用方得到超时
                Background(() => HandleCrashAsync(instance, new Error(PluginErrors.Timeout, PluginMessages.ProcessTimeout, MessageArguments.Of(("id", Manifest.Id), ("phase", export)))));
                return new Error(KernelErrors.DeadlineExceeded, KernelMessages.DeadlineExceeded);
            default:
                // 这个错误会返回给调用方，陷阱原文可能带模块内部的函数名：错误里只写陷阱种类，原文只进日志
                FailureDetail = outcome.Detail;
                LogCallCrashed(Logger, Manifest.Id, export, outcome.Detail);
                var crashed = Error.Unexpected(PluginErrors.Crashed, PluginMessages.ModuleTrapped, details: MessageArguments.Of(("id", Manifest.Id), ("trap", outcome.Summary)));
                Background(() => HandleCrashAsync(instance, crashed));
                return crashed;
        }
    }

    /// <summary>
    /// 排队等实例，最多等到这次调用的截止时间
    /// </summary>
    /// <remarks>
    /// 等到了就持有调用锁，由调用方释放；调用方先取消时抛出 <see cref="OperationCanceledException"/>
    /// </remarks>
    /// <param name="budget">这次调用的截止时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>轮到了为真；截止时间先到为假</returns>
    private async ValueTask<bool> WaitForTurnAsync(DateTimeOffset budget, CancellationToken cancellationToken)
    {
        // 没有别的调用占着实例：直接拿到，不必起计时器
        if (_calls.Wait(TimeSpan.Zero, cancellationToken))
        {
            return true;
        }

        var remaining = budget - _host.Clock.GetUtcNow();
        // 进来时就已经过了截止时间：不排队
        if (remaining <= TimeSpan.Zero)
        {
            return false;
        }

        // 时限长过计时器能表示的范围：不会等那么久，不起计时器（ADR-0203）
        using var timer = new CancellationTokenSource(remaining > _maxTimerDuration ? System.Threading.Timeout.InfiniteTimeSpan : remaining, _host.Clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            await _calls.WaitAsync(linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested)
        {
            // 截止时间到了：不论调用方是否也取消了，都算超时（RFC-0003 第 1 条）
            return false;
        }
    }

    /// <summary>
    /// 在执行线程上做一次外层调用，排队用掉的时间不再给它
    /// </summary>
    /// <remarks>
    /// 剩余不足 <see cref="_minimumRun"/> 时给到这么多，但不超过原来的时限
    /// </remarks>
    /// <param name="instance">要调用的实例</param>
    /// <param name="export">导出函数名</param>
    /// <param name="request">请求的 UTF-8 JSON 字节</param>
    /// <param name="timeout">这次调用原来的时限</param>
    /// <param name="budget">这次调用的截止时间</param>
    /// <param name="tenant">随这次调用交给插件的租户；没有时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>调用的结果；开始之前就到了截止时间时是 <see cref="WasmCallStatus.Expired"/></returns>
    private WasmCallOutcome RunOuterCall(WasmInstance instance, string export, byte[] request, TimeSpan timeout, DateTimeOffset budget, string? tenant, CancellationToken cancellationToken)
    {
        // 等调用锁与等线程都用掉了时间：开始执行时再算还剩多少
        var remaining = budget - _host.Clock.GetUtcNow();
        // 已经没有时间：不进客体，免得刚开始就被中断、白白重建实例
        if (remaining <= TimeSpan.Zero)
        {
            return WasmCallOutcome.Failed(WasmCallStatus.Expired, $"the deadline passed before '{export}' started");
        }

        // 剩得太少时放宽到最短执行时间，正常的调用来得及做完；写坏的最多晚这么久被中断
        var limit = remaining > _minimumRun ? remaining : _minimumRun;
        // 不超过原来的时限：时限本来就短的照旧，系统时间往回调过、剩余变长时也不会多给
        return _functions.RunCall(() => instance.Call(export, request, limit < timeout ? limit : timeout), budget, tenant, cancellationToken);
    }

    /// <summary>
    /// 还没进入客体就过了截止时间的错误
    /// </summary>
    /// <returns>超时的错误，消息说明调用没有开始</returns>
    private static Error ExpiredBeforeStart() => new(KernelErrors.DeadlineExceeded, KernelMessages.DeadlineBeforeStart);

    /// <summary>
    /// 启动后台工作
    /// </summary>
    /// <remarks>
    /// 同步前缀立刻执行（崩溃标记要先于调用方拿到结果），之后的延续不带当前异步流——回调流的标记不能漏进健康轮询与崩溃重建，否则它们的调用会被当成再入
    /// </remarks>
    /// <param name="work">要启动的后台工作</param>
    private static void Background(Func<Task> work)
    {
        using (ExecutionContext.SuppressFlow())
        {
            _ = work();
        }
    }

    /// <summary>
    /// 运行期崩溃
    /// </summary>
    /// <remarks>
    /// 若该实例仍是当前实例则丢弃、记为 Failed 并按退避重建；启动阶段的失败由各自的路径记下、由宿主排退避重建（<see cref="ScheduleRestart"/>），这里不重复
    /// </remarks>
    /// <param name="instance">出错的实例</param>
    /// <param name="error">崩溃的原因</param>
    private async Task HandleCrashAsync(WasmInstance instance, Error error)
    {
        // 已显式停止：实例由停止的一方丢弃
        if (_stopping)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 已经换了实例，或还在启动阶段：这里不处理
            if (!ReferenceEquals(_instance, instance) || State is LifecycleState.Declared or LifecycleState.Resolved or LifecycleState.Configured)
            {
                return;
            }

            // 先排退避重建再丢实例：同一次调用的 after 阶段等中间件会紧跟着取实例，不能让它抢先重建
            _lifecycle.MarkRestartPending();
            await DropInstanceAsync().ConfigureAwait(false);
            _lifecycle.Fail(error);
            LogCrashed(Logger, Manifest.Id, error.Message);
        }
        finally
        {
            // 让出互斥量：接下来的重建自己要拿这把锁
            _gate.Release();
        }

        await _lifecycle.RestartAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    bool IPluginCarrier.IsStopped => _stopping;

    /// <inheritdoc />
    /// <remarks>
    /// 重建实例并重走握手、配置、启动（<c>spec/plugin/wasm.md</c> §5）
    /// </remarks>
    Task<Result> IPluginCarrier.RecoverAsync(CancellationToken cancellationToken) => EnsureRunningAsync(cancellationToken);

    /// <inheritdoc />
    void IPluginCarrier.OnStateEntered(LifecycleState state) => LogState(Logger, Manifest.Id, state);

    /// <inheritdoc />
    void IPluginCarrier.OnRestartScheduled(TimeSpan delay, int attempt) => LogRestartScheduled(Logger, Manifest.Id, delay, attempt);

    /// <inheritdoc />
    void IPluginCarrier.OnRestarted(int restarts) => LogRestarted(Logger, Manifest.Id, restarts);

    /// <inheritdoc />
    void IPluginCarrier.OnRestartFaulted(Exception exception) => LogRestartFaulted(Logger, Manifest.Id, exception);

    /// <inheritdoc />
    void IPluginCarrier.OnRestartLimitReached(int limit, TimeSpan window) => LogRestartLimit(Logger, Manifest.Id, limit, window);

    /// <summary>
    /// 开始健康轮询
    /// </summary>
    /// <param name="instance">要监视的实例</param>
    private void StartMonitoring(WasmInstance instance)
    {
        _monitor?.Dispose();
        // 运行时停止或实例丢弃时都会取消这次监视
        var monitor = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _monitor = monitor;
        Background(() => HealthLoopAsync(instance, monitor.Token));
    }

    /// <summary>
    /// 每 <see cref="WasmPluginOptions.HealthInterval"/> 调一次 <c>xihan_health</c>
    /// </summary>
    /// <remarks>
    /// 连续失败达到阈值即按崩溃处理
    /// </remarks>
    /// <param name="instance">要监视的实例</param>
    /// <param name="token">停止监视时取消</param>
    private async Task HealthLoopAsync(WasmInstance instance, CancellationToken token)
    {
        var failures = 0;
        // 停止监视或实例已经换掉就结束
        while (!token.IsCancellationRequested && ReferenceEquals(_instance, instance))
        {
            try
            {
                await Task.Delay(_host.Options.HealthInterval, _host.Clock, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 停止监视：直接结束
                return;
            }

            // 停止之后不再轮询；登记为进行中的调用，释放运行时前会等这一轮结束
            if (!ReferenceEquals(_instance, instance) || !TryEnter())
            {
                return;
            }

            Result<HealthResponse> health;
            try
            {
                health = await CallAsync<HealthResponse>(instance, "xihan_health", new HealthRequest(), _host.Options.CallTimeout, null, null, token).ConfigureAwait(false);
            }
            finally
            {
                // 这一轮调用已经离开，不再挡着释放
                Exit();
            }

            // 探测成功：失败次数重新计
            if (health.TryGetValue(out var response))
            {
                failures = 0;
                // 插件自报 Failed 或已显式停止：不再轮询
                if (!Apply(instance, response))
                {
                    return;
                }
            }
            else if (health.Error!.MessageKey == KernelMessages.DeadlineBeforeStart)
            {
                // 实例一直忙着别的调用，探测没有轮到：说明不了它坏没坏，失败次数不变
                continue;
            }
            else if (++failures >= _host.Options.HealthFailures)
            {
                // 连续失败达到阈值：按崩溃丢弃实例并退避重建
                LogHealthLost(Logger, Manifest.Id, failures);
                await HandleCrashAsync(instance, health.Error!).ConfigureAwait(false);
                return;
            }
        }
    }

    /// <summary>
    /// 采纳一次健康应答
    /// </summary>
    /// <remarks>
    /// 插件自报 Failed 时按崩溃处理。返回是否继续轮询
    /// </remarks>
    /// <param name="instance">给出这次应答的实例</param>
    /// <param name="health">健康应答</param>
    /// <returns>可以继续轮询为真</returns>
    private bool Apply(WasmInstance instance, HealthResponse health)
    {
        // 已显式停止：健康结果不再改变状态
        if (_stopping)
        {
            return false;
        }

        var (state, error) = PluginHealth.Read(health, Manifest.Id);
        if (state == LifecycleState.Failed)
        {
            // 自报 Failed 的实例不再可信：按崩溃丢弃并退避重建，没带错误时记成一次陷阱
            Background(() => HandleCrashAsync(instance, error ?? Error.Unexpected(PluginErrors.Crashed, PluginMessages.ModuleTrapped, details: MessageArguments.Of(("id", Manifest.Id), ("trap", "the plugin reported Failed")))));
            return false;
        }

        // 报的是插件能自报的状态才采纳，否则状态不变
        if (state is { } reported)
        {
            _lifecycle.Enter(reported, error);
        }

        return true;
    }

    /// <summary>
    /// 组装握手请求：没有回调端点，回调经导入函数
    /// </summary>
    /// <returns>握手请求，实例 ID 每次都不同</returns>
    private HandshakeRequest BuildHandshake()
    {
        var request = new HandshakeRequest
        {
            Primitives = (uint)_host.Primitives,
            InstanceId = $"{Manifest.Id}#{Interlocked.Increment(ref _instanceNo).ToString(CultureInfo.InvariantCulture)}",
            Host = new HostInfo { FrameworkVersion = FrameworkInfo.Version, Sdk = "dotnet", SdkVersion = Environment.Version.ToString(), Application = _host.Application },
            DefaultLocale = _host.DefaultLocale,
        };
        request.ProtocolVersions.AddRange(PluginProtocol.SupportedVersions);
        return request;
    }

    /// <summary>
    /// 组装 <c>Configure</c> 请求
    /// </summary>
    /// <remarks>
    /// 配置节 JSON、已授予权限（含已映射的文件系统权限）、清单声明的绑定与工作目录。缺省的工作目录根要先核对是私有的，子目录只给本用户（ADR-0207）
    /// </remarks>
    /// <returns>配置请求；工作目录备不出来，或配置节、绑定不合格时是说明原因的错误</returns>
    private Result<ConfigureRequest> BuildConfigure()
        => PluginConfigureRequests.Build(Manifest, _host.Configuration, _host.ServiceBindingRoot, _host.WorkRoot, _host.Options.WorkDirectory is null, Logger);

    /// <summary>
    /// WASI 配置：协议约定的环境变量、按权限预开放目录
    /// </summary>
    /// <remarks>
    /// stdout / stderr 不配置，写入即丢弃：Wasmtime 只能把它们接到文件上，文件大小没有上限（ADR-0186）；插件的日志走 <c>xihan.log</c>
    /// </remarks>
    /// <returns>这个插件的 WASI 配置</returns>
    private WasiConfiguration BuildWasi()
    {
        var wasi = new WasiConfiguration()
            .WithEnvironmentVariable(PluginProtocol.PrimitivesVariable, _host.Primitives.ToString(CultureInfo.InvariantCulture))
            .WithEnvironmentVariable(PluginProtocol.ProtocolVersionsVariable, string.Join(',', PluginProtocol.SupportedVersions.Select(static v => v.ToString(CultureInfo.InvariantCulture))))
            .WithEnvironmentVariable(PluginProtocol.InstanceVariable, $"{Manifest.Id}#{_instanceNo.ToString(CultureInfo.InvariantCulture)}")
            .WithEnvironmentVariable(PluginProtocol.LocaleVariable, _host.DefaultLocale);
        foreach (var permission in Manifest.Permissions)
        {
            // fs.read:<客体路径> / fs.write:<客体路径>：发现阶段已确认映射存在
            if (permission.StartsWith("fs.read:", StringComparison.Ordinal) && Mounts.TryGetValue(permission["fs.read:".Length..], out var readable))
            {
                wasi = wasi.WithPreopenedDirectory(readable, permission["fs.read:".Length..], mutable: false);
            }
            else if (permission.StartsWith("fs.write:", StringComparison.Ordinal) && Mounts.TryGetValue(permission["fs.write:".Length..], out var writable))
            {
                // fs.write 的目录以可写方式预开放
                wasi = wasi.WithPreopenedDirectory(writable, permission["fs.write:".Length..], mutable: true);
            }
        }

        return wasi;
    }

    /// <summary>
    /// 调用的时限：上下文的剩余时间，没有截止时间时取调用时限
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>这次调用的时限，不超过调用时限</returns>
    private TimeSpan Timeout(InvocationContext context)
        => context.RemainingTime(_host.Clock.GetUtcNow()) is { } remaining && remaining > TimeSpan.Zero && remaining < _host.Options.CallTimeout ? remaining : _host.Options.CallTimeout;

    /// <summary>
    /// 丢弃当前实例并停止它的健康轮询
    /// </summary>
    /// <remarks>
    /// 在调用锁内释放，Store 不会在别的线程执行 Wasm 时被释放
    /// </remarks>
    private async Task DropInstanceAsync()
    {
        await _calls.WaitAsync().ConfigureAwait(false);
        try
        {
            DropInstanceCore();
        }
        finally
        {
            // 成败都让出调用锁
            _calls.Release();
        }
    }

    /// <summary>
    /// 丢弃当前实例（调用方已持有调用锁，或运行时正在释放）
    /// </summary>
    private void DropInstanceCore()
    {
        // 先停掉这个实例的健康轮询
        if (_monitor is { } monitor)
        {
            _monitor = null;
            monitor.Cancel();
            monitor.Dispose();
        }

        // 先置空再释放：之后的调用核对不到它，按不可用返回
        var instance = _instance;
        _instance = null;
        instance?.Dispose();
    }

    /// <summary>
    /// 记录不认识的暴露面
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exposures">没有生效的暴露面，以逗号分隔</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Wasm plugin {PluginId} declares exposures the host does not recognize; they have no effect: {Exposures}.")]
    private static partial void LogIgnoredExposures(ILogger logger, string pluginId, string exposures);

    /// <summary>
    /// 记录握手完成
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="protocolVersion">协商出的协议版本</param>
    /// <param name="operations">声明的操作数</param>
    /// <param name="subscriptions">声明的订阅数</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Wasm plugin {PluginId} completed the handshake with protocol v{ProtocolVersion}: {Operations} operations, {Subscriptions} subscriptions.")]
    private static partial void LogHandshake(ILogger logger, string pluginId, uint protocolVersion, int operations, int subscriptions);

    /// <summary>
    /// 记录启动完成
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="abiVersion">模块的 ABI 版本</param>
    /// <param name="sdk">插件的 SDK 说明；插件没写时为空串</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Wasm plugin {PluginId} started (ABI v{AbiVersion}, sdk {Sdk}).")]
    private static partial void LogStarted(ILogger logger, string pluginId, uint abiVersion, string sdk);

    /// <summary>
    /// 记录状态变化
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="state">进入的状态</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Wasm plugin {PluginId} entered {State}.")]
    private static partial void LogState(ILogger logger, string pluginId, LifecycleState state);

    /// <summary>
    /// 记录崩溃
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="reason">崩溃的原因</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Wasm plugin {PluginId} crashed: {Reason}")]
    private static partial void LogCrashed(ILogger logger, string pluginId, string reason);

    /// <summary>
    /// 记录重建排期
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="delay">多久之后重建</param>
    /// <param name="attempt">时间窗内的第几次重建</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Wasm plugin {PluginId} will be rebuilt in {Delay} (attempt {Attempt}).")]
    private static partial void LogRestartScheduled(ILogger logger, string pluginId, TimeSpan delay, int attempt);

    /// <summary>
    /// 记录重建成功
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="restarts">累计自动重建次数</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Wasm plugin {PluginId} rebuilt (total restarts: {Restarts}).")]
    private static partial void LogRestarted(ILogger logger, string pluginId, int restarts);

    /// <summary>
    /// 记录重建时抛出的异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exception">抛出的异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Rebuilding Wasm plugin {PluginId} threw an unexpected exception; the restart counts as failed.")]
    private static partial void LogRestartFaulted(ILogger logger, string pluginId, Exception exception);

    /// <summary>
    /// 记录重建次数耗尽
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="limit">时间窗内最多自动重建几次</param>
    /// <param name="window">时间窗</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Wasm plugin {PluginId} reached the restart limit of {Limit} within {Window}; it stays failed until it is reloaded.")]
    private static partial void LogRestartLimit(ILogger logger, string pluginId, int limit, TimeSpan window);

    /// <summary>
    /// 记录健康探测连续失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="failures">连续失败的次数</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Wasm plugin {PluginId} failed {Failures} consecutive health probes; rebuilding the instance.")]
    private static partial void LogHealthLost(ILogger logger, string pluginId, int failures);

    /// <summary>
    /// 记录 Stop 调用失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="code">停止调用失败的错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Stop call to Wasm plugin {PluginId} failed with {Code}; dropping the instance.")]
    private static partial void LogStopFailed(ILogger logger, string pluginId, string code);

    /// <summary>
    /// 模块实例化失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exception">失败原因，带原文</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "WebAssembly plugin '{PluginId}' could not be instantiated.")]
    private static partial void LogInstantiationFailed(ILogger logger, string pluginId, Exception exception);

    /// <summary>
    /// 调用崩溃
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="export">导出函数名</param>
    /// <param name="detail">失败原因的原文</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Calling '{Export}' of WebAssembly plugin '{PluginId}' crashed: {Detail}")]
    private static partial void LogCallCrashed(ILogger logger, string pluginId, string export, string? detail);
}
