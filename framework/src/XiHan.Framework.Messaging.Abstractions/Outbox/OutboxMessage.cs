// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Outbox;

/// <summary>
/// 发件箱里的一条消息：与业务数据同事务写入，提交后投递
/// </summary>
/// <remarks>
/// 状态由三个时间决定：<see cref="DispatchedAt"/> 非空为已投递（保留 <see cref="OutboxOptions.DispatchedRetention"/> 后删除），<see cref="DeadLetteredAt"/> 非空为死信（不再投递），都为空时到了 <see cref="NextAttemptAt"/>（为空即已到）才会被取到。
/// 索引 <c>(DispatchedAt, DeadLetteredAt, NextAttemptAt, CreatedAt)</c>：投递循环取「未投递、未进死信、到期」的行在前三列上取范围，还没到期的排期行不被扫过；保留期清理按投递时间范围删除，死信计数落在前两列上（ADR-0366）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
[EntityIndex(nameof(DispatchedAt), nameof(DeadLetteredAt), nameof(NextAttemptAt), nameof(CreatedAt))]
public sealed class OutboxMessage : IEntity<Guid>, IHasCreationTime
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 主题
    /// </summary>
    /// <remarks>
    /// 主题文法限定最长 128 个字符
    /// </remarks>
    [StringLength(128)]
    public string Topic { get; set; } = string.Empty;

    /// <summary>
    /// CloudEvents 结构化 JSON
    /// </summary>
    [SuppressMessage("Performance", "CA1819:属性不应返回数组", Justification = "持久化字段，Provider 直接映射为二进制列。")]
    public byte[] Payload { get; set; } = [];

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// 下一次可以投递的时间
    /// </summary>
    /// <remarks>
    /// 立即发布的行写入时等于创建时间，排期的行等于 <see cref="NotBefore"/>；投递失败后按退避推后，到了这个时间才会再被取到。为 <see langword="null"/> 视为已到（列加在已有数据的表上时旧行为空）
    /// </remarks>
    public DateTimeOffset? NextAttemptAt { get; set; }

    /// <summary>
    /// 开始该投递的时刻
    /// </summary>
    /// <remarks>
    /// 经 <see cref="OutboxScheduler"/> 排期写入的行是 <see cref="Publishing.ScheduledMessage.NotBefore"/> 与写入时刻中较晚的那个，此后不变；立即发布的行为 <see langword="null"/>（列加在已有数据的表上时旧行同样为空）。
    /// 健康项只把到了这个时刻的行算作积压，等待时间从它起算，为空时从创建时间起算（ADR-0366）
    /// </remarks>
    public DateTimeOffset? NotBefore { get; set; }

    /// <summary>
    /// 投递成功时间
    /// </summary>
    /// <remarks>
    /// 未投递为 <see langword="null"/>
    /// </remarks>
    public DateTimeOffset? DispatchedAt { get; set; }

    /// <summary>
    /// 进入死信的时间
    /// </summary>
    /// <remarks>
    /// 尝试次数用尽或载荷无法解码时写入，之后不再投递；行保留供排查，用 <see cref="OutboxDeadLetters.RedriveManyAsync"/> 重投（置空它、把 <see cref="NextAttemptAt"/> 设为现在、<see cref="Attempts"/> 归零）。未进死信为 <see langword="null"/>
    /// </remarks>
    public DateTimeOffset? DeadLetteredAt { get; set; }

    /// <summary>
    /// 已尝试投递次数
    /// </summary>
    public int Attempts { get; set; }

    /// <summary>
    /// 最近一次失败原因
    /// </summary>
    [LongText]
    public string? LastError { get; set; }
}
