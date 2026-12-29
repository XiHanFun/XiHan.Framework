// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 用户任务的内置结果
/// </summary>
/// <remarks>
/// 自定义结果也允许（须在节点的 <c>AllowedOutcomes</c> 里）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class UserTaskOutcomes
{
    /// <summary>
    /// 通过
    /// </summary>
    public const string Approved = "approved";

    /// <summary>
    /// 拒绝
    /// </summary>
    public const string Rejected = "rejected";

    /// <summary>
    /// 超时
    /// </summary>
    public const string Timeout = "timeout";

    /// <summary>
    /// 节点历史：退回
    /// </summary>
    public const string Returned = "returned";

    /// <summary>
    /// 节点历史：撤销本人的一票
    /// </summary>
    public const string Revoked = "revoked";

    /// <summary>
    /// 节点历史与任务完成事件：发起人重新提交
    /// </summary>
    public const string Resubmitted = "resubmitted";
}
