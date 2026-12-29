// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Leadership;
using XiHan.Framework.Scheduling.Kubernetes.Leases;

namespace XiHan.Framework.Scheduling.Kubernetes;

/// <summary>
/// 以 Lease 对象承载的租约
/// </summary>
/// <remarks>
/// 续约写 <c>renewTime</c>，释放清空 <c>holderIdentity</c>；每次写都带 resourceVersion，版本过期即视为已被他人接管。请求结果报给取得它的选举的失败日志（ADR-0378）
/// </remarks>
internal sealed class KubernetesLeaderLease : LeaderLease
{
    /// <summary>
    /// 客户端
    /// </summary>
    private readonly KubernetesLeaseClient _client;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 存活时间
    /// </summary>
    private readonly TimeSpan _timeToLive;

    /// <summary>
    /// API Server 请求失败与恢复的日志（与选举共用）
    /// </summary>
    private readonly LeaseFailureLog _failures;

    /// <summary>
    /// 最近一次写入后的 Lease 对象（含 resourceVersion）
    /// </summary>
    private LeaseDocument _document;

    /// <summary>
    /// 是否已释放或已失去
    /// </summary>
    private bool _lost;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="client">Lease 客户端</param>
    /// <param name="clock">时钟</param>
    /// <param name="resource">资源名</param>
    /// <param name="holder">持有者标识</param>
    /// <param name="timeToLive">存活时间，每次续约按它延长</param>
    /// <param name="document">获取时写入后返回的 Lease 对象，续约从它的版本开始</param>
    /// <param name="failures">请求失败与恢复的日志，与选举共用</param>
    public KubernetesLeaderLease(KubernetesLeaseClient client, TimeProvider clock, JobName resource, string holder, TimeSpan timeToLive, LeaseDocument document, LeaseFailureLog failures)
        : base(resource, holder)
    {
        _client = client;
        _clock = clock;
        _timeToLive = timeToLive;
        _document = document;
        _failures = failures;
    }

    /// <inheritdoc />
    public override DateTimeOffset ExpiresAt => (MicroTime.Parse(_document.Spec.RenewTime) ?? DateTimeOffset.MinValue) + _timeToLive;

    /// <inheritdoc />
    public override bool IsHeld => !_lost && _clock.GetUtcNow() < ExpiresAt;

    /// <inheritdoc />
    public override async ValueTask<Result> RenewAsync(CancellationToken cancellationToken)
    {
        // 已释放、已失去或已过期：续不了，只能重新竞选
        if (_lost || !IsHeld)
        {
            return Held();
        }

        // 带着上次写入的 resourceVersion 续约：期间被他人接管会因版本过期得到 409
        var renewed = Clone(_document);
        renewed.Spec.RenewTime = MicroTime.Format(_clock.GetUtcNow());
        var result = await _client.ReplaceAsync(renewed, cancellationToken).ConfigureAwait(false);
        _failures.Report(renewed.Metadata.Name, LeaseFailureLog.Renew, result.Error);
        if (!result.TryGetValue(out var written))
        {
            // 版本过期或对象没了：租约已归别人，从持有转为失去；其余失败在到期前还能再试
            if (string.Equals(result.Error!.Code, SchedulingErrors.LeaseHeld, StringComparison.Ordinal))
            {
                _lost = true;
            }

            return result.Error;
        }

        _document = written;
        return Result.Success();
    }

    /// <inheritdoc />
    public override async ValueTask<Result> ReleaseAsync(CancellationToken cancellationToken)
    {
        // 已释放或已失去：没有可让出的
        if (_lost)
        {
            return Result.Success();
        }

        _lost = true;
        // 清空持有者让他人立即可取；失败（已被接管、不可达）不影响释放语义
        var released = Clone(_document);
        released.Spec.HolderIdentity = string.Empty;
        released.Spec.RenewTime = MicroTime.Format(_clock.GetUtcNow());
        var written = await _client.ReplaceAsync(released, cancellationToken).ConfigureAwait(false);
        _failures.Report(released.Metadata.Name, LeaseFailureLog.Release, written.Error);
        return written.IsSuccess ? Result.Success() : written.Error!;
    }

    /// <summary>
    /// 被占用
    /// </summary>
    /// <returns>租约被占用的冲突错误</returns>
    private Error Held() => Error.Conflict(SchedulingErrors.LeaseHeld, SchedulingMessages.LeaseHeld, MessageArguments.Of(("resource", Resource.Value)));

    /// <summary>
    /// 复制一份文档用于写入
    /// </summary>
    /// <param name="source">要复制的文档</param>
    /// <returns>内容相同的新文档，改它不影响原文档</returns>
    internal static LeaseDocument Clone(LeaseDocument source) => new()
    {
        ApiVersion = source.ApiVersion,
        Kind = source.Kind,
        Metadata = new LeaseMetadata { Name = source.Metadata.Name, Namespace = source.Metadata.Namespace, ResourceVersion = source.Metadata.ResourceVersion },
        Spec = new LeaseSpec
        {
            HolderIdentity = source.Spec.HolderIdentity,
            LeaseDurationSeconds = source.Spec.LeaseDurationSeconds,
            AcquireTime = source.Spec.AcquireTime,
            RenewTime = source.Spec.RenewTime,
            LeaseTransitions = source.Spec.LeaseTransitions,
        },
    };
}
