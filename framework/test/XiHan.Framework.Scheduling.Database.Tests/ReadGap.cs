// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 在读完一张表之后插入一段动作，只触发一次
/// </summary>
/// <remarks>
/// 挂在 SqlSugar 的执行完成回调上：读与写之间别的节点先提交的时序由它固定下来，用例不靠并发碰运气
/// </remarks>
/// <param name="table">表名，读这张表的语句执行完就触发</param>
internal sealed class ReadGap(string table)
{
    /// <summary>
    /// 待触发的动作
    /// </summary>
    /// <remarks>
    /// 没有装上或已经触发时为空
    /// </remarks>
    private Func<Task>? _action;

    /// <summary>
    /// 动作是否已经触发并完成
    /// </summary>
    public bool Fired { get; private set; }

    /// <summary>
    /// 装上动作，下一次读这张表之后触发
    /// </summary>
    /// <param name="action">插队的动作，用别的连接写入</param>
    public void Arm(Func<Task> action) => _action = action;

    /// <summary>
    /// 一条语句执行完：读的是这张表就触发动作
    /// </summary>
    /// <param name="sql">执行过的语句</param>
    public void OnExecuted(string sql)
    {
        // 没有待触发的动作，或不是读这张表：照常继续
        if (_action is null || !sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || !sql.Contains(table, StringComparison.Ordinal))
        {
            return;
        }

        // 先取下再执行，动作里的读不会再次触发；回调是同步的，等它提交完才让原来的写入继续
        var action = _action;
        _action = null;
        Task.Run(action).GetAwaiter().GetResult();
        Fired = true;
    }
}
