// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Engine;

namespace XiHan.Framework.Workflow.Database.Polling;

/// <summary>
/// 到期书签的轮询循环（单例）
/// </summary>
/// <remarks>
/// 按 <see cref="DatabaseWorkflowOptions.PollInterval"/> 定时，每个周期先经 <see cref="PollerLeadership"/> 拿或续领导权，只有持有时才调用 <see cref="DueBookmarkPoller.RunCycleAsync"/>（覆盖平台与每个启用的租户分区，到了维护周期再按保留期清理）。应用不在服务状态（启动中、排空中）的周期不拿也不续领导权，持有就立即释放：排空开始后最多一个轮询周期，另一个在服务的实例就能接手，不用等本节点的特性停止或租约到期。领导权是全局一份：平台库里的租约行 <see cref="PollerLeadership.Resource"/>，领导节点逐个分区轮询。不用 <see cref="DueBookmarkPoller.StartAsync"/> 的内置循环，领导权判定才能插在每个周期之前。
/// 本节点没有 <see cref="NodeRoles.Worker"/> 角色时不起循环，周期什么也不做，从不拿轮询领导权（ADR-0370）
/// </remarks>
internal sealed partial class DueBookmarkPollingLoop : IDisposable
{
    /// <summary>
    /// 轮询器
    /// </summary>
    private readonly DueBookmarkPoller _poller;

    /// <summary>
    /// 领导权
    /// </summary>
    private readonly PollerLeadership _leadership;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly DatabaseWorkflowOptions _options;

    /// <summary>
    /// 应用：每个周期先看它是否在服务状态，启动时看本节点角色
    /// </summary>
    private readonly App _app;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 同一时刻只有一个周期在跑（循环的刻度与手动调用互斥）：领导权对象不做并发保护
    /// </summary>
    private readonly SemaphoreSlim _cycle = new(1, 1);

    /// <summary>
    /// 按轮询间隔执行周期的后台循环
    /// </summary>
    private readonly BackgroundLoop _loop;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="poller">到期书签轮询器</param>
    /// <param name="leadership">轮询的领导权</param>
    /// <param name="options">数据库工作流选项，取其中的轮询间隔与每批条数</param>
    /// <param name="app">应用，从它看服务状态与本节点角色</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    public DueBookmarkPollingLoop(DueBookmarkPoller poller, PollerLeadership leadership, DatabaseWorkflowOptions options, App app, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _poller = poller ?? throw new ArgumentNullException(nameof(poller));
        _leadership = leadership ?? throw new ArgumentNullException(nameof(leadership));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        ArgumentNullException.ThrowIfNull(clock);
        _logger = loggerFactory.CreateLogger<DueBookmarkPollingLoop>();
        _loop = BackgroundLoop.Periodic("workflow.database.bookmarks", _options.PollInterval, async stopping => await RunCycleAsync(stopping).ConfigureAwait(false), clock, loggerFactory);
    }

    /// <summary>
    /// 是否在循环
    /// </summary>
    public bool IsRunning => _loop.IsRunning;

    /// <summary>
    /// 本节点当前是否持有轮询领导权
    /// </summary>
    public bool IsLeader => _leadership.IsLeader;

    /// <summary>
    /// 启动循环
    /// </summary>
    /// <remarks>
    /// 已在跑时什么也不做；本节点没有 <see cref="NodeRoles.Worker"/> 角色时不起循环，记一条 Information
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // 到期书签的推进是后台工作：只在 worker 节点上轮询，其余节点不进领导权的竞争
        if (!_app.NodeRoles.Has(NodeRoles.Worker))
        {
            LogNotWorker(_logger);
            return Task.CompletedTask;
        }

        _loop.Start();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止：不再开始新的周期，等进行中的一次结束，然后释放领导权
    /// </summary>
    /// <remarks>
    /// 只在 <paramref name="cancellationToken"/> 内等；没在循环时什么也不做
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 循环没在跑：没有要停的
        if (!_loop.IsRunning)
        {
            return;
        }

        await _loop.StopAsync(cancellationToken).ConfigureAwait(false);

        // 与手动调用的周期互斥：领导权对象不做并发保护
        await _cycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _leadership.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 释放领导权出错也要放开周期的互斥
            _cycle.Release();
        }
    }

    /// <summary>
    /// 执行一个周期：拿或续领导权并轮询，不在服务状态时释放领导权
    /// </summary>
    /// <remarks>
    /// 应用在服务状态时拿或续领导权，持有时轮询一次；不在服务状态时释放领导权（没持有时什么也不做）。本节点没有 <see cref="NodeRoles.Worker"/> 角色时直接返回 0、不碰领导权。循环的每个刻度调用它；测试推进注入的时钟后调用一次即可断言，不必等计时器。与循环互斥。返回成功恢复的书签数
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功恢复的书签数；没有轮询的周期为 0</returns>
    public async ValueTask<int> RunCycleAsync(CancellationToken cancellationToken)
    {
        // 没有 worker 角色的节点从不参与：手动调用的周期同样什么也不做，也就从不持有轮询领导权
        if (!_app.NodeRoles.Has(NodeRoles.Worker))
        {
            return 0;
        }

        await _cycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 不在服务状态（启动中、排空中）的周期本来就不轮询，领导权不拿也不续，持有就立即释放：
            // 排空要等依赖本特性的特性逐个停完（在途调用、各自的停止超时），这期间续着领导权，在服务的另一个实例就一直拿不到，
            // 到期的书签停在原地；释放后它下一个周期就接手。没持有时释放什么也不做
            if (!_app.State.IsServing())
            {
                await _leadership.ReleaseAsync(cancellationToken).ConfigureAwait(false);
                return 0;
            }

            // 没拿到领导权就跳过本周期：多节点部署只有一个节点在轮询
            if (!await _leadership.TryHoldAsync(cancellationToken).ConfigureAwait(false))
            {
                return 0;
            }

            return await _poller.RunCycleAsync(_options.BatchSize, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 不论这个周期结果如何都放开互斥，下一个周期才进得来
            _cycle.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _loop.Dispose();
        _cycle.Dispose();
    }

    /// <summary>
    /// 本节点没有 worker 角色，不起轮询循环
    /// </summary>
    /// <param name="logger">日志</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "This node does not have the 'worker' role; due workflow bookmarks are not polled here and the poller leadership is never taken.")]
    private static partial void LogNotWorker(ILogger logger);
}
