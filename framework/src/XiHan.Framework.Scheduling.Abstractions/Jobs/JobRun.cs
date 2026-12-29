// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;

namespace XiHan.Framework.Scheduling.Abstractions.Jobs;

/// <summary>
/// 一次运行
/// </summary>
/// <remarks>
/// 成员都经初始化器给出，以后加字段只加属性（ADR-0142、ADR-0148）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record JobRun
{
    /// <summary>
    /// 运行 ID（32 位十六进制），也是本次调用的关联 ID
    /// </summary>
    /// <exception cref="ArgumentException">为空或空白</exception>
    public required string Id
    {
        get;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    }

    /// <summary>
    /// 作业名
    /// </summary>
    public required JobName Name { get; init; }

    /// <summary>
    /// 触发器名
    /// </summary>
    /// <remarks>
    /// 手动触发为 <see langword="null"/>
    /// </remarks>
    public string? TriggerName { get; init; }

    /// <summary>
    /// 计划的运行时刻（手动触发为触发时刻）
    /// </summary>
    public required DateTimeOffset ScheduledAt { get; init; }

    /// <summary>
    /// 触发来源
    /// </summary>
    public required JobTrigger Trigger { get; init; }

    /// <summary>
    /// 传给作业的数据：作业数据 ← 触发器数据 ← 手动触发的数据逐层覆盖
    /// </summary>
    public JsonObject Data
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = [];

    /// <summary>
    /// 第几次尝试
    /// </summary>
    /// <remarks>
    /// 从 1 起，重试一次加一（ADR-0060）
    /// </remarks>
    public int Attempt
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The attempt starts at 1.");
    } = 1;

    /// <summary>
    /// 重试时为首次运行的 ID
    /// </summary>
    /// <remarks>
    /// 首次运行为空
    /// </remarks>
    public string? RetryOf { get; init; }

    /// <summary>
    /// 生成新的运行 ID
    /// </summary>
    /// <returns>32 位小写十六进制的运行 ID，按生成时间大致有序</returns>
    public static string NewId() => Guid.CreateVersion7().ToString("N");

    /// <summary>
    /// 创建一次新运行
    /// </summary>
    /// <remarks>
    /// <c>triggerName</c> 取 <c>null</c>、<c>data</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="name">作业名</param>
    /// <param name="scheduledAt">计划的运行时刻；手动触发为触发时刻</param>
    /// <param name="trigger">触发来源</param>
    /// <returns>首次尝试的运行，带新的运行 ID</returns>
    public static JobRun Create(JobName name, DateTimeOffset scheduledAt, JobTrigger trigger)
        => Create(name, scheduledAt, trigger, null, null);

    /// <summary>
    /// 创建一次新运行
    /// </summary>
    /// <remarks>
    /// <c>data</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="name">作业名</param>
    /// <param name="scheduledAt">计划的运行时刻；手动触发为触发时刻</param>
    /// <param name="trigger">触发来源</param>
    /// <param name="triggerName">触发器名；手动触发为 <see langword="null"/></param>
    /// <returns>首次尝试的运行，带新的运行 ID</returns>
    public static JobRun Create(JobName name, DateTimeOffset scheduledAt, JobTrigger trigger, string? triggerName)
        => Create(name, scheduledAt, trigger, triggerName, null);

    /// <summary>
    /// 创建一次新运行
    /// </summary>
    /// <param name="name">作业名</param>
    /// <param name="scheduledAt">计划的运行时刻；手动触发为触发时刻</param>
    /// <param name="trigger">触发来源</param>
    /// <param name="triggerName">触发器名；手动触发为 <see langword="null"/></param>
    /// <param name="data">传给作业的数据，会拷贝一份；为 <see langword="null"/> 时是空对象</param>
    /// <returns>首次尝试的运行，带新的运行 ID</returns>
    public static JobRun Create(JobName name, DateTimeOffset scheduledAt, JobTrigger trigger, string? triggerName, JsonObject? data)
        => new() { Id = NewId(), Name = name, TriggerName = triggerName, ScheduledAt = scheduledAt, Trigger = trigger, Data = data is null ? [] : (JsonObject)data.DeepClone() };
}
