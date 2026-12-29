// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 多节点用例的运行记录
/// </summary>
/// <remarks>
/// 每次运行所在的节点、运行 ID 与开始、结束时刻，供断言区间不交叠
/// </remarks>
internal sealed class OverlapLog
{
    /// <summary>
    /// 保护记录的锁
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 记录
    /// </summary>
    private readonly List<(string NodeId, string RunId, DateTimeOffset StartedAt, DateTimeOffset CompletedAt)> _runs = [];

    /// <summary>
    /// 已记录的运行快照
    /// </summary>
    public IReadOnlyList<(string NodeId, string RunId, DateTimeOffset StartedAt, DateTimeOffset CompletedAt)> Runs
    {
        get
        {
            lock (_lock)
            {
                return _runs.ToList();
            }
        }
    }

    /// <summary>
    /// 记录一次已结束的运行
    /// </summary>
    public void Record(string nodeId, string runId, DateTimeOffset startedAt, DateTimeOffset completedAt)
    {
        lock (_lock)
        {
            _runs.Add((nodeId, runId, startedAt, completedAt));
        }
    }
}
