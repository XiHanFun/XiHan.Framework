// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Calendars;
using XiHan.Framework.Scheduling.Abstractions.Events;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Leadership;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Scheduling.Abstractions.Storage;

namespace XiHan.Framework.Scheduling.Abstractions.Schedulers;

/// <summary>
/// 调度引擎（RFC-0013）
/// </summary>
/// <remarks>
/// 按周期抢占到期的触发器并在本节点运行，推算下一次、处理 misfire 与并发阻塞，记录运行历史；领导者负责失联恢复与历史清理。Provider 注册 <see cref="IJobStore"/> 与 <see cref="ILeaderElection"/> 后装配并启停它
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class JobSchedulerEngine : IJobScheduler, IDisposable
{
    /// <summary>
    /// 手动入队的一次性触发器名前缀
    /// </summary>
    public const string ManualTriggerPrefix = "manual-";

    /// <summary>
    /// 恢复运行的一次性触发器名前缀
    /// </summary>
    public const string RecoveryTriggerPrefix = "recovery-";

    /// <summary>
    /// 重试的一次性触发器名前缀
    /// </summary>
    public const string RetryTriggerPrefix = "retry-";

    /// <summary>
    /// 一次性触发器的优先级：高于普通触发器，入队的运行先于到期的计划
    /// </summary>
    private const int TransientPriority = 10;

    /// <summary>
    /// 本地触发器集合的刷新周期（按轮询次数）
    /// </summary>
    private const int LocalRefreshTicks = 10;

    /// <summary>
    /// 最多登记多少条没能写进存储的运行结果
    /// </summary>
    private const int MaxUncompletedRuns = 1000;

    /// <summary>
    /// 最多登记多少次没能排进去的补跑
    /// </summary>
    private const int MaxUnrecoveredRuns = 1000;

    /// <summary>
    /// 存储
    /// </summary>
    private readonly IJobStore _store;

    /// <summary>
    /// 代码登记的作业
    /// </summary>
    private readonly JobRegistry _codeJobs;

    /// <summary>
    /// 作业类型登记表
    /// </summary>
    private readonly JobTypeRegistry _types;

    /// <summary>
    /// 日历登记表
    /// </summary>
    private readonly JobCalendars _calendars;

    /// <summary>
    /// 派发器
    /// </summary>
    private readonly JobDispatcher _dispatcher;

    /// <summary>
    /// 领导选举
    /// </summary>
    private readonly ILeaderElection _election;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly SchedulerOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 应用（服务状态判定）
    /// </summary>
    private readonly App _app;

    /// <summary>
    /// 根服务提供者：按需解析消息发布者
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 保护运行表、本地触发器表与租约
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 本节点进行中的运行，按运行 ID
    /// </summary>
    private readonly Dictionary<string, RunningRun> _running = new(StringComparer.Ordinal);

    /// <summary>
    /// 本地触发器的推算状态，按触发器键文本
    /// </summary>
    private readonly Dictionary<string, LocalTriggerState> _local = new(StringComparer.Ordinal);

    /// <summary>
    /// 本实例等待中的重试
    /// </summary>
    /// <remarks>
    /// 每个实例各自运行的作业的重试只在失败的实例上进行，不进存储
    /// </remarks>
    private readonly List<PendingRetry> _localRetries = [];

    /// <summary>
    /// 轮询周期之间互斥：循环与手动 <see cref="PollOnceAsync"/> 不重叠
    /// </summary>
    private readonly SemaphoreSlim _polling = new(1, 1);

    /// <summary>
    /// 手动轮询周期里起的后台运行
    /// </summary>
    /// <remarks>
    /// 只在 <see cref="PollOnceAsync"/> 持有轮询互斥期间非空，循环的周期不收集；起运行的代码都在周期内，读写因而不会交错
    /// </remarks>
    private List<Task>? _pollRuns;

    /// <summary>
    /// 触发器读改写的互斥
    /// </summary>
    /// <remarks>
    /// 存储整体替换、不比对版本：抢占后运行、运行结束推算下一次、暂停与恢复、登记与删除各自读出触发器改完写回，本节点上交错就会互相覆盖（如结束时把刚暂停的写回等待）
    /// </remarks>
    private readonly SemaphoreSlim _triggerWrites = new(1, 1);

    /// <summary>
    /// 本节点抢占着、收尾却没能写进存储的触发器，按触发器键
    /// </summary>
    /// <remarks>
    /// 值是收尾要做的改动，由之后的周期重读存储里的状态再补写。失联恢复只管死掉的节点：本节点还活着时没人放回它，触发器会一直停在已抢占、再也不运行。
    /// 只在触发器写锁内读写；每条触发器至多一项，不会超过本节点抢占着的条数
    /// </remarks>
    private readonly Dictionary<TriggerKey, Action<TriggerRecord>> _unsettled = [];

    /// <summary>
    /// 已经结束、结果却没能写进存储的运行
    /// </summary>
    /// <remarks>
    /// 由之后的周期补写。不补的话存储里一直是运行中，独占的作业被它占着、再也不运行，失联恢复也只管死掉的节点。
    /// 只在轮询互斥内取出，至多 <see cref="MaxUncompletedRuns"/> 条，满了不再登记
    /// </remarks>
    private readonly Queue<JobRunRecord> _uncompleted = new();

    /// <summary>
    /// 已标为丢失、补跑却没能排进去的运行
    /// </summary>
    /// <remarks>
    /// 存储只在标为丢失的那一次交出它们，之后由本节点的周期补排；不进存储，本节点退出时没排进去的就不再补跑。
    /// 只在轮询互斥内读写，至多 <see cref="MaxUnrecoveredRuns"/> 条，满了不再登记
    /// </remarks>
    private readonly Queue<JobRunRecord> _unrecovered = new();

    /// <summary>
    /// 启动时刻
    /// </summary>
    private DateTimeOffset _startedAt;

    /// <summary>
    /// 是否接受手动触发：启动后为真，开始停止时为假，再次启动又为真
    /// </summary>
    /// <remarks>
    /// 启动之前没有轮询，停止只等待已经开始的运行：这两段时间里起的手动运行都无人照看，记录会停在运行中直到被判失联
    /// </remarks>
    private volatile bool _accepting;

    /// <summary>
    /// 按轮询间隔执行周期的后台循环
    /// </summary>
    private readonly BackgroundLoop _loop;

    /// <summary>
    /// 持有的领导租约
    /// </summary>
    private LeaderLease? _lease;

    /// <summary>
    /// 代码作业是否已写入存储
    /// </summary>
    private bool _synced;

    /// <summary>
    /// 本地触发器集合是否需要立即刷新
    /// </summary>
    private bool _localDirty = true;

    /// <summary>
    /// 距上次刷新本地触发器集合的轮询次数
    /// </summary>
    private int _ticksSinceLocalRefresh;

    /// <summary>
    /// 上次维护时刻
    /// </summary>
    private DateTimeOffset _lastHousekeeping = DateTimeOffset.MinValue;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="store">作业存储</param>
    /// <param name="codeJobs">代码登记的作业</param>
    /// <param name="types">作业类型登记表</param>
    /// <param name="calendars">日历登记表</param>
    /// <param name="dispatcher">派发器，把一次运行变成一次内核调用</param>
    /// <param name="election">领导选举</param>
    /// <param name="options">调度选项</param>
    /// <param name="clock">时钟</param>
    /// <param name="app">应用，用来判断服务状态与节点角色</param>
    /// <param name="services">服务提供者</param>
    /// <param name="loggerFactory">日志工厂</param>
    public JobSchedulerEngine(IJobStore store, JobRegistry codeJobs, JobTypeRegistry types, JobCalendars calendars, JobDispatcher dispatcher, ILeaderElection election, SchedulerOptions options, TimeProvider clock, App app, IServiceProvider services, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _codeJobs = codeJobs ?? throw new ArgumentNullException(nameof(codeJobs));
        _types = types ?? throw new ArgumentNullException(nameof(types));
        _calendars = calendars ?? throw new ArgumentNullException(nameof(calendars));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _election = election ?? throw new ArgumentNullException(nameof(election));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = loggerFactory.CreateLogger<JobSchedulerEngine>();
        // 循环只建不启动：StartAsync 才开始轮询
        _loop = BackgroundLoop.Periodic("scheduling.engine", _options.PollInterval, TickInLoopAsync, _clock, loggerFactory);
    }

    /// <summary>
    /// 节点 ID
    /// </summary>
    public string NodeId => _options.NodeId;

    /// <summary>
    /// 轮询是否在进行
    /// </summary>
    public bool IsRunning => _loop.IsRunning;

    /// <summary>
    /// 是否持有领导租约
    /// </summary>
    public bool IsLeader => _lease is { IsHeld: true };

    /// <summary>
    /// 本节点进行中的运行数
    /// </summary>
    public int RunningCount
    {
        get
        {
            lock (_lock)
            {
                return _running.Count;
            }
        }
    }

    /// <summary>
    /// 开始轮询
    /// </summary>
    /// <remarks>
    /// 幂等。先核对代码登记的作业：不合法（日历未登记，以及登记之后才改坏的说明与数据）即抛出 <see cref="FrameworkException"/>（<see cref="SchedulingErrors.DefinitionInvalid"/>，消息写明作业名与原因），宿主启动失败，不再在每个周期同步时记日志重试（ADR-0335）。
    /// 本节点没有 <see cref="NodeRoles.Worker"/> 角色时核对照做，但不开始轮询：不心跳、不参与选主、不抢占与运行作业，<c>TriggerAsync</c> 返回 <see cref="SchedulingErrors.SchedulerUnavailable"/>；写存储的方法照常（RFC-0013「引擎」，ADR-0370）
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <exception cref="FrameworkException">代码登记的作业不合法</exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // 已在轮询：重复启动不做任何事
        if (_loop.IsRunning)
        {
            return Task.CompletedTask;
        }

        // 日历可以在作业之后登记，登记 AddJob 的那一刻判定不了，到这里日历都登记完了；与运行时 ScheduleAsync 同一份规则。
        // 以前同步每个周期以校验错误失败、记一条日志，按名字排在它后面的代码作业也一直写不进存储
        foreach (var definition in _codeJobs.Jobs)
        {
            if (JobDefinitionRules.FindProblem(definition, _calendars).TryGetValue(out var problem))
            {
                throw new FrameworkException(SchedulingErrors.DefinitionInvalid, $"Code-defined job '{definition.Name}' is invalid: {problem}.");
            }
        }

        // 定义的核对在每个节点上做（写错在哪个节点都报出）；轮询只在 worker 节点上：没有它的节点不进节点表、不拿领导租约，
        // 共享存储下也不抢占到期的触发器，作业全部留给 worker 节点运行
        if (!_app.NodeRoles.Has(NodeRoles.Worker))
        {
            LogNotWorker(_logger, NodeId);
            return Task.CompletedTask;
        }

        // 先起轮询再放行手动触发：运行期间要有周期照看取消请求与维护
        _startedAt = _clock.GetUtcNow();
        _loop.Start();
        _accepting = true;
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止轮询
    /// </summary>
    /// <remarks>
    /// 等待进行中的运行结束；<paramref name="cancellationToken"/> 触发时取消它们并再等待收尾；最后释放领导租约
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 没在轮询（未启动、已停止或没有 worker 角色）：没有要收尾的
        if (!_loop.IsRunning)
        {
            return;
        }

        // 第一步：不再接受手动触发，停掉轮询，之后不会再有新的运行
        _accepting = false;
        // 只在 cancellationToken 内等进行中的周期：等不及时周期仍会收到信号退出，下面拿轮询互斥时再等它
        await _loop.StopAsync(cancellationToken).ConfigureAwait(false);

        // 第二步：取出此刻进行中的运行，等它们自己结束
        Task[] running;
        lock (_lock)
        {
            running = _running.Values.Select(static run => run.Task).ToArray();
        }

        try
        {
            await Task.WhenAll(running).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 宿主不再等待：取消进行中的运行，再给它们收尾的机会（不受取消令牌约束，作业自己决定多快退出）
            RunningRun[] remaining;
            lock (_lock)
            {
                remaining = [.. _running.Values];
            }

            foreach (var run in remaining)
            {
                await run.CancelAsync().ConfigureAwait(false);
            }

            await Task.WhenAll(running).ConfigureAwait(false);
        }

        // 循环已退出，只剩手动调用的周期可能在跑：与它互斥（周期在应用不在服务状态时也会释放租约）
        // 不用停止令牌等：宿主不再等待时令牌已取消，等待会直接抛出，租约就留到到期
        await _polling.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // 没写回的结果不会再有周期来补：停止前再写一次，还不行就留给失联恢复
            await CompleteRemainingAsync().ConfigureAwait(false);
            await ReleaseLeadershipAsync().ConfigureAwait(false);
        }
        finally
        {
            // 释放时出了意外也要归还互斥
            _polling.Release();
        }

        lock (_lock)
        {
            // 本实例未到期的重试随进程结束（RFC-0013）
            _localRetries.Clear();
        }
    }

    /// <summary>
    /// 执行一个轮询周期，并等本周期起的运行连同收尾结束
    /// </summary>
    /// <remarks>
    /// 周期即心跳、领导、维护、取消、本地触发器、本地重试与抢占，等的是本节点起的运行
    /// 测试与一致性套件用，与循环互斥：推进注入的时钟、调用一次即可断言，不必按墙钟等待。返回时本周期起的运行已标为完成，间隔触发器已推算下一次，失败的已排好重试
    /// 作业要等时钟推进才能结束（停留、执行时限）时，先发起调用、推进时钟，再等它完成
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async ValueTask PollOnceAsync(CancellationToken cancellationToken)
    {
        List<Task> started = [];
        // 与后台循环互斥：拿到之后本周期独占推进
        await _polling.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 挂上收集表，本周期起的后台运行都会登记进来
            _pollRuns = started;
            await TickAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 先摘掉收集表再放开互斥：循环的周期不会往这张表里记
            _pollRuns = null;
            _polling.Release();
        }

        // 在互斥之外等待：运行收尾的触发器写回不需要轮询互斥，循环的下一个周期也不必等这些运行结束
        await Task.WhenAll(started).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> ScheduleAsync(IReadOnlyList<JobDefinition> definitions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        cancellationToken.ThrowIfCancellationRequested();
        // 先把代码作业写进存储：首个轮询周期之前的修改也按代码作业判定来源，不被随后的同步冲掉
        await EnsureSyncedAsync(cancellationToken).ConfigureAwait(false);
        return await EachAsync(definitions, definition => ScheduleOneAsync(definition, JobSource.Runtime, CancellationToken.None), static (_, error) => error, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> RestoreAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        cancellationToken.ThrowIfCancellationRequested();
        // 先把代码作业写进存储：首个轮询周期之前的修改也按代码作业判定来源，不被随后的同步冲掉
        await EnsureSyncedAsync(cancellationToken).ConfigureAwait(false);
        return await EachAsync(
            names,
            async name => _codeJobs.Find(name).TryGetValue(out var definition)
                ? await ScheduleOneAsync(definition, JobSource.Code, CancellationToken.None, force: true).ConfigureAwait(false)
                : Error.NotFound(SchedulingErrors.CodeDefinitionNotFound, SchedulingMessages.CodeDefinitionNotFound, MessageArguments.Of(("name", name.Value))),
            static (_, error) => error,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> UnscheduleAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        cancellationToken.ThrowIfCancellationRequested();
        // 先把代码作业写进存储：首个轮询周期之前的修改也按代码作业判定来源，不被随后的同步冲掉
        await EnsureSyncedAsync(cancellationToken).ConfigureAwait(false);
        return await EachAsync(names, UnscheduleOneAsync, static (_, error) => error, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 删除一个作业与它的触发器
    /// </summary>
    /// <remarks>
    /// 已开始的项不随调用方取消中断，写入与事件一起完成
    /// </remarks>
    /// <param name="name">要删除的作业名</param>
    /// <returns>删除成功；未登记或存储失败时为对应的错误</returns>
    private async ValueTask<Result> UnscheduleOneAsync(JobName name)
    {
        var found = await _store.FindJobAsync(name, CancellationToken.None).ConfigureAwait(false);
        // 存储读失败：原样返回，不当作未登记
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 作业未登记，没有可删的
        if (!maybe.HasValue)
        {
            return JobNotFound(name);
        }

        // 在触发器写锁内删除，不与运行收尾、暂停等的读改写交错
        var deleted = await UnderTriggerLockAsync(() => _store.DeleteJobsAsync([name], CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        // 删除成功才清掉本节点的推算状态并发事件
        if (deleted.IsSuccess)
        {
            ForgetLocal(name);
            await PublishAsync(SchedulingTopics.JobUnscheduled, new SchedulingEventData { Job = name.Value, NodeId = NodeId, At = _clock.GetUtcNow() }, CancellationToken.None).ConfigureAwait(false);
        }

        return deleted;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> PauseAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken)
        => SetPausedAsync(names, paused: true, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> ResumeAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken)
        => SetPausedAsync(names, paused: false, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> PauseTriggersAsync(IReadOnlyList<TriggerKey> keys, CancellationToken cancellationToken)
        => SetTriggersPausedAsync(keys, paused: true, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> ResumeTriggersAsync(IReadOnlyList<TriggerKey> keys, CancellationToken cancellationToken)
        => SetTriggersPausedAsync(keys, paused: false, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> TriggerAsync(IReadOnlyList<JobTriggerRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();
        // 运行等待的是调用方：令牌照常传进运行，取消即取消运行，结果里报告运行被取消
        return await EachAsync(
            requests,
            async request =>
            {
                try
                {
                    return await TriggerOneAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // 运行开始之前就被取消：没有留下运行记录，按取消报告这一项
                    return CancelledError();
                }
            },
            static (_, error) => error,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result<string>>> EnqueueAsync(IReadOnlyList<JobTriggerRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();
        return await EachAsync(requests, EnqueueOneAsync, static (_, error) => Result.Failure<string>(error), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 入队一次立即到期的运行
    /// </summary>
    /// <remarks>
    /// 已开始的项不随调用方取消中断
    /// </remarks>
    /// <param name="request">要入队的作业与附带的数据</param>
    /// <returns>一次性触发器的名字；作业未登记、类型未登记或存储失败时为对应的错误</returns>
    private async ValueTask<Result<string>> EnqueueOneAsync(JobTriggerRequest request)
    {
        var resolved = await ResolveJobAsync(request.Name, CancellationToken.None).ConfigureAwait(false);
        // 存储读失败、作业未登记或类型未登记：不入队
        if (!resolved.TryGetValue(out var job))
        {
            return resolved.Error!;
        }

        // 造一个立即到期的一次性触发器写进存储，哪个节点抢到就由哪个节点运行
        var trigger = TransientTrigger(job.Record.Name, ManualTriggerPrefix + JobRun.NewId(), JobTrigger.Manual, request.Data, _clock.GetUtcNow());
        var saved = await _store.SaveTriggersAsync([trigger], CancellationToken.None).ConfigureAwait(false);
        return saved.IsSuccess ? Result.Success(trigger.Name) : saved.Error!;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> CancelRunsAsync(IReadOnlyList<string> runIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        cancellationToken.ThrowIfCancellationRequested();
        return await EachAsync(runIds, CancelRunAsync, static (_, error) => error, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 请求取消一次运行
    /// </summary>
    /// <remarks>
    /// 本节点的运行直接取消令牌，其他节点的经存储标记
    /// </remarks>
    /// <param name="runId">运行 ID</param>
    /// <returns>请求已受理为成功，不代表运行已经停下；不在运行中时为找不到</returns>
    private async ValueTask<Result> CancelRunAsync(string runId)
    {
        // 先在本节点的运行表里找
        RunningRun? local;
        lock (_lock)
        {
            _running.TryGetValue(runId, out local);
        }

        if (local is not null)
        {
            // 本节点的运行：直接取消令牌，不必绕存储
            await local.CancelAsync().ConfigureAwait(false);
            return Result.Success();
        }

        // 不在本节点：在存储里打取消标记，执行它的节点在下个周期看到后取消
        var requested = await _store.RequestCancelAsync([runId], CancellationToken.None).ConfigureAwait(false);
        return requested[0];
    }

    /// <inheritdoc />
    public async ValueTask<Result<IReadOnlyList<Maybe<JobStatus>>>> FindStatusesAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        // 没有要查的名字：不访问存储
        if (names.Count == 0)
        {
            return Result.Success<IReadOnlyList<Maybe<JobStatus>>>([]);
        }

        // 读取没有半批的问题：任一项读不到就整批失败，不把存储故障当作未登记；重复的名字只读一次
        var statuses = new Dictionary<JobName, Maybe<JobStatus>>();
        foreach (var name in names)
        {
            // 这个名字已经读过：直接用前面的结果
            if (statuses.ContainsKey(name))
            {
                continue;
            }

            var status = await StatusOfAsync(name, cancellationToken).ConfigureAwait(false);
            // 读不到这个作业的状态：整批失败
            if (!status.TryGetValue(out var found))
            {
                return status.Error!;
            }

            statuses[name] = found;
        }

        return Result.Success<IReadOnlyList<Maybe<JobStatus>>>(names.Select(name => statuses[name]).ToList());
    }

    /// <inheritdoc />
    public async ValueTask<Result<JobStatusPage>> ListStatusesAsync(JobStatusQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var valid = query.Validate();
        // 查询条件不合法：不进存储，直接返回校验错误
        if (valid.IsFailure)
        {
            return valid.Error!;
        }

        var all = await AllStatusesAsync(cancellationToken).ConfigureAwait(false);
        // 存储读不到：整页失败，不返回残缺的列表
        if (!all.TryGetValue(out var statuses))
        {
            return all.Error!;
        }

        // 键集分页：令牌是上一页最后一个作业名，下一页从它之后开始；中途新增或删除的作业不会让翻页重复或跳过别的作业
        var rest = query.ContinuationToken is { } token
            ? statuses.Where(status => string.CompareOrdinal(status.Name.Value, token) > 0).ToList()
            : statuses;
        var items = rest.Take(query.PageSize).ToList();
        return new JobStatusPage
        {
            Items = items,
            // 还有剩余才给续页令牌，为空即最后一页
            ContinuationToken = rest.Count > items.Count ? items[^1].Name.Value : null,
        };
    }

    /// <summary>
    /// 一个作业的状态
    /// </summary>
    /// <remarks>
    /// 未登记为无值
    /// </remarks>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>状态；未登记为无值，存储读不到时为失败</returns>
    private async ValueTask<Result<Maybe<JobStatus>>> StatusOfAsync(JobName name, CancellationToken cancellationToken)
    {
        // 依次读作业、触发器、运行中的记录与最近结束的一次，任一步读失败就整体失败
        var found = await FindJobRecordAsync(name, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 存储与代码登记里都没有：未登记
        if (!maybe.TryGetValue(out var job))
        {
            return Maybe.None<JobStatus>();
        }

        var triggers = await _store.ListTriggersAsync(name, cancellationToken).ConfigureAwait(false);
        // 触发器、运行中的记录、最近一次运行三样都要，任一读失败就整体失败
        if (!triggers.TryGetValue(out var triggerList))
        {
            return triggers.Error!;
        }

        var running = await _store.ListRunningRunsAsync(name, cancellationToken).ConfigureAwait(false);
        if (!running.TryGetValue(out var runningList))
        {
            return running.Error!;
        }

        var last = await _store.ListLastRunsAsync([name], cancellationToken).ConfigureAwait(false);
        if (!last.TryGetValue(out var lastList))
        {
            return last.Error!;
        }

        return Maybe.Some(BuildStatus(job, triggerList, runningList.Count, lastList.Count > 0 ? lastList[0] : null));
    }

    /// <summary>
    /// 全部作业的状态，按作业名的序数升序
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>状态列表；任一次读取失败时整体失败</returns>
    private async ValueTask<Result<IReadOnlyList<JobStatus>>> AllStatusesAsync(CancellationToken cancellationToken)
    {
        // 几张表各整体读一次，再在内存里按作业归组，不逐个作业查询；任一步读失败就整体失败
        var jobs = await _store.ListJobsAsync(cancellationToken).ConfigureAwait(false);
        if (!jobs.TryGetValue(out var jobList))
        {
            return jobs.Error!;
        }

        var triggers = await _store.ListTriggersAsync(null, cancellationToken).ConfigureAwait(false);
        // 触发器、运行中的记录、最近一次运行三样都要，任一读失败就整体失败
        if (!triggers.TryGetValue(out var triggerList))
        {
            return triggers.Error!;
        }

        var running = await _store.ListRunningRunsAsync(null, cancellationToken).ConfigureAwait(false);
        if (!running.TryGetValue(out var runningList))
        {
            return running.Error!;
        }

        var last = await _store.ListLastRunsAsync(jobList.Select(static job => job.Name).ToList(), cancellationToken).ConfigureAwait(false);
        if (!last.TryGetValue(out var lastList))
        {
            return last.Error!;
        }

        // 尚未同步进存储的代码作业也算在内（没有触发器状态，手动可触发）
        var known = jobList.Select(static job => job.Name).ToHashSet();
        var pending = new List<JobRecord>();
        foreach (var definition in _codeJobs.Jobs)
        {
            // 只补存储里没有的代码作业；类型没登记的拼不出记录，不列出
            if (!known.Contains(definition.Name) && (await FindJobRecordAsync(definition.Name, cancellationToken).ConfigureAwait(false)).TryGetValue(out var maybe) && maybe.TryGetValue(out var record))
            {
                pending.Add(record);
            }
        }

        // 按作业归组，下面组装时直接取用
        var triggersByJob = triggerList.ToLookup(static trigger => trigger.Job);
        var runningByJob = runningList.ToLookup(static run => run.Job);
        var lastByJob = lastList.ToDictionary(static run => run.Job);
        IReadOnlyList<JobStatus> statuses = jobList.Concat(pending)
            .OrderBy(static job => job.Name.Value, StringComparer.Ordinal)
            .Select(job => BuildStatus(job, triggersByJob[job.Name].ToList(), runningByJob[job.Name].Count(), lastByJob.GetValueOrDefault(job.Name)))
            .ToList();
        return Result.Success(statuses);
    }

    /// <inheritdoc />
    public ValueTask<Result<long>> CountRunsAsync(JobRunQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _store.CountRunsAsync(query, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<Result<IReadOnlyList<JobRunView>>> ListRunsAsync(JobRunQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 分页越界是调用方可以改正的输入（查询常由请求绑定）：以校验错误返回而不是抛出，也不进存储；上限与持久化的查询条数上限一致
        if (query.Skip < 0 || query.Take is < 1 or > JobRunQuery.MaxTake)
        {
            return Error.Validation(SchedulingErrors.RunQueryInvalid, SchedulingMessages.RunQueryPageInvalid, MessageArguments.Of(("skip", query.Skip), ("take", query.Take), ("max", JobRunQuery.MaxTake)));
        }

        // 存储记录是可变的存储形态：交给应用的是只读视图
        var runs = await _store.ListRunsAsync(query, cancellationToken).ConfigureAwait(false);
        return runs.TryGetValue(out var records) ? Result.Success<IReadOnlyList<JobRunView>>(records.Select(static record => record.ToView()).ToList()) : runs.Error!;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _loop.Dispose();
        _polling.Dispose();
        _triggerWrites.Dispose();
    }

    /// <summary>
    /// 循环的一个刻度：与手动调用的周期互斥地执行一个周期
    /// </summary>
    /// <remarks>
    /// 单次周期的意外由 <see cref="BackgroundLoop"/> 记下，不停掉循环
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    private async ValueTask TickInLoopAsync(CancellationToken stopping)
    {
        await _polling.WaitAsync(stopping).ConfigureAwait(false);
        try
        {
            await TickAsync(stopping).ConfigureAwait(false);
        }
        finally
        {
            // 周期抛出异常也要归还互斥，下个周期才能进入
            _polling.Release();
        }
    }

    /// <summary>
    /// 一个周期
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask TickAsync(CancellationToken cancellationToken)
    {
        // 没有 worker 角色的节点从不参与：手动调用的周期（PollOnceAsync）同样什么也不做，也就从不持有领导租约
        if (!_app.NodeRoles.Has(NodeRoles.Worker))
        {
            return;
        }

        // 宿主未进入服务状态前不按计划运行：此时特性可能尚未就绪，数据库存储也无法经管道访问
        // 领导租约同样不拿不续，持有就立即释放：排空要等依赖调度的特性逐个停完（在途调用、各自的停止超时），
        // 这期间续着租约，在服务的另一个实例就一直拿不到，失联恢复与历史清理停在原地；释放后它下一个周期就接手（ADR-0091）
        if (!_app.State.IsServing())
        {
            await ReleaseLeadershipAsync().ConfigureAwait(false);
            return;
        }

        // 代码作业还没全部写进存储：本周期不运行任何东西，下个周期再试
        if (!await EnsureSyncedAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var now = _clock.GetUtcNow();
        // 共享存储才需要心跳：领导者据此判断本节点是否失联
        if (_store.IsShared)
        {
            var beat = await _store.HeartbeatAsync(new SchedulerNodeRecord { Id = NodeId, StartedAt = _startedAt, LastHeartbeatAt = now }, cancellationToken).ConfigureAwait(false);
            // 心跳没写上只记日志，本周期照常进行
            if (beat.IsFailure)
            {
                LogStoreFailed(_logger, "heartbeat", beat.Error!.Code);
            }
        }

        // 续约或竞选领导，后面的步骤要知道自己是不是领导者
        await EnsureLeadershipAsync(cancellationToken).ConfigureAwait(false);
        // 先补排以前没排进去的补跑，再做维护：维护里新出现的留到下个周期
        await RecoverRemainingAsync(now, cancellationToken).ConfigureAwait(false);
        // 只有领导者做维护，且距上次维护够一个间隔才做
        if (IsLeader && now - _lastHousekeeping >= _options.HousekeepingInterval)
        {
            _lastHousekeeping = now;
            await HousekeepAsync(now, cancellationToken).ConfigureAwait(false);
        }

        // 先补写以前没写回的运行结果：被它们占着的作业这个周期就能再运行
        await CompleteRemainingAsync().ConfigureAwait(false);
        // 再处理取消请求，依次运行本地触发器、本地重试与抢占到的触发器
        await ApplyCancelRequestsAsync(cancellationToken).ConfigureAwait(false);
        await RefreshLocalIfDueAsync(now, cancellationToken).ConfigureAwait(false);
        await FireLocalTriggersAsync(now, cancellationToken).ConfigureAwait(false);
        await FireLocalRetriesAsync(now, cancellationToken).ConfigureAwait(false);
        await AcquireAndFireAsync(now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 首次把代码登记的作业写入存储
    /// </summary>
    /// <remarks>
    /// 失败时记日志并在下个周期重试。定义本身不合法的在登记（<c>AddJob</c>）与启动（<see cref="StartAsync"/>）时就已失败（ADR-0335），这里剩下的是存储写不进去
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>代码作业已全部写入存储为真；有写不进去的为假</returns>
    private async ValueTask<bool> EnsureSyncedAsync(CancellationToken cancellationToken)
    {
        // 已经同步过：之后的周期不再重写
        if (_synced)
        {
            return true;
        }

        // 逐个按代码来源写入
        foreach (var definition in _codeJobs.Jobs)
        {
            var scheduled = await ScheduleOneAsync(definition, JobSource.Code, cancellationToken).ConfigureAwait(false);
            // 有一个写不进去就停下，记日志，下个周期从头再来
            if (scheduled.IsFailure)
            {
                LogSyncFailed(_logger, definition.Name.Value, scheduled.Error!.Code);
                return false;
            }
        }

        _synced = true;
        return true;
    }

    /// <summary>
    /// 续约或获取领导租约
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask EnsureLeadershipAsync(CancellationToken cancellationToken)
    {
        // 持有租约且续约成功：继续当领导者
        if (_lease is not null && (await _lease.RenewAsync(cancellationToken).ConfigureAwait(false)).IsSuccess)
        {
            return;
        }

        // 持有过但续约没成：领导权已丢，先放下旧租约，再重新竞选
        if (_lease is not null)
        {
            LogLeadershipLost(_logger, _options.LeaseResource.Value);
            _lease = null;
        }

        var acquired = await _election.TryAcquireAsync(_options.LeaseResource, _options.LeaseTimeToLive, cancellationToken).ConfigureAwait(false);
        // 竞选成功即成为领导者；没拿到就当普通节点，下个周期再竞选
        if (acquired.TryGetValue(out var lease))
        {
            _lease = lease;
            LogLeadershipAcquired(_logger, _options.LeaseResource.Value);
        }
    }

    /// <summary>
    /// 释放持有的领导租约
    /// </summary>
    /// <remarks>
    /// 没持有时什么也不做。调用方持有轮询互斥：周期与停止都会调用，两边不能同时改 <c>_lease</c>。租约的释放幂等、不受取消约束（Provider 自己保证在应用不在服务状态时也能放掉）
    /// </remarks>
    private async ValueTask ReleaseLeadershipAsync()
    {
        // 没有持有租约：没有可释放的
        if (_lease is null)
        {
            return;
        }

        // 先摘下再释放：释放失败由 Provider 记日志、租约到期后自然可被接管，本节点都不再当自己是领导者
        var lease = _lease;
        _lease = null;
        await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        LogLeadershipReleased(_logger, _options.LeaseResource.Value);
    }

    /// <summary>
    /// 领导者维护：失联节点恢复、历史清理
    /// </summary>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask HousekeepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 第一步（共享存储才有多个节点）：找出心跳超时的其他节点，接管它们的工作
        if (_store.IsShared)
        {
            var nodes = await _store.ListNodesAsync(cancellationToken).ConfigureAwait(false);
            // 节点表读到了才能判断谁失联；自己不算在内
            if (nodes.TryGetValue(out var nodeList))
            {
                var dead = nodeList.Where(node => !string.Equals(node.Id, NodeId, StringComparison.Ordinal) && node.LastHeartbeatAt + _options.NodeTimeout < now).Select(static node => node.Id).ToList();
                // 有失联的才恢复
                if (dead.Count > 0)
                {
                    await RecoverAsync(dead, now, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                // 节点表读不到：记日志，留到下次维护
                LogStoreFailed(_logger, "nodes", nodes.Error!.Code);
            }
        }

        // 第二步：清理超过保留时长的历史；保留时长不大于零表示不清理
        if (_options.HistoryRetention > TimeSpan.Zero)
        {
            var purged = await _store.PurgeRunsAsync(now - _options.HistoryRetention, cancellationToken).ConfigureAwait(false);
            // 清理失败不影响调度，下次维护再清
            if (purged.IsFailure)
            {
                LogStoreFailed(_logger, "purge", purged.Error!.Code);
            }
        }
    }

    /// <summary>
    /// 恢复失联节点：它们的运行记为 Lost，要求恢复的作业以恢复触发器重新入队
    /// </summary>
    /// <param name="nodeIds">失联节点的 ID</param>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask RecoverAsync(IReadOnlyList<string> nodeIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        LogNodesLost(_logger, string.Join(", ", nodeIds));
        // 存储把失联节点的运行标为丢失、放回它们抢占的触发器，并返回丢失的运行
        var recovered = await _store.RecoverNodesAsync(nodeIds, now, cancellationToken).ConfigureAwait(false);
        // 恢复没做成：记日志，留到下次维护再试
        if (!recovered.TryGetValue(out var lost))
        {
            LogStoreFailed(_logger, "recover", recovered.Error!.Code);
            return;
        }

        // 逐个处理丢失的运行：先发事件，再看作业要不要补跑
        foreach (var run in lost)
        {
            await PublishAsync(SchedulingTopics.RunLost, EventOf(run), cancellationToken).ConfigureAwait(false);
            // 没排进去：这次运行不会再被认出来，登记下来由之后的周期补排；攒到上限说明存储长期不可用，不再登记
            if (!await TryRecoverRunAsync(run, now, cancellationToken).ConfigureAwait(false) && _unrecovered.Count < MaxUnrecoveredRuns)
            {
                _unrecovered.Enqueue(run);
            }
        }
    }

    /// <summary>
    /// 补排以前没能排进去的补跑
    /// </summary>
    /// <remarks>
    /// 调用方已持有轮询互斥；平时是空的，不访问存储
    /// </remarks>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask RecoverRemainingAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 先看不取：存储抛出异常时这一条还在
        while (_unrecovered.TryPeek(out var run))
        {
            // 存储还没恢复：剩下的留到下个周期
            if (!await TryRecoverRunAsync(run, now, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            _unrecovered.Dequeue();
        }
    }

    /// <summary>
    /// 给一次丢失的运行排上补跑
    /// </summary>
    /// <param name="run">已标为丢失的运行</param>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已排上或不用补跑为真；存储读写失败、需要再试为假</returns>
    private async ValueTask<bool> TryRecoverRunAsync(JobRunRecord run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var job = await _store.FindJobAsync(run.Job, cancellationToken).ConfigureAwait(false);
        // 读失败不等于作业不存在：不知道要不要补跑，之后再看
        if (!job.TryGetValue(out var maybe))
        {
            LogStoreFailed(_logger, "recovery-job", job.Error!.Code);
            return false;
        }

        // 作业已删除，或没要求恢复：不补跑
        if (!maybe.TryGetValue(out var record) || !record.RequestsRecovery)
        {
            return true;
        }

        // 用原来的数据造一个立即到期的恢复触发器，由任一节点重新运行
        var trigger = TransientTrigger(run.Job, RecoveryTriggerPrefix + run.Id, JobTrigger.Recovery, run.Data, now);
        var saved = await _store.SaveTriggersAsync([trigger], cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            LogStoreFailed(_logger, "recovery-trigger", saved.Error!.Code);
            return false;
        }

        return true;
    }

    /// <summary>
    /// 取消本节点被请求取消的运行
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask ApplyCancelRequestsAsync(CancellationToken cancellationToken)
    {
        // 本节点没有进行中的运行：不必查存储
        if (RunningCount == 0)
        {
            return;
        }

        var requested = await _store.ListCancelRequestedRunsAsync(NodeId, cancellationToken).ConfigureAwait(false);
        // 读不到取消请求：记日志，下个周期再查
        if (!requested.TryGetValue(out var ids))
        {
            LogStoreFailed(_logger, "cancel-requests", requested.Error!.Code);
            return;
        }

        // 逐个取消本节点上的运行
        foreach (var id in ids)
        {
            RunningRun? run;
            lock (_lock)
            {
                _running.TryGetValue(id, out run);
            }

            // 运行可能刚结束、已离开运行表，找不到就不用取消
            if (run is not null)
            {
                await run.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 到了刷新周期或有变更时重建本地触发器集合
    /// </summary>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask RefreshLocalIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 没有变更且没到刷新周期：沿用现有集合；顺带累加轮询计数
        if (!_localDirty && ++_ticksSinceLocalRefresh < LocalRefreshTicks)
        {
            return;
        }

        var jobs = await _store.ListJobsAsync(cancellationToken).ConfigureAwait(false);
        var triggers = await _store.ListTriggersAsync(null, cancellationToken).ConfigureAwait(false);
        // 作业与触发器任一读失败：保留旧集合，标记不清，下个周期再刷新
        if (!jobs.TryGetValue(out var jobList) || !triggers.TryGetValue(out var triggerList))
        {
            LogStoreFailed(_logger, "local-refresh", (jobs.Error ?? triggers.Error)!.Code);
            return;
        }

        _localDirty = false;
        _ticksSinceLocalRefresh = 0;
        var jobsByName = jobList.ToDictionary(static job => job.Name);
        // 锁内把存储里的本地触发器合并进本节点的推算状态
        lock (_lock)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var trigger in triggerList)
            {
                // 不参与的跳过：不是本地触发器、作业没了或已暂停、触发器已暂停、完成或出错
                if (!trigger.Local || !jobsByName.TryGetValue(trigger.Job, out var job) || job.Paused || trigger.State is TriggerState.Paused or TriggerState.Complete or TriggerState.Error)
                {
                    continue;
                }

                var key = trigger.Key.ToString();
                seen.Add(key);
                if (_local.TryGetValue(key, out var state))
                {
                    // 计划变了才重新推算，否则保留本节点的进度（下一次时刻与次数）
                    var changed = !string.Equals(state.Trigger.Schedule.ToString(), trigger.Schedule.ToString(), StringComparison.Ordinal);
                    state.Trigger = trigger;
                    state.Job = job;
                    if (changed)
                    {
                        state.FireCount = trigger.FireCount;
                        state.NextFireAt = NextFire(trigger.Schedule, now, state.FireCount);
                    }

                    continue;
                }

                // 新出现的触发器：从现在推算第一次运行时刻
                _local[key] = new LocalTriggerState(trigger, job, NextFire(trigger.Schedule, now, trigger.FireCount));
            }

            // 这次没见到的都移除：被删除、被暂停或不再是本地触发器
            foreach (var key in _local.Keys.ToList())
            {
                if (!seen.Contains(key))
                {
                    _local.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// 运行到期的本地触发器
    /// </summary>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask FireLocalTriggersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 锁内取出到期的：先到期的在前，同时到期的优先级高的在前
        List<LocalTriggerState> due;
        lock (_lock)
        {
            due = _local.Values.Where(state => state.NextFireAt is { } next && next <= now).OrderBy(static state => state.NextFireAt).ThenByDescending(static state => state.Trigger.Priority).ToList();
        }

        // 逐个处理；有一个这次运行不了只跳过它自己，不影响其余的
        foreach (var state in due)
        {
            var planned = state.NextFireAt!.Value;
            // 作业类型没在本节点登记：清掉下一次时刻，免得每个周期重复报
            if (!_types.Find(state.Job.JobTypeName).TryGetValue(out var jobType))
            {
                lock (_lock)
                {
                    state.NextFireAt = null;
                }

                LogTypeMissing(_logger, state.Job.Name.Value, state.Job.JobTypeName);
                continue;
            }

            // 不允许并发且本节点正在运行这个作业：这个周期不起
            if (!state.Job.AllowConcurrent)
            {
                bool busy;
                lock (_lock)
                {
                    busy = IsRunningHere(state.Job.Name);
                    // 挡住它的是自己的上一次：跳过本次，下一次按现在推算；
                    // 是别的触发器、手动触发或重试：到期时刻不变，等它结束再运行，只运行一次的计划才不会就此错过
                    if (state.Running > 0)
                    {
                        state.NextFireAt = NextFire(state.Trigger.Schedule, now, state.FireCount);
                    }
                }

                if (busy)
                {
                    continue;
                }
            }

            // 按 misfire 策略算出本次的计划时刻，以及下一次从哪个时刻推算
            var (run, scheduledAt) = Plan(state.Trigger, planned, now, out var skip);
            // 策略是跳过：这次不运行，下一次从现在推算
            if (skip)
            {
                lock (_lock)
                {
                    state.NextFireAt = NextFire(state.Trigger.Schedule, now, state.FireCount);
                }

                continue;
            }

            // 合并作业与触发器的数据生成运行；本地触发器各实例各跑各的，登记时不独占作业
            var jobRun = JobRun.Create(state.Job.Name, scheduledAt, state.Trigger.RunAs, state.Trigger.Name, Merge(state.Job.Data, state.Trigger.Data, null));
            var record = NewRecord(jobRun, now);
            var begun = await _store.TryBeginRunAsync(record, exclusive: false, cancellationToken).ConfigureAwait(false);
            // 登记不了运行：不运行也不改进度，下个周期再试
            if (!begun.TryGetValue(out _))
            {
                LogStoreFailed(_logger, "begin-run", begun.Error!.Code);
                continue;
            }

            // 先推进进度再起运行：次数加一、推算下一次；间隔计划要等结束才推算，先留空
            lock (_lock)
            {
                state.Running++;
                state.FireCount++;
                state.PreviousFireAt = scheduledAt;
                state.NextFireAt = state.Trigger.Schedule.Kind == JobScheduleKind.Interval ? null : NextFire(state.Trigger.Schedule, run, state.FireCount);
            }

            StartBackground(record, jobRun, jobType, state.Job, completedAt =>
            {
                // 运行结束：进行中的数量减一；间隔计划这时才从结束时刻推算下一次
                lock (_lock)
                {
                    state.Running--;
                    // 只有间隔计划要在这里推算，别的计划起运行时已经推算好
                    if (state.Trigger.Schedule.Kind == JobScheduleKind.Interval)
                    {
                        state.NextFireAt = NextFire(state.Trigger.Schedule, completedAt, state.FireCount);
                    }
                }

                return ValueTask.CompletedTask;
            });
        }
    }

    /// <summary>
    /// 本节点是否正在运行这个作业，不论由谁触发
    /// </summary>
    /// <remarks>
    /// 调用方已持有 <see cref="_lock"/>
    /// </remarks>
    /// <param name="name">作业名</param>
    /// <returns>有没结束的运行为真</returns>
    private bool IsRunningHere(JobName name) => _running.Values.Any(running => running.Record.Job == name);

    /// <summary>
    /// 抢占到期的触发器并运行
    /// </summary>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask AcquireAndFireAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 先补上之前存储故障时没写成的收尾：放回等待的触发器这个周期就能重新抢占
        await UnderTriggerLockAsync(() => SettleHeldLockedAsync(cancellationToken), cancellationToken).ConfigureAwait(false);

        // 不共享的存储（进程内）：集群唯一的作业只在领导者上按计划运行，否则多实例各跑一份；入队的一次性运行只有本进程看得到，不受领导限制
        var scheduledAllowed = _store.IsShared || IsLeader;
        // 还能再起多少个运行：受抢占批量与本节点并发上限两者约束
        var capacity = Math.Min(_options.AcquireBatchSize, _options.MaxConcurrentRuns - RunningCount);
        // 本节点并发已满：不抢占，留给别的节点或下个周期
        if (capacity <= 0)
        {
            return;
        }

        var acquired = await _store.AcquireDueAsync(now, capacity, NodeId, now, cancellationToken).ConfigureAwait(false);
        // 抢占失败：记日志，下个周期再抢
        if (!acquired.TryGetValue(out var triggers))
        {
            LogStoreFailed(_logger, "acquire", acquired.Error!.Code);
            return;
        }

        // 没有到期的触发器
        if (triggers.Count == 0)
        {
            return;
        }

        // 逐条在触发器写锁内运行，与暂停、改计划、删除互斥
        foreach (var trigger in triggers)
        {
            await UnderTriggerLockAsync(() => FireAcquiredAsync(trigger.Key, scheduledAllowed, now, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 在锁内以存储里的当前状态运行一条刚抢占的触发器
    /// </summary>
    /// <remarks>
    /// 抢占之后、拿到锁之前，暂停、改计划或删除可能已经改了它：不再由本节点持有就不动，作业没了就删掉孤儿
    /// </remarks>
    /// <param name="key">刚抢占的触发器的键</param>
    /// <param name="scheduledAllowed">本节点能否运行按计划的触发器；为假时只运行一次性触发器</param>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask FireAcquiredAsync(TriggerKey key, bool scheduledAllowed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 刚重新抢占到：以前没写成的收尾已经过时
        _unsettled.Remove(key);

        var found = await _store.FindJobAsync(key.Job, cancellationToken).ConfigureAwait(false);
        // 读不到作业不等于作业没了：触发器留着，下个周期放回等待再抢占
        if (!found.TryGetValue(out var maybe))
        {
            LogStoreFailed(_logger, "fire-job", found.Error!.Code);
            _unsettled[key] = Requeue;
            return;
        }

        // 确实没有这个作业：触发器是孤儿，删掉；删不掉就放回，下次抢占到再删
        if (!maybe.TryGetValue(out var job))
        {
            var deleted = await _store.DeleteTriggersAsync([key], cancellationToken).ConfigureAwait(false);
            if (deleted.IsFailure)
            {
                LogStoreFailed(_logger, "delete-trigger", deleted.Error!.Code);
                _unsettled[key] = Requeue;
            }

            return;
        }

        // 重读触发器的当前状态：抢占时拿到的那份可能已经过时
        var current = await FindTriggerAsync(key, "fire-trigger", cancellationToken).ConfigureAwait(false);
        // 读不到当前状态：不运行，下个周期放回等待再抢占
        if (!current.TryGetValue(out var held))
        {
            _unsettled[key] = Requeue;
            return;
        }

        // 已被删除、暂停或改过，不再由本节点持有：不运行
        if (!held.TryGetValue(out var trigger) || !IsHeldHere(trigger))
        {
            return;
        }

        if (!scheduledAllowed && !trigger.Transient)
        {
            // 没有领导权：按计划的触发器放回等待，等领导权（或换成共享存储）再运行
            await SettleAsync(trigger, Requeue, cancellationToken).ConfigureAwait(false);
            return;
        }

        await FireAcquiredAsync(trigger, job, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 运行一条已抢占的触发器
    /// </summary>
    /// <remarks>
    /// 暂停与类型检查、misfire、独占开始、推算下一次、后台运行
    /// </remarks>
    /// <param name="trigger">已由本节点抢占的触发器，原地修改后写回</param>
    /// <param name="job">触发器所属的作业</param>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask FireAcquiredAsync(TriggerRecord trigger, JobRecord job, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 作业已暂停：触发器从已抢占转为暂停，等恢复后再运行
        if (job.Paused)
        {
            await SettleAsync(
                trigger,
                static held =>
                {
                    held.State = TriggerState.Paused;
                    held.AcquiredBy = null;
                    held.AcquiredAt = null;
                },
                cancellationToken).ConfigureAwait(false);
            return;
        }

        // 作业类型没在本节点登记，运行不了：触发器从已抢占转为出错，写明原因
        if (!_types.Find(job.JobTypeName).TryGetValue(out var jobType))
        {
            LogTypeMissing(_logger, job.Name.Value, job.JobTypeName);
            await SettleAsync(
                trigger,
                held =>
                {
                    held.State = TriggerState.Error;
                    held.Error = $"Job type '{job.JobTypeName}' is not registered.";
                    held.AcquiredBy = null;
                    held.AcquiredAt = null;
                },
                cancellationToken).ConfigureAwait(false);
            return;
        }

        // 没有到期时刻的按现在算，再按 misfire 策略决定跳过还是运行
        var planned = trigger.NextFireAt ?? now;
        var (runFrom, scheduledAt) = Plan(trigger, planned, now, out var skip);
        // 策略是跳过：这次不运行，从现在推算下一次后放回等待
        if (skip)
        {
            await SettleAsync(trigger, held => ReleaseTrigger(held, NextFire(held.Schedule, now, held.FireCount)), cancellationToken).ConfigureAwait(false);
            return;
        }

        // 合并作业与触发器的数据生成运行；重试触发器带着第几次尝试与首次运行的 ID
        var run = JobRun.Create(job.Name, scheduledAt, trigger.RunAs, trigger.Transient ? null : trigger.Name, Merge(job.Data, trigger.Data, null)) with { Attempt = trigger.Attempt, RetryOf = trigger.RetryOf };
        var record = NewRecord(run, now);
        // 登记运行；不允许并发的作业以独占方式开始，已有运行占用时得到假
        var begun = await _store.TryBeginRunAsync(record, exclusive: !job.AllowConcurrent, cancellationToken).ConfigureAwait(false);
        // 登记出错：放回等待，到期时刻不变，之后再抢占
        if (!begun.TryGetValue(out var started))
        {
            LogStoreFailed(_logger, "begin-run", begun.Error!.Code);
            await SettleAsync(trigger, Requeue, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!started)
        {
            // 上一次未结束：阻塞到它结束，存储在结束时把它改回等待，到期时刻不变，届时按 misfire 策略处理；
            // 确认占用与写入阻塞由存储一次完成，上一次恰在此时结束则直接回到等待，不会阻塞在一个再也不会结束的运行上
            var blocked = await _store.BlockTriggerAsync(trigger, cancellationToken).ConfigureAwait(false);
            // 没写成：下个周期放回等待，重新抢占时再判断占用
            if (blocked.IsFailure)
            {
                LogStoreFailed(_logger, "block-trigger", blocked.Error!.Code);
                _unsettled[trigger.Key] = Requeue;
            }

            return;
        }

        // 已经开始：记下次数与本次时刻，再按触发器的种类决定它接下来的状态
        var fireCount = trigger.FireCount + 1;
        var interval = trigger.Schedule.Kind == JobScheduleKind.Interval;
        if (interval)
        {
            // 间隔计划：完成后再推算下一次；运行期间保持已抢占，失联时由恢复改回等待
            trigger.FireCount = fireCount;
            trigger.PreviousFireAt = scheduledAt;
            trigger.NextFireAt = null;
            await SaveTriggerAsync(trigger, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // 按时刻的计划：马上推算下一次并放回等待，没有下一次即完成；一次性触发器已经用掉，没有下一次、收尾时删除
            var next = trigger.Transient ? null : NextFire(trigger.Schedule, runFrom, fireCount);
            await SettleAsync(
                trigger,
                held =>
                {
                    held.FireCount = fireCount;
                    held.PreviousFireAt = scheduledAt;
                    ReleaseTrigger(held, next);
                },
                cancellationToken).ConfigureAwait(false);
        }

        // 间隔计划的收尾分两段：标为完成之前写下一次时刻，之后才放回等待
        StartBackground(
            record,
            run,
            jobType,
            job,
            interval ? completedAt => FinishIntervalTriggerAsync(trigger, completedAt) : null,
            interval ? completedAt => ReleaseIntervalTriggerAsync(trigger, completedAt) : null);
    }

    /// <summary>
    /// 间隔触发器在运行结束时写下一次时刻
    /// </summary>
    /// <remarks>
    /// 在运行标为完成之前执行：触发器仍由本节点持有，状态里已能看到下一次。重读存储里的状态，只在仍由本节点持有时写回；被暂停的只更新时刻、保持暂停
    /// </remarks>
    /// <param name="trigger">运行开始时的触发器记录，只用来定位，状态以重读的为准</param>
    /// <param name="completedAt">运行结束时刻</param>
    private ValueTask FinishIntervalTriggerAsync(TriggerRecord trigger, DateTimeOffset completedAt)
        => UnderTriggerLockAsync(() => FinishIntervalTriggerLockedAsync(trigger, completedAt), CancellationToken.None);

    /// <summary>
    /// 在锁内写间隔触发器的下一次时刻
    /// </summary>
    /// <param name="trigger">运行开始时的触发器记录，只用来定位，状态以重读的为准</param>
    /// <param name="completedAt">运行结束时刻</param>
    private async ValueTask FinishIntervalTriggerLockedAsync(TriggerRecord trigger, DateTimeOffset completedAt)
    {
        var found = await FindTriggerAsync(trigger.Key, "finish-trigger", CancellationToken.None).ConfigureAwait(false);
        // 触发器已被删除，或这次读不到：没有可更新的，下一次时刻由放回等待时再写
        if (!found.TryGetValue(out var maybe) || !maybe.TryGetValue(out var fresh))
        {
            return;
        }

        // 运行期间被暂停：清掉抢占信息，下面只更新时刻，状态仍是暂停
        if (fresh.State == TriggerState.Paused)
        {
            fresh.AcquiredBy = null;
            fresh.AcquiredAt = null;
        }
        else if (!IsHeldHere(fresh))
        {
            // 已不由本节点持有（如改过计划）：不覆盖别人写的状态
            return;
        }

        fresh.NextFireAt = NextFire(fresh.Schedule, completedAt, fresh.FireCount);
        await SaveTriggerAsync(fresh, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 间隔触发器在运行标为完成之后放回等待
    /// </summary>
    /// <remarks>
    /// 占用此时已释放：别的节点不会在本次运行结束前抢到它、再因占用未释放把它阻塞。重读存储里的状态，只在仍由本节点持有时写回；下一次按同一结束时刻推算，没有下一次即完成（一次性的删除）
    /// </remarks>
    /// <param name="trigger">运行开始时的触发器记录，只用来定位，状态以重读的为准</param>
    /// <param name="completedAt">运行结束时刻</param>
    private ValueTask ReleaseIntervalTriggerAsync(TriggerRecord trigger, DateTimeOffset completedAt)
        => UnderTriggerLockAsync(() => ReleaseIntervalTriggerLockedAsync(trigger, completedAt), CancellationToken.None);

    /// <summary>
    /// 在锁内放回间隔触发器
    /// </summary>
    /// <param name="trigger">运行开始时的触发器记录，只用来定位，状态以重读的为准</param>
    /// <param name="completedAt">运行结束时刻</param>
    private async ValueTask ReleaseIntervalTriggerLockedAsync(TriggerRecord trigger, DateTimeOffset completedAt)
    {
        // 下一次总从这次运行的结束时刻推算，隔几个周期才补写成也一样
        void Release(TriggerRecord held) => ReleaseTrigger(held, NextFire(held.Schedule, completedAt, held.FireCount));

        var found = await FindTriggerAsync(trigger.Key, "release-trigger", CancellationToken.None).ConfigureAwait(false);
        // 这次读不到：登记下来，由之后的周期放回
        if (!found.TryGetValue(out var maybe))
        {
            _unsettled[trigger.Key] = Release;
            return;
        }

        // 已被删除、被暂停或不再由本节点持有：不放回
        if (!maybe.TryGetValue(out var fresh) || !IsHeldHere(fresh))
        {
            return;
        }

        await SettleAsync(fresh, Release, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 在锁内对本节点抢占着的触发器做收尾并写进存储
    /// </summary>
    /// <remarks>
    /// 收尾后是一次性且已完成的删除，其余写回。写不进去时存储里仍是已抢占：登记下来，由之后的周期重读再补
    /// </remarks>
    /// <param name="trigger">本节点抢占着的触发器，原地修改</param>
    /// <param name="settle">收尾要做的改动，可能在之后的周期对重读出的状态再执行一次</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask SettleAsync(TriggerRecord trigger, Action<TriggerRecord> settle, CancellationToken cancellationToken)
    {
        settle(trigger);
        // 一次性触发器用完即删，别的带着新状态写回
        var settled = trigger is { Transient: true, State: TriggerState.Complete }
            ? await _store.DeleteTriggersAsync([trigger.Key], cancellationToken).ConfigureAwait(false)
            : await _store.SaveTriggersAsync([trigger], cancellationToken).ConfigureAwait(false);
        // 没写成：留着改动，下个周期再补
        if (settled.IsFailure)
        {
            LogStoreFailed(_logger, "settle-trigger", settled.Error!.Code);
            _unsettled[trigger.Key] = settle;
            return;
        }

        _unsettled.Remove(trigger.Key);
    }

    /// <summary>
    /// 在锁内补上以前没能写进存储的收尾
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask SettleHeldLockedAsync(CancellationToken cancellationToken)
    {
        // 先取快照再逐条补：补的过程会改这张表；平时是空的，不访问存储
        foreach (var (key, settle) in _unsettled.ToList())
        {
            var found = await FindTriggerAsync(key, "settle-trigger", cancellationToken).ConfigureAwait(false);
            // 存储还没恢复：剩下的也留到下个周期
            if (!found.TryGetValue(out var maybe))
            {
                return;
            }

            // 已被删除、暂停、改过计划或被别的节点恢复：不再归本节点收尾
            if (!maybe.TryGetValue(out var trigger) || !IsHeldHere(trigger))
            {
                _unsettled.Remove(key);
                continue;
            }

            await SettleAsync(trigger, settle, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 读一条触发器在存储里的当前状态
    /// </summary>
    /// <param name="key">触发器键</param>
    /// <param name="operation">读失败写日志用的操作名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>当前状态；已被删除为无值，存储读不到时为失败（已记日志）</returns>
    private async ValueTask<Result<Maybe<TriggerRecord>>> FindTriggerAsync(TriggerKey key, string operation, CancellationToken cancellationToken)
    {
        var found = await _store.ListTriggersAsync(key.Job, cancellationToken).ConfigureAwait(false);
        // 读失败要与已被删除分开：前者由调用方留着触发器，后者才是没有可做的
        if (!found.TryGetValue(out var triggers))
        {
            LogStoreFailed(_logger, operation, found.Error!.Code);
            return found.Error!;
        }

        return triggers.FirstOrDefault(candidate => string.Equals(candidate.Name, key.Trigger, StringComparison.Ordinal)) is { } trigger
            ? Maybe.Some(trigger)
            : Maybe.None<TriggerRecord>();
    }

    /// <summary>
    /// 触发器仍由本节点抢占持有
    /// </summary>
    /// <param name="trigger">重读出来的触发器</param>
    /// <returns>处于已抢占且抢占者是本节点为真</returns>
    private bool IsHeldHere(TriggerRecord trigger)
        => trigger.State == TriggerState.Acquired && string.Equals(trigger.AcquiredBy, NodeId, StringComparison.Ordinal);

    /// <summary>
    /// 后台运行
    /// </summary>
    /// <remarks>
    /// 运行标为完成之前执行 <paramref name="completed"/>，之后执行 <paramref name="released"/>
    /// </remarks>
    /// <param name="record">已登记的运行记录</param>
    /// <param name="run">要执行的运行</param>
    /// <param name="jobType">作业类型</param>
    /// <param name="job">作业记录</param>
    /// <param name="completed">标为完成之前的收尾，参数是结束时刻；没有为 <see langword="null"/></param>
    /// <param name="released">标为完成之后的收尾，参数是结束时刻；没有为 <see langword="null"/></param>
    private void StartBackground(JobRunRecord record, JobRun run, Type jobType, JobRecord job, Func<DateTimeOffset, ValueTask>? completed, Func<DateTimeOffset, ValueTask>? released = null)
    {
        var cancellation = new CancellationTokenSource();
        // 两段收尾各只执行一次：正常在 ExecuteAsync 里运行标为完成的前后，执行中途抛出时在这里补上
        var running = new RunningRun(record, cancellation) { Finish = Once(completed, run), Release = Once(released, run) };
        // 先登记进运行表再起任务：停止与取消都从这张表里找它
        lock (_lock)
        {
            _running[record.Id] = running;
        }

        running.Task = Task.Run(async () =>
        {
            try
            {
                await ExecuteAsync(running, run, jobType, job, CancellationToken.None).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 被取消的运行已记录
            }
            catch (Exception exception)
            {
                // 管道之外的意外：只记日志，不影响调度循环
                LogRunThrew(_logger, exception, run.Name.Value, run.Id);
            }
            finally
            {
                // 补上没执行到的收尾（执行过的不会重复），最后移出运行表
                var now = _clock.GetUtcNow();
                if (running.Finish is { } finish)
                {
                    await finish(now).ConfigureAwait(false);
                }

                if (running.Release is { } release)
                {
                    await release(now).ConfigureAwait(false);
                }

                Forget(record.Id);
            }
        }, CancellationToken.None);
        // 手动轮询周期要等本周期起的运行：登记进收集表
        _pollRuns?.Add(running.Task);
    }

    /// <summary>
    /// 包成只执行一次的收尾
    /// </summary>
    /// <remarks>
    /// 抛出的异常记日志，不影响运行的结果
    /// </remarks>
    /// <param name="action">要包装的收尾，参数是结束时刻；没有为 <see langword="null"/></param>
    /// <param name="run">所属的运行，写日志用</param>
    /// <returns>只执行一次的收尾；没有收尾时为 <see langword="null"/></returns>
    private Func<DateTimeOffset, ValueTask>? Once(Func<DateTimeOffset, ValueTask>? action, JobRun run)
    {
        // 没有收尾要做：不用包装
        if (action is null)
        {
            return null;
        }

        var done = 0;
        return async completedAt =>
        {
            // 只有第一次调用能把标记从 0 换成 1，之后的调用直接返回
            if (Interlocked.Exchange(ref done, 1) != 0)
            {
                return;
            }

            try
            {
                await action(completedAt).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // 收尾失败只记日志，运行结果不变
                LogRunThrew(_logger, exception, run.Name.Value, run.Id);
            }
        };
    }

    /// <summary>
    /// 手动触发一项：找作业与类型、独占开始、在本实例运行并等待
    /// </summary>
    /// <param name="request">要触发的作业与附带的数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业的结果，或没能开始的原因</returns>
    private async ValueTask<Result> TriggerOneAsync(JobTriggerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 尚未启动或已开始停止都不起新的手动运行：启动前没有轮询照看（取消请求、维护都不进行），停止只等待已开始的运行，
        // 这时起的运行无人等待，记录会停在运行中直到被判失联
        if (!_accepting)
        {
            return Error.Unavailable(SchedulingErrors.SchedulerUnavailable, SchedulingMessages.SchedulerUnavailable);
        }

        // 代码作业可能还没写进存储：先补一次同步；没成也继续，找作业时会退到代码登记
        await EnsureSyncedAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveJobAsync(request.Name, cancellationToken).ConfigureAwait(false);
        // 存储读失败、作业未登记或类型未登记：没有可运行的对象
        if (!resolved.TryGetValue(out var job))
        {
            return resolved.Error!;
        }

        var now = _clock.GetUtcNow();
        var run = JobRun.Create(job.Record.Name, now, JobTrigger.Manual, null, Merge(job.Record.Data, null, request.Data));
        var record = NewRecord(run, now);
        var begun = await _store.TryBeginRunAsync(record, exclusive: !job.Record.AllowConcurrent, cancellationToken).ConfigureAwait(false);
        // 登记运行出错：原样返回存储的错误
        if (!begun.TryGetValue(out var started))
        {
            return begun.Error!;
        }

        // 作业不允许并发且已有运行占用：拒绝这次触发，不排队
        if (!started)
        {
            return Error.Conflict(SchedulingErrors.JobRunning, SchedulingMessages.JobRunning, MessageArguments.Of(("name", job.Record.Name.Value)));
        }

        // 取消源连着调用方的令牌；登记进运行表后，取消请求与停止也能找到它
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = new RunningRun(record, cancellation);
        lock (_lock)
        {
            _running[record.Id] = running;
        }

        try
        {
            return await ExecuteAsync(running, run, job.Type, job.Record, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 无论结果如何都移出运行表
            Forget(record.Id);
        }
    }

    /// <summary>
    /// 运行连同收尾回调都结束后才从运行表移除：停止时等待的是整个任务
    /// </summary>
    /// <param name="runId">运行 ID</param>
    private void Forget(string runId)
    {
        lock (_lock)
        {
            _running.Remove(runId);
        }
    }

    /// <summary>
    /// 执行一次运行并写回结果
    /// </summary>
    /// <remarks>
    /// 调用方的令牌取消时抛出，其他取消（取消请求、宿主停止）记为取消的失败结果；作业返回之前执行时限已过记为超时失败。失败（不含取消）按作业的重试策略排下一次尝试（ADR-0060）
    /// </remarks>
    /// <param name="running">运行表里的登记项，带运行记录、取消源与收尾</param>
    /// <param name="run">要执行的运行</param>
    /// <param name="jobType">作业类型</param>
    /// <param name="job">作业记录，取其中的执行时限与重试策略</param>
    /// <param name="callerToken">等待结果的调用方的令牌；后台运行没有调用方，传不会取消的令牌</param>
    /// <returns>运行的结果；取消与超时也以失败结果返回</returns>
    private async ValueTask<Result> ExecuteAsync(RunningRun running, JobRun run, Type jobType, JobRecord job, CancellationToken callerToken)
    {
        var record = running.Record;
        await PublishAsync(SchedulingTopics.RunStarted, EventOf(record), CancellationToken.None).ConfigureAwait(false);
        // 执行时限是另一个按时钟取消的源，与取消请求合成作业拿到的令牌
        using var deadline = job.Timeout is { } limit ? new CancellationTokenSource(limit, _clock) : null;
        using var linked = deadline is null ? null : CancellationTokenSource.CreateLinkedTokenSource(running.Cancellation.Token, deadline.Token);
        var token = linked?.Token ?? running.Cancellation.Token;
        Result? returned = null;
        var expired = false;
        try
        {
            // 执行作业；返回后再看时限有没有到，作业可能没理会取消而照常返回
            returned = await _dispatcher.DispatchAsync(run, jobType, token).ConfigureAwait(false);
            expired = deadline?.IsCancellationRequested == true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 取消请求或超时，下面归类
            expired = deadline?.IsCancellationRequested == true;
        }
        finally
        {
            // 作业已退出，取消源不再需要；有没有取消过在释放后仍能读到
            running.Cancellation.Dispose();
        }

        // 管道把取消翻译成失败结果（KERNEL_CANCELLED_001）而不是抛出：取消请求在先且没有成功即视为取消，其次是超时
        var canceled = running.Cancellation.IsCancellationRequested && returned is not { IsSuccess: true };
        // 归类结果：取消优先于超时，两者都不是才用作业自己的结果
        Result result;
        if (canceled)
        {
            result = Error.Conflict(SchedulingErrors.RunCanceled, SchedulingMessages.RunCanceled, MessageArguments.Of(("id", run.Id)));
        }
        else if (expired)
        {
            // 时限已到：作业即使返回了成功也按超时失败记录
            result = new Error(SchedulingErrors.RunTimedOut, SchedulingMessages.RunTimedOut, MessageArguments.Of(("id", run.Id), ("timeout", job.Timeout)));
        }
        else
        {
            result = returned!.Value;
        }

        // 把结束时刻、最终状态与错误写进运行记录
        record.CompletedAt = _clock.GetUtcNow();
        record.State = canceled ? JobRunState.Canceled : result.IsSuccess ? JobRunState.Succeeded : JobRunState.Failed;
        record.ErrorCode = result.Error?.Code;
        record.ErrorMessage = result.Error?.Message;
        // 收尾在标为完成之前：间隔触发器先有下一次运行时刻，状态里不会出现「已不在运行、也没有下一次」的空档
        if (running.Finish is { } finish)
        {
            await finish(record.CompletedAt.Value).ConfigureAwait(false);
        }

        var completed = await _store.CompleteRunAsync(record, CancellationToken.None).ConfigureAwait(false);
        // 写不回去：登记下来由之后的周期补写，后面的收尾与事件照常进行
        if (completed.IsFailure)
        {
            LogStoreFailed(_logger, "complete-run", completed.Error!.Code);
            lock (_lock)
            {
                // 攒到上限说明存储长期只读得了、写不回：不再登记，免得无限增长
                if (_uncompleted.Count < MaxUncompletedRuns)
                {
                    _uncompleted.Enqueue(record);
                }
            }
        }

        // 标为完成、占用释放之后间隔触发器才回到等待
        if (running.Release is { } release)
        {
            await release(record.CompletedAt.Value).ConfigureAwait(false);
        }

        // 失败记一条日志；被取消是有意为之，不记
        if (result.IsFailure && !canceled)
        {
            LogRunFailed(_logger, run.Name.Value, run.Id, result.Error!.Code);
        }

        await PublishAsync(canceled ? SchedulingTopics.RunCanceled : result.IsSuccess ? SchedulingTopics.RunSucceeded : SchedulingTopics.RunFailed, EventOf(record), CancellationToken.None).ConfigureAwait(false);
        // 只有失败才重试，取消不算；已尝试的次数没超过重试上限就排下一次
        if (record.State == JobRunState.Failed && job.Retry is { } policy && run.Attempt <= policy.MaxRetries)
        {
            await ScheduleRetryAsync(job, run, policy, record.CompletedAt.Value).ConfigureAwait(false);
        }

        // 是调用方自己取消的：抛给它；其他来源的取消以失败结果返回
        if (canceled && callerToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(callerToken);
        }

        return result;
    }

    /// <summary>
    /// 补写以前没能写进存储的运行结果
    /// </summary>
    /// <remarks>
    /// 调用方已持有轮询互斥；平时是空的，不访问存储
    /// </remarks>
    private async ValueTask CompleteRemainingAsync()
    {
        while (true)
        {
            JobRunRecord? record;
            lock (_lock)
            {
                // 先看不取：存储抛出异常时这一条还在
                if (!_uncompleted.TryPeek(out record))
                {
                    return;
                }
            }

            var completed = await _store.CompleteRunAsync(record, CancellationToken.None).ConfigureAwait(false);
            lock (_lock)
            {
                _uncompleted.Dequeue();
                // 还是写不回：排到最后，始终写不回的一条不挡住别的
                if (completed.IsFailure)
                {
                    _uncompleted.Enqueue(record);
                }
            }

            // 存储还没恢复：剩下的留到下个周期
            if (completed.IsFailure)
            {
                LogStoreFailed(_logger, "complete-run", completed.Error!.Code);
                return;
            }
        }
    }

    /// <summary>
    /// 按重试策略排下一次尝试
    /// </summary>
    /// <remarks>
    /// 集群唯一的作业写成存储里的一次性触发器，任一节点到期抢占；每个实例各自运行的作业在本实例进程内等待
    /// </remarks>
    /// <param name="job">作业记录</param>
    /// <param name="failed">失败的那次运行</param>
    /// <param name="policy">作业的重试策略</param>
    /// <param name="failedAt">失败时刻，等待从它起算</param>
    private async ValueTask ScheduleRetryAsync(JobRecord job, JobRun failed, JobRetryPolicy policy, DateTimeOffset failedAt)
    {
        // 首次运行的 ID 沿着重试链一路传下去，几次尝试才串得起来
        var due = failedAt + policy.DelayFor(failed.Attempt);
        var retryOf = failed.RetryOf ?? failed.Id;
        // 每个实例各自运行的作业：放进本实例的等待表，由轮询周期到期运行
        if (job.RunOnEveryInstance)
        {
            lock (_lock)
            {
                _localRetries.Add(new PendingRetry(job.Name, (JsonObject)failed.Data.DeepClone(), failed.Attempt + 1, retryOf, due));
            }

            return;
        }

        // 集群唯一的作业：写成到期时刻在将来的一次性触发器，尝试次数加一
        var trigger = TransientTrigger(job.Name, RetryTriggerPrefix + JobRun.NewId(), JobTrigger.Retry, failed.Data, due);
        trigger.Attempt = failed.Attempt + 1;
        trigger.RetryOf = retryOf;
        var saved = await _store.SaveTriggersAsync([trigger], CancellationToken.None).ConfigureAwait(false);
        // 写不进去只记日志：这次重试不会发生
        if (saved.IsFailure)
        {
            LogStoreFailed(_logger, "retry-trigger", saved.Error!.Code);
        }
    }

    /// <summary>
    /// 运行本实例到期的重试
    /// </summary>
    /// <remarks>
    /// 以存储里的当前作业为准：作业没了即丢弃，暂停了就等恢复，不允许并发的等本实例上的运行结束
    /// </remarks>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask FireLocalRetriesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<PendingRetry> due;
        // 先整批取出到期的，这次没能运行的再放回
        lock (_lock)
        {
            due = [.. _localRetries.Where(retry => retry.DueAt <= now)];
            _localRetries.RemoveAll(retry => retry.DueAt <= now);
        }

        // 逐条重试；暂时运行不了的放回，作业没了或类型没登记的丢弃
        foreach (var retry in due)
        {
            var found = await _store.FindJobAsync(retry.Job, cancellationToken).ConfigureAwait(false);
            // 存储读失败：放回，下个周期再试
            if (!found.TryGetValue(out var maybe))
            {
                LogStoreFailed(_logger, "retry-job", found.Error!.Code);
                Requeue(retry);
                continue;
            }

            // 作业已被删除：丢弃这次重试
            if (!maybe.TryGetValue(out var job))
            {
                continue;
            }

            bool busy;
            lock (_lock)
            {
                busy = !job.AllowConcurrent && IsRunningHere(job.Name);
            }

            // 作业暂停，或不允许并发而本实例正在运行它：放回，等下个周期
            if (job.Paused || busy)
            {
                Requeue(retry);
                continue;
            }

            // 作业类型没在本节点登记：运行不了，丢弃
            if (!_types.Find(job.JobTypeName).TryGetValue(out var jobType))
            {
                LogTypeMissing(_logger, job.Name.Value, job.JobTypeName);
                continue;
            }

            // 计划时刻沿用到期时刻，尝试次数与首次运行 ID 接着重试链往下传
            var run = JobRun.Create(job.Name, retry.DueAt, JobTrigger.Retry, null, retry.Data) with { Attempt = retry.Attempt, RetryOf = retry.RetryOf };
            var record = NewRecord(run, now);
            var begun = await _store.TryBeginRunAsync(record, exclusive: false, cancellationToken).ConfigureAwait(false);
            // 登记运行出错：放回，下个周期再试
            if (!begun.TryGetValue(out _))
            {
                LogStoreFailed(_logger, "begin-run", begun.Error!.Code);
                Requeue(retry);
                continue;
            }

            StartBackground(record, run, jobType, job, null);
        }

        // 放回等待表，到期时刻不变
        void Requeue(PendingRetry retry)
        {
            lock (_lock)
            {
                _localRetries.Add(retry);
            }
        }
    }

    /// <summary>
    /// 新增或替换一个作业及其触发器
    /// </summary>
    /// <remarks>
    /// 按代码写入（<paramref name="source"/> 为 <see cref="JobSource.Code"/>）时记下代码定义的指纹；存储里是运行时改过、指纹没变的作业时保留运行时的修改，<paramref name="force"/> 为真时（恢复）照样按代码写入
    /// 运行时替换代码作业时来源记为 <see cref="JobSource.Overridden"/> 并带上原来的指纹
    /// </remarks>
    /// <param name="definition">作业定义</param>
    /// <param name="source">来源：代码登记或运行时</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="force">恢复为代码定义时为真：运行时改过也按代码写入</param>
    /// <returns>写入成功；类型未登记、定义不合法或存储失败时为对应的错误</returns>
    private ValueTask<Result> ScheduleOneAsync(JobDefinition definition, JobSource source, CancellationToken cancellationToken, bool force = false)
        => UnderTriggerLockAsync(() => ScheduleOneLockedAsync(definition, source, force, cancellationToken), cancellationToken);

    /// <summary>
    /// 在锁内新增或替换一个作业及其触发器
    /// </summary>
    /// <param name="definition">作业定义</param>
    /// <param name="source">来源：代码登记或运行时</param>
    /// <param name="force">恢复为代码定义时为真：运行时改过也按代码写入</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入成功；类型未登记、定义不合法或存储失败时为对应的错误</returns>
    private async ValueTask<Result> ScheduleOneLockedAsync(JobDefinition definition, JobSource source, bool force, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        // 存储里只记类型的键：类型没登记就没有键，写不进去
        if (!_types.KeyFor(definition.JobType).TryGetValue(out var typeKey))
        {
            return Error.NotFound(SchedulingErrors.JobTypeNotRegistered, SchedulingMessages.JobTypeNotRegistered, MessageArguments.Of(("type", definition.JobType.FullName ?? definition.JobType.Name)));
        }

        // 孤立的代理项、触发器名重复、日历未登记：运行时与代码登记同一份规则；代码作业在登记与启动时已核对过（ADR-0335）
        if (JobDefinitionRules.FindProblem(definition, _calendars).TryGetValue(out var problem))
        {
            return DefinitionInvalid(definition.Name, problem);
        }

        var names = definition.Triggers.Select(static trigger => trigger.Name).ToHashSet(StringComparer.Ordinal);

        // 读出现有的作业与触发器，替换时要沿用暂停状态与进度；任一读失败就放弃，不盲目覆盖
        var existing = await _store.FindJobAsync(definition.Name, cancellationToken).ConfigureAwait(false);
        if (!existing.TryGetValue(out var existingMaybe))
        {
            return existing.Error!;
        }

        var previousTriggers = await _store.ListTriggersAsync(definition.Name, cancellationToken).ConfigureAwait(false);
        // 读不到旧触发器就无法保留它们的状态，不写入新定义
        if (!previousTriggers.TryGetValue(out var previous))
        {
            return previousTriggers.Error!;
        }

        var now = _clock.GetUtcNow();
        var current = existingMaybe.TryGetValue(out var found) ? found : null;
        string? fingerprint = null;
        // 判定来源与指纹：代码写入时指纹取自这份定义
        if (source == JobSource.Code)
        {
            fingerprint = FingerprintOf(definition, typeKey);
            // 存储里是运行时改过的，且不是恢复：看代码定义有没有变，决定保留哪一边
            if (current is { Source: JobSource.Overridden } overridden && !force)
            {
                if (string.Equals(overridden.CodeFingerprint, fingerprint, StringComparison.Ordinal))
                {
                    // 代码定义没变：保留运行时的修改
                    return Result.Success();
                }

                // 代码定义变了：以代码为准，运行时的修改作废
                LogOverrideDiscarded(_logger, definition.Name.Value);
            }
        }
        else if (current is { Source: JobSource.Code or JobSource.Overridden } coded)
        {
            // 运行时替换代码作业：记为改过，指纹沿用，启动时据此判断代码有没有变
            source = JobSource.Overridden;
            fingerprint = coded.CodeFingerprint;
        }

        // 组装作业记录，暂停状态沿用现有的
        var record = new JobRecord
        {
            Name = definition.Name,
            JobTypeName = typeKey,
            Data = definition.Data is null ? [] : (JsonObject)definition.Data.DeepClone(),
            AllowConcurrent = definition.AllowConcurrent,
            RunOnEveryInstance = definition.RunOnEveryInstance,
            RequestsRecovery = definition.RequestsRecovery,
            Description = definition.Description,
            Retry = definition.Retry,
            Timeout = definition.Timeout,
            Paused = current?.Paused ?? false,
            Source = source,
            UpdatedAt = now,
            CodeFingerprint = fingerprint,
        };
        var previousByName = previous.ToDictionary(static trigger => trigger.Name, StringComparer.Ordinal);
        var triggers = new List<TriggerRecord>(definition.Triggers.Count);
        // 逐个组装触发器
        foreach (var trigger in definition.Triggers)
        {
            var next = new TriggerRecord
            {
                Job = definition.Name,
                Name = trigger.Name,
                Schedule = trigger.Schedule,
                Data = trigger.Data is null ? [] : (JsonObject)trigger.Data.DeepClone(),
                Priority = trigger.Priority,
                MisfirePolicy = trigger.MisfirePolicy,
                Description = trigger.Description,
                Local = definition.RunOnEveryInstance,
                RunAs = JobTrigger.Schedule,
                State = record.Paused ? TriggerState.Paused : TriggerState.Waiting,
            };
            if (previousByName.TryGetValue(trigger.Name, out var prior) && string.Equals(prior.Schedule.ToString(), trigger.Schedule.ToString(), StringComparison.Ordinal))
            {
                // 计划没变：保留进度（上一次时刻、次数、等待中的下一次时刻与暂停状态）
                next.PreviousFireAt = prior.PreviousFireAt;
                next.FireCount = prior.FireCount;
                next.State = prior.State is TriggerState.Paused or TriggerState.Complete ? prior.State : next.State;
                next.NextFireAt = prior.State is TriggerState.Waiting or TriggerState.Paused or TriggerState.Blocked ? prior.NextFireAt : null;
            }

            // 没有可沿用的时刻（新触发器、计划变了或当时已被抢占）：从现在推算
            if (next.State != TriggerState.Complete && next.NextFireAt is null)
            {
                var fire = NextFire(trigger.Schedule, now, next.FireCount);
                next.NextFireAt = fire;
                // 没有下一次（次数用尽或已过结束时刻）：直接转为完成
                if (fire is null)
                {
                    next.State = TriggerState.Complete;
                }
            }

            triggers.Add(next);
        }

        // 旧定义里有、新定义里没有的触发器要删；入队与重试用的一次性触发器不动
        var removed = previous.Where(prior => !prior.Transient && !names.Contains(prior.Name)).Select(static prior => prior.Key).ToList();
        // 依次写作业、写触发器、删多余的触发器，任一步失败就返回
        var saved = await _store.SaveJobsAsync([record], cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved;
        }

        // 没有触发器的作业不用写
        if (triggers.Count > 0)
        {
            saved = await _store.SaveTriggersAsync(triggers, cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return saved;
            }
        }

        // 定义里已经没有的触发器才要删
        if (removed.Count > 0)
        {
            saved = await _store.DeleteTriggersAsync(removed, cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return saved;
            }
        }

        // 本地触发器可能变了：让下个周期立即刷新
        lock (_lock)
        {
            _localDirty = true;
        }

        await PublishAsync(SchedulingTopics.JobScheduled, new SchedulingEventData { Job = definition.Name.Value, NodeId = NodeId, At = now }, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 暂停或恢复作业（及其全部触发器）
    /// </summary>
    /// <param name="names">作业名</param>
    /// <param name="paused">为真暂停，为假恢复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果</returns>
    private async ValueTask<IReadOnlyList<Result>> SetPausedAsync(IReadOnlyList<JobName> names, bool paused, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        cancellationToken.ThrowIfCancellationRequested();
        // 先把代码作业写进存储，暂停状态才有地方记
        await EnsureSyncedAsync(cancellationToken).ConfigureAwait(false);
        return await EachAsync(names, name => SetPausedOneAsync(name, paused, CancellationToken.None), static (_, error) => error, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 暂停或恢复一个作业
    /// </summary>
    /// <param name="name">作业名</param>
    /// <param name="paused">为真暂停，为假恢复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；未登记或存储失败时为对应的错误</returns>
    private ValueTask<Result> SetPausedOneAsync(JobName name, bool paused, CancellationToken cancellationToken)
        => UnderTriggerLockAsync(() => SetPausedOneLockedAsync(name, paused, cancellationToken), cancellationToken);

    /// <summary>
    /// 在锁内暂停或恢复一个作业
    /// </summary>
    /// <param name="name">作业名</param>
    /// <param name="paused">为真暂停，为假恢复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；未登记或存储失败时为对应的错误</returns>
    private async ValueTask<Result> SetPausedOneLockedAsync(JobName name, bool paused, CancellationToken cancellationToken)
    {
        // 读出作业与它的全部触发器，任一读失败就返回
        var found = await _store.FindJobAsync(name, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 作业未登记
        if (!maybe.TryGetValue(out var job))
        {
            return JobNotFound(name);
        }

        var triggers = await _store.ListTriggersAsync(name, cancellationToken).ConfigureAwait(false);
        // 触发器读不到：还没写任何东西，直接返回
        if (!triggers.TryGetValue(out var triggerList))
        {
            return triggers.Error!;
        }

        var now = _clock.GetUtcNow();
        // 作业上记下暂停标记，再逐个改触发器的状态，只写回真正变了的
        job.Paused = paused;
        job.UpdatedAt = now;
        var changed = new List<TriggerRecord>();
        foreach (var trigger in triggerList)
        {
            // 状态没变的触发器不写回
            if (ApplyPause(trigger, paused, now))
            {
                changed.Add(trigger);
            }
        }

        var saved = await _store.SaveJobsAsync([job], cancellationToken).ConfigureAwait(false);
        // 作业没写成：触发器还没动，直接返回
        if (saved.IsFailure)
        {
            return saved;
        }

        // 有改动的触发器才写回
        if (changed.Count > 0)
        {
            saved = await _store.SaveTriggersAsync(changed, cancellationToken).ConfigureAwait(false);
            // 触发器没写成：作业的暂停标记已经写入，把失败报告给调用方
            if (saved.IsFailure)
            {
                return saved;
            }
        }

        // 本地触发器可能要停或要恢复：让下个周期立即刷新
        lock (_lock)
        {
            _localDirty = true;
        }

        await PublishAsync(paused ? SchedulingTopics.JobPaused : SchedulingTopics.JobResumed, new SchedulingEventData { Job = name.Value, NodeId = NodeId, At = now }, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 暂停或恢复单个触发器
    /// </summary>
    /// <param name="keys">触发器键</param>
    /// <param name="paused">为真暂停，为假恢复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果</returns>
    private async ValueTask<IReadOnlyList<Result>> SetTriggersPausedAsync(IReadOnlyList<TriggerKey> keys, bool paused, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        cancellationToken.ThrowIfCancellationRequested();
        // 先把代码作业写进存储，暂停状态才有地方记
        await EnsureSyncedAsync(cancellationToken).ConfigureAwait(false);
        return await EachAsync(keys, key => UnderTriggerLockAsync(() => SetTriggerPausedLockedAsync(key, paused, CancellationToken.None), CancellationToken.None), static (_, error) => error, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在锁内暂停或恢复一个触发器
    /// </summary>
    /// <param name="key">触发器键</param>
    /// <param name="paused">为真暂停，为假恢复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；触发器不存在或存储失败时为对应的错误</returns>
    private async ValueTask<Result> SetTriggerPausedLockedAsync(TriggerKey key, bool paused, CancellationToken cancellationToken)
    {
        var triggers = await _store.ListTriggersAsync(key.Job, cancellationToken).ConfigureAwait(false);
        // 存储读失败：不当作触发器不存在
        if (!triggers.TryGetValue(out var triggerList))
        {
            return triggers.Error!;
        }

        var trigger = triggerList.FirstOrDefault(candidate => string.Equals(candidate.Name, key.Trigger, StringComparison.Ordinal));
        // 作业或触发器不存在
        if (trigger is null)
        {
            return Error.NotFound(SchedulingErrors.TriggerNotFound, SchedulingMessages.TriggerNotFound, MessageArguments.Of(("job", key.Job.Value), ("trigger", key.Trigger)));
        }

        // 不需要改（已是目标状态，或已完成、出错而没有可暂停的）：不写存储，直接成功
        if (!ApplyPause(trigger, paused, _clock.GetUtcNow()))
        {
            return Result.Success();
        }

        var saved = await _store.SaveTriggersAsync([trigger], cancellationToken).ConfigureAwait(false);
        // 本地触发器可能要停或要恢复：让下个周期立即刷新
        lock (_lock)
        {
            _localDirty = true;
        }

        return saved;
    }

    /// <summary>
    /// 在触发器写锁内执行
    /// </summary>
    /// <typeparam name="T">返回值类型</typeparam>
    /// <param name="action">要在锁内执行的读改写</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns><paramref name="action"/> 的返回值</returns>
    private async ValueTask<T> UnderTriggerLockAsync<T>(Func<ValueTask<T>> action, CancellationToken cancellationToken)
    {
        await _triggerWrites.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            // 出错也要归还，否则后面的触发器写入都会卡住
            _triggerWrites.Release();
        }
    }

    /// <summary>
    /// 在触发器写锁内执行，没有返回值
    /// </summary>
    /// <param name="action">要在锁内执行的读改写</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask UnderTriggerLockAsync(Func<ValueTask> action, CancellationToken cancellationToken)
    {
        await _triggerWrites.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            // 出错也要归还，否则后面的触发器写入都会卡住
            _triggerWrites.Release();
        }
    }

    /// <summary>
    /// 把触发器改成暂停或从暂停恢复
    /// </summary>
    /// <remarks>
    /// 返回是否有改动。恢复时没有下一次时刻的（间隔计划在运行中被暂停）从现在推算
    /// </remarks>
    /// <param name="trigger">要修改的触发器，原地修改</param>
    /// <param name="paused">为真暂停，为假恢复</param>
    /// <param name="now">当前时刻</param>
    /// <returns>状态有改动、需要写回为真</returns>
    private bool ApplyPause(TriggerRecord trigger, bool paused, DateTimeOffset now)
    {
        if (paused)
        {
            // 已抢占的也改成暂停：间隔计划整个运行期间保持已抢占，结束时的写回看到暂停只更新时刻、保持暂停
            if (trigger.State is TriggerState.Waiting or TriggerState.Blocked or TriggerState.Acquired)
            {
                trigger.State = TriggerState.Paused;
                trigger.AcquiredBy = null;
                trigger.AcquiredAt = null;
                return true;
            }

            // 已暂停、已完成或出错：没有可暂停的
            return false;
        }

        // 恢复只针对暂停中的触发器，其他状态不动
        if (trigger.State != TriggerState.Paused)
        {
            return false;
        }

        // Skip 策略下错过的到期时刻直接丢弃：恢复时就从现在推算，状态里不会出现一个不会运行的过去时刻；其他策略留到抢占时按 misfire 处理
        if (trigger.NextFireAt is null || (trigger.MisfirePolicy == MisfirePolicy.Skip && now - trigger.NextFireAt.Value > _options.MisfireThreshold))
        {
            trigger.NextFireAt = NextFire(trigger.Schedule, now, trigger.FireCount);
        }

        // 推算不出下一次即完成，否则从暂停回到等待
        trigger.State = trigger.NextFireAt is null ? TriggerState.Complete : TriggerState.Waiting;
        return true;
    }

    /// <summary>
    /// 找作业记录：存储里没有时退到代码登记（尚未同步时也能手动触发与看状态）
    /// </summary>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业记录；存储与代码登记里都没有为无值，存储读不到时为失败</returns>
    private async ValueTask<Result<Maybe<JobRecord>>> FindJobRecordAsync(JobName name, CancellationToken cancellationToken)
    {
        var found = await _store.FindJobAsync(name, cancellationToken).ConfigureAwait(false);
        // 存储读失败：直接返回，不退到代码登记，免得把故障当作未同步
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 存储里有就以它为准，里面可能带着运行时的修改
        if (maybe.HasValue)
        {
            return maybe;
        }

        // 存储里没有但代码登记过：按代码定义临时拼一份记录，不写存储
        if (_codeJobs.Find(name).TryGetValue(out var definition) && _types.KeyFor(definition.JobType).TryGetValue(out var key))
        {
            return Maybe.Some(new JobRecord
            {
                Name = definition.Name,
                JobTypeName = key,
                Data = definition.Data is null ? [] : (JsonObject)definition.Data.DeepClone(),
                AllowConcurrent = definition.AllowConcurrent,
                RunOnEveryInstance = definition.RunOnEveryInstance,
                RequestsRecovery = definition.RequestsRecovery,
                Description = definition.Description,
                Retry = definition.Retry,
                Timeout = definition.Timeout,
                Source = JobSource.Code,
            });
        }

        return Maybe.None<JobRecord>();
    }

    /// <summary>
    /// 找作业记录与已登记的类型
    /// </summary>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业记录与它的类型；作业未登记、类型未登记或存储读不到时为失败</returns>
    private async ValueTask<Result<(JobRecord Record, Type Type)>> ResolveJobAsync(JobName name, CancellationToken cancellationToken)
    {
        var found = await FindJobRecordAsync(name, cancellationToken).ConfigureAwait(false);
        // 存储读不到：不当作未登记
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 作业未登记
        if (!maybe.TryGetValue(out var record))
        {
            return JobNotFound(name);
        }

        // 作业还在，但记录里的类型键在本节点找不到对应的类型
        if (!_types.Find(record.JobTypeName).TryGetValue(out var type))
        {
            return Error.NotFound(SchedulingErrors.JobTypeNotRegistered, SchedulingMessages.JobTypeNotRegistered, MessageArguments.Of(("type", record.JobTypeName)));
        }

        return (record, type);
    }

    /// <summary>
    /// 组装状态：本地触发器的下一次时刻取本节点的推算
    /// </summary>
    /// <param name="job">作业记录</param>
    /// <param name="triggers">这个作业的触发器</param>
    /// <param name="runningCount">运行中的数量（整个集群）</param>
    /// <param name="last">最近一次结束的运行；没有为 <see langword="null"/></param>
    /// <returns>作业的状态快照</returns>
    private JobStatus BuildStatus(JobRecord job, IReadOnlyList<TriggerRecord> triggers, int runningCount, JobRunRecord? last)
    {
        var statuses = new List<JobTriggerStatus>(triggers.Count);
        // 锁内读本节点的推算状态，不与轮询周期交错
        lock (_lock)
        {
            foreach (var trigger in triggers.OrderBy(static trigger => trigger.Name, StringComparer.Ordinal))
            {
                var status = trigger.ToStatus();
                // 本地触发器各节点进度不同：用本节点的推算盖掉存储里的
                if (trigger.Local && _local.TryGetValue(trigger.Key.ToString(), out var local))
                {
                    status = status with { NextFireAt = local.NextFireAt, PreviousFireAt = local.PreviousFireAt ?? status.PreviousFireAt, FireCount = local.FireCount };
                }

                statuses.Add(status);
            }
        }

        return new JobStatus { Job = job.ToView(), Triggers = statuses, RunningCount = runningCount, Last = last?.ToOutcome() };
    }

    /// <summary>
    /// 批量逐项执行
    /// </summary>
    /// <remarks>
    /// 调用方已在开始前检查过取消。之后取消时不再开始新项，尚未开始的项以 <see cref="KernelErrors.Cancelled"/> 结束；已开始的项照常给出结果，不在中途抛出而丢掉已完成项的结果（ADR-0148）
    /// </remarks>
    /// <typeparam name="TItem">入参项的类型</typeparam>
    /// <typeparam name="TResult">每项结果的类型</typeparam>
    /// <param name="items">要处理的项</param>
    /// <param name="run">执行一项</param>
    /// <param name="cancelled">为没有开始的项造出取消结果</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果</returns>
    private static async ValueTask<IReadOnlyList<TResult>> EachAsync<TItem, TResult>(IReadOnlyList<TItem> items, Func<TItem, ValueTask<TResult>> run, Func<TItem, Error, TResult> cancelled, CancellationToken cancellationToken)
    {
        var results = new List<TResult>(items.Count);
        foreach (var item in items)
        {
            results.Add(cancellationToken.IsCancellationRequested ? cancelled(item, CancelledError()) : await run(item).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>
    /// 批量里因取消而没有开始的项的错误
    /// </summary>
    /// <returns>取消错误</returns>
    private static Error CancelledError() => new(KernelErrors.Cancelled, KernelMessages.Cancelled);

    /// <summary>
    /// 到期触发器的 misfire 判定与计划时刻
    /// </summary>
    /// <remarks>
    /// 返回推算下一次的基准时刻与本次运行的计划时刻；<paramref name="skip"/> 为真表示本次不运行
    /// </remarks>
    /// <param name="trigger">到期的触发器，取其中的 misfire 策略</param>
    /// <param name="planned">原定的运行时刻</param>
    /// <param name="now">当前时刻</param>
    /// <param name="skip">为真表示本次不运行</param>
    /// <returns>推算下一次的基准时刻，与本次运行的计划时刻</returns>
    private (DateTimeOffset NextFrom, DateTimeOffset ScheduledAt) Plan(TriggerRecord trigger, DateTimeOffset planned, DateTimeOffset now, out bool skip)
    {
        skip = false;
        if (now - planned <= _options.MisfireThreshold)
        {
            // 没有 misfire：下一次从计划时刻推算，节奏不漂移
            return (planned, planned);
        }

        switch (trigger.MisfirePolicy)
        {
            case MisfirePolicy.Skip:
                // 跳过：错过的这次作废，下一次从现在推算
                skip = true;
                return (now, now);
            case MisfirePolicy.RunAll:
                // 逐次补齐：本次按原计划时刻运行，下一次从该时刻推算，每个周期补一次直至追平
                return (planned, planned);
            default:
                // 只补一次：错过多少次都按现在运行一次，下一次也从现在推算
                return (now, now);
        }
    }

    /// <summary>
    /// 把触发器改回等待（或完成）
    /// </summary>
    /// <param name="trigger">要放回的触发器，原地修改</param>
    /// <param name="next">下一次运行时刻；没有为 <see langword="null"/></param>
    private static void ReleaseTrigger(TriggerRecord trigger, DateTimeOffset? next)
    {
        trigger.NextFireAt = next;
        // 有下一次就回到等待，没有就是完成；两种情况都不再由任何节点持有
        trigger.State = next is null ? TriggerState.Complete : TriggerState.Waiting;
        trigger.AcquiredBy = null;
        trigger.AcquiredAt = null;
    }

    /// <summary>
    /// 把没能运行的触发器从已抢占放回等待
    /// </summary>
    /// <remarks>
    /// 到期时刻不变：之后重新抢占，按 misfire 策略处理
    /// </remarks>
    /// <param name="trigger">要放回的触发器，原地修改</param>
    private static void Requeue(TriggerRecord trigger)
    {
        trigger.State = TriggerState.Waiting;
        trigger.AcquiredBy = null;
        trigger.AcquiredAt = null;
    }

    /// <summary>
    /// 套用日历与次数上限推算下一次
    /// </summary>
    /// <remarks>
    /// 日历未登记按不排除处理（登记时已校验）
    /// </remarks>
    /// <param name="schedule">计划</param>
    /// <param name="after">从这个时刻之后开始找</param>
    /// <param name="fireCount">已运行次数，用来判断限次计划是否用尽</param>
    /// <returns>下一次运行时刻；没有为 <see langword="null"/></returns>
    private DateTimeOffset? NextFire(JobSchedule schedule, DateTimeOffset after, long fireCount)
    {
        IJobCalendar? calendar = null;
        // 计划指定了日历：取出来，推算时跳过被它排除的时刻
        if (schedule.Calendar is { } name && _calendars.Find(name).TryGetValue(out var found))
        {
            calendar = found;
        }

        return JobPlanner.NextFire(schedule, after, calendar, fireCount).Match(static next => (DateTimeOffset?)next, static () => null);
    }

    /// <summary>
    /// 一次性触发器：立即到期、运行一次后删除
    /// </summary>
    /// <param name="job">作业名</param>
    /// <param name="name">触发器名，带来源前缀</param>
    /// <param name="runAs">由它产生的运行的触发来源</param>
    /// <param name="data">传给作业的数据，会拷贝一份；为 <see langword="null"/> 时是空对象</param>
    /// <param name="now">到期时刻：立即运行时为现在，重试时为等待之后的时刻</param>
    /// <returns>等待中的一次性触发器，还没写进存储</returns>
    private static TriggerRecord TransientTrigger(JobName job, string name, JobTrigger runAs, JsonObject? data, DateTimeOffset now) => new()
    {
        Job = job,
        Name = name,
        Schedule = JobSchedule.Once(now),
        Data = data is null ? [] : (JsonObject)data.DeepClone(),
        Priority = TransientPriority,
        MisfirePolicy = MisfirePolicy.RunOnce,
        State = TriggerState.Waiting,
        NextFireAt = now,
        Transient = true,
        RunAs = runAs,
    };

    /// <summary>
    /// 新的运行记录
    /// </summary>
    /// <param name="run">本次运行</param>
    /// <param name="startedAt">开始时刻</param>
    /// <returns>状态为运行中、归本节点的记录</returns>
    private JobRunRecord NewRecord(JobRun run, DateTimeOffset startedAt) => new()
    {
        Id = run.Id,
        Job = run.Name,
        TriggerName = run.TriggerName,
        Trigger = run.Trigger,
        ScheduledAt = run.ScheduledAt,
        Attempt = run.Attempt,
        RetryOf = run.RetryOf,
        StartedAt = startedAt,
        State = JobRunState.Running,
        NodeId = NodeId,
        Data = (JsonObject)run.Data.DeepClone(),
    };

    /// <summary>
    /// 作业数据 ← 触发器数据 ← 手动数据逐层覆盖
    /// </summary>
    /// <param name="job">作业数据；没有为 <see langword="null"/></param>
    /// <param name="trigger">触发器数据；没有为 <see langword="null"/></param>
    /// <param name="manual">手动触发附带的数据；没有为 <see langword="null"/></param>
    /// <returns>合并后的新对象，不与入参共享节点</returns>
    private static JsonObject Merge(JsonObject? job, JsonObject? trigger, JsonObject? manual)
    {
        var merged = new JsonObject();
        // 后一层覆盖前一层的同名成员；没有的层跳过
        foreach (var layer in new[] { job, trigger, manual })
        {
            if (layer is null)
            {
                continue;
            }

            foreach (var (key, value) in layer)
            {
                merged[key] = value?.DeepClone();
            }
        }

        return merged;
    }

    /// <summary>
    /// 写回一条触发器，失败只记日志
    /// </summary>
    /// <param name="trigger">要写回的触发器</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask SaveTriggerAsync(TriggerRecord trigger, CancellationToken cancellationToken)
    {
        var saved = await _store.SaveTriggersAsync([trigger], cancellationToken).ConfigureAwait(false);
        // 写不进去只记日志：存储里仍是原来的状态
        if (saved.IsFailure)
        {
            LogStoreFailed(_logger, "save-trigger", saved.Error!.Code);
        }
    }

    /// <summary>
    /// 删除某作业的本地触发器状态
    /// </summary>
    /// <param name="name">作业名</param>
    private void ForgetLocal(JobName name)
    {
        // 键是「作业名/触发器名」，按前缀找出这个作业的；先取快照再删，避免边遍历边改
        lock (_lock)
        {
            foreach (var key in _local.Keys.Where(key => key.StartsWith(name.Value + "/", StringComparison.Ordinal)).ToList())
            {
                _local.Remove(key);
            }
        }
    }

    /// <summary>
    /// 发布事件：装配了消息能力时经新作用域里的发布者发出
    /// </summary>
    /// <param name="topic">主题，同时作为事件类型</param>
    /// <param name="data">事件数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask PublishAsync(string topic, SchedulingEventData data, CancellationToken cancellationToken)
    {
        await using var scope = _services.CreateAsyncScope();
        var publisher = new SchedulingEventPublisher(scope.ServiceProvider.GetService<IMessagePublisher>(), scope.ServiceProvider.GetService<MessageDataSchemas>(), _logger);
        // 没有装配消息能力时不发布
        if (publisher.IsEnabled)
        {
            await publisher.PublishAsync(topic, data, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 运行记录的事件数据
    /// </summary>
    /// <param name="record">运行记录</param>
    /// <returns>事件数据，时刻取现在</returns>
    private SchedulingEventData EventOf(JobRunRecord record) => new()
    {
        Job = record.Job.Value,
        TriggerName = record.TriggerName,
        RunId = record.Id,
        Trigger = record.Trigger,
        State = record.State,
        ScheduledAt = record.ScheduledAt,
        StartedAt = record.StartedAt,
        CompletedAt = record.CompletedAt,
        ErrorCode = record.ErrorCode,
        ErrorMessage = record.ErrorMessage,
        Attempt = record.Attempt,
        RetryOf = record.RetryOf,
        NodeId = record.NodeId,
        At = _clock.GetUtcNow(),
    };

    /// <summary>
    /// 作业未登记
    /// </summary>
    /// <param name="name">作业名</param>
    /// <returns>找不到作业的错误</returns>
    private static Error JobNotFound(JobName name) => Error.NotFound(SchedulingErrors.JobNotFound, SchedulingMessages.JobNotFound, MessageArguments.Of(("name", name.Value)));

    /// <summary>
    /// 定义不合法
    /// </summary>
    /// <param name="name">作业名</param>
    /// <param name="reason">不合法的原因</param>
    /// <returns>定义不合法的校验错误</returns>
    private static Error DefinitionInvalid(JobName name, string reason) => Error.Validation(SchedulingErrors.DefinitionInvalid, SchedulingMessages.DefinitionInvalid, MessageArguments.Of(("name", name.Value), ("reason", reason)));

    /// <summary>
    /// 代码定义变了，运行时的修改被覆盖
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="job">作业名</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The code definition of job {Job} changed; the runtime changes made to it are replaced by the code definition.")]
    private static partial void LogOverrideDiscarded(ILogger logger, string job);

    /// <summary>
    /// 本节点没有 worker 角色，不开始轮询
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="nodeId">本节点的 ID</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduler node '{NodeId}' does not have the 'worker' role; it does not poll, join the leader election or run jobs.")]
    private static partial void LogNotWorker(ILogger logger, string nodeId);

    /// <summary>
    /// 获取领导租约
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">租约的资源名</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Acquired the leader lease for '{Resource}'.")]
    private static partial void LogLeadershipAcquired(ILogger logger, string resource);

    /// <summary>
    /// 失去领导租约
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">租约的资源名</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Lost the leader lease for '{Resource}'.")]
    private static partial void LogLeadershipLost(ILogger logger, string resource);

    /// <summary>
    /// 释放领导租约（应用不在服务状态或调度器停止）
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">租约的资源名</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Released the leader lease for '{Resource}'.")]
    private static partial void LogLeadershipReleased(ILogger logger, string resource);

    /// <summary>
    /// 运行失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="job">作业名</param>
    /// <param name="runId">运行 ID</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Job} run {RunId} failed: {ErrorCode}")]
    private static partial void LogRunFailed(ILogger logger, string job, string runId, string errorCode);

    /// <summary>
    /// 运行抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="job">作业名</param>
    /// <param name="runId">运行 ID</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Job} run {RunId} threw outside the pipeline.")]
    private static partial void LogRunThrew(ILogger logger, Exception exception, string job, string runId);

    /// <summary>
    /// 存储操作失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="operation">失败的存储操作名</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Job store operation '{Operation}' failed with '{ErrorCode}'.")]
    private static partial void LogStoreFailed(ILogger logger, string operation, string errorCode);

    /// <summary>
    /// 代码作业同步失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="job">作业名</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing code-defined job '{Job}' to the store failed with '{ErrorCode}'; retrying next cycle.")]
    private static partial void LogSyncFailed(ILogger logger, string job, string errorCode);

    /// <summary>
    /// 作业类型未登记
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="job">作业名</param>
    /// <param name="jobType">存储里记的作业类型键</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Job '{Job}' references job type '{JobType}', which is not registered on this node.")]
    private static partial void LogTypeMissing(ILogger logger, string job, string jobType);

    /// <summary>
    /// 节点失联
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="nodes">失联节点的 ID，逗号分隔</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduler nodes [{Nodes}] missed their heartbeat and are being recovered.")]
    private static partial void LogNodesLost(ILogger logger, string nodes);
    /// <summary>
    /// 代码定义的指纹
    /// </summary>
    /// <remarks>
    /// 类型键、数据、标志、说明、重试策略与执行时限（设置了才计入，ADR-0060）与各触发器（名字、计划文本、数据、优先级、misfire 策略、说明）按行拼接后的 SHA-256 十六进制
    /// </remarks>
    /// <param name="definition">代码登记的作业定义</param>
    /// <param name="typeKey">作业类型的键</param>
    /// <returns>SHA-256 的十六进制文本</returns>
    private static string FingerprintOf(JobDefinition definition, string typeKey)
    {
        var text = new StringBuilder()
            .Append(typeKey).Append('\n')
            .Append(definition.Data?.ToJsonString() ?? "{}").Append('\n')
            .Append(definition.AllowConcurrent).Append(definition.RunOnEveryInstance).Append(definition.RequestsRecovery).Append('\n')
            .Append(definition.Description).Append('\n');
        // 重试策略与执行时限设置了才写进文本：没设置的定义指纹不受影响
        if (definition.Retry is { } retry)
        {
            text.Append("retry ").Append(retry.MaxRetries.ToString(CultureInfo.InvariantCulture)).Append(' ')
                .Append(retry.Delay.Ticks.ToString(CultureInfo.InvariantCulture)).Append(' ')
                .Append(retry.Backoff).Append(' ')
                .Append(retry.MaxDelay?.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        // 有执行时限才写进文本
        if (definition.Timeout is { } timeout)
        {
            text.Append("timeout ").Append(timeout.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        foreach (var trigger in definition.Triggers)
        {
            text.Append(trigger.Name).Append('\t')
                .Append(trigger.Schedule.ToString()).Append('\t')
                .Append(trigger.Data?.ToJsonString() ?? "{}").Append('\t')
                .Append(trigger.Priority.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(trigger.MisfirePolicy).Append('\t')
                .Append(trigger.Description).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
