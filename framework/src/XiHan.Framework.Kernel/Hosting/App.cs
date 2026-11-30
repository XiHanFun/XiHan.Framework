// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Diagnostics;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 应用实例
/// </summary>
/// <remarks>
/// 持有已解析图、特性运行时与管道；按拓扑顺序启动、逆序停止；聚合健康状态
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial class App : IDisposable
{
    /// <summary>
    /// 调用处理器在 <see cref="InvocationContext.Items"/> 中的键
    /// </summary>
    /// <remarks>
    /// <see cref="InvokeAsync"/> 写入，<see cref="Terminal"/> 与 <see cref="FindHandler"/> 读取
    /// </remarks>
    private static readonly ContextItemKey<PipelineStep> _handlerKey = new("xihan.handler");

    /// <summary>
    /// 根服务提供器，传给特性的 <see cref="IHostedFeature.StartAsync"/>
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 构建产物：已解析图、特性运行时、管道与选项
    /// </summary>
    private readonly AppModel _model;

    /// <summary>
    /// 应用的日志器
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 串行化启动与停止，防止两者交错执行
    /// </summary>
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    /// <summary>
    /// 串行化管道委托的重建
    /// </summary>
    private readonly Lock _pipelineGate = new();

    /// <summary>
    /// 已构建的管道委托与它对应的管道版本
    /// </summary>
    /// <remarks>
    /// 首次访问 <see cref="Pipeline"/> 时构建；管道改动（成组登记、按归属撤回）使版本前进后，下一次访问重建。为空表示还没有构建过
    /// </remarks>
    private PipelineSnapshot? _pipeline;

    /// <summary>
    /// 启动核对是否已全部通过
    /// </summary>
    /// <remarks>
    /// 只在 <see cref="_lifecycleLock"/> 内读写；通过后重复调用 <see cref="StartAsync"/> 不再核对
    /// </remarks>
    private bool _checked;

    /// <summary>
    /// 创建应用实例
    /// </summary>
    /// <remarks>
    /// 供公开构造函数与测试直接传入已构建的模型
    /// </remarks>
    /// <param name="services">根服务提供器</param>
    /// <param name="model">构建产物</param>
    /// <param name="loggerFactory">日志工厂</param>
    internal App(IServiceProvider services, AppModel model, ILoggerFactory loggerFactory)
    {
        _services = services;
        _model = model;
        _logger = loggerFactory.CreateLogger<App>();
    }

    /// <summary>
    /// 创建应用实例
    /// </summary>
    /// <remarks>
    /// 由容器调用
    /// </remarks>
    public App(IServiceProvider services, ILoggerFactory loggerFactory)
        : this(services, (services ?? throw new ArgumentNullException(nameof(services))).GetRequiredService<AppModel>(), loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory)))
    {
    }

    /// <summary>
    /// 已解析图
    /// </summary>
    public ResolvedGraph Graph => _model.Graph;

    /// <summary>
    /// 内核选项
    /// </summary>
    public KernelOptions Options => _model.Options;

    /// <summary>
    /// 宿主解析出的绑定
    /// </summary>
    public IReadOnlyDictionary<string, BindingValue> Bindings => _model.Bindings;

    /// <summary>
    /// 本节点角色
    /// </summary>
    /// <remarks>
    /// 构建时从配置 <c>XiHan:Hosting:Roles</c> 读出（或由 <see cref="AppBuilder.UseNodeRoles"/> 给出），与容器里的单例是同一个（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public NodeRoles NodeRoles => _model.NodeRoles;

    /// <summary>
    /// 各特性的状态快照，按拓扑顺序
    /// </summary>
    public IReadOnlyList<FeatureStatus> Features => _model.Features.Select(static f => f.Status).ToList();

    /// <summary>
    /// 应用聚合状态
    /// </summary>
    public LifecycleState State => Degrade(Aggregate(_model.Features.Select(static f => f.State).ToList(), _model.Options.FailurePolicy), Contributions);

    /// <summary>
    /// 各 <see cref="IHealthContributor"/> 的条目状态
    /// </summary>
    /// <remarks>
    /// 贡献者抛出的异常不传播，记为该贡献者整体 Failed
    /// </remarks>
    public IReadOnlyList<ContributorStatus> Contributions
    {
        get
        {
            var contributions = new List<ContributorStatus>();
            foreach (var contributor in _services.GetServices<IHealthContributor>())
            {
                try
                {
                    contributions.AddRange(contributor.Check());
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // 健康采集不能因为某个贡献者出错而失败：把异常本身记成一条 Failed 条目
                    contributions.Add(new ContributorStatus(contributor.GetType().FullName ?? contributor.GetType().Name, LifecycleState.Failed)
                    {
                        Error = Error.Unexpected(KernelErrors.Unexpected, KernelMessages.UnhandledException, null, exception is FrameworkException framework ? framework.ToError() : null),
                    });
                }
            }

            return contributions;
        }
    }

    /// <summary>
    /// 健康快照
    /// </summary>
    public HealthSnapshot Health()
    {
        var features = Features;
        var contributions = Contributions;
        var state = Degrade(Aggregate(features.Select(static f => f.State).ToList(), _model.Options.FailurePolicy), contributions);
        var started = features.All(static f => f.State is >= LifecycleState.Started);
        return new HealthSnapshot
        {
            Started = started,
            Ready = state.IsServing(),
            Live = state != LifecycleState.Failed,
            State = state,
            Features = features,
            Contributions = contributions,
        };
    }

    /// <summary>
    /// 贡献条目只把 Ready 压成 Degraded
    /// </summary>
    /// <remarks>
    /// 条目 Degraded / Failed 表示应用仍在服务但有部件不健康，不改变其他聚合状态
    /// </remarks>
    private static LifecycleState Degrade(LifecycleState state, IReadOnlyList<ContributorStatus> contributions)
        => state == LifecycleState.Ready && contributions.Any(static c => c.State is LifecycleState.Degraded or LifecycleState.Failed)
            ? LifecycleState.Degraded
            : state;

    /// <summary>
    /// 当前管道的委托
    /// </summary>
    /// <remarks>
    /// 首次访问时构建，之后复用；管道在运行期改动（<see cref="PipelineBuilder.UseOwned"/>、<see cref="PipelineBuilder.RemoveOwnedBy"/>，如插件的运行期加载与卸载）之后的首次访问重新构建。每次调用在进入管道时取一次：已经取到委托、正在执行的调用按取到时的管道走完，之后开始的调用经过改动后的管道（RFC-0004「运行期改动」）
    /// </remarks>
    public PipelineStep Pipeline
    {
        get
        {
            // 热路径不取锁：版本没变就复用已构建的委托
            var snapshot = Volatile.Read(ref _pipeline);
            if (snapshot is not null && snapshot.Version == _model.Pipeline.Version)
            {
                return snapshot.Step;
            }

            lock (_pipelineGate)
            {
                // 拿到锁后再判一次：并发的调用在版本变化后只重建一次
                snapshot = _pipeline;
                if (snapshot is not null && snapshot.Version == _model.Pipeline.Version)
                {
                    return snapshot.Step;
                }

                var step = _model.Pipeline.Build(Terminal, out var version);
                Volatile.Write(ref _pipeline, new PipelineSnapshot(version, step));
                return step;
            }
        }
    }

    /// <summary>
    /// 打印已解析图
    /// </summary>
    public string DescribeGraph() => _model.Graph.Describe();

    /// <summary>
    /// 打印管道最终顺序
    /// </summary>
    public string DescribePipeline() => _model.Pipeline.Dump();

    /// <summary>
    /// 创建一次调用的上下文
    /// </summary>
    /// <remarks>
    /// 不带载体的追踪、截止时间与 Baggage，同 <see cref="CreateContext(IServiceProvider, InvocationContextOptions, CancellationToken)"/> 传 <see cref="InvocationContextOptions.None"/>
    /// </remarks>
    /// <param name="scopedServices">调用作用域的服务提供器</param>
    /// <param name="cancellationToken">取消令牌</param>
    public static InvocationContext CreateContext(IServiceProvider scopedServices, CancellationToken cancellationToken)
        => CreateContext(scopedServices, InvocationContextOptions.None, cancellationToken);

    /// <summary>
    /// 按调用方给出的值创建一次调用的上下文
    /// </summary>
    /// <remarks>
    /// 给了 <see cref="InvocationContextOptions.TraceId"/> 时用载体的 trace-id、parent-id（缺省生成）与标志（缺省按上游已采样处理）。没有给时并入宿主当前的 W3C Activity（ASP.NET Core 的请求 Span、外层调用的 Span）：取它的 trace-id 与 span-id，它有采样决定时连同标志；也没有当前 Activity 时生成新的 trace-id 与 parent-id，标志为空，这次调用是链路的根（RFC-0003 规则 7）
    /// </remarks>
    /// <param name="scopedServices">调用作用域的服务提供器</param>
    /// <param name="options">载体给出的追踪、截止时间与 Baggage</param>
    /// <param name="cancellationToken">取消令牌</param>
    public static InvocationContext CreateContext(IServiceProvider scopedServices, InvocationContextOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopedServices);
        ArgumentNullException.ThrowIfNull(options);
        var traceId = options.TraceId;
        var spanId = options.SpanId;
        var traceFlags = options.TraceFlags;
        var deadline = options.Deadline;
        var baggage = Acceptable(options.Baggage);
        ActivityTraceFlags? flags;
        if (traceId is not null)
        {
            // 载体给了 trace：标志随它；只给 trace-id 不给标志的创建方按上游已采样处理
            flags = traceFlags ?? ActivityTraceFlags.Recorded;
        }
        else if (Activity.Current is { IdFormat: ActivityIdFormat.W3C } current)
        {
            // 没有载体的 trace 时并入宿主当前的 Activity，不另起一条链路；它没有采样决定（旧式 Activity 的根）时标志留空，按链路的根处理
            traceId = current.TraceId.ToHexString();
            spanId = current.SpanId.ToHexString();
            flags = FrameworkDiagnostics.HasSamplingDecision(current) ? current.ActivityTraceFlags : null;
        }
        else
        {
            flags = null;
        }

        return new InvocationContext
        {
            CancellationToken = cancellationToken,
            Deadline = deadline,
            TraceId = traceId ?? ActivityTraceId.CreateRandom().ToHexString(),
            SpanId = spanId ?? ActivitySpanId.CreateRandom().ToHexString(),
            TraceFlags = flags,
            Baggage = baggage ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Services = scopedServices,
        };
    }

    /// <summary>
    /// 去掉不能进入调用上下文的 Baggage 值
    /// </summary>
    /// <remarks>
    /// 已登记的键里超长、为空或含控制字符的值丢弃，与 W3C Baggage 忽略不合法的成员一致（<see cref="BaggageKeys.IsAcceptableValue"/>，ADR-0204）。幂等键例外：丢了它重复的调用会被执行两次，留给 Idempotency 阶段按校验错误拒绝。没有要丢的时原样返回
    /// </remarks>
    private static IReadOnlyDictionary<string, string>? Acceptable(IReadOnlyDictionary<string, string>? baggage)
    {
        if (baggage is null || baggage.All(static pair => Keeps(pair.Key, pair.Value)))
        {
            return baggage;
        }

        return baggage.Where(static pair => Keeps(pair.Key, pair.Value)).ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);

        // 未登记的键不在这里管（载体与插件协议各自剥离）；登记的键按值核对
        static bool Keeps(string key, string value)
            => !BaggageKeys.IsRegistered(key) || key == BaggageKeys.IdempotencyKey || BaggageKeys.IsAcceptableValue(value);
    }

    /// <summary>
    /// 让一次调用经过完整管道，<paramref name="handler"/> 在 Handle 阶段之后、所有中间件之内执行
    /// </summary>
    public async ValueTask<Result> InvokeAsync(InvocationContext context, PipelineStep handler)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(handler);
        if (!State.IsServing())
        {
            throw new FrameworkException(KernelErrors.InvalidAppState, $"The application is in state '{State}' and cannot accept invocations.");
        }

        // 处理器通过上下文传给终点而不是闭包捕获：管道委托每个版本只构建一次，对所有调用共享
        context.Set(_handlerKey, handler);

        // 调用链深处不传上下文的服务经 IInvocationAccessor 取当前上下文：进入管道前设置，离开时恢复上一层（同一作用域内的嵌套调用）
        var accessor = context.Services.GetService<InvocationAccessor>();
        using var current = accessor is null ? default : accessor.Enter(context);

        // 整个调用链里 key.L() 按调用方区域解析：解析器取自本次调用的服务作用域（没有装配本地化时沿用进程默认），
        // 区域是 Baggage 里的区域经解析器协商后的启用区域，与 context.Localize、Problem Details 用的是同一个（RFC-0010）
        var resolver = context.Services.GetService<IMessageResolver>();
        var requested = context.TryGetBaggage(BaggageKeys.Locale, out var locale) ? locale : null;
        using var messages = MessageScope.Use(resolver, resolver is null ? requested : resolver.Negotiate(requested));
        await Pipeline(context).ConfigureAwait(false);
        return context.FindOutcome().ValueOr(Result.Success());
    }

    /// <summary>
    /// 执行启动核对，再按拓扑顺序启动特性
    /// </summary>
    /// <remarks>
    /// 启动核对（<see cref="FeatureContext.AddStartupCheck"/>）在任何特性启动之前按登记顺序执行，任一抛出即原样抛出、终止启动，不归 <see cref="KernelOptions.FailurePolicy"/> 管；特性启动失败按 <see cref="KernelOptions.FailurePolicy"/> 处理
    /// </remarks>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 图谱与管道的打印有成本，只在信息级别启用时才生成
            if (_logger.IsEnabled(LogLevel.Information))
            {
                var graph = DescribeGraph();
                var pipeline = DescribePipeline();
                LogGraph(_logger, graph);
                LogPipeline(_logger, pipeline);
                // 没有配置节点角色时不多打一行，启动日志与不分角色时相同
                if (!_model.NodeRoles.IsAll)
                {
                    LogNodeRoles(_logger, _model.NodeRoles);
                }
            }

            RunStartupChecks();

            foreach (var runtime in _model.Features)
            {
                // 只启动尚未启动过的特性：已失败、已停止或已就绪的跳过，使重复调用 StartAsync 幂等
                if (runtime.State is not LifecycleState.Configured and not LifecycleState.Resolved)
                {
                    continue;
                }

                if (runtime.State == LifecycleState.Resolved)
                {
                    runtime.Transition(LifecycleState.Configured);
                }

                await StartFeatureAsync(runtime, cancellationToken).ConfigureAwait(false);
            }

            LogState(_logger, State);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <summary>
    /// 执行启动核对
    /// </summary>
    /// <remarks>
    /// 在生命周期锁内、第一个特性启动之前调用；全部通过后记下，重复启动不再执行
    /// </remarks>
    private void RunStartupChecks()
    {
        if (_checked)
        {
            return;
        }

        // 启动核对查的是装配错误（契约引用了不存在的策略这类），隔离哪个特性都修不好，所以不经失败策略：
        // 任一不过就原样抛出、终止启动，后面的核对与全部特性都不再执行。放在任何特性启动之前，
        // 核对挂到登记表上的规则（OperationRegistry.Enforce）也就先于插件宿主启动后的重试登记生效
        foreach (var (ownerId, check) in _model.StartupChecks)
        {
            try
            {
                check(_services);
            }
            catch (Exception exception)
            {
                LogStartupCheckFailed(_logger, exception, ownerId);
                throw;
            }
        }

        _checked = true;
    }

    /// <summary>
    /// 按逆序停止特性
    /// </summary>
    /// <remarks>
    /// 超时的特性记为 <see cref="LifecycleState.Failed"/>，其余继续
    /// </remarks>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 逆拓扑序：依赖者先停，被依赖者后停，停止期间依赖仍可用
            for (var i = _model.Features.Count - 1; i >= 0; i--)
            {
                var runtime = _model.Features[i];
                if (runtime.State is not (LifecycleState.Started or LifecycleState.Ready or LifecycleState.Degraded))
                {
                    continue;
                }

                await StopFeatureAsync(runtime, cancellationToken).ConfigureAwait(false);
            }

            LogState(_logger, State);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <summary>
    /// 释放生命周期锁
    /// </summary>
    /// <remarks>
    /// 由容器在应用停止后调用
    /// </remarks>
    public void Dispose() => _lifecycleLock.Dispose();

    /// <summary>
    /// 找出 <see cref="InvokeAsync"/> 放进上下文的处理器
    /// </summary>
    /// <remarks>
    /// Observe 阶段的内置中间件在进入时据此认出 XGI 入口的调用（<see cref="Operations.OperationCall"/>）；不经 <see cref="InvokeAsync"/> 的管道为 <see langword="null"/>
    /// </remarks>
    /// <param name="context">调用上下文</param>
    internal static PipelineStep? FindHandler(InvocationContext context)
        => context.Find(_handlerKey).TryGetValue(out var handler) ? handler : null;

    /// <summary>
    /// 管道终点
    /// </summary>
    /// <remarks>
    /// 执行 <see cref="InvokeAsync"/> 放入上下文的处理器；没有处理器时什么都不做
    /// </remarks>
    private static ValueTask Terminal(InvocationContext context)
        => context.Find(_handlerKey).Match(handler => handler(context), static () => ValueTask.CompletedTask);

    /// <summary>
    /// 把各特性状态聚合为应用状态
    /// </summary>
    /// <remarks>
    /// 判定顺序：失败且终止策略 → 全部停止 → 任一排空或停止 → 全部可服务 → 隔离策略下有失败 → 最保守状态
    /// </remarks>
    /// <param name="states">各特性的状态</param>
    /// <param name="policy">启动失败策略，决定单个特性失败是否拖垮整个应用</param>
    private static LifecycleState Aggregate(List<LifecycleState> states, FailurePolicy policy)
    {
        // 没有任何特性的应用没有东西可失败，直接视为就绪
        if (states.Count == 0)
        {
            return LifecycleState.Ready;
        }

        if (states.Contains(LifecycleState.Failed) && policy == FailurePolicy.TerminateStartup)
        {
            return LifecycleState.Failed;
        }

        if (states.All(static s => s == LifecycleState.Stopped))
        {
            return LifecycleState.Stopped;
        }

        // 停止过程中只要有一个特性开始排空或已停止，整个应用就不再接收新调用
        if (states.Contains(LifecycleState.Draining) || states.Contains(LifecycleState.Stopped))
        {
            return LifecycleState.Draining;
        }

        if (states.All(static s => s.IsServing()))
        {
            return states.Contains(LifecycleState.Degraded) ? LifecycleState.Degraded : LifecycleState.Ready;
        }

        if (states.Contains(LifecycleState.Failed))
        {
            // 隔离策略下有特性失败：其余就绪也不算就绪，报告为降级以便探针区分
            return states.Where(static s => s != LifecycleState.Failed).All(static s => s.IsServing()) ? LifecycleState.Degraded : states.Min();
        }

        // 其余情况（启动进行中）取最早的状态，表示应用还没走到该阶段
        return states.Min();
    }

    /// <summary>
    /// 启动一个特性
    /// </summary>
    /// <remarks>
    /// 进入 Started，带启动超时调用 <see cref="IHostedFeature.StartAsync"/>（在本节点上休眠的特性不调用），再按是否有缺失的可选依赖进入 Ready 或 Degraded。失败时记录错误；终止策略下重新抛出 <see cref="KernelErrors.FeatureStartFailed"/>
    /// </remarks>
    private async Task StartFeatureAsync(FeatureRuntime runtime, CancellationToken cancellationToken)
    {
        var id = runtime.Node.Manifest.Id;
        try
        {
            runtime.Transition(LifecycleState.Started);
            if (runtime.Feature is IHostedFeature hosted)
            {
                // 清单的节点角色与本节点不相交：已经装配（能力与服务别的特性要用），只是不在这里运行；
                // 状态照常推进到 Ready，不算失败也不算降级，健康快照以 FeatureStatus.IsDormant 区分
                if (runtime.IsDormant)
                {
                    LogFeatureDormant(_logger, id, runtime.Node.Manifest.NodeRoles);
                }
                else
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(_model.Options.StartTimeout);
                    await hosted.StartAsync(_services, timeout.Token).ConfigureAwait(false);
                }
            }

            runtime.Transition(runtime.Node.IsDegraded ? LifecycleState.Degraded : LifecycleState.Ready);
            LogFeatureState(_logger, id, runtime.State);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 宿主自己的取消（外部 token 已触发）不算特性失败，原样向上传播；启动超时属于特性失败
            var error = new Error(KernelErrors.FeatureStartFailed, KernelMessages.FeatureStartFailed, MessageArguments.Of(("id", id), ("reason", exception.Message)), exception is FrameworkException framework ? framework.ToError() : null);
            runtime.Fail(error);
            LogFeatureFailed(_logger, exception, id);

            if (_model.Options.FailurePolicy == FailurePolicy.TerminateStartup)
            {
                throw new FrameworkException(KernelErrors.FeatureStartFailed, error.Message, exception);
            }
        }
    }

    /// <summary>
    /// 停止一个特性
    /// </summary>
    /// <remarks>
    /// 进入 Draining，带停止超时调用 <see cref="IHostedFeature.StopAsync"/>，成功后进入 Stopped。超时记为 <see cref="KernelErrors.FeatureStopTimeout"/>，其他异常记为失败；两者都不中断其余特性的停止
    /// </remarks>
    private async Task StopFeatureAsync(FeatureRuntime runtime, CancellationToken cancellationToken)
    {
        var id = runtime.Node.Manifest.Id;
        runtime.Transition(LifecycleState.Draining);
        try
        {
            // 休眠的特性没有启动过，也就不停止
            if (runtime.Feature is IHostedFeature hosted && !runtime.IsDormant)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_model.Options.StopTimeout);
                await hosted.StopAsync(timeout.Token).ConfigureAwait(false);
            }

            runtime.Transition(LifecycleState.Stopped);
            LogFeatureState(_logger, id, runtime.State);
        }
        catch (OperationCanceledException exception)
        {
            runtime.Fail(new Error(KernelErrors.FeatureStopTimeout, KernelMessages.FeatureStopTimeout, MessageArguments.Of(("id", id))));
            LogFeatureFailed(_logger, exception, id);
        }
        catch (Exception exception)
        {
            runtime.Fail(new Error(KernelErrors.FeatureStartFailed, KernelMessages.FeatureStopFailed, MessageArguments.Of(("id", id), ("reason", exception.Message))));
            LogFeatureFailed(_logger, exception, id);
        }
    }

    /// <summary>
    /// 在启动时打印已解析图
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Capability graph:\n{Graph}")]
    private static partial void LogGraph(ILogger logger, string graph);

    /// <summary>
    /// 在启动时打印管道最终顺序
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Pipeline:\n{Pipeline}")]
    private static partial void LogPipeline(ILogger logger, string pipeline);

    /// <summary>
    /// 在启动时打印配置了的本节点角色
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Node roles: {Roles}.")]
    private static partial void LogNodeRoles(ILogger logger, NodeRoles roles);

    /// <summary>
    /// 记录在本节点上休眠、不启动的特性
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Feature '{FeatureId}' is dormant on this node: it runs on nodes with the role(s) '{NodeRoles}'.")]
    private static partial void LogFeatureDormant(ILogger logger, string featureId, IReadOnlyList<string> nodeRoles);

    /// <summary>
    /// 记录特性进入的新状态
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Feature '{FeatureId}' entered state '{State}'.")]
    private static partial void LogFeatureState(ILogger logger, string featureId, LifecycleState state);

    /// <summary>
    /// 记录特性启动或停止失败及其异常
    /// </summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "Feature '{FeatureId}' failed.")]
    private static partial void LogFeatureFailed(ILogger logger, Exception exception, string featureId);

    /// <summary>
    /// 记录启动核对不通过（启动随之终止）
    /// </summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "A startup check registered by feature '{FeatureId}' failed; startup is terminated regardless of the failure policy.")]
    private static partial void LogStartupCheckFailed(ILogger logger, Exception exception, string featureId);

    /// <summary>
    /// 记录启动或停止完成后的应用聚合状态
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Application state is '{State}'.")]
    private static partial void LogState(ILogger logger, LifecycleState state);

    /// <summary>
    /// 一个版本的管道委托
    /// </summary>
    /// <param name="version">委托对应的管道版本</param>
    /// <param name="step">构建出的委托</param>
    private sealed class PipelineSnapshot(long version, PipelineStep step)
    {
        /// <summary>
        /// 委托对应的管道版本
        /// </summary>
        public long Version { get; } = version;

        /// <summary>
        /// 构建出的委托
        /// </summary>
        public PipelineStep Step { get; } = step;
    }
}
