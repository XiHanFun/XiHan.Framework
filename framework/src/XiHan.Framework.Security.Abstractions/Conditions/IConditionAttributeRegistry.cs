// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 条件属性登记表
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public interface IConditionAttributeRegistry
{
    /// <summary>
    /// 全部登记项（含族）
    /// </summary>
    IReadOnlyList<ConditionAttributeDescriptor> Attributes { get; }

    /// <summary>
    /// 按属性名（不区分大小写）查登记项：先精确名，再别名，再最长匹配的族
    /// </summary>
    /// <param name="attributeName">条件里写的属性名</param>
    /// <param name="resolution">解析结果；没登记时为 <see langword="null"/></param>
    /// <returns>找到登记项为真</returns>
    bool TryResolve(string attributeName, [NotNullWhen(true)] out ConditionAttributeResolution? resolution);
}
