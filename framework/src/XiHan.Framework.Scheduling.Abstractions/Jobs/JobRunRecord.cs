// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;

namespace XiHan.Framework.Scheduling.Abstractions.Jobs;

/// <summary>
/// 运行记录（历史）：存储里的可变形态
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class JobRunRecord
{
    /// <summary>
    /// 运行 ID
    /// </summary>
    public required string Id { get; set; }

    /// <summary>
    /// 作业名
    /// </summary>
    public required JobName Job { get; set; }

    /// <summary>
    /// 触发器名
    /// </summary>
    /// <remarks>
    /// 手动触发为空
    /// </remarks>
    public string? TriggerName { get; set; }

    /// <summary>
    /// 触发来源
    /// </summary>
    public JobTrigger Trigger { get; set; }

    /// <summary>
    /// 第几次尝试
    /// </summary>
    /// <remarks>
    /// 从 1 起
    /// </remarks>
    public int Attempt { get; set; } = 1;

    /// <summary>
    /// 重试时为首次运行的 ID
    /// </summary>
    public string? RetryOf { get; set; }

    /// <summary>
    /// 计划的运行时刻
    /// </summary>
    public DateTimeOffset ScheduledAt { get; set; }

    /// <summary>
    /// 开始时刻
    /// </summary>
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>
    /// 结束时刻
    /// </summary>
    /// <remarks>
    /// 运行中为空
    /// </remarks>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// 状态
    /// </summary>
    public JobRunState State { get; set; }

    /// <summary>
    /// 失败的错误码
    /// </summary>
    public string? ErrorCode { get; set; }

    /// <summary>
    /// 失败的错误消息
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// 运行所在节点
    /// </summary>
    public required string NodeId { get; set; }

    /// <summary>
    /// 是否已请求取消
    /// </summary>
    public bool CancelRequested { get; set; }

    /// <summary>
    /// 传给作业的数据
    /// </summary>
    public JsonObject Data { get; set; } = [];

    /// <summary>
    /// 还原为运行
    /// </summary>
    /// <returns>交给作业的运行，数据是副本</returns>
    public JobRun ToRun() => new() { Id = Id, Name = Job, TriggerName = TriggerName, ScheduledAt = ScheduledAt, Trigger = Trigger, Data = (JsonObject)Data.DeepClone(), Attempt = Attempt, RetryOf = RetryOf };

    /// <summary>
    /// 还原为结果：成功，或按错误码与消息还原的失败（文案按原样还原，不再翻译）
    /// </summary>
    /// <returns>成功，或带原错误码与消息的失败；没有错误码（含运行中）一律视为成功</returns>
    public Result ToResult() => State == JobRunState.Succeeded || ErrorCode is null
        ? Result.Success()
        : Result.Failure(Error.Literal(ErrorCode, ErrorMessage ?? ErrorCode));

    /// <summary>
    /// 还原为运行结果
    /// </summary>
    /// <remarks>
    /// 运行中为空
    /// </remarks>
    /// <returns>运行结果；还没有结束时刻（运行中）为 <see langword="null"/></returns>
    public JobOutcome? ToOutcome() => CompletedAt is { } completed ? new JobOutcome { Run = ToRun(), StartedAt = StartedAt, CompletedAt = completed, Result = ToResult() } : null;

    /// <summary>
    /// 还原为交给应用的只读视图
    /// </summary>
    /// <remarks>
    /// 数据是副本；运行中的结果为 <see langword="null"/>
    /// </remarks>
    /// <returns>只读视图</returns>
    internal JobRunView ToView() => new()
    {
        Id = Id,
        Job = Job,
        Trigger = Trigger,
        Attempt = Attempt,
        ScheduledAt = ScheduledAt,
        StartedAt = StartedAt,
        State = State,
        NodeId = NodeId,
        TriggerName = TriggerName,
        RetryOf = RetryOf,
        CompletedAt = CompletedAt,
        Outcome = CompletedAt is null ? (Result?)null : ToResult(),
        CancelRequested = CancelRequested,
        Data = (JsonObject)Data.DeepClone(),
    };

    /// <summary>
    /// 深拷贝
    /// </summary>
    /// <returns>独立的副本，改它不影响原记录</returns>
    public JobRunRecord Clone() => new()
    {
        Id = Id,
        Job = Job,
        TriggerName = TriggerName,
        Trigger = Trigger,
        ScheduledAt = ScheduledAt,
        Attempt = Attempt,
        RetryOf = RetryOf,
        StartedAt = StartedAt,
        CompletedAt = CompletedAt,
        State = State,
        ErrorCode = ErrorCode,
        ErrorMessage = ErrorMessage,
        NodeId = NodeId,
        CancelRequested = CancelRequested,
        Data = (JsonObject)Data.DeepClone(),
    };
}
