// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Amazon.S3;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.S3;

/// <summary>
/// 一个 S3 存储实例的条件写入状态：探明服务认条件写入之前，不放行不覆盖写入
/// </summary>
/// <remarks>
/// 状态只往前走：尚未确认 → 已确认，或尚未确认 → 不认；关闭条件写入时一直是关闭（ADR-0089、ADR-0090）。启动或建实例时经 <see cref="StartAsync"/> 探一次：探明不认、被拒绝、探测桶不存在都返回失败（配置问题要早暴露，调用方启动失败或不建实例，ADR-0093）；只有连不上（含服务的应答不合规，ADR-0313）是尚未确认，照常启动，在后台按退避重试（第一次 <see cref="InitialRetryDelay"/> 后，每次加倍，最长 <see cref="S3ObjectStorageOptions.HealthProbeInterval"/>，按注入的时钟计时），有了终态即停止。发起分片上传的应答缺上传标识时改从健康探测间隔起加倍、最长 <see cref="UploadIdMissingRetryDelayLimit"/>，其间写入不就地探测，累计 <see cref="UploadIdMissingLimit"/> 次之后不再探测、健康项 Failed：这种应答每次都可能留下一个放弃不了的上传（ADR-0317）。启动之后的探测才被拒绝或缺桶时仍是尚未确认、照常重试，健康项 Failed。不覆盖写入经 <see cref="RefuseAsync"/> 放行或拒绝：尚未确认时等正在进行的探测，或距上一次探测满最小间隔时就地探一次（每个实例同一时刻只有一个探测，后台重试与写入共用），仍未确认返回 <see cref="ObjectStorageErrors.ConditionalWriteUnconfirmed"/>，探明不认返回 <see cref="ObjectStorageErrors.ConditionalWriteUnavailable"/>。健康项经 <see cref="Annotate"/> 与 <see cref="Health"/> 反映当前状态
/// </remarks>
internal sealed partial class S3ConditionalWriteGate : IAsyncDisposable, IDisposable
{
    /// <summary>
    /// 第一次后台重试的延迟，也是写入时就地探测的最小间隔
    /// </summary>
    /// <remarks>
    /// <see cref="S3ObjectStorageOptions.HealthProbeInterval"/> 比它短时两者都取那个间隔。发起分片上传的应答缺上传标识时不用它，按 <see cref="UploadIdMissingDelay"/> 退避（ADR-0317）
    /// </remarks>
    internal static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 发起分片上传的应答缺上传标识时重试间隔的上限：1 小时
    /// </summary>
    /// <remarks>
    /// 间隔从 <see cref="S3ObjectStorageOptions.HealthProbeInterval"/> 起每次加倍，到它为止；健康探测间隔比它长时每次都取健康探测间隔（ADR-0317）
    /// </remarks>
    internal static readonly TimeSpan UploadIdMissingRetryDelayLimit = TimeSpan.FromHours(1);

    /// <summary>
    /// 发起分片上传的应答缺上传标识累计到这么多次即不再探测
    /// </summary>
    /// <remarks>
    /// 每次这种应答都可能在服务端留下一个放弃不了的上传：累计计数（不因中间正常的应答清零），每个实例至多留下这么多个（ADR-0317）
    /// </remarks>
    internal const int UploadIdMissingLimit = 10;

    /// <summary>
    /// 最多留下多少次后台重试的延迟
    /// </summary>
    /// <remarks>
    /// 服务长期连不上时重试没有次数上限，更早的不再留
    /// </remarks>
    internal const int ScheduledDelayHistory = 32;

    /// <summary>
    /// 客户端
    /// </summary>
    private readonly IAmazonS3 _client;

    /// <summary>
    /// 选项（探测桶、建桶、单次探测的超时与重试上限）
    /// </summary>
    private readonly S3ObjectStorageOptions _options;

    /// <summary>
    /// 是否也探测分片上传的条件完成
    /// </summary>
    private readonly bool _multipart;

    /// <summary>
    /// 时钟：重试计时、单次探测的超时与就地探测的间隔都按它
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 上一次探测抛出的异常类型
    /// </summary>
    /// <remarks>
    /// 探测成功后为空。探测一次只有一个在跑，不需要同步
    /// </remarks>
    private Type? _lastProbeFailure;

    /// <summary>
    /// 存储名（日志用）：缺省实例为 <c>default</c>，命名实例为实例名
    /// </summary>
    private readonly string _store;

    /// <summary>
    /// 第一次重试的延迟与就地探测的最小间隔
    /// </summary>
    private readonly TimeSpan _firstDelay;

    /// <summary>
    /// 保护下列可变状态
    /// </summary>
    private readonly Lock _sync = new();

    /// <summary>
    /// 停止信号：结束后台重试并取消正在进行的探测
    /// </summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// 有了终态（已确认或不认）时完成
    /// </summary>
    private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 等待后台重试排定到第几次的测试钩子
    /// </summary>
    private readonly List<(int Count, TaskCompletionSource Signal)> _scheduledWaiters = [];

    /// <summary>
    /// 后台重试最近排定的延迟，按次序（测试核对退避用）
    /// </summary>
    /// <remarks>
    /// 至多 <see cref="ScheduledDelayHistory"/> 个，满了丢最早的
    /// </remarks>
    private readonly Queue<TimeSpan> _scheduledDelays = new(ScheduledDelayHistory);

