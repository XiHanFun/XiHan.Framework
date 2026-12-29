// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 等待信号
/// </summary>
/// <remarks>
/// 以 <c>Signal</c> 书签（键 = <c>SignalName</c>，关联 = 实例关联 ID，<c>AcceptAnyCorrelation</c> 时不限）挂起；信号载荷成为节点输出
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class WaitSignalActivity : IActivity
{
    /// <summary>
    /// 属性：信号名
    /// </summary>
    public const string SignalNameProperty = "SignalName";

    /// <summary>
    /// 属性：接受任意关联
    /// </summary>
    public const string AcceptAnyCorrelationProperty = "AcceptAnyCorrelation";

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var rendered = context.RenderProperty(SignalNameProperty);
        // 信号名的模板渲染失败：节点故障
        if (!rendered.TryGetValue(out var signalName))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(rendered.Error!));
        }

        // 信号名为空：没有可等的信号
        if (string.IsNullOrWhiteSpace(signalName))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.Empty(SignalNameProperty)));
        }

        var acceptAny = context.Property(AcceptAnyCorrelationProperty, false);
        // 没有关联 ID 的信号书签会接受任意关联的信号：没有明确允许就报错
        if (!acceptAny && string.IsNullOrWhiteSpace(context.Instance.CorrelationId))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.NeedsCorrelation(AcceptAnyCorrelationProperty)));
        }

        // 以信号书签挂起；接受任意关联时书签不限定关联 ID
        var bookmark = new BookmarkRequest { Kind = BookmarkKinds.Signal, Key = signalName, CorrelationId = acceptAny ? null : context.Instance.CorrelationId };
        return ValueTask.FromResult(Result.Success(ActivityOutcome.Suspend(bookmark)));
    }
}
