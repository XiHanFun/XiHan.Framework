// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace KubernetesApp.Heartbeat;

/// <summary>
/// 每 10 秒一次的心跳作业
/// </summary>
/// <remarks>
/// <c>LeaderOnly</c>（默认）让它只在持有租约的 Pod 上按计划运行
/// </remarks>
/// <param name="counter">心跳计数</param>
/// <param name="logger">日志</param>
public sealed partial class HeartbeatJob(HeartbeatCounter counter, ILogger<HeartbeatJob> logger) : IJob
{
    /// <inheritdoc />
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        var tick = counter.Increment();
        var pod = Environment.MachineName;
        LogHeartbeat(logger, tick, run.Id, pod);
        return ValueTask.FromResult(Result.Success());
    }

    /// <summary>
    /// 一次心跳
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="tick">这是第几次心跳</param>
    /// <param name="runId">这次作业运行的 ID</param>
    /// <param name="pod">所在机器名，在 Kubernetes 里即 Pod 名</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Heartbeat {Tick} (run {RunId}) on {Pod}.")]
    private static partial void LogHeartbeat(ILogger logger, long tick, string runId, string pod);
}