    /// <summary>
    /// 后台重试一共排定过多少次
    /// </summary>
    private long _scheduledCount;

    /// <summary>
    /// 当前状态
    /// </summary>
    private GateState _state;

    /// <summary>
    /// 最近一次探测失败的错误
    /// </summary>
    /// <remarks>
    /// 不认时是不认的错误；已确认与关闭时为 <see langword="null"/>
    /// </remarks>
    private Error? _error;

    /// <summary>
    /// 最近一次探测结束的时刻
    /// </summary>
    /// <remarks>
    /// 还没探过为 <see langword="null"/>
    /// </remarks>
    private DateTimeOffset? _lastAttemptEnded;

    /// <summary>
    /// 正在进行的探测
    /// </summary>
    /// <remarks>
    /// 没有为 <see langword="null"/>
    /// </remarks>
    private Task<Result>? _inflight;

    /// <summary>
    /// 后台重试
    /// </summary>
    /// <remarks>
    /// 还没起为 <see langword="null"/>
    /// </remarks>
    private Task? _retrying;

    /// <summary>
    /// 启动或建实例时的那次探测是否已放行（<see cref="StartAsync"/> 返回了成功）
    /// </summary>
    /// <remarks>
    /// 放行之前的配置错误由调用方以启动失败或不建实例报告，不再另记日志；放行之后的配置错误才记 Error 日志
    /// </remarks>
    private bool _started;

    /// <summary>
    /// 是否已停止（停止后不再起新的探测）
    /// </summary>
    private bool _stopped;

    /// <summary>
    /// 探测的发起连续几次拿到缺上传标识的应答
    /// </summary>
    /// <remarks>
    /// 不为 0 时后台按它退避、写入不就地探测；发起的应答带着可用的上传标识即清零，没走到发起的探测不增不减（ADR-0317）
    /// </remarks>
    private int _uploadIdMissingStreak;

    /// <summary>
    /// 探测的发起累计几次拿到缺上传标识的应答
    /// </summary>
    /// <remarks>
    /// 不清零：到 <see cref="UploadIdMissingLimit"/> 即不再探测（ADR-0317）
    /// </remarks>
    private int _uploadIdMissingTotal;

    /// <summary>
    /// 是否因缺上传标识的应答到了次数上限而不再探测
    /// </summary>
    /// <remarks>
    /// 状态仍是尚未确认；后台停止、写入不探，健康项 Failed，重启或重建实例才再探测（ADR-0317）
    /// </remarks>
    private bool _abandoned;

    /// <summary>
    /// 是否已释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="client">S3 客户端</param>
    /// <param name="options">存储选项</param>
    /// <param name="multipart">是否也探测分片上传的条件完成</param>
    /// <param name="clock">时钟</param>
    /// <param name="logger">日志</param>
    /// <param name="store">存储名，只用在日志里</param>
    /// <param name="state">初始状态；不是尚未确认的不会再变</param>
    private S3ConditionalWriteGate(IAmazonS3 client, S3ObjectStorageOptions options, bool multipart, TimeProvider clock, ILogger logger, string store, GateState state)
    {
        _client = client;
        _options = options;
        _multipart = multipart;
        _clock = clock;
        _logger = logger;
        _store = store;
        _state = state;
        // 第一次重试的延迟不超过健康探测间隔
        _firstDelay = InitialRetryDelay < options.HealthProbeInterval ? InitialRetryDelay : options.HealthProbeInterval;
        // 关闭或已确认的状态不必探测，一开始就是终态
        if (state is not GateState.Unconfirmed)
        {
            _settled.SetResult();
        }
    }

    /// <summary>
    /// 条件写入的状态
    /// </summary>
    private enum GateState
    {
        /// <summary>
        /// 关闭（<c>ConditionalWrites = false</c>）：不探测，不覆盖写入一律拒绝
        /// </summary>
        Disabled,

        /// <summary>
        /// 尚未确认：还没探过，或探测连不上
        /// </summary>
        /// <remarks>
        /// 启动之后的探测被拒绝、探测桶不存在也停在这里（配置错误，健康项 Failed，照常重试，ADR-0093）
        /// </remarks>
        Unconfirmed,

        /// <summary>
        /// 已确认服务认条件写入（或不探测的存储，由调用方负责）
        /// </summary>
        Confirmed,

        /// <summary>
        /// 探明服务不认条件写入
        /// </summary>
        Unsupported,
    }

    /// <summary>
    /// 有了终态（已确认或不认）时完成
    /// </summary>
    /// <remarks>
    /// 关闭与不探测的状态一开始就完成
    /// </remarks>
    internal Task Settled => _settled.Task;

    /// <summary>
    /// 后台重试最近排定的延迟，按次序，至多 <see cref="ScheduledDelayHistory"/> 个
    /// </summary>
    internal IReadOnlyList<TimeSpan> ScheduledDelays
    {
        get
        {
            lock (_sync)
            {
                return [.. _scheduledDelays];
            }
        }
    }

