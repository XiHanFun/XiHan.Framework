// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Assignees;

/// <summary>
/// 规则 <c>Starter</c>
/// </summary>
/// <remarks>
/// 实例的发起人；没有发起人解析为空
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class StarterAssigneeProvider : IAssigneeProvider
{
    /// <inheritdoc />
    public string RuleType => AssigneeRuleTypes.Starter;

    /// <inheritdoc />
    public Result Validate(AssigneeRule rule) => Result.Success();

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<string>>> ResolveAsync(AssigneeResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        IReadOnlyList<string> starter = string.IsNullOrWhiteSpace(resolution.Instance.StarterId) ? [] : [resolution.Instance.StarterId];
        return ValueTask.FromResult(Result.Success(starter));
    }
}
