// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Extensions.AI;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 交给模型的一个外部 MCP 工具
/// </summary>
/// <param name="tool">登记的工具</param>
/// <param name="server">所属服务在这次会话里的调用</param>
internal sealed class McpToolFunction(McpToolBinding tool, McpServerLink server) : AIFunction
{
    /// <inheritdoc />
    public override string Name { get; } = tool.Name;

    /// <inheritdoc />
    public override string Description { get; } = tool.Description ?? string.Empty;

    /// <inheritdoc />
    public override JsonElement JsonSchema { get; } = tool.InputSchema;

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        => await server.CallAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
}
