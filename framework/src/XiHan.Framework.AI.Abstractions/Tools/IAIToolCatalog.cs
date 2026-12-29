// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.AI;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Tools;

/// <summary>
/// 工具目录
/// </summary>
/// <remarks>
/// <c>AddAITool</c> 显式登记的工具，加上登记表里 <c>Expose.Ai</c> 且非 <c>Internal</c> 的操作桥接成的 <see cref="AIFunction"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IAIToolCatalog
{
    /// <summary>
    /// 全部工具的声明（名字、描述、Schema），按名字排序
    /// </summary>
    /// <remarks>
    /// 操作工具是不可调用的声明
    /// </remarks>
    /// <returns>全部工具的声明</returns>
    IReadOnlyList<AITool> All();

    /// <summary>
    /// 按名字查声明
    /// </summary>
    /// <param name="name">工具名</param>
    /// <returns>工具的声明；没有这个名字时无值</returns>
    Maybe<AITool> Find(string name);

    /// <summary>
    /// 绑定到调用方上下文的可执行工具
    /// </summary>
    /// <remarks>
    /// 操作工具在调用方的 Baggage、截止时间与区域下执行
    /// </remarks>
    /// <param name="caller">调用方的调用上下文</param>
    /// <returns>可执行的工具，按名字排序</returns>
    IReadOnlyList<AITool> Bind(InvocationContext caller);
}
