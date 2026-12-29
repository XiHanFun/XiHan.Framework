// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 事件网关
/// </summary>
/// <remarks>
/// 同时等待 <c>Signals</c> 列表里的任一信号与可选的 <c>TimeoutSeconds</c>，先到的一个决定出路——结果标签 = 信号名或 <c>timeout</c>，输出 <c>signal</c>、<c>payload</c>；其余书签由引擎清掉。<c>AcceptAnyCorrelation</c> 同 <c>WaitSignal</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class EventGatewayActivity : IResumableActivity
{
    /// <summary>
    /// 属性：信号名列表（元素为模板）
    /// </summary>
    public const string SignalsProperty = "Signals";

    /// <summary>
    /// 属性
    /// </summary>
    /// <remarks>
    /// 超时秒数；空为不超时
    /// </remarks>
    public const string TimeoutSecondsProperty = "TimeoutSeconds";

    /// <summary>
    /// 属性：接受任意关联
    /// </summary>
    public const string AcceptAnyCorrelationProperty = "AcceptAnyCorrelation";

    /// <summary>
    /// 超时的结果标签
    /// </summary>
    public const string TimeoutOutcome = "timeout";

    /// <summary>
    /// 输出：命中的信号名
    /// </summary>
    public const string SignalOutput = "signal";

    /// <summary>
    /// 输出：信号载荷
    /// </summary>
    public const string PayloadOutput = "payload";

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var names = new List<string>();
        // 逐个渲染信号名，跳过空白与重复的
        foreach (var raw in WorkflowValues.ToStringList(context.Property(SignalsProperty)))
        {
            var rendered = context.Evaluator.Render(raw, context.Scope());
            // 任一信号名渲染失败：节点故障，不带着缺一个的列表去等
            if (!rendered.TryGetValue(out var name))
            {
                return ValueTask.FromResult(Result.Failure<ActivityOutcome>(rendered.Error!));
            }

            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.Ordinal))
            {
                names.Add(name);
            }
        }

        // 没有有效的信号名：没有可等的信号
        if (names.Count == 0)
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.NoSignal(SignalsProperty)));
        }

        var acceptAny = context.Property(AcceptAnyCorrelationProperty, false);
        // 没有关联 ID 的信号书签会接受任意关联的信号：没有明确允许就报错
        if (!acceptAny && string.IsNullOrWhiteSpace(context.Instance.CorrelationId))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.NeedsCorrelation(AcceptAnyCorrelationProperty)));
        }

        // 每个信号名一个书签；接受任意关联时书签不限定关联 ID
        var bookmarks = names.Select(name => new BookmarkRequest { Kind = BookmarkKinds.Signal, Key = name, CorrelationId = acceptAny ? null : context.Instance.CorrelationId }).ToList();
        // 可选的超时也是一个书签，和信号比谁先到
        if (context.Property(TimeoutSecondsProperty) is { } timeoutNode)
        {
            // 超时必须是正的有限秒数
            if (!WorkflowValues.TryConvert<double>(timeoutNode, out var seconds) || seconds <= 0 || !double.IsFinite(seconds))
            {
                return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.NotSeconds(TimeoutSecondsProperty)));
            }

            // 到期时刻超出日历的上限
            if (UserTaskActivity.TryAfter(context.Clock.GetUtcNow(), seconds, TimeoutSecondsProperty, out var dueAt) is { } overLimit)
            {
                return ValueTask.FromResult(Result.Failure<ActivityOutcome>(overLimit));
            }

            bookmarks.Add(new BookmarkRequest { Kind = BookmarkKinds.Timer, DueAt = dueAt });
        }

        return ValueTask.FromResult(Result.Success(ActivityOutcome.Suspend(bookmarks)));
    }

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ResumeAsync(ActivityResumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 节点级超时先到：按节点故障处理，与网关自己的 TimeoutSeconds 不同
        if (context.IsTimeout)
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.TimedOut(context.Node)));
        }

        // 网关自己的定时书签先到：正常完成，走 timeout 出路
        if (string.Equals(context.Bookmark.Kind, BookmarkKinds.Timer, StringComparison.Ordinal))
        {
            return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(new JsonObject { [SignalOutput] = TimeoutOutcome }, TimeoutOutcome)));
        }

        // 信号先到：输出信号名与载荷，并以信号名作结果标签选出边
        var signal = context.Bookmark.Key ?? string.Empty;
        var outputs = new JsonObject { [SignalOutput] = signal, [PayloadOutput] = WorkflowJson.CloneObject(context.Inputs) };
        return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(outputs, signal)));
    }
}
