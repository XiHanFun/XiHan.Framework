// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 读取一个外部 MCP 服务的工具清单得到的结果
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record McpToolListing
{
    /// <summary>
    /// 由 <see cref="McpConnector"/> 创建
    /// </summary>
    internal McpToolListing()
    {
    }

    /// <summary>
    /// 对方提供的全部工具
    /// </summary>
    /// <remarks>
    /// 没连上为 <see langword="null"/>；空列表表示连上了而对方一个工具都没有，与没连上不是一回事
    /// </remarks>
    public IReadOnlyList<McpRemoteTool>? Tools { get; internal init; }

    /// <summary>
    /// 没连上的原因
    /// </summary>
    /// <remarks>
    /// 连上了为 <see langword="null"/>。给配置服务的人看：超时是翻译过的文案，其余是抹掉密钥的异常消息，至多 500 个字符
    /// </remarks>
    public string? FailureReason { get; internal init; }

    /// <summary>
    /// 对方报的名称
    /// </summary>
    /// <remarks>
    /// 原样给出，没有截断；没报为 <see langword="null"/>
    /// </remarks>
    public string? ServerName { get; internal init; }

    /// <summary>
    /// 对方报的版本
    /// </summary>
    /// <remarks>
    /// 原样给出，没有截断；没报为 <see langword="null"/>
    /// </remarks>
    public string? ServerVersion { get; internal init; }

    /// <summary>
    /// 从连接到读完或失败用了多久
    /// </summary>
    public TimeSpan Elapsed { get; internal init; }
}
