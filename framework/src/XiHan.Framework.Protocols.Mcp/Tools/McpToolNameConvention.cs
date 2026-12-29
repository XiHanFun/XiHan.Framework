// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Mcp.Tools;

/// <summary>
/// 从操作 ID 推导 tool 名（<c>spec/conventions/operation-ids.md</c>）
/// </summary>
/// <remarks>
/// <c>{resource}_{verb}</c>，如 <c>orders.create</c> → <c>orders_create</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class McpToolNameConvention
{
    /// <summary>
    /// 推导 tool 名
    /// </summary>
    /// <remarks>
    /// 结果可能超过 <see cref="McpToolName.MaxLength"/>，由调用方校验并用配置覆盖
    /// </remarks>
    /// <param name="contract">操作契约</param>
    /// <returns>形如 <c>资源_动词</c> 的名字</returns>
    public static string Derive(OperationContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return contract.Resource + "_" + contract.Verb;
    }
}
