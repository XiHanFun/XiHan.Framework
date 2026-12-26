// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
