// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Events;
using XiHan.Framework.Workflow.Abstractions.Serialization;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 发布自定义事件
/// </summary>
/// <remarks>
/// 主题 <c>workflow.custom</c>，信封 <c>Subject</c> 为 <c>EventName</c>（模板），<c>Payload</c> 里的字符串按模板渲染，应用给 <c>workflow.custom</c> 登记了数据模式时带上 <c>dataschema</c>（ADR-0323）。没有装配消息发布者时跳过
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class PublishEventActivity : IActivity
{
    /// <summary>
    /// 属性：事件名
    /// </summary>
    public const string EventNameProperty = "EventName";

    /// <summary>
    /// 属性：载荷
    /// </summary>
    public const string PayloadProperty = "Payload";

    /// <inheritdoc />
    public async ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var rendered = context.RenderProperty(EventNameProperty);
        // 事件名的模板渲染失败：节点故障
        if (!rendered.TryGetValue(out var eventName))
        {
            return rendered.Error!;
        }

        // 事件名是信封的 Subject，订阅方靠它区分事件，不能为空
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return ActivityFailures.Empty(EventNameProperty);
        }

        var payload = new JsonObject();
        // 载荷里的字符串当模板渲染，其他值原样拷贝
        if (context.Property(PayloadProperty) is JsonObject source)
        {
            var scope = context.Scope();
            foreach (var (name, value) in source)
            {
                if (value is JsonValue scalar && scalar.TryGetValue<string>(out var template))
                {
                    var text = context.Evaluator.Render(template, scope);
                    // 任一值渲染失败：节点故障，不发出残缺的事件
                    if (!text.TryGetValue(out var renderedText))
                    {
                        return text.Error!;
                    }

                    payload[name] = renderedText;
                }
                else
                {
                    payload[name] = value?.DeepClone();
                }
            }
        }

        // 没有装配消息发布者时跳过，节点照常完成
        if (context.Services.GetService<IMessagePublisher>() is { } publisher)
        {
            var instance = context.Instance;
            var data = new WorkflowEventData
            {
                InstanceId = instance.Id,
                DefinitionId = instance.DefinitionId,
                DefinitionName = instance.DefinitionName.Value,
                DefinitionVersion = instance.DefinitionVersion,
                Status = instance.Status,
                Title = instance.Title,
                NodeId = context.Node.Id,
                NodeInstanceId = context.NodeInstance.Id,
                CorrelationId = instance.CorrelationId,
                StarterId = instance.StarterId,
                ParentInstanceId = instance.ParentInstanceId,
                TenantId = instance.TenantId,
                Payload = payload,
                At = context.Clock.GetUtcNow(),
            };
            var envelope = new MessageEnvelope
            {
                Id = WorkflowIdentifiers.NewId(),
                Source = WorkflowTopics.Source,
                Type = WorkflowTopics.Custom,
                Subject = eventName,
                Time = data.At,
                DataSchema = WorkflowEventPublisher.DataSchemaOf(context.Services.GetService<MessageDataSchemas>(), WorkflowTopics.Custom),
                Data = WorkflowJson.SerializeEvent(data),
            };
            var published = await publisher.PublishAsync(WorkflowTopics.Custom, envelope, cancellationToken).ConfigureAwait(false);
            // 发布失败：节点故障，可按节点的重试策略重来
            if (published.IsFailure)
            {
                return published.Error!;
            }
        }

        return ActivityOutcome.Complete();
    }
}
