// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Assignees;

/// <summary>
/// 内置指派规则类型
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class AssigneeRuleTypes
{
    /// <summary>
    /// 指定用户：参数即指派人
    /// </summary>
    public const string User = "User";

    /// <summary>
    /// 发起人
    /// </summary>
    /// <remarks>
    /// 无参数
    /// </remarks>
    public const string Starter = "Starter";

    /// <summary>
    /// 表达式：一个表达式，求值为列表或逗号分隔字符串
    /// </summary>
    public const string Expression = "Expression";
}
