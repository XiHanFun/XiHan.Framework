// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Scheduling.Abstractions.Storage;
using XiHan.Framework.Scheduling.Database.Entities;

namespace XiHan.Framework.Scheduling.Database.Storage;

/// <summary>
/// 契约记录与实体行之间的换算
/// </summary>
/// <remarks>
/// 枚举存整数值，JSON 数据存文本，计划存 <see cref="JobSchedule.ToString"/> 的文本。<c>Copy</c> 把新内容复制到取回的行上，不碰标识、并发戳与写入序号——整体替换由协议维护的列保持在取回的实例里
/// </remarks>
internal static class RecordMapping
{
    /// <summary>
    /// 作业记录 → 行
    /// </summary>
    /// <param name="record">作业记录</param>
    /// <returns>新的作业行</returns>
    public static JobEntity ToEntity(JobRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var row = new JobEntity { Id = record.Name.Value };
        Copy(record, row);
        return row;
    }

    /// <summary>
    /// 作业行 → 记录
    /// </summary>
    /// <param name="row">作业行</param>
    /// <returns>作业记录</returns>
    public static JobRecord ToRecord(JobEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new JobRecord
        {
            Name = new JobName(row.Id),
            JobTypeName = row.JobTypeName,
            Data = ParseData(row.Data),
            AllowConcurrent = row.AllowConcurrent,
            RunOnEveryInstance = row.RunOnEveryInstance,
            RequestsRecovery = row.RequestsRecovery,
            Description = row.Description,
            Paused = row.Paused,
            ActiveRunId = row.ActiveRunId,
            Source = (JobSource)row.Source,
            UpdatedAt = row.UpdatedAt,
            CodeFingerprint = row.CodeFingerprint,
            Retry = RetryOf(row),
            Timeout = row.TimeoutMilliseconds is { } timeout ? TimeSpan.FromMilliseconds(timeout) : null,
        };
    }

    /// <summary>
    /// 把新作业行的内容复制到已有行上
    /// </summary>
    /// <param name="source">新内容</param>
    /// <param name="target">已取回的行，标识与并发戳不动</param>
    public static void Copy(JobEntity source, JobEntity target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        target.JobTypeName = source.JobTypeName;
        target.Data = source.Data;
        target.AllowConcurrent = source.AllowConcurrent;
        target.RunOnEveryInstance = source.RunOnEveryInstance;
        target.RequestsRecovery = source.RequestsRecovery;
        target.Description = source.Description;
        target.Paused = source.Paused;
        // 占用的运行 ID 由存储自己维护（独占开始 / 完成 / 失联恢复），替换定义不动它
        target.Source = source.Source;
        target.UpdatedAt = source.UpdatedAt;
        target.CodeFingerprint = source.CodeFingerprint;
        target.RetryMaxRetries = source.RetryMaxRetries;
        target.RetryDelayMilliseconds = source.RetryDelayMilliseconds;
        target.RetryBackoff = source.RetryBackoff;
        target.RetryMaxDelayMilliseconds = source.RetryMaxDelayMilliseconds;
        target.TimeoutMilliseconds = source.TimeoutMilliseconds;
    }

    /// <summary>
    /// 触发器记录 → 行
    /// </summary>
    /// <param name="record">触发器记录</param>
    /// <returns>新的触发器行，标识是键文本</returns>
    public static TriggerEntity ToEntity(TriggerRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var row = new TriggerEntity { Id = record.Key.ToString() };
        Copy(record, row);
        return row;
    }

    /// <summary>
    /// 触发器行 → 记录
    /// </summary>
    /// <param name="row">触发器行</param>
    /// <returns>触发器记录；计划文本读不回来时抛出</returns>
    public static TriggerRecord ToRecord(TriggerEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new TriggerRecord
        {
            Job = new JobName(row.Job),
            Name = row.Name,
            // 计划按文本存，读出时再解析
            Schedule = JobSchedule.Parse(row.Schedule),
            Data = ParseData(row.Data),
            Priority = row.Priority,
            MisfirePolicy = (MisfirePolicy)row.MisfirePolicy,
            Description = row.Description,
            State = (TriggerState)row.State,
            NextFireAt = row.NextFireAt,
            PreviousFireAt = row.PreviousFireAt,
            AcquiredBy = row.AcquiredBy,
            AcquiredAt = row.AcquiredAt,
            FireCount = row.FireCount,
            Error = row.Error,
            Local = row.Local,
            Transient = row.Transient,
            RunAs = (JobTrigger)row.RunAs,
            Attempt = row.Attempt ?? 1,
            RetryOf = row.RetryOf,
        };
    }

