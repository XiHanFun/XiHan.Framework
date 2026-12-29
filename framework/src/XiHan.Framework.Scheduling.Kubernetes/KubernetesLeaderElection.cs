// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Leadership;
using XiHan.Framework.Scheduling.Kubernetes.Leases;

namespace XiHan.Framework.Scheduling.Kubernetes;

/// <summary>
/// 以 Kubernetes Lease 实现的领导选举
/// </summary>
/// <remarks>
/// Lease 不存在就创建，持有者为空或 <c>renewTime + leaseDurationSeconds</c> 已过就接管（交接次数加一），否则返回被占用；并发竞争由 resourceVersion 裁决。存活时间按秒向上取整写进 Lease，本地判定仍用精确值。
/// 获取、续约与释放时 API Server 不可达、超时或返回失败状态，按 Lease 名与原因记日志：同一原因第一次记 Warning、持续时记 Debug，重新作答时记 Information（ADR-0378）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class KubernetesLeaderElection : ILeaderElection
{
    /// <summary>
    /// 客户端
    /// </summary>
    private readonly KubernetesLeaseClient _client;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly KubernetesSchedulingOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 本实例的持有者标识
    /// </summary>
    private readonly string _holder;

    /// <summary>
    /// API Server 请求失败与恢复的日志，本实例取得的租约共用
    /// </summary>
    private readonly LeaseFailureLog _failures;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="client">Lease 客户端</param>
    /// <param name="options">Kubernetes 选项，取其中的 Lease 名与持有者标识</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    public KubernetesLeaderElection(KubernetesLeaseClient client, KubernetesSchedulingOptions options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = loggerFactory.CreateLogger<KubernetesLeaderElection>();
        _holder = options.ResolveHolder();
        _failures = new LeaseFailureLog(_logger);
    }

    /// <summary>
    /// 本实例的持有者标识
    /// </summary>
    public string Holder => _holder;

    /// <inheritdoc />
    public async ValueTask<Result<LeaderLease>> TryAcquireAsync(JobName resource, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        if (timeToLive <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeToLive), timeToLive, "The time to live must be positive.");
        }

        var name = _options.LeaseNameFor(resource);
        var acquired = await AcquireAsync(name, resource, timeToLive, cancellationToken).ConfigureAwait(false);
        _failures.Report(name, LeaseFailureLog.Acquire, acquired.Error);
        // 拿到才记日志；没拿到的原因由上面的失败日志处理
        if (acquired.IsSuccess)
        {
            LogAcquired(_logger, name, _holder);
        }

        return acquired;
    }

    /// <summary>
    /// 读取 Lease 后创建或接管
    /// </summary>
    /// <param name="name">Lease 名</param>
    /// <param name="resource">资源名，写进错误与租约</param>
    /// <param name="timeToLive">存活时间，向上取整到秒写进 Lease</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>拿到的租约；被占用或 API Server 不可达时为对应的错误</returns>
    private async ValueTask<Result<LeaderLease>> AcquireAsync(string name, JobName resource, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var seconds = (int)Math.Ceiling(timeToLive.TotalSeconds);
        var existing = await _client.GetAsync(name, cancellationToken).ConfigureAwait(false);
        // Lease 读不到：无从判断有没有人持有，直接失败
        if (!existing.TryGetValue(out var maybe))
        {
            return existing.Error!;
        }

        Result<LeaseDocument> written;
        if (!maybe.TryGetValue(out var current))
        {
            // 不存在：创建就是获取；并发创建只有一个成功，其余 409
            written = await _client.CreateAsync(new LeaseDocument
            {
                Metadata = new LeaseMetadata { Name = name, Namespace = _client.Namespace },
                Spec = new LeaseSpec { HolderIdentity = _holder, LeaseDurationSeconds = seconds, AcquireTime = MicroTime.Format(now), RenewTime = MicroTime.Format(now), LeaseTransitions = 0 },
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // 有持有者且未过期（含自己：不可重入）→ 被占用；否则带版本接管
            var renewedAt = MicroTime.Parse(current.Spec.RenewTime);
            var expired = string.IsNullOrEmpty(current.Spec.HolderIdentity)
                || renewedAt is null
                || renewedAt.Value + TimeSpan.FromSeconds(current.Spec.LeaseDurationSeconds ?? 0) <= now;
            if (!expired)
            {
                return Error.Conflict(SchedulingErrors.LeaseHeld, SchedulingMessages.LeaseHeld, MessageArguments.Of(("resource", resource.Value)));
            }

            var takeover = KubernetesLeaderLease.Clone(current);
            takeover.Spec.HolderIdentity = _holder;
            takeover.Spec.LeaseDurationSeconds = seconds;
            takeover.Spec.AcquireTime = MicroTime.Format(now);
            takeover.Spec.RenewTime = MicroTime.Format(now);
            takeover.Spec.LeaseTransitions = (current.Spec.LeaseTransitions ?? 0) + 1;
            written = await _client.ReplaceAsync(takeover, cancellationToken).ConfigureAwait(false);
        }

        // 没写成：中途被别人抢先为被占用，其余为不可达
        if (!written.TryGetValue(out var document))
        {
            return written.Error!;
        }

        return Result.Success<LeaderLease>(new KubernetesLeaderLease(_client, _clock, resource, _holder, timeToLive, document, _failures));
    }

    /// <summary>
    /// 取得租约
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="lease">Lease 名</param>
    /// <param name="holder">持有者标识</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Acquired Kubernetes lease '{Lease}' as '{Holder}'.")]
    private static partial void LogAcquired(ILogger logger, string lease, string holder);
}