    /// <summary>
    /// 后台重试结束时完成
    /// </summary>
    /// <remarks>
    /// 测试钩子：有了终态、停止，或缺上传标识的应答到了次数上限（ADR-0317）；还没起后台重试时已完成
    /// </remarks>
    internal Task RetriesEnded
    {
        get
        {
            lock (_sync)
            {
                return _retrying ?? Task.CompletedTask;
            }
        }
    }

    /// <summary>
    /// 建一个要探测的状态
    /// </summary>
    /// <remarks>
    /// <see cref="S3ObjectStorageOptions.ConditionalWrites"/> 关闭时为关闭状态，不探测；开启时 <see cref="S3ObjectStorageOptions.HealthBucket"/> 必须有值（<see cref="S3ConditionalWriteProbe.RequireBucket"/> 已核对）
    /// </remarks>
    /// <param name="client">客户端</param>
    /// <param name="options">选项</param>
    /// <param name="multipart">是否也探测分片上传的条件完成</param>
    /// <param name="clock">时钟</param>
    /// <param name="logger">日志</param>
    /// <param name="store">存储名（日志用）</param>
    /// <returns>尚未确认或关闭的状态；还没有开始探测</returns>
    internal static S3ConditionalWriteGate Create(IAmazonS3 client, S3ObjectStorageOptions options, bool multipart, TimeProvider clock, ILogger logger, string store)
        => new(client, options, multipart, clock, logger, store, options.ConditionalWrites ? GateState.Unconfirmed : GateState.Disabled);

    /// <summary>
    /// 不探测的状态：服务是否认条件写入由调用方负责
    /// </summary>
    /// <remarks>
    /// 给 <see cref="S3BlobStore"/> 不探测的内部构造用（只在包内与测试里，ADR-0266）。条件写入开启时视作已确认，关闭时为关闭状态
    /// </remarks>
    /// <param name="client">S3 客户端</param>
    /// <param name="options">存储选项</param>
    /// <param name="clock">时钟</param>
    /// <returns>已确认或关闭的状态，不会再变</returns>
    internal static S3ConditionalWriteGate Unprobed(IAmazonS3 client, S3ObjectStorageOptions options, TimeProvider clock)
        => new(client, options, multipart: false, clock, NullLogger.Instance, "unprobed", options.ConditionalWrites ? GateState.Confirmed : GateState.Disabled);