    /// <summary>
    /// 把新触发器行的内容复制到已有行上
    /// </summary>
    /// <param name="source">新内容</param>
    /// <param name="target">已取回的行，标识与并发戳不动</param>
    public static void Copy(TriggerEntity source, TriggerEntity target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        // 除标识与并发戳外整体替换
        target.Job = source.Job;
        target.Name = source.Name;
        target.Schedule = source.Schedule;
        target.Data = source.Data;
        target.Priority = source.Priority;
        target.MisfirePolicy = source.MisfirePolicy;
        target.Description = source.Description;
        target.State = source.State;
        target.NextFireAt = source.NextFireAt;
        target.PreviousFireAt = source.PreviousFireAt;
        target.AcquiredBy = source.AcquiredBy;
        target.AcquiredAt = source.AcquiredAt;
        target.FireCount = source.FireCount;
        target.Error = source.Error;
        target.Local = source.Local;
        target.Transient = source.Transient;
        target.RunAs = source.RunAs;
        target.Attempt = source.Attempt;
        target.RetryOf = source.RetryOf;
    }

    /// <summary>
    /// 运行记录 → 行
    /// </summary>
    /// <remarks>
    /// <paramref name="sequence"/> 只对新增的行生效，替换已有行时 <see cref="Copy(JobRunEntity, JobRunEntity)"/> 不复制它
    /// </remarks>
    /// <param name="record">运行记录</param>
    /// <param name="sequence">写入序号，同刻的运行按它排先后</param>
    /// <returns>新的运行行</returns>
    public static JobRunEntity ToEntity(JobRunRecord record, long sequence)
    {
        ArgumentNullException.ThrowIfNull(record);
        var row = new JobRunEntity { Id = record.Id, Sequence = sequence };
        Copy(record, row);
        return row;
    }

    /// <summary>
    /// 运行行 → 记录
    /// </summary>
    /// <param name="row">运行行</param>
    /// <returns>运行记录</returns>
    public static JobRunRecord ToRecord(JobRunEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new JobRunRecord
        {
            Id = row.Id,
            Job = new JobName(row.Job),
            TriggerName = row.TriggerName,
            Trigger = (JobTrigger)row.Trigger,
            ScheduledAt = row.ScheduledAt,
            Attempt = row.Attempt ?? 1,
            RetryOf = row.RetryOf,
            StartedAt = row.StartedAt,
            CompletedAt = row.CompletedAt,
            State = (JobRunState)row.State,
            ErrorCode = row.ErrorCode,
            ErrorMessage = row.ErrorMessage,
            NodeId = row.NodeId,
            CancelRequested = row.CancelRequested,
            Data = ParseData(row.Data),
        };
    }

    /// <summary>
    /// 把新运行行的内容复制到已有行上
    /// </summary>
    /// <param name="source">新内容</param>
    /// <param name="target">已取回的行，标识、写入序号与并发戳不动</param>
    public static void Copy(JobRunEntity source, JobRunEntity target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        // 除标识、写入序号与并发戳外整体替换
        target.Job = source.Job;
        target.TriggerName = source.TriggerName;
        target.Trigger = source.Trigger;
        target.ScheduledAt = source.ScheduledAt;
        target.Attempt = source.Attempt;
        target.RetryOf = source.RetryOf;
        target.StartedAt = source.StartedAt;
        target.CompletedAt = source.CompletedAt;
        target.State = source.State;
        target.ErrorCode = source.ErrorCode;
        target.ErrorMessage = source.ErrorMessage;
        target.NodeId = source.NodeId;
        target.CancelRequested = source.CancelRequested;
        target.Data = source.Data;
    }

    /// <summary>
    /// 节点记录 → 行
    /// </summary>
    /// <param name="record">节点记录</param>
    /// <returns>新的节点行</returns>
    public static SchedulerNodeEntity ToEntity(SchedulerNodeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new SchedulerNodeEntity { Id = record.Id, StartedAt = record.StartedAt, LastHeartbeatAt = record.LastHeartbeatAt };
    }

    /// <summary>
    /// 节点行 → 记录
    /// </summary>
    /// <param name="row">节点行</param>
    /// <returns>节点记录</returns>
    public static SchedulerNodeRecord ToRecord(SchedulerNodeEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new SchedulerNodeRecord { Id = row.Id, StartedAt = row.StartedAt, LastHeartbeatAt = row.LastHeartbeatAt };
    }

    /// <summary>
    /// 把新节点行的内容复制到已有行上
    /// </summary>
    /// <param name="source">新内容</param>
    /// <param name="target">已取回的行，标识不动</param>
    public static void Copy(SchedulerNodeEntity source, SchedulerNodeEntity target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        target.StartedAt = source.StartedAt;
        target.LastHeartbeatAt = source.LastHeartbeatAt;
    }

