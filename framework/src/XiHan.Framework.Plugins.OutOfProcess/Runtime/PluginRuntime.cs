// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Plugins.OutOfProcess.Processes;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.Hosting;
using XiHan.Framework.Plugins.Protocol.Mapping;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Error = XiHan.Framework.Primitives.Error;
using LifecycleState = XiHan.Framework.Primitives.LifecycleState;
using Status = XiHan.Framework.Plugins.Protocol.V1.Status;

namespace XiHan.Framework.Plugins.OutOfProcess.Runtime;

/// <summary>
/// 一个进程外插件的运行时
/// </summary>
/// <remarks>
/// 进程的启动、握手、配置、启动、健康监视、崩溃重启与停止（<c>spec/plugin/lifecycle.md</c>），以及经它的调用与事件投递
/// </remarks>
internal sealed partial class PluginRuntime : IPluginRuntime, IPluginCarrier, IDisposable
{
    /// <summary>
    /// 宿主环境
    /// </summary>
    private readonly PluginHostContext _host;

    /// <summary>
    /// 串行化启动、停止与重启的互斥量
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 显式停止后取消：终止退避中的重启
    /// </summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>
    /// 宿主正交给插件处理的调用的租户
    /// </summary>
    /// <remarks>
    /// 回调与发布能带的租户以它为限（ADR-0195）
    /// </remarks>
    private readonly PluginTenantCalls _tenants = new();

    /// <summary>
    /// 状态、错误与退避重启
    /// </summary>
    /// <remarks>
    /// 与 Wasm 运行时共用的组件（ADR-0260）；「重新起来」做什么由本类经 <see cref="IPluginCarrier"/> 给出
    /// </remarks>
    private readonly PluginLifecycle _lifecycle;

    /// <summary>
    /// 当前进程
    /// </summary>
    /// <remarks>
    /// 没有运行中的进程为空
    /// </remarks>
    private PluginProcess? _process;

    /// <summary>
    /// 当前进程的监视（健康与退出）
    /// </summary>
    /// <remarks>
    /// 停止时取消，退出监视据此区分有序停止与崩溃
    /// </remarks>
    private CancellationTokenSource? _monitor;

    /// <summary>
    /// 首次成功握手的结果
    /// </summary>
    /// <remarks>
    /// 重启后核对
    /// </remarks>
    private HandshakeInfo? _handshake;

    /// <summary>
    /// 实例序号，拼进实例 ID
    /// </summary>
    private int _instance;

    /// <summary>
    /// 已显式停止，不再启动也不再重启
    /// </summary>
    private volatile bool _stopping;

