// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 密钥放在请求的哪里
/// </summary>
internal enum McpCredentialPlacement
{
    /// <summary>
    /// <c>Authorization: Bearer</c>
    /// </summary>
    Bearer,

    /// <summary>
    /// 指定的请求头
    /// </summary>
    Header,

    /// <summary>
    /// 指定的地址参数
    /// </summary>
    Query,
}
