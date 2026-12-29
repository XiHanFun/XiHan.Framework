// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Definitions;

/// <summary>
/// 定义列表的一个排序项：字段加方向
/// </summary>
/// <remarks>
/// 放进 <see cref="WorkflowDefinitionQuery.Sorts"/>，列表的顺序就是排序的先后（第一项是主排序字段，ADR-0104）
/// </remarks>
/// <param name="Field">排序字段，白名单见 <see cref="WorkflowDefinitionSortField"/></param>
/// <param name="Descending">是否降序，缺省升序</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WorkflowDefinitionSort(WorkflowDefinitionSortField Field, bool Descending = false);
