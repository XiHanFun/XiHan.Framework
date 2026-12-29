// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Events;

/// <summary>
/// 把调度事件发成 CloudEvents 信封
/// </summary>
/// <remarks>
/// 没有发布者时跳过，发布失败只记日志（事件是旁路，不影响调度状态）
/// </remarks>
internal sealed partial class SchedulingEventPublisher
{
    /// <summary>
    /// 发布者
    /// </summary>
    /// <remarks>
    /// 没有装配消息能力时为空
    /// </remarks>
    private readonly IMessagePublisher? _publisher;

    /// <summary>
    /// 按 <c>type</c> 登记的数据模式
    /// </summary>
    /// <remarks>
    /// 应用没有登记任何模式时为空
    /// </remarks>
    private readonly MessageDataSchemas? _schemas;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="publisher">发布者；没有装配消息能力时为 <see langword="null"/></param>
    /// <param name="schemas">按 <c>type</c> 登记的数据模式；没有时为 <see langword="null"/></param>
    /// <param name="logger">日志</param>
    public SchedulingEventPublisher(IMessagePublisher? publisher, MessageDataSchemas? schemas, ILogger logger)
    {
        _publisher = publisher;
        _schemas = schemas;
        _logger = logger;
    }

    /// <summary>
    /// 是否会发布
    /// </summary>
    public bool IsEnabled => _publisher is not null;

    /// <summary>
    /// 发布一个事件
    /// </summary>
    /// <param name="topic">主题，同时作为信封的 <c>type</c></param>
    /// <param name="data">事件数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async ValueTask PublishAsync(string topic, SchedulingEventData data, CancellationToken cancellationToken)
    {
        // 没有装配消息能力：事件是可选的，直接跳过
        if (_publisher is null)
        {
            return;
        }

        // 主题就是 type：应用给它登记了数据模式才带上 dataschema（RFC-0009「框架事件的数据模式」，ADR-0323）
        string? dataSchema = null;
        _ = _schemas?.Find(topic).TryGetValue(out dataSchema);
        // 组装 CloudEvents 信封：主体优先取运行 ID，与运行无关的事件取作业名
        var envelope = new MessageEnvelope
        {
            Id = JobRun.NewId(),
            Source = SchedulingTopics.Source,
            Type = topic,
            Time = data.At,
            Subject = data.RunId ?? data.Job,
            DataSchema = dataSchema,
            Data = JsonSerializer.SerializeToUtf8Bytes(data, SchedulingJsonContext.Default.SchedulingEventData),
        };
        try
        {
            var result = await _publisher.PublishAsync(topic, envelope, cancellationToken).ConfigureAwait(false);
            // 发布者报告失败：只记日志，不把失败带回调度流程
            if (result.IsFailure)
            {
                LogPublishFailed(_logger, topic, result.Error!.Code);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 发布者抛出异常同样只记日志；取消不在此列，照常抛给调用方
            LogPublishThrew(_logger, exception, topic);
        }
    }

    /// <summary>
    /// 发布失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="topic">没发出去的主题</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing scheduling event '{Topic}' failed with '{ErrorCode}'.")]
    private static partial void LogPublishFailed(ILogger logger, string topic, string errorCode);

    /// <summary>
    /// 发布抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="topic">发布时抛出异常的主题</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing scheduling event '{Topic}' threw.")]
    private static partial void LogPublishThrew(ILogger logger, Exception exception, string topic);
}
