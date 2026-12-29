// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Serialization;

namespace XiHan.Framework.Workflow.Conformance.Engine;

/// <summary>
/// 套件活动 <c>Record</c>
/// </summary>
/// <remarks>
/// 记录执行，以 <c>Outputs</c> 属性为输出、<c>Label</c> 属性为结果标签完成；<c>FailTimes</c> 属性让前几次尝试失败
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class RecordActivity : ICompensableActivity
{
    /// <summary>
    /// 类型名
    /// </summary>
    public const string TypeName = "Record";

    /// <summary>
    /// 属性：输出
    /// </summary>
    public const string OutputsProperty = "Outputs";

    /// <summary>
    /// 属性：结果标签
    /// </summary>
    public const string LabelProperty = "Label";

    /// <summary>
    /// 属性：前几次尝试失败
    /// </summary>
    public const string FailTimesProperty = "FailTimes";

    /// <summary>
    /// 记录器
    /// </summary>
    private readonly ConformanceLog _log;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="log">记录器</param>
    public RecordActivity(ConformanceLog log)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 不论这次成败都先记下：失败的尝试也要数得出来
        _log.RecordExecution(context.Instance.Id, context.Node.Id, context.NodeInstance.Attempt);
        _log.RecordOrigin(context.Invocation.FindOrigin().TryGetValue(out var origin) ? origin : null);
        // 前几次尝试按要求失败，用来检验重试
        if (context.NodeInstance.Attempt <= context.Property(FailTimesProperty, 0))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ActivityFailed, details: MessageArguments.Of(("type", TypeName), ("reason", "flaky")))));
        }

        // 复制一份输出，不与节点定义共用同一个对象
        var outputs = WorkflowJson.CloneObject(context.Property(OutputsProperty) as JsonObject);
        return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(outputs, context.Property<string>(LabelProperty))));
    }

    /// <inheritdoc />
    public ValueTask<Result> CompensateAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        _log.RecordCompensation(context.Node.Id);
        return ValueTask.FromResult(Result.Success());
    }
}