    /// <summary>
    /// 已释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 创建运行时
    /// </summary>
    /// <param name="manifest">插件清单</param>
    /// <param name="directory">插件目录</param>
    /// <param name="executable">可执行文件的完整路径；发现时被拒的插件为空串</param>
    /// <param name="permissions">宿主授予的权限</param>
    /// <param name="host">各插件共用的宿主环境</param>
    /// <param name="logger">日志</param>
    public PluginRuntime(Manifest manifest, string directory, string executable, PluginPermissions permissions, PluginHostContext host, ILogger logger)
    {
        Manifest = manifest;
        Directory = directory;
        Executable = executable;
        Permissions = permissions;
        _host = host;
        Logger = logger;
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
    /// 可执行文件绝对路径
    /// </summary>
    public string Executable { get; }

    /// <summary>
    /// 授予的权限
    /// </summary>
    public PluginPermissions Permissions { get; }

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 宿主附着到容器后换成真正的日志工厂产出的实例
    /// </remarks>
    public ILogger Logger { get; set; }

    /// <summary>
    /// 是否在发现时被拒
    /// </summary>
    /// <remarks>
    /// 清单、权限或入口不合格，没有进程可启动：停在 Failed，不启动也不重启（<c>lifecycle.md</c> §1）
    /// </remarks>
    public bool IsRejected { get; private set; }

    /// <summary>
    /// 首次握手在重试中才成功时交给宿主登记声明
    /// </summary>
    /// <remarks>
    /// 发现时握手失败的插件那时还没有声明可登记；返回失败（如与已有操作重名、引用了未登记的权限码）时插件按发现时被拒处理、不再重试
    /// </remarks>
    public Func<PluginRuntime, Result>? Discovered { get; set; }

    /// <summary>
    /// 是否懒激活：清单 <c>activation</c> 不含 <c>onStartup</c>
    /// </summary>
    public bool IsLazy => !Manifest.Activation.Contains("onStartup", StringComparer.Ordinal);

    /// <summary>
    /// 首次成功握手的结果
    /// </summary>
    /// <remarks>
    /// 尚未握手成功为空
    /// </remarks>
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
    /// 进程在运行且处于可服务状态
    /// </summary>
    public bool IsServing => Serving is not null;

    /// <summary>
    /// 可服务的进程
    /// </summary>
    /// <remarks>
    /// 只读一次进程字段：判断与取用之间进程可能被停止或换掉
    /// </remarks>
    private PluginProcess? Serving
        => _process is { HasExited: false } process && State is LifecycleState.Started or LifecycleState.Ready or LifecycleState.Degraded ? process : null;

    /// <summary>
    /// 诊断快照
    /// </summary>
    /// <returns>此刻的诊断快照</returns>
    public OutOfProcessPluginStatus Describe()
        => new()
        {
            Status = Status,
            ProcessId = _process is { HasExited: false } process ? process.ProcessId : null,
            ProtocolVersion = _handshake?.ProtocolVersion,
            Restarts = _lifecycle.Restarts,
            Lazy = IsLazy,
        };

    /// <summary>
    /// 以发现时被拒登记：进入 Failed，之后不启动也不重启
    /// </summary>
    /// <param name="error">拒绝的原因</param>
    public void Reject(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        IsRejected = true;
        // 当作已经停止：之后的启动与重启都被挡在外面
        _stopping = true;
        _lifecycle.Fail(error);
    }

    /// <summary>
    /// 启动阶段失败后按重启策略在后台重试
    /// </summary>
    /// <remarks>
    /// 握手、<c>Configure</c>、<c>Start</c> 失败与崩溃一样按退避重试并计入次数上限（<c>lifecycle.md</c> §6、<c>handshake.md</c> §5）；首次握手还没成功过的重新探测启动。发现时被拒或已显式停止的什么都不做
    /// </remarks>
    public void ScheduleRestart() => _lifecycle.ScheduleRestart();

    /// <summary>
    /// 探测启动
    /// </summary>
    /// <remarks>
    /// 启动进程并握手；懒激活的插件随即停止进程，其余保持运行等待 <see cref="StartAsync"/>
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>握手结果；失败时是说明原因的错误</returns>
    public async Task<Result<HandshakeInfo>> DiscoverAsync(CancellationToken cancellationToken)
    {
        // 与启动、停止、重启互斥，同一时刻只有一方操作进程
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var launched = await LaunchAndHandshakeAsync(cancellationToken).ConfigureAwait(false);
            // 没启动起来或握手不合格：进程已丢弃，状态已记为 Failed
            if (!launched.TryGetValue(out var info))
            {
                return launched.Error!;
            }

            if (IsLazy)
            {
                // 懒激活只为取得声明：拿到就停，首次调用或事件到达时再启动
                await ShutdownProcessAsync("unload", LifecycleState.Resolved, cancellationToken).ConfigureAwait(false);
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
    /// 显式停止：不再重启，发 <c>Stop</c> 并在宽限内等待退出，超时终止
    /// </summary>
    /// <remarks>
    /// 开始之后一定做完，不因取消抛出：调用方这时往往已经把插件移出名册，半途放弃会留下没人管的进程。取消只表示不再给宽限，直接发终止信号
    /// </remarks>
    /// <param name="reason">停止的原因，随 <c>Stop</c> 告诉插件</param>
    /// <param name="cancellationToken">触发后不再等插件自行收尾</param>
    public async Task StopAsync(string reason, CancellationToken cancellationToken)
    {
        // 已经释放：没有进程可停
        if (_disposed)
        {
            return;
        }

        // 先置停止标志并取消退避中的重启，再排队拿锁：排在前面的启动完成后紧接着就停
        _stopping = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        // 等锁不带取消令牌：排在前面的启动每一步都有时限，等得到；不等就停不掉它启动的进程
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await ShutdownProcessAsync(reason, LifecycleState.Stopped, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 成败都让出互斥量
            _gate.Release();
        }
    }

    /// <summary>
    /// 调用插件的一个操作
    /// </summary>
    /// <param name="operation">操作 ID</param>
    /// <param name="payload">请求载荷</param>
    /// <param name="context">调用上下文</param>
    /// <returns>插件返回的载荷；失败时是宿主或插件给出的错误</returns>
    public async ValueTask<Result<object>> InvokeAsync(string operation, ReadOnlyMemory<byte> payload, InvocationContext context)
    {
        var acquired = await AcquireAsync(context.CancellationToken).ConfigureAwait(false);
        // 没有可服务的进程：返回启动失败的原因或不可用
        if (!acquired.TryGetValue(out var process))
        {
            return acquired.Error!;
        }

        var request = new InvokeRequest
        {
            Operation = operation,
            Payload = ByteString.CopyFrom(payload.Span),
            Metadata = PluginMetadata.FromContext(context),
        };
        // 调用在途期间插件的回调可以带这次调用的租户，调用返回即撤销
        using var tenant = _tenants.Enter(PluginMetadata.TenantOf(context));
        try
        {
            var response = await process.Client.InvokeAsync(request, PluginMetadata.CallOptionsFor(context)).ConfigureAwait(false);
            // 插件答成功：载荷原样交回
            if (response.Status is { Ok: true })
            {
                return Result.Success<object>(new PluginPayload(response.Payload.Memory));
            }

            // 插件报失败：还原成宿主的错误
            return PluginErrorMapper.FromStatus(response.Status, Manifest.Id, operation).Error!;
        }
        catch (RpcException exception)
        {
            // 令牌已触发时 gRPC 的 Cancelled 写成取消，不按时钟判断是不是超时：定时器可能早于时钟读数到达截止时间，按时钟判断会把超时报成取消，
            // 晚于时也会在调用方取消时报成超时；截止令牌是谁触发的只有 Resilience 阶段的 DeadlineMiddleware 知道，由它统一归因（RFC-0004）
            // 令牌没触发就是插件停机或通道释放切断了调用，映射成不可用（ADR-0127）
            return PluginErrorMapper.FromRpc(exception, Manifest.Id, operation, State, processExited: process.HasExited, callerCancelled: context.CancellationToken.IsCancellationRequested);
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
        var acquired = await AcquireAsync(context.CancellationToken).ConfigureAwait(false);
        // 没有可服务的进程：这次投递失败
        if (!acquired.TryGetValue(out var process))
        {
            return acquired.Error!;
        }

        var request = new HandleEventRequest
        {
            Envelope = PluginEnvelopeMapper.ToProto(delivery.Topic, delivery.Envelope),
            Metadata = PluginMetadata.FromContext(context),
            Attempt = (uint)delivery.Attempt,
            // 插件按（主题，方式）找处理器：同一主题的不同类型可以各用一种方式，一条消息可能以两种方式各到一次（ADR-0226）
            Mode = PluginSubscriptionModes.ToProto(delivery.Mode),
        };
        using var tenant = _tenants.Enter(PluginMetadata.TenantOf(context));
        try
        {
            var response = await process.Client.HandleEventAsync(request, PluginMetadata.CallOptionsFor(context)).ConfigureAwait(false);
            return PluginErrorMapper.FromStatus(response.Status, Manifest.Id, "event");
        }
        catch (RpcException exception)
        {
            // 同上：取消交给 DeadlineMiddleware 归因
            return PluginErrorMapper.FromRpc(exception, Manifest.Id, "event", State, processExited: process.HasExited, callerCancelled: context.CancellationToken.IsCancellationRequested);
        }
    }

    /// <summary>
    /// 是不是宿主此刻交给插件处理的某个调用的租户
    /// </summary>
    /// <remarks>
    /// 回调与发布据此限定插件能带的租户（<c>spec/plugin/invocation.md</c> §5，ADR-0195）
    /// </remarks>
    /// <param name="tenant">租户 ID</param>
    /// <returns>有这个租户的在途调用为真</returns>
    public bool IsHandlingTenant(string tenant) => _tenants.Contains(tenant);

    /// <summary>
    /// 释放同步原语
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
        _monitor?.Dispose();
        _lifetime.Dispose();
        _gate.Dispose();
    }

    /// <summary>
    /// 取可服务的进程
    /// </summary>
    /// <remarks>
    /// 没有在运行就按需启动（懒激活、停止后的首次调用）；退避中的重启不被绕过，重启次数用完之后不再启动，直到卸载再加载（<c>lifecycle.md</c> §6）
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>可服务的进程；没有时是说明原因的错误</returns>
    private async Task<Result<PluginProcess>> AcquireAsync(CancellationToken cancellationToken)
    {
        // 正在服务：直接用当前进程，不用排队拿锁
        if (Serving is { } current)
        {
            return current;
        }

        // 先读退避标志再读用完标志，与生命周期组件置标志的次序相反，不会两个都读成假
        if (_stopping || _lifecycle.IsRestartPending || _lifecycle.IsRestartLimitReached)
        {
            return _lifecycle.Unavailable();
        }

        var running = await EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
        // 按需启动没成功：把原因返回给这次调用
        if (running.IsFailure)
        {
            return running.Error!;
        }

        // 启动之后再看一眼：这期间可能又退出或被停止
        return Serving is { } started ? started : _lifecycle.Unavailable();
    }

    /// <summary>
    /// 保证进程在运行并已 <c>Start</c>：必要时启动、握手、配置、启动并开始监视
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已可服务为成功；失败时是说明原因的错误</returns>
    private async Task<Result> EnsureRunningAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 等锁期间已被显式停止：不再启动
            if (_stopping)
            {
                return _lifecycle.Unavailable();
            }

            // 等锁期间别的调用已经启动好了
            if (IsServing)
            {
                return Result.Success();
            }

            // 拿到锁后再判一次用完：排在锁上的调用可能在次数用完之前就过了 AcquireAsync 的判断，这时不能再启动进程
            if (_lifecycle.IsRestartLimitReached)
            {
                return _lifecycle.Unavailable();
            }

            // 没有活着的进程才重新启动并握手；发现阶段留着的进程直接往下配置
            if (_process is null || _process.HasExited)
            {
                // 旧进程已退出：先作废它的会话并清理
                if (_process is { } stale)
                {
                    await DiscardAsync(stale).ConfigureAwait(false);
                }

                var launched = await LaunchAndHandshakeAsync(cancellationToken).ConfigureAwait(false);
                // 没启动起来或握手不合格：状态已记为 Failed
                if (launched.IsFailure)
                {
                    return launched.Error!;
                }
            }

            var process = _process!;
            // 请求在发出之前组装：工作目录备不出来、绑定读不出来（挂载的目录读失败）与配置这一步失败同样处理，丢弃进程、记为 Failed，由重启策略再试
            var request = BuildConfigure();
            if (!request.TryGetValue(out var configure))
            {
                await DiscardAsync(process).ConfigureAwait(false);
                _lifecycle.Fail(request.Error!);
                return request.Error!;
            }

            var configured = await StepAsync(process, "configure", () => process.Client.ConfigureAsync(configure, deadline: DateTime.UtcNow + _host.Options.StartTimeout, cancellationToken: cancellationToken).ResponseAsync, static r => r.Status, cancellationToken).ConfigureAwait(false);
            // 配置没成功：进程已丢弃，状态已记为 Failed
            if (configured.IsFailure)
            {
                return configured;
            }

            // Resolved → Configured，接着启动
            _lifecycle.Enter(LifecycleState.Configured, null);
            var started = await StepAsync(process, "start", () => process.Client.StartAsync(new StartRequest(), deadline: DateTime.UtcNow + _host.Options.StartTimeout, cancellationToken: cancellationToken).ResponseAsync, static r => r.Status, cancellationToken).ConfigureAwait(false);
            // 启动没成功：进程已丢弃，状态已记为 Failed
            if (started.IsFailure)
            {
                return started;
            }

            // 插件可在健康推送里再报 Started / Degraded；Start 返回即视为 Ready
            _lifecycle.Enter(LifecycleState.Ready, null);
            LogStarted(Logger, Manifest.Id, process.ProcessId, _handshake?.Sdk ?? string.Empty);
            StartMonitoring(process);
            return Result.Success();
        }
        finally
        {
            // 成败都让出互斥量
            _gate.Release();
        }
    }

    /// <summary>
    /// 启动进程并完成 <c>Handshake</c>
    /// </summary>
    /// <remarks>
    /// 成功后进程保持运行、状态为 Resolved
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>握手结果；失败时是说明原因的错误</returns>
    private async Task<Result<HandshakeInfo>> LaunchAndHandshakeAsync(CancellationToken cancellationToken)
    {
        // 每次启动都换新的会话令牌与实例 ID
        var token = _host.Sessions.Issue(this);
        var instance = $"{Manifest.Id}#{Interlocked.Increment(ref _instance).ToString(CultureInfo.InvariantCulture)}";
        var launch = new PluginLaunch(Manifest.Id, Executable, Directory, token, _host.HostEndpoints, instance, _host.Primitives, _host.DefaultLocale, _host.Options.HandshakeTimeout);
        Result<PluginProcess> launched;
        try
        {
            launched = await PluginProcess.LaunchAsync(launch, _host.Clock, Logger, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // 等握手行时被取消或读取出错：进程已经终止，令牌没有别人会作废，不作废就一直留在登记表里
            _host.Sessions.Revoke(token);
            throw;
        }

        // 进程没起来或没写出合法的握手行：作废令牌，记为 Failed
        if (!launched.TryGetValue(out var process))
        {
            _host.Sessions.Revoke(token);
            _lifecycle.Fail(launched.Error!);
            return launched.Error!;
        }

        HandshakeResponse response;
        try
        {
            var request = new HandshakeRequest
            {
                Primitives = (uint)_host.Primitives,
                InstanceId = instance,
                Host = new HostInfo { FrameworkVersion = FrameworkInfo.Version, Sdk = "dotnet", SdkVersion = Environment.Version.ToString(), Application = _host.Application },
                // 只供诊断：插件选回调端点以环境变量为准（handshake.md §3）
                HostEndpoint = new Endpoint { Network = _host.HostEndpoints[0].Network, Address = _host.HostEndpoints[0].Address },
                DefaultLocale = _host.DefaultLocale,
            };
            request.ProtocolVersions.AddRange(PluginProtocol.SupportedVersions);
            response = await process.Client.HandshakeAsync(request, deadline: DateTime.UtcNow + _host.Options.HandshakeTimeout, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            // 握手调用失败：丢弃进程，超时与其他原因分开报
            await DiscardAsync(process).ConfigureAwait(false);
            var error = exception.StatusCode == StatusCode.DeadlineExceeded
                ? Timeout("handshake")
                : new Error(PluginErrors.InvalidHandshake, PluginMessages.HandshakeInvalid, MessageArguments.Of(("id", Manifest.Id), ("reason", $"{exception.StatusCode}: {exception.Status.Detail}")));
            _lifecycle.Fail(error);
            return error;
        }

        var validated = HandshakeValidator.Validate(Manifest, response, _host.Primitives, PluginIsolation.OutOfProcess);
        // 握手内容与清单对不上：丢弃进程，记为 Failed
        if (!validated.TryGetValue(out var info))
        {
            await DiscardAsync(process).ConfigureAwait(false);
            _lifecycle.Fail(validated.Error!);
            return validated.Error!;
        }

        if (_handshake is { } previous && !previous.IsSameAs(info))
        {
            // 重启后的声明必须与首次相同：代理操作与订阅已经按首次登记
            await DiscardAsync(process).ConfigureAwait(false);
            var error = new Error(PluginErrors.HandshakeMismatch, PluginMessages.HandshakeMismatch, MessageArguments.Of(("id", Manifest.Id), ("reason", "the declarations changed since the plugin was first loaded")));
            _lifecycle.Fail(error);
            return error;
        }

        // 声明只留首次握手的；进程就位，状态进入 Resolved
        _handshake ??= info;
        _process = process;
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
    /// 执行一个生命周期调用（配置 / 启动）
    /// </summary>
    /// <remarks>
    /// gRPC 失败或插件报失败都丢弃进程并记为 Failed
    /// </remarks>
    /// <typeparam name="TResponse">应答的类型</typeparam>
    /// <param name="process">要调用的进程</param>
    /// <param name="phase">阶段名，写进错误</param>
    /// <param name="call">发出这一步的调用</param>
    /// <param name="status">从应答里取状态</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；失败时进程已丢弃、状态已是 Failed</returns>
    private async Task<Result> StepAsync<TResponse>(PluginProcess process, string phase, Func<Task<TResponse>> call, Func<TResponse, Status?> status, CancellationToken cancellationToken)
    {
        Error error;
        try
        {
            var response = await call().ConfigureAwait(false);
            var result = PluginErrorMapper.FromStatus(status(response), Manifest.Id, phase);
            // 插件答成功：可以进入下一步
            if (result.IsSuccess)
            {
                return result;
            }

            // 插件报失败：它给的错误作为原因带上
            error = Error.Unexpected(PluginErrors.Unexpected, PluginMessages.ProcessFailed, MessageArguments.Of(("id", Manifest.Id), ("phase", phase), ("reason", result.Error!.Code)), result.Error);
        }
        catch (RpcException exception)
        {
            // gRPC 失败：超时单独报，其余按状态码归类
            error = exception.StatusCode == StatusCode.DeadlineExceeded ? Timeout(phase) : PluginErrorMapper.FromRpc(exception, Manifest.Id, phase, State, processExited: process.HasExited, callerCancelled: cancellationToken.IsCancellationRequested);
        }

        // 失败一律丢弃进程并记为 Failed
        await DiscardAsync(process).ConfigureAwait(false);
        _lifecycle.Fail(error);
        return error;
    }

    /// <summary>
    /// 有序停止当前进程
    /// </summary>
    /// <remarks>
    /// 取消监视、发 <c>Stop</c>、等宽限、必要时终止；最后进入 <paramref name="finalState"/>。取消时不抛出：跳过宽限，直接终止
    /// </remarks>
    /// <param name="reason">停止的原因，随 <c>Stop</c> 告诉插件</param>
    /// <param name="finalState">停止完成后进入的状态</param>
    /// <param name="cancellationToken">触发后不再给宽限</param>
    private async Task ShutdownProcessAsync(string reason, LifecycleState finalState, CancellationToken cancellationToken)
    {
        // 先取消监视：接下来的退出是有意的，不能当成崩溃
        if (_monitor is { } monitor)
        {
            _monitor = null;
            await monitor.CancelAsync().ConfigureAwait(false);
            monitor.Dispose();
        }

        var process = _process;
        _process = null;
        // 没有进程：直接进入目标状态
        if (process is null)
        {
            _lifecycle.Enter(finalState, null);
            return;
        }

        // 进程还在：先进入 Draining，再请插件自行停止
        if (!process.HasExited)
        {
            _lifecycle.Enter(LifecycleState.Draining, null);
            var grace = _host.StopGrace;
            try
            {
                await process.Client.StopAsync(new StopRequest { GraceSeconds = (uint)Math.Ceiling(grace.TotalSeconds), Reason = reason }, deadline: DateTime.UtcNow + grace, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException exception)
            {
                // Stop 调用失败只记日志，照样等进程退出
                LogStopFailed(Logger, Manifest.Id, exception.StatusCode);
            }

            if (!await process.WaitForExitAsync(grace, _host.Clock, cancellationToken).ConfigureAwait(false))
            {
                // 宽限内没有退出：先发终止信号（关闭 stdin，Unix 上再发 SIGTERM），5 秒后仍在才终止进程树（lifecycle.md §5）
                LogStopTimeout(Logger, Manifest.Id, grace);
                var exited = await process.TerminateAsync().ConfigureAwait(false);
                LogTerminated(Logger, Manifest.Id, exited ? "exited after the termination signal" : "was killed");
                await DiscardAsync(process).ConfigureAwait(false);
                // 被迫终止算停止失败：状态记为 Failed，不进入目标状态
                _lifecycle.Fail(Timeout("stop"));
                return;
            }
        }

        await DiscardAsync(process).ConfigureAwait(false);
        _lifecycle.Enter(finalState, null);
    }

    /// <summary>
    /// 作废会话并释放进程（仍在运行则终止）
    /// </summary>
    /// <param name="process">要丢弃的进程</param>
    private async Task DiscardAsync(PluginProcess process)
    {
        _host.Sessions.Revoke(process.SessionToken);
        await process.DisposeAsync().ConfigureAwait(false);
        // 丢弃的正是当前进程才清空，不误清别的
        if (ReferenceEquals(_process, process))
        {
            _process = null;
        }
    }

    /// <summary>
    /// 开始监视进程：健康推送 / 轮询与退出
    /// </summary>
    /// <param name="process">要监视的进程</param>
    private void StartMonitoring(PluginProcess process)
    {
        var monitor = new CancellationTokenSource();
        _monitor = monitor;
        _ = WatchHealthAsync(process, monitor.Token);
        _ = WatchExitAsync(process, monitor);
    }

    /// <summary>
    /// 等待进程退出：监视未取消即为崩溃，记为 Failed 并按退避重启
    /// </summary>
    /// <param name="process">要等待的进程</param>
    /// <param name="monitor">这个进程的监视，停止时取消</param>
    private async Task WatchExitAsync(PluginProcess process, CancellationTokenSource monitor)
    {
        var exitCode = await process.Exited.ConfigureAwait(false);
        // 监视已取消或已显式停止：是有意的退出，不重启
        if (monitor.IsCancellationRequested || _stopping)
        {
            return;
        }

        await monitor.CancelAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 等锁期间当前进程已经换掉：这次退出不用再处理
            if (!ReferenceEquals(_process, process))
            {
                return;
            }

            // 丢弃进程、记为 Failed，并标记有重启在退避中，退避期间的调用直接得到不可用
            await DiscardAsync(process).ConfigureAwait(false);
            _lifecycle.Fail(Error.Unexpected(PluginErrors.Crashed, PluginMessages.ProcessCrashed, details: MessageArguments.Of(("id", Manifest.Id), ("exitCode", exitCode))));
            LogCrashed(Logger, Manifest.Id, exitCode);
            _lifecycle.MarkRestartPending();
        }
        finally
        {
            // 让出互斥量：接下来的重启自己要拿这把锁
            _gate.Release();
        }

        await _lifecycle.RestartAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    bool IPluginCarrier.IsStopped => _stopping;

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

    /// <inheritdoc />
    /// <remarks>
    /// 首次握手还没成功过的先重新探测启动、交宿主登记声明；之后（非懒激活）配置并启动
    /// </remarks>
    async Task<Result> IPluginCarrier.RecoverAsync(CancellationToken cancellationToken)
    {
        // 从没握手成功过：重新探测启动，成功后补登记声明
        if (_handshake is null)
        {
            var discovered = await DiscoverAsync(cancellationToken).ConfigureAwait(false);
            // 这次仍没握手成功：交给重启策略再试
            if (discovered.IsFailure)
            {
                return discovered.Error!;
            }

            if (Discovered?.Invoke(this) is { IsFailure: true } registered)
            {
                // 声明登记不进去（如与已有操作重名、引用了未登记的权限码）是配置错误，重试也不会好
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await ShutdownProcessAsync("unload", LifecycleState.Failed, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    // 成败都让出互斥量
                    _gate.Release();
                }

                Reject(registered.Error!);
                return registered;
            }

            if (IsLazy)
            {
                // 懒激活只为取得声明：探测启动后已停止，首次调用时再启动
                return Result.Success();
            }
        }

        // 配置并启动，回到可服务
        return await EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 健康监视
    /// </summary>
    /// <remarks>
    /// 先订阅推送，推送断开后回退为轮询；连续失败达到阈值即终止进程交给退出监视处理
    /// </remarks>
    /// <param name="process">要监视的进程</param>
    /// <param name="token">停止监视时取消</param>
    private async Task WatchHealthAsync(PluginProcess process, CancellationToken token)
    {
        try
        {
            using var call = process.Client.WatchHealth(new HealthRequest(), cancellationToken: token);
            // 插件推一条就采纳一条；推送正常结束也转为轮询
            await foreach (var health in call.ResponseStream.ReadAllAsync(token).ConfigureAwait(false))
            {
                // 插件自报 Failed 或已显式停止：不再监视
                if (!Apply(process, health))
                {
                    return;
                }
            }
        }
        catch (RpcException exception) when (!token.IsCancellationRequested)
        {
            // 推送断开：记日志，改用轮询
            LogHealthStreamLost(Logger, Manifest.Id, exception.StatusCode);
        }
        catch (Exception exception) when (exception is RpcException or OperationCanceledException)
        {
            // 停止监视：直接结束。gRPC 把取消报成 RpcException，没有人等这个任务，不能漏出去
            return;
        }

        // 轮询：连续失败才算失联，成功一次就重新计数
        var failures = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_host.Options.HealthInterval, _host.Clock, token).ConfigureAwait(false);
                var health = await process.Client.HealthAsync(new HealthRequest(), deadline: DateTime.UtcNow + _host.Options.HealthInterval, cancellationToken: token).ConfigureAwait(false);
                failures = 0;
                // 插件自报 Failed 或已显式停止：不再监视
                if (!Apply(process, health))
                {
                    return;
                }
            }
            catch (RpcException) when (!token.IsCancellationRequested)
            {
                // 连续失败达到阈值：终止进程，退出监视会按崩溃处理
                if (++failures >= _host.Options.HealthFailures)
                {
                    LogHealthLost(Logger, Manifest.Id, failures);
                    await process.KillAsync().ConfigureAwait(false);
                    return;
                }
            }
            catch (Exception exception) when (exception is RpcException or OperationCanceledException)
            {
                // 停止监视：直接结束
                return;
            }
        }
    }

    /// <summary>
    /// 采纳一次健康应答
    /// </summary>
    /// <remarks>
    /// 插件自报 Failed 时终止进程（退出监视随后按崩溃重启）。返回进程是否仍可继续监视
    /// </remarks>
    /// <param name="process">给出这次应答的进程</param>
    /// <param name="health">健康应答</param>
    /// <returns>可以继续监视为真</returns>
    private bool Apply(PluginProcess process, HealthResponse health)
    {
        // 已显式停止：健康结果不再改变状态
        if (_stopping)
        {
            return false;
        }

        var (state, error) = PluginHealth.Read(health, Manifest.Id);
        if (state == LifecycleState.Failed)
        {
            // 自报 Failed 的进程不再可信：记下状态并终止它，退出监视看到的是一次崩溃
            _lifecycle.Enter(LifecycleState.Failed, error);
            _ = process.KillAsync();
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
    /// 组装 <c>Configure</c> 请求：配置节 JSON、已授予权限、清单声明的绑定与工作目录
    /// </summary>
    /// <remarks>
    /// 缺省的工作目录根要先核对是私有的，子目录只给本用户（ADR-0207）
    /// </remarks>
    /// <returns>配置请求；工作目录备不出来，或配置节、绑定不合格时是说明原因的错误</returns>
    private Result<ConfigureRequest> BuildConfigure()
        => PluginConfigureRequests.Build(Manifest, _host.Configuration, _host.ServiceBindingRoot, _host.WorkRoot, _host.Options.WorkDirectory is null, Logger);

    /// <summary>
    /// 某阶段超时
    /// </summary>
    /// <param name="phase">阶段名，写进错误</param>
    /// <returns>超时的错误</returns>
    private Error Timeout(string phase)
        => new(PluginErrors.Timeout, PluginMessages.ProcessTimeout, MessageArguments.Of(("id", Manifest.Id), ("phase", phase)));

    /// <summary>
    /// 记录握手完成
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="protocolVersion">协商出的协议版本</param>
    /// <param name="operations">声明的操作数</param>
    /// <param name="subscriptions">声明的订阅数</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Plugin {PluginId} completed the handshake with protocol v{ProtocolVersion}: {Operations} operations, {Subscriptions} subscriptions.")]
    private static partial void LogHandshake(ILogger logger, string pluginId, uint protocolVersion, int operations, int subscriptions);

    /// <summary>
    /// 记录不认识的暴露面
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exposures">没有生效的暴露面，以逗号分隔</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Plugin {PluginId} declares exposures the host does not recognize; they have no effect: {Exposures}.")]
    private static partial void LogIgnoredExposures(ILogger logger, string pluginId, string exposures);

    /// <summary>
    /// 记录启动完成
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="processId">进程 ID</param>
    /// <param name="sdk">插件的 SDK 说明；插件没写时为空串</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Plugin {PluginId} started (pid {ProcessId}, sdk {Sdk}).")]
    private static partial void LogStarted(ILogger logger, string pluginId, int processId, string sdk);

    /// <summary>
    /// 记录状态变化
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="state">进入的状态</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Plugin {PluginId} entered {State}.")]
    private static partial void LogState(ILogger logger, string pluginId, LifecycleState state);

    /// <summary>
    /// 记录崩溃
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exitCode">退出码；拿不到时为 -1</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Plugin {PluginId} exited unexpectedly with code {ExitCode}.")]
    private static partial void LogCrashed(ILogger logger, string pluginId, int exitCode);

    /// <summary>
    /// 记录重启排期
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="delay">多久之后重启</param>
    /// <param name="attempt">时间窗内的第几次重启</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Plugin {PluginId} will be restarted in {Delay} (attempt {Attempt}).")]
    private static partial void LogRestartScheduled(ILogger logger, string pluginId, TimeSpan delay, int attempt);

    /// <summary>
    /// 记录重启成功
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="restarts">累计自动重启次数</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Plugin {PluginId} restarted (total restarts: {Restarts}).")]
    private static partial void LogRestarted(ILogger logger, string pluginId, int restarts);

    /// <summary>
    /// 记录重启时抛出的异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exception">抛出的异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Restarting plugin {PluginId} threw an unexpected exception; the restart counts as failed.")]
    private static partial void LogRestartFaulted(ILogger logger, string pluginId, Exception exception);

    /// <summary>
    /// 记录重启次数耗尽
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="limit">时间窗内最多自动重启几次</param>
    /// <param name="window">时间窗</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Plugin {PluginId} reached the restart limit of {Limit} within {Window}; it stays failed until it is reloaded.")]
    private static partial void LogRestartLimit(ILogger logger, string pluginId, int limit, TimeSpan window);

    /// <summary>
    /// 记录健康推送断开
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="statusCode">gRPC 状态码</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Health stream of plugin {PluginId} ended with {StatusCode}; falling back to polling.")]
    private static partial void LogHealthStreamLost(ILogger logger, string pluginId, StatusCode statusCode);

    /// <summary>
    /// 记录健康探测连续失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="failures">连续失败的次数</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Plugin {PluginId} failed {Failures} consecutive health probes; terminating the process.")]
    private static partial void LogHealthLost(ILogger logger, string pluginId, int failures);

    /// <summary>
    /// 记录 Stop 调用失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="statusCode">gRPC 状态码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Stop call to plugin {PluginId} failed with {StatusCode}; waiting for the process to exit.")]
    private static partial void LogStopFailed(ILogger logger, string pluginId, StatusCode statusCode);

    /// <summary>
    /// 记录停止超时
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="grace">停止宽限</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Plugin {PluginId} did not exit within {Grace}; sending the termination signal.")]
    private static partial void LogStopTimeout(ILogger logger, string pluginId, TimeSpan grace);

    /// <summary>
    /// 记录停止超时后的终止结局
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="outcome">结局的英文短语：自行退出或被强制终止</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Plugin {PluginId} {Outcome}.")]
    private static partial void LogTerminated(ILogger logger, string pluginId, string outcome);
}
