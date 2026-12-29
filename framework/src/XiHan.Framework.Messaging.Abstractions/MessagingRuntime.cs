// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions;

/// <summary>
/// 消息运行时
/// </summary>
/// <remarks>
/// 启动时让代理消费全部订阅（主题加方式）并把投递交给 <see cref="MessageDispatcher"/>，停止时等待进行中的投递结束。本节点没有 <see cref="NodeRoles.Worker"/> 角色时代理照常启动（发布要用它），只是不交给它任何订阅，本节点不消费消息（RFC-0009「投递」，ADR-0370）
/// </remarks>
/// <param name="broker">消息代理，执行消费的启动与停止</param>
/// <param name="dispatcher">派发器，代理的每次投递交给它</param>
/// <param name="subscriptions">订阅表，创建运行时即冻结</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class MessagingRuntime(IMessageBroker broker, MessageDispatcher dispatcher, MessageSubscriptions subscriptions)
{
    /// <summary>
    /// 按本节点角色创建
    /// </summary>
    /// <remarks>
    /// 容器里登记了 <see cref="NodeRoles"/>（内核构建应用时总会登记）时由容器选用；没有 <see cref="NodeRoles.Worker"/> 角色的节点启动时不交出订阅
    /// </remarks>
    /// <param name="broker">消息代理</param>
    /// <param name="dispatcher">派发器</param>
    /// <param name="subscriptions">订阅表</param>
    /// <param name="roles">本节点角色</param>
    [ApiLevel(Stability.Preview, "5.0")]
    public MessagingRuntime(IMessageBroker broker, MessageDispatcher dispatcher, MessageSubscriptions subscriptions, NodeRoles roles)
        : this(broker, dispatcher, subscriptions)
        => _roles = roles ?? throw new ArgumentNullException(nameof(roles));

    /// <summary>
    /// 本节点角色
    /// </summary>
    /// <remarks>
    /// 不经容器、用三个参数的构造创建时是全部角色，照旧消费全部订阅
    /// </remarks>
    private readonly NodeRoles _roles = NodeRoles.All;

    /// <summary>
    /// 消息代理
    /// </summary>
    /// <remarks>
    /// 启动与停止消费由它执行
    /// </remarks>
    private readonly IMessageBroker _broker = broker ?? throw new ArgumentNullException(nameof(broker));

    /// <summary>
    /// 派发器
    /// </summary>
    /// <remarks>
    /// 代理的每次投递交给它
    /// </remarks>
    private readonly MessageDispatcher _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

    /// <summary>
    /// 订阅表
    /// </summary>
    /// <remarks>
    /// 决定要消费哪些主题
    /// </remarks>
    private readonly MessageSubscriptions _subscriptions = (subscriptions ?? throw new ArgumentNullException(nameof(subscriptions))).Frozen();

    /// <summary>
    /// 是否已启动
    /// </summary>
    public bool IsRunning { get; private set; }

    /// <summary>
    /// 启动消费
    /// </summary>
    /// <remarks>
    /// 本节点没有 <see cref="NodeRoles.Worker"/> 角色时交给代理的订阅为空：代理照常连接、可以发布，不消费任何主题
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // 已经在消费：重复启动什么都不做
        if (IsRunning)
        {
            return;
        }

        // 订阅表照常冻结、派发器照常可用（CloudEvents 入站在请求内派发不经代理）；只是不让代理消费，消息留给有 worker 角色的节点
        var consumed = _roles.Has(NodeRoles.Worker) ? _subscriptions.All.ToList() : [];
        await _broker.StartAsync(consumed, _dispatcher.DispatchAsync, cancellationToken).ConfigureAwait(false);
        IsRunning = true;
    }

    /// <summary>
    /// 停止消费
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 没有启动过或已经停止：不再停一次
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        await _broker.StopAsync(cancellationToken).ConfigureAwait(false);
    }
}
