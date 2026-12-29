// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Schedulers;

/// <summary>
/// 本节点正在进行的一次运行：记录、取消源与任务
/// </summary>
internal sealed class RunningRun
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="record">运行记录</param>
    /// <param name="cancellation">取消源，取消它即取消这次运行</param>
    public RunningRun(JobRunRecord record, CancellationTokenSource cancellation)
    {
        Record = record;
        Cancellation = cancellation;
    }

    /// <summary>
    /// 运行记录
    /// </summary>
    public JobRunRecord Record { get; }

    /// <summary>
    /// 取消源：<c>CancelRunsAsync</c> 或宿主停止时取消
    /// </summary>
    public CancellationTokenSource Cancellation { get; }

    /// <summary>
    /// 请求取消这次运行
    /// </summary>
    /// <remarks>
    /// 作业退出后取消源就释放了，而写回结果与收尾还要一会儿，这期间运行仍在运行表里：来晚的取消什么也不做
    /// </remarks>
    public async Task CancelAsync()
    {
        try
        {
            await Cancellation.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 作业已经退出，没有要取消的了
        }
    }

    /// <summary>
    /// 运行结束后的收尾
    /// </summary>
    /// <remarks>
    /// 间隔触发器写下一次时刻（仍由本节点持有）、本地触发器计数；在运行记录标为完成之前执行，只执行一次
    /// </remarks>
    public Func<DateTimeOffset, ValueTask>? Finish { get; set; }

    /// <summary>
    /// 运行标为完成之后的收尾
    /// </summary>
    /// <remarks>
    /// 间隔触发器放回等待：占用已释放，别的节点抢到它也能开始运行；只执行一次
    /// </remarks>
    public Func<DateTimeOffset, ValueTask>? Release { get; set; }

    /// <summary>
    /// 运行任务
    /// </summary>
    /// <remarks>
    /// 停止时等待它
    /// </remarks>
    public Task Task { get; set; } = Task.CompletedTask;
}