    /// <summary>
    /// 作业记录的字段写到行上（标识除外）
    /// </summary>
    /// <param name="record">作业记录</param>
    /// <param name="row">要写的作业行</param>
    private static void Copy(JobRecord record, JobEntity row)
    {
        // 数据存 JSON 文本，枚举存整数值，时长存整毫秒
        row.JobTypeName = record.JobTypeName;
        row.Data = record.Data.ToJsonString();
        row.AllowConcurrent = record.AllowConcurrent;
        row.RunOnEveryInstance = record.RunOnEveryInstance;
        row.RequestsRecovery = record.RequestsRecovery;
        row.Description = record.Description;
        row.Paused = record.Paused;
        row.ActiveRunId = record.ActiveRunId;
        row.Source = (int)record.Source;
        row.UpdatedAt = record.UpdatedAt;
        row.CodeFingerprint = record.CodeFingerprint;
        row.RetryMaxRetries = record.Retry?.MaxRetries;
        row.RetryDelayMilliseconds = record.Retry is { } retry ? ToMilliseconds(retry.Delay) : null;
        row.RetryBackoff = record.Retry is null ? null : (int)record.Retry.Backoff;
        row.RetryMaxDelayMilliseconds = record.Retry?.MaxDelay is { } maxDelay ? ToMilliseconds(maxDelay) : null;
        row.TimeoutMilliseconds = record.Timeout is { } timeout ? ToMilliseconds(timeout) : null;
    }

    /// <summary>
    /// 触发器记录的字段写到行上（标识除外）
    /// </summary>
    /// <param name="record">触发器记录</param>
    /// <param name="row">要写的触发器行</param>
    private static void Copy(TriggerRecord record, TriggerEntity row)
    {
        // 计划与数据存文本，枚举存整数值
        row.Job = record.Job.Value;
        row.Name = record.Name;
        row.Schedule = record.Schedule.ToString();
        row.Data = record.Data.ToJsonString();
        row.Priority = record.Priority;
        row.MisfirePolicy = (int)record.MisfirePolicy;
        row.Description = record.Description;
        row.State = (int)record.State;
        row.NextFireAt = record.NextFireAt;
        row.PreviousFireAt = record.PreviousFireAt;
        row.AcquiredBy = record.AcquiredBy;
        row.AcquiredAt = record.AcquiredAt;
        row.FireCount = record.FireCount;
        row.Error = record.Error;
        row.Local = record.Local;
        row.Transient = record.Transient;
        row.RunAs = (int)record.RunAs;
        row.Attempt = record.Attempt;
        row.RetryOf = record.RetryOf;
    }

    /// <summary>
    /// 运行记录的字段写到行上（标识与序号除外）
    /// </summary>
    /// <param name="record">运行记录</param>
    /// <param name="row">要写的运行行</param>
    private static void Copy(JobRunRecord record, JobRunEntity row)
    {
        // 数据存 JSON 文本，枚举存整数值
        row.Job = record.Job.Value;
        row.TriggerName = record.TriggerName;
        row.Trigger = (int)record.Trigger;
        row.ScheduledAt = record.ScheduledAt;
        row.Attempt = record.Attempt;
        row.RetryOf = record.RetryOf;
        row.StartedAt = record.StartedAt;
        row.CompletedAt = record.CompletedAt;
        row.State = (int)record.State;
        row.ErrorCode = record.ErrorCode;
        row.ErrorMessage = record.ErrorMessage;
        row.NodeId = record.NodeId;
        row.CancelRequested = record.CancelRequested;
        row.Data = record.Data.ToJsonString();
    }

    /// <summary>
    /// 正的时长 → 整毫秒
    /// </summary>
    /// <remarks>
    /// 不足 1 毫秒的存成 1：存成 0 读回来就不是合法的等待或时限了
    /// </remarks>
    /// <param name="value">时长，必须为正</param>
    /// <returns>毫秒数，至少为 1</returns>
    private static long ToMilliseconds(TimeSpan value) => Math.Max(1, (long)value.TotalMilliseconds);

    /// <summary>
    /// 行上的重试策略
    /// </summary>
    /// <remarks>
    /// 次数与等待时间都有值才算有策略；时间按毫秒存
    /// </remarks>
    /// <param name="row">作业行</param>
    /// <returns>重试策略；没有为 <see langword="null"/></returns>
    private static JobRetryPolicy? RetryOf(JobEntity row)
        => row.RetryMaxRetries is { } retries && row.RetryDelayMilliseconds is { } delay
            ? new JobRetryPolicy(retries, TimeSpan.FromMilliseconds(delay))
            {
                Backoff = (JobRetryBackoff)(row.RetryBackoff ?? 0),
                MaxDelay = row.RetryMaxDelayMilliseconds is { } maxDelay ? TimeSpan.FromMilliseconds(maxDelay) : null,
            }
            : null;

    /// <summary>
    /// JSON 文本 → 对象
    /// </summary>
    /// <remarks>
    /// 空文本或不是对象的文本按空对象处理
    /// </remarks>
    /// <param name="text">JSON 文本</param>
    /// <returns>JSON 对象</returns>
    private static JsonObject ParseData(string text)
        => string.IsNullOrWhiteSpace(text) ? [] : JsonNode.Parse(text) as JsonObject ?? [];
}
