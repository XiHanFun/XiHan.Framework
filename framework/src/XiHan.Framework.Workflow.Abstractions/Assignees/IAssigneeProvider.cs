// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Assignees;

/// <summary>
/// 指派规则的解析器
/// </summary>
/// <remarks>
/// 按规则类型登记（<c>AddAssigneeProvider&lt;T&gt;()</c>，同类型只能一个）。只读，在实例锁内运行；数据不可用时返回失败，不得以空列表掩盖
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IAssigneeProvider
{
    /// <summary>
    /// 规则类型
    /// </summary>
    string RuleType { get; }

    /// <summary>
    /// 校验规则参数（发布定义时）
    /// </summary>
    /// <param name="rule">要校验的指派规则</param>
    /// <returns>参数合法为成功；不合法时的错误原样报给发布定义的人</returns>
    Result Validate(AssigneeRule rule);

    /// <summary>
    /// 解析出指派人
    /// </summary>
    /// <param name="resolution">这次解析的规则与节点执行上下文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>指派人的用户 ID，可为空列表；数据不可用时为错误</returns>
    ValueTask<Result<IReadOnlyList<string>>> ResolveAsync(AssigneeResolution resolution, CancellationToken cancellationToken);
}