    /// <summary>
    /// 启动或建实例时探一次，连不上就起后台重试
    /// </summary>
    /// <remarks>
    /// 探明服务不认条件写入（<see cref="ObjectStorageErrors.ConditionalWriteUnavailable"/>）、探测被拒绝（<see cref="ObjectStorageErrors.ProbeDenied"/>）或探测桶不存在（<see cref="ObjectStorageErrors.BlobNotFound"/>）时返回该失败，调用方据此启动失败或不建实例，不起后台重试；只有连不上（<see cref="ObjectStorageErrors.StoreUnavailable"/>，含服务的应答不合规，ADR-0313）返回成功，状态是尚未确认（ADR-0093）。调用方的取消原样抛出。重复调用不再起第二个后台重试
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>可以启动为成功（含暂时连不上）；不认、被拒绝或缺桶时为对应的错误</returns>
    internal async ValueTask<Result> StartAsync(CancellationToken cancellationToken)
    {
        // 不需要探测的状态直接放行
        lock (_sync)
        {
            // 已确认、不认或关闭：这里不探测，也不起后台重试
            if (_state is not GateState.Unconfirmed)
            {
                _started = true;
                return Result.Success();
            }
        }

        // 探一次并等结论；调用方取消只是不再等，探测本身继续
        await ProbeShared().WaitAsync(cancellationToken).ConfigureAwait(false);
        // 按结论决定放行、失败还是转入后台重试，判断与起重试在同一把锁内
        lock (_sync)
        {
            // 探明服务不认条件写入：由调用方启动失败或不建实例
            if (_state is GateState.Unsupported && _error is { } unsupported)
            {
                return Result.Failure(unsupported);
            }

            // 被拒绝与缺桶是配置错误：修好它要改凭据或建桶，启动这一刻就报出来，不带着它进入服务（ADR-0093）
            if (_state is GateState.Unconfirmed && _error is { } misconfigured && IsConfigurationError(misconfigured))
            {
                return Result.Failure(misconfigured);
            }

            _started = true;
            // 只剩连不上（S3 晚于应用就绪、网络抖动）：不阻止启动，在后台按退避重试；停止后、不再探测时不再起
            if (_state is GateState.Unconfirmed && _retrying is null && !_stopped && !_abandoned)
            {
                var stopping = _stopping.Token;
                _retrying = Task.Run(() => RetryAsync(stopping), CancellationToken.None);
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 不覆盖写入之前调用：放行返回 <see langword="null"/>，否则返回拒绝的原因
    /// </summary>
    /// <remarks>
    /// 已确认放行；关闭返回 <see cref="ObjectStorageErrors.ConditionalWriteUnavailable"/>（消息键 <see cref="ObjectStorageMessages.ConditionalWriteDisabled"/>）；不认返回探明时的 <see cref="ObjectStorageErrors.ConditionalWriteUnavailable"/>。尚未确认时有探测在进行就等它；没有而距上一次探测结束已满最小间隔、发起的应答也没有连续缺上传标识（ADR-0317）时就地探一次；否则不探测。之后仍未确认返回 <see cref="ObjectStorageErrors.ConditionalWriteUnconfirmed"/>（参数 <c>reason</c> 是最近一次探测失败的错误码）。调用方的取消原样抛出；共用的探测不因某个写入方取消而中止
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>放行为 <see langword="null"/>；否则为拒绝的错误</returns>
    internal async ValueTask<Error?> RefuseAsync(ContainerName container, BlobKey key, CancellationToken cancellationToken)
    {
        Task<Result>? probe = null;
        // 第一步：锁内看状态，决定要不要等一次探测
        lock (_sync)
        {
            // 已经有结论：按状态直接放行或拒绝，不发请求
            if (_state is not GateState.Unconfirmed)
            {
                return Refusal(container, key);
            }

            // 尚未确认：已有探测就等它；没有就看间隔——写入密集时不能把探测压成连发，最小间隔内直接拒绝。
            // 发起的应答缺上传标识时不就地探测：每次探测都可能留下一个放弃不了的上传，只由后台按退避探测（ADR-0317）
            if (_inflight is not null)
            {
                probe = _inflight;
            }
            else if (!_stopped && !_abandoned && _uploadIdMissingStreak == 0 && (_lastAttemptEnded is not { } ended || _clock.GetUtcNow() - ended >= _firstDelay))
            {
                // 没有探测在跑，且没停止、没放弃、没在等缺标识的退避，又过了最小间隔：就地探一次
                probe = StartProbeLocked();
            }
        }

        // 第二步：在锁外等探测结束；调用方取消只是不再等
        if (probe is not null)
        {
            await probe.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        // 第三步：按探测之后的状态再判一次
        lock (_sync)
        {
            return Refusal(container, key);
        }
    }

    /// <summary>
    /// 把条件写入的状态并进连通性的健康条目
    /// </summary>
    /// <remarks>
    /// 数据 <c>conditionalWrites</c> 为 <c>confirmed</c> / <c>unconfirmed</c> / <c>unsupported</c> / <c>disabled</c>。尚未确认时错误是最近一次探测失败（连通性探测成功也一样）：连不上 Degraded，被拒绝或探测桶不存在 Failed，发起的应答缺上传标识到了次数上限、不再探测时 Failed（ADR-0317）；不认时 Failed，错误是不认的错误；其余照连通性的状态
    /// </remarks>
    /// <param name="status">连通性探测得到的健康条目</param>
    /// <returns>并入条件写入状态之后的健康条目</returns>
    internal ContributorStatus Annotate(ContributorStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        GateState state;
        Error? error;
        bool abandoned;
        // 锁内一次取齐，三个值属于同一刻
        lock (_sync)
        {
            state = _state;
            error = _error;
            abandoned = _abandoned;
        }

        var data = new Dictionary<string, object?>(status.Data, StringComparer.Ordinal) { ["conditionalWrites"] = Describe(state) };
        return state switch
        {
            // 不认是终态，要换服务或关闭条件写入后重启：与"暂时降级"区分开
            GateState.Unsupported => status with { State = LifecycleState.Failed, Error = error, Data = data },
            // 缺上传标识的应答到了次数上限、不再探测：不会自己恢复，要人修好服务后重启，同样 Failed（ADR-0317）
            GateState.Unconfirmed when abandoned => status with { State = LifecycleState.Failed, Error = error ?? status.Error, Data = data },
            // 启动之后才被拒绝或缺桶是配置错误，要人改凭据或建桶（改好后重试自动恢复）：同样 Failed，不混同于连不上
            GateState.Unconfirmed when error is not null && IsConfigurationError(error) => status with { State = LifecycleState.Failed, Error = error, Data = data },
            GateState.Unconfirmed => status with { State = LifecycleState.Degraded, Error = error ?? status.Error, Data = data },
            _ => status with { Data = data },
        };
    }

    /// <summary>
    /// 条件写入的状态作为探测结果（命名实例的健康项用）
    /// </summary>
    /// <remarks>
    /// 已确认与关闭为成功；尚未确认与不认为失败，错误同 <see cref="Annotate"/>（注册表对 Provider 的探测失败一律记为 Degraded，被拒绝与缺桶也是）
    /// </remarks>
    /// <returns>已确认或关闭为成功；尚未确认或不认时为对应的错误</returns>
    internal Result Health()
    {
        lock (_sync)
        {
            // 还没探过时没有错误可报，按成功返回
            return _state is GateState.Unconfirmed or GateState.Unsupported && _error is { } error ? Result.Failure(error) : Result.Success();
        }
    }

    /// <summary>
    /// 后台重试排定到第 <paramref name="count"/> 次时完成
    /// </summary>
    /// <remarks>
    /// 测试钩子：推进假时钟之前先等计时器排定，否则推进可能落在排定之前、被错过
    /// </remarks>
    /// <param name="count">要等到第几次排定，从 1 起</param>
    internal Task WhenRetryScheduledAsync(int count)
    {
        // 判断与登记在同一把锁内，不会漏掉刚好排定的那一次
        lock (_sync)
        {
            // 已经排定到这一次：不用等
            if (_scheduledCount >= count)
            {
                return Task.CompletedTask;
            }

            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _scheduledWaiters.Add((count, signal));
            return signal.Task;
        }
    }

    /// <summary>
    /// 停止后台重试，取消并等待正在进行的探测
    /// </summary>
    /// <remarks>
    /// 状态保留；停止后写入不再触发探测
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    internal async Task StopAsync(CancellationToken cancellationToken)
    {
        Task? retrying;
        Task? inflight;
        bool first;
        // 锁内标记停止并取出正在跑的任务：此后不会再起新的探测
        lock (_sync)
        {
            first = !_stopped;
            _stopped = true;
            retrying = _retrying;
            inflight = _inflight;
        }

        // 停止信号只发一次：释放之后再调用不能碰已释放的令牌源
        if (first)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }

        try
        {
            // 后台重试与探测都不抛出（取消已转成结果），这里只等它们放下客户端
            await Task.WhenAll(retrying ?? Task.CompletedTask, inflight ?? Task.CompletedTask).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 调用方等不及：停止信号已发出，它们会自行结束
        }
    }

    /// <summary>
    /// 同步释放：只发出停止信号，不等待（容器同步释放时走这里）
    /// </summary>
    /// <remarks>
    /// 令牌源不在这里释放：后台重试与探测可能仍在观察它，它们见到取消后自行结束；令牌源没有挂计时器，不释放也不泄漏
    /// </remarks>
    public void Dispose() => Cancel();

    /// <summary>
    /// 只发出停止信号，不等待（同步释放用）
    /// </summary>
    internal void Cancel()
    {
        bool first;
        // 锁内标记停止：此后不会再起新的探测
        lock (_sync)
        {
            first = !_stopped;
            _stopped = true;
        }

        // 停止信号只发一次，避免重复调用时碰到已释放的令牌源
        if (first)
        {
            _stopping.Cancel();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 释放只做一次，重复调用直接返回
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        // 等后台重试与探测都停下，再释放它们用着的令牌源
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _stopping.Dispose();
    }

    /// <summary>
    /// 探测失败是配置错误：被拒绝（<see cref="ObjectStorageErrors.ProbeDenied"/>）或探测桶不存在（<see cref="ObjectStorageErrors.BlobNotFound"/>）
    /// </summary>
    /// <remarks>
    /// 启动或建实例时遇到即失败；启动之后遇到时健康项 Failed、记 Error 日志，仍照常重试。其余的尚未确认（连不上、超时、服务端错误）是暂时的
    /// </remarks>
    /// <param name="error">探测失败的错误</param>
    /// <returns>是配置错误为真</returns>
    private static bool IsConfigurationError(Error error) => error.Code is ObjectStorageErrors.ProbeDenied or ObjectStorageErrors.BlobNotFound;

    /// <summary>
    /// 状态名
    /// </summary>
    /// <param name="state">条件写入的状态</param>
    /// <returns>健康条目里用的英文状态名</returns>
    private static string Describe(GateState state) => state switch
    {
        GateState.Confirmed => "confirmed",
        GateState.Unsupported => "unsupported",
        GateState.Disabled => "disabled",
        // 尚未确认
        _ => "unconfirmed",
    };

    /// <summary>
    /// 按当前状态拒绝或放行（在锁内调用）
    /// </summary>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>放行为 <see langword="null"/>；否则为拒绝的错误</returns>
    private Error? Refusal(ContainerName container, BlobKey key) => _state switch
    {
        GateState.Confirmed => null,
        // 选项关掉了条件写入：没有原子保证，一律拒绝
        GateState.Disabled => Error.Unavailable(ObjectStorageErrors.ConditionalWriteUnavailable, ObjectStorageMessages.ConditionalWriteDisabled, MessageArguments.Of(("container", container.Value), ("key", key.Value))),
        // 服务不认条件写入：返回探明时记下的错误
        GateState.Unsupported => _error,
        // 尚未确认：拒绝并带上最近一次探测失败的错误码，等探明之后再写
        _ => Error.Unavailable(ObjectStorageErrors.ConditionalWriteUnconfirmed, ObjectStorageMessages.ConditionalWriteUnconfirmed, MessageArguments.Of(("container", container.Value), ("key", key.Value), ("reason", _error?.Code ?? "not probed yet"))),
    };

    /// <summary>
    /// 共用的探测：有正在进行的就返回它，没有就起一个
    /// </summary>
    /// <returns>探测的任务，结果就是这次的结论</returns>
    private Task<Result> ProbeShared()
    {
        // 查与起在同一把锁内，同一时刻只有一个探测
        lock (_sync)
        {
            return _inflight ?? StartProbeLocked();
        }
    }

    /// <summary>
    /// 起一个探测（在锁内调用）
    /// </summary>
    /// <remarks>
    /// 在线程池上执行：探测结束时要回到锁里记结论，不能在持锁的线程上同步跑完
    /// </remarks>
    /// <returns>刚起的探测任务，同时记为正在进行的探测</returns>
    private Task<Result> StartProbeLocked()
    {
        var probe = Task.Run(ProbeAndRecordAsync, CancellationToken.None);
        _inflight = probe;
        return probe;
    }

    /// <summary>
    /// 探一次并记下结论，不抛出
    /// </summary>
    /// <returns>探测的结论；正在停止时为存储不可用的错误</returns>
    private async Task<Result> ProbeAndRecordAsync()
    {
        Result outcome;
        // 发起分片上传有了应答时，应答里的上传标识是否可用；没走到发起为 null（ADR-0317）
        bool? uploadIdUsable = null;
        try
        {
            // 探测用停止信号作取消令牌，超时由探测自己计
            outcome = await S3ConditionalWriteProbe.RunAsync(_client, _options, _multipart, _clock, ReportProbeFailure, usable => uploadIdUsable = usable, _stopping.Token).ConfigureAwait(false);
            // 探测成功：下次再抛出同一种异常时重新记 Warning
            if (outcome.IsSuccess)
            {
                _lastProbeFailure = null;
            }
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            // 停止或释放中（客户端可能已释放）：这次的结论没有意义，不改状态
            lock (_sync)
            {
                _inflight = null;
            }

            return Error.Unavailable(ObjectStorageErrors.StoreUnavailable, ObjectStorageMessages.StoreUnavailable, MessageArguments.Of(("reason", "The store is stopping.")));
        }
        catch (Exception exception)
        {
            // 探测没有归类的异常（客户端的意外错误）：按连不上记为尚未确认，健康项与日志都报告它，后台照常重试
            LogProbeCrashed(_logger, exception, _store, _options.HealthBucket);
            var type = exception.GetType();
            outcome = Error.Unavailable(ObjectStorageErrors.StoreUnavailable, ObjectStorageMessages.StoreUnavailable, MessageArguments.Of(("reason", type.FullName ?? type.Name)));
        }

        Record(outcome, uploadIdUsable);
        return outcome;
    }

    /// <summary>
    /// 记下探测抛出的异常
    /// </summary>
    /// <remarks>
    /// 后台按周期重试：同一种失败只记一次 Warning，持续时记 Debug，否则每次重试一条带堆栈的 Warning 会淹没日志
    /// </remarks>
    /// <param name="operation">抛出异常的是哪一步请求</param>
    /// <param name="exception">异常</param>
    private void ReportProbeFailure(string operation, Exception exception)
    {
        var failure = exception.GetType();
        // 与上一次是同一种失败：只记 Debug
        if (failure == _lastProbeFailure)
        {
            LogProbeStillFailing(_logger, exception, _store, operation);
        }
        else
        {
            // 换了一种失败：记一次 Warning
            LogProbeFailed(_logger, exception, _store, operation);
        }

        _lastProbeFailure = failure;
    }

    /// <summary>
    /// 记下一次探测的结论
    /// </summary>
    /// <remarks>
    /// 只在尚未确认时改变状态：通过 → 已确认，不认 → 不认，其余仍是尚未确认、记下错误；状态或错误码变化时记日志（启动或建实例那次探测的配置错误除外，调用方以失败报告它）。<paramref name="uploadIdUsable"/> 为假时缺上传标识的连续与累计次数各加一，累计到上限即不再探测、记一条 Error 日志；为真时连续次数清零；为 <see langword="null"/>（没走到发起）不动（ADR-0317）
    /// </remarks>
    /// <param name="outcome">这次探测的结论</param>
    /// <param name="uploadIdUsable">发起的应答里上传标识是否可用；没走到发起为 <see langword="null"/></param>
    private void Record(Result outcome, bool? uploadIdUsable)
    {
        GateState previous;
        GateState current;
        string? previousCode;
        Error? error;
        bool started;
        var abandonedNow = false;
        // 第一步：锁内记下结论并改状态，同时留下改之前的样子供后面比较
        lock (_sync)
        {
            previous = _state;
            previousCode = _error?.Code;
            started = _started;
            _inflight = null;
            _lastAttemptEnded = _clock.GetUtcNow();
            if (_state is GateState.Unconfirmed)
            {
                // 状态机：已确认与不认是终态（服务的能力不会在运行中改变），只从尚未确认迁出
                if (outcome.Error is not { } failure)
                {
                    // 探测通过：尚未确认 → 已确认，清掉之前的错误
                    _state = GateState.Confirmed;
                    _error = null;
                }
                else if (failure.Code == ObjectStorageErrors.ConditionalWriteUnavailable)
                {
                    // 服务不认条件写入：尚未确认 → 不认
                    _state = GateState.Unsupported;
                    _error = failure;
                }
                else
                {
                    // 其余失败：停在尚未确认，只更新错误
                    _error = failure;
                }
            }

            // 发起的应答缺上传标识：服务可能已经建了上传，探测没有标识、放弃不了它。连续次数定退避，
            // 累计次数定上限——中间夹着正常的应答也照样累计，留下的上传才有界（ADR-0317）
            if (uploadIdUsable is true)
            {
                _uploadIdMissingStreak = 0;
            }
            else if (uploadIdUsable is false)
            {
                // 又一次缺上传标识：连续与累计都加一
                _uploadIdMissingStreak++;
                _uploadIdMissingTotal++;
                // 累计到上限且仍未确认：不再探测，只在这一次记下要报告
                if (_uploadIdMissingTotal >= UploadIdMissingLimit && _state is GateState.Unconfirmed && !_abandoned)
                {
                    _abandoned = true;
                    abandonedNow = true;
                }
            }

            current = _state;
            error = _error;
        }

        // 第二步：在锁外按变化记日志；第一次探测就通过的不记，没有变化的也不记
        switch (current)
        {
            case GateState.Confirmed when previous is GateState.Unconfirmed && previousCode is not null:
                LogConfirmed(_logger, _store, _options.HealthBucket);
                break;
            case GateState.Unsupported when previous is GateState.Unconfirmed && error is not null:
                LogUnsupported(_logger, _store, error.Code, error.Message);
                break;
            case GateState.Unconfirmed when error is not null && !string.Equals(previousCode, error.Code, StringComparison.Ordinal):
                // 只在原因变化时记：稳定的失败（一直连不上）不随每次重试刷屏；
                // 配置错误在启动放行之前由调用方以启动失败报告，放行之后才记，而且是要人处理的 Error
                if (!IsConfigurationError(error))
                {
                    LogUnconfirmed(_logger, _store, error.Code, error.Message);
                }
                else if (started)
                {
                    // 启动放行之后才出现的配置错误：要人处理，记 Error
                    LogMisconfigured(_logger, _store, error.Code, error.Message);
                }

                break;
        }

        // 刚刚到达次数上限：记一次 Error，之后不会再有
        if (abandonedNow)
        {
            LogAbandoned(_logger, _store, UploadIdMissingLimit, _options.HealthBucket);
        }

        // 记完日志再宣告终态：等终态的一方（测试、停止流程）看到的日志已经完整
        if (current != previous)
        {
            _settled.TrySetResult();
        }
    }

    /// <summary>
    /// 后台重试：按退避等待，再共用探测，直到有了终态、停止或不再探测
    /// </summary>
    /// <remarks>
    /// 连不上时每次探测之后间隔加倍，上限是健康探测间隔；发起的应答缺上传标识时改按 <see cref="UploadIdMissingDelay"/>，从上一次探测结束起算（ADR-0317）
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    private async Task RetryAsync(CancellationToken stopping)
    {
        var delay = _firstDelay;
        // 每一轮：算间隔、等待、再探一次，直到有结论或停止
        while (true)
        {
            TimeSpan next;
            // 锁内判断还要不要继续，并取这一轮的间隔
            lock (_sync)
            {
                // 有了终态、已停止或不再探测：后台重试到此结束
                if (_state is not GateState.Unconfirmed || _stopped || _abandoned)
                {
                    return;
                }

                // 缺上传标识时按它自己的退避等剩下的时间，其余情况按连不上的退避
                next = _uploadIdMissingStreak > 0 ? UploadIdMissingRemainingLocked() : delay;
            }

            // 先排定计时器再报告排定：测试推进假时钟时计时器已经在等，不会错过
            var wait = Task.Delay(next, _clock, stopping);
            MarkScheduled(next);
            try
            {
                await wait.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 等待期间收到停止信号
                return;
            }

            Task<Result> probe;
            lock (_sync)
            {
                // 期间写入的就地探测可能已经有了终态；已停止或不再探测则不再探
                if (_state is not GateState.Unconfirmed || _stopped || _abandoned)
                {
                    return;
                }

                // 期间写入的就地探测（只在没有缺上传标识时才会有）可能刚拿到缺上传标识的应答：
                // 退避从那次探测结束起算，没满就回到开头等剩下的，不紧接着再发一次（ADR-0317）
                if (_inflight is null && UploadIdMissingRemainingLocked() > TimeSpan.Zero)
                {
                    continue;
                }

                // 已有写入触发的探测就一起等它，没有才起一个
                probe = _inflight ?? StartProbeLocked();
            }

            await probe.ConfigureAwait(false);
            // 探完再看状态，决定是否还要下一轮
            lock (_sync)
            {
                // 有了终态、已停止或不再探测：后台重试到此结束
                if (_state is not GateState.Unconfirmed || _stopped || _abandoned)
                {
                    return;
                }
            }

            // 退避：每次加倍，上限是健康探测间隔——长时间连不上时与健康项同一节奏，有界
            var doubled = delay * 2;
            delay = doubled < _options.HealthProbeInterval ? doubled : _options.HealthProbeInterval;
        }
    }

    /// <summary>
    /// 发起的应答连续缺上传标识 <paramref name="streak"/> 次之后，下一次探测要等多久
    /// </summary>
    /// <remarks>
    /// 健康探测间隔 × 2^(<paramref name="streak"/> − 1)，最长 <see cref="UploadIdMissingRetryDelayLimit"/>；健康探测间隔比它长时每次都取健康探测间隔。起点是连不上时退避的上限，不比连不上时重试得快（ADR-0317）
    /// </remarks>
    /// <param name="streak">连续缺上传标识的次数，从 1 起</param>
    /// <returns>下一次探测之前的间隔</returns>
    private TimeSpan UploadIdMissingDelay(int streak)
    {
        var interval = _options.HealthProbeInterval;
        // 健康探测间隔本来就比上限长：不再加倍，直接用它
        if (interval >= UploadIdMissingRetryDelayLimit)
        {
            return interval;
        }

        // 到上限即停：倍增只发生在不到 1 小时的值上，不会溢出
        var delay = interval;
        for (var count = 1; count < streak && delay < UploadIdMissingRetryDelayLimit; count++)
        {
            delay *= 2;
        }

        return delay < UploadIdMissingRetryDelayLimit ? delay : UploadIdMissingRetryDelayLimit;
    }

    /// <summary>
    /// 缺上传标识的退避还剩多久（在锁内调用）
    /// </summary>
    /// <remarks>
    /// 从上一次探测结束起算；连续次数为 0、还没探过或已经等满时为 0
    /// </remarks>
    /// <returns>还要等的时间；不必等时为 0</returns>
    private TimeSpan UploadIdMissingRemainingLocked()
    {
        // 没有缺上传标识，或还没探过：不用等
        if (_uploadIdMissingStreak == 0 || _lastAttemptEnded is not { } ended)
        {
            return TimeSpan.Zero;
        }

        // 该等的总时间减去上次探测结束到现在过去的时间
        var remaining = UploadIdMissingDelay(_uploadIdMissingStreak) - (_clock.GetUtcNow() - ended);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>
    /// 记下又排定了一次后台重试，唤醒等到这一次的测试钩子
    /// </summary>
    /// <param name="delay">这次排定的间隔</param>
    private void MarkScheduled(TimeSpan delay)
    {
        List<TaskCompletionSource> ready = [];
        // 锁内记下间隔并挑出已满足的等待者，到锁外再唤醒它们
        lock (_sync)
        {
            _scheduledCount++;
            // 只留最近的一批：满了先丢最早的
            if (_scheduledDelays.Count == ScheduledDelayHistory)
            {
                _scheduledDelays.Dequeue();
            }

            _scheduledDelays.Enqueue(delay);
            // 从后往前找，边找边删不会漏掉
            for (var index = _scheduledWaiters.Count - 1; index >= 0; index--)
            {
                // 等的次数已经到了
                if (_scheduledWaiters[index].Count <= _scheduledCount)
                {
                    ready.Add(_scheduledWaiters[index].Signal);
                    _scheduledWaiters.RemoveAt(index);
                }
            }
        }

        foreach (var signal in ready)
        {
            signal.TrySetResult();
        }
    }

    /// <summary>
    /// 条件写入尚未确认（或原因变了）
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="store">存储名</param>
    /// <param name="code">失败的错误码</param>
    /// <param name="message">失败的说明</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Conditional writes of S3 store '{Store}' are not confirmed yet ({Code}: {Message}); writes without overwrite are refused until a probe succeeds, retrying in the background.")]
    private static partial void LogUnconfirmed(ILogger logger, string store, string code, string message);

    /// <summary>
    /// 启动之后的探测被拒绝或探测桶不存在（或原因变了）
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="store">存储名</param>
    /// <param name="code">失败的错误码</param>
    /// <param name="message">失败的说明</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The conditional write probe of S3 store '{Store}' failed because of its configuration ({Code}: {Message}); writes without overwrite are refused. Grant the credentials access to the probe key or create the probe bucket; the probe keeps retrying in the background.")]
    private static partial void LogMisconfigured(ILogger logger, string store, string code, string message);

    /// <summary>
    /// 重试后确认了条件写入
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="store">存储名</param>
    /// <param name="bucket">探测用的桶</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Conditional writes of S3 store '{Store}' are confirmed in bucket '{Bucket}'; writes without overwrite are accepted.")]
    private static partial void LogConfirmed(ILogger logger, string store, string? bucket);

    /// <summary>
    /// 启动之后才探明服务不认条件写入
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="store">存储名</param>
    /// <param name="code">失败的错误码</param>
    /// <param name="message">失败的说明</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The service behind S3 store '{Store}' ignores conditional writes ({Code}: {Message}); writes without overwrite are refused. Use a service that honours 'If-None-Match: *', or set 'ConditionalWrites' to 'false' and restart.")]
    private static partial void LogUnsupported(ILogger logger, string store, string code, string message);

    /// <summary>
    /// 发起分片上传的应答缺上传标识到了次数上限，不再探测
    /// </summary>
    /// <remarks>
    /// 只记一次：之后不再探测，不会再有这条
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="store">存储名</param>
    /// <param name="count">缺上传标识的应答累计次数</param>
    /// <param name="bucket">探测用的桶</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The conditional write probe of S3 store '{Store}' got {Count} answers to CreateMultipartUpload without a usable upload ID and stops probing; writes without overwrite are refused until the store is restarted. Each of those answers may have left an incomplete multipart upload in bucket '{Bucket}' that cannot be aborted: fix the service or the proxy in front of it, and let a lifecycle rule abort incomplete multipart uploads.")]
    private static partial void LogAbandoned(ILogger logger, string store, int count, string? bucket);

    /// <summary>
    /// 探测抛出了没有归类的异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="store">存储名</param>
    /// <param name="bucket">探测用的桶</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The conditional write probe of S3 store '{Store}' in bucket '{Bucket}' failed unexpectedly.")]
    private static partial void LogProbeCrashed(ILogger logger, Exception exception, string store, string? bucket);

    /// <summary>
    /// 探测抛出（这一种失败第一次）
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="store">存储名</param>
    /// <param name="operation">失败的是哪一步请求</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The conditional write probe of store '{Store}' failed at {Operation}.")]
    private static partial void LogProbeFailed(ILogger logger, Exception exception, string store, string operation);

    /// <summary>
    /// 探测持续抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="store">存储名</param>
    /// <param name="operation">失败的是哪一步请求</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "The conditional write probe of store '{Store}' still fails at {Operation}.")]
    private static partial void LogProbeStillFailing(ILogger logger, Exception exception, string store, string operation);
}
