// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Leadership;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;

namespace XiHan.Framework.Scheduling.Database.Leadership;

/// <summary>
/// 以租约行实现的领导选举（单例）
/// </summary>
/// <remarks>
/// 资源名对应一行，行不存在就插入，过期就带并发戳接管，否则返回被占用；持有者是本节点的 ID（<see cref="SchedulerOptions.NodeId"/>），每次获取另带随机令牌，旧租约对象在释放或被接管后失效。存储不可达 → <see cref="SchedulingErrors.LeaseUnavailable"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class DatabaseLeaderElection : ILeaderElection
{
    /// <summary>
    /// 租约行操作
    /// </summary>
    private readonly LeaseRows _rows;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 本节点的持有者标识
    /// </summary>
    private readonly string _holder;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="app">应用，读写租约行经它的调用管道</param>
    /// <param name="options">调度选项，取其中的节点 ID 作为持有者标识</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    public DatabaseLeaderElection(IServiceProvider services, App app, SchedulerOptions options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger<DatabaseLeaderElection>();
        _rows = new LeaseRows(services, app, clock, _logger);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _holder = options.NodeId;
    }

    /// <summary>
    /// 本节点的持有者标识
    /// </summary>
    public string Holder => _holder;

    /// <inheritdoc />
    public async ValueTask<Result<LeaderLease>> TryAcquireAsync(JobName resource, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        if (timeToLive <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeToLive), timeToLive, "The time to live must be positive.");
        }

        // 每次获取用新令牌：续约与释放凭令牌认领，同一节点的旧租约动不了新租约
        var token = Guid.NewGuid().ToString("N");
        var attempt = await _rows.TryAcquireAsync(resource.Value, _holder, token, timeToLive, cancellationToken).ConfigureAwait(false);
        if (!attempt.TryGetValue(out var expiresAt))
        {
            // 跨节点同时插入同一行时唯一约束以异常出现，内核把它转成 Unexpected：当作被占用，下个周期再试；其余是存储不可达
            return string.Equals(attempt.Error!.Code, KernelErrors.Unexpected, StringComparison.Ordinal) ? Held(resource) : Unavailable(resource, attempt.Error);
        }

        // 租约还在别人手里，或刚被别人抢先：这次没有拿到
        if (!expiresAt.TryGetValue(out var expires))
        {
            return Held(resource);
        }

        LogAcquired(_logger, resource.Value, _holder);
        return Result.Success<LeaderLease>(new DatabaseLeaderLease(_rows, _clock, resource, _holder, token, timeToLive, expires, _logger));
    }

    /// <summary>
    /// 租约被占用
    /// </summary>
    /// <param name="resource">资源名</param>
    /// <returns>租约被占用的冲突错误</returns>
    internal static Error Held(JobName resource)
        => Error.Conflict(SchedulingErrors.LeaseHeld, SchedulingMessages.LeaseHeld, MessageArguments.Of(("resource", resource.Value)));

    /// <summary>
    /// 领导选举的存储不可达：以原错误码为原因、原错误为内部错误
    /// </summary>
    /// <param name="resource">资源名</param>
    /// <param name="cause">原错误</param>
    /// <returns>领导选举不可用的错误</returns>
    internal static Error Unavailable(JobName resource, Error cause)
        => new(SchedulingErrors.LeaseUnavailable, SchedulingMessages.LeaseUnavailable, MessageArguments.Of(("resource", resource.Value), ("reason", cause.Code)), cause);

    /// <summary>
    /// 取得租约
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">资源名</param>
    /// <param name="holder">持有者标识</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Acquired the leader lease row for '{Resource}' as '{Holder}'.")]
    private static partial void LogAcquired(ILogger logger, string resource, string holder);
}
