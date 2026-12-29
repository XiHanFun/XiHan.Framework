// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.ExternalTasks;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 外部任务
/// </summary>
/// <remarks>
/// 以 <c>External</c> 书签（<c>Key</c> = 主题）挂起，由外部工作者经 <c>IWorkflowExternalTaskService</c> 领取并完成；输出合并进实例变量。锁到期的书签由轮询恢复，活动重新挂起（解锁）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ExternalTaskActivity : IResumableActivity
{
    /// <summary>
    /// 属性：主题（模板）
    /// </summary>
    public const string TopicProperty = "Topic";

    /// <summary>
    /// 属性
    /// </summary>
    /// <remarks>
    /// 交给工作者的载荷（对象；字符串值按模板渲染）
    /// </remarks>
    public const string PayloadProperty = "Payload";

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var rendered = context.RenderProperty(TopicProperty);
        // 主题的模板渲染失败：节点故障
        if (!rendered.TryGetValue(out var topic))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(rendered.Error!));
        }

        // 主题为空：工作者按主题领取，没有主题就领不到
        if (string.IsNullOrWhiteSpace(topic))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.Empty(TopicProperty)));
        }

        var payload = new JsonObject();
        if (context.Property(PayloadProperty) is JsonObject declared)
        {
            // 字符串值按模板渲染，其他值原样
            foreach (var (key, value) in declared)
            {
                if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
                {
                    var renderedValue = context.Evaluator.Render(text, context.Scope());
                    // 任一载荷值渲染失败：节点故障，不发出残缺的任务
                    if (!renderedValue.TryGetValue(out var renderedText))
                    {
                        return ValueTask.FromResult(Result.Failure<ActivityOutcome>(renderedValue.Error!));
                    }

                    payload[key] = renderedText;
                }
                else
                {
                    payload[key] = value?.DeepClone();
                }
            }
        }

        // 以 External 书签挂起等工作者领取：主题作键，载荷与第 1 次尝试写进书签
        return ValueTask.FromResult(Result.Success(ActivityOutcome.Suspend(new BookmarkRequest
        {
            Kind = BookmarkKinds.External,
            Key = topic,
            Payload = new JsonObject { [ExternalTaskPayloadKeys.Topic] = topic, [ExternalTaskPayloadKeys.Payload] = payload, [ExternalTaskPayloadKeys.Attempt] = 1 },
            CorrelationId = context.Instance.CorrelationId,
        })));
    }

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ResumeAsync(ActivityResumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 节点级超时先到：节点故障
        if (context.IsTimeout)
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.TimedOut(context.Node)));
        }

        // 工作者报告完成：带着它给的输出完成节点
        if (context.Inputs.TryGetPropertyValue(ExternalTaskPayloadKeys.Outputs, out var outputs))
        {
            return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(outputs as JsonObject)));
        }

        // 工作者报告失败且不再重试：以它给的原因使节点故障
        if (context.Inputs.TryGetPropertyValue(ExternalTaskPayloadKeys.Error, out var error) && error is JsonValue errorValue)
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ExternalTaskFailed, details: MessageArguments.Of(("reason", WorkflowValues.AsString(errorValue))))));
        }

        // 没有输入：锁到期或重试时刻到了，原样重新挂起（去掉锁），工作者可再次领取
        var payload = WorkflowJson.CloneObject(context.Bookmark.Payload);
        payload.Remove(ExternalTaskPayloadKeys.LockedBy);
        payload.Remove(ExternalTaskPayloadKeys.LockedUntil);
        payload.Remove(ExternalTaskPayloadKeys.NotBefore);
        return ValueTask.FromResult(Result.Success(ActivityOutcome.Suspend(new BookmarkRequest
        {
            Kind = BookmarkKinds.External,
            Key = context.Bookmark.Key,
            Payload = payload,
            CorrelationId = context.Bookmark.CorrelationId,
        })));
    }
}
