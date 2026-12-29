// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 让分表写入停在 SqlSugar 置空写库回调的那段时间里
/// </summary>
/// <remarks>
/// SqlSugar 的分表插入先把连接配置上的 <c>AopEvents.DataExecuting</c> 置空，再建内层插入（这时逐列读实体的值），建完才还原。实体读值时看到写入方连接的回调已空，就是进了这段时间：在这里停住，直到测试放行
/// </remarks>
internal sealed class SplitWindowGate : IDisposable
{
    /// <summary>
    /// 停住时等的上限
    /// </summary>
    /// <remarks>
    /// 测试失败也会放行，这只防止写入线程永远挂住
    /// </remarks>
    private static readonly TimeSpan _holdLimit = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 测试放行的信号
    /// </summary>
    private readonly ManualResetEventSlim _released = new();

    /// <summary>
    /// 是否已经停过一次
    /// </summary>
    private int _held;

    /// <summary>
    /// 写入已停在这段时间里的信号
    /// </summary>
    public ManualResetEventSlim Entered { get; } = new();

    /// <summary>
    /// 执行分表写入的连接
    /// </summary>
    public ISqlSugarClient? Writer { get; set; }

    /// <summary>
    /// 实体读值时调用：写入方连接的回调已空时停住
    /// </summary>
    public void OnRead()
    {
        // 只停第一次：还原之后内层插入照常执行
        if (Writer?.CurrentConnectionConfig.AopEvents is { DataExecuting: null } && Interlocked.Exchange(ref _held, 1) == 0)
        {
            Entered.Set();
            _released.Wait(_holdLimit);
        }
    }

    /// <summary>
    /// 放行停住的写入
    /// </summary>
    public void Release() => _released.Set();

    /// <summary>
    /// 释放两个信号
    /// </summary>
    public void Dispose()
    {
        _released.Dispose();
        Entered.Dispose();
    }
}
