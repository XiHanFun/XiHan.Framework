// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 一次回复里用到的外部 MCP 工具
/// </summary>
/// <remarks>
/// 一次回复开一个，说完释放：不同的人不共用对方的会话，改了配置下一次回复就生效。模型真的调用了工具才去连，同一个服务只连一次；没调成的原因作为 <c>{"error","message"}</c> 交给模型，不抛异常。登记工具不能多线程同时进行，调用可以
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class McpToolSession : IAsyncDisposable
{
    /// <summary>
    /// 一次调用交给模型的内容最多多少个字符，超过即截断
    /// </summary>
    public const int MaxResultLength = 32 * 1024;

    /// <summary>
    /// 连接器
    /// </summary>
    private readonly McpConnector _connector;

    /// <summary>
    /// 调用上下文
    /// </summary>
    private readonly InvocationContext _caller;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 用到的服务
    /// </summary>
    private readonly Dictionary<McpEndpoint, McpServerLink> _servers = [];

    /// <summary>
    /// 登记的工具，按名字排序
    /// </summary>
    /// <remarks>
    /// 次序固定，同样的一组工具每次交给模型的都一样
    /// </remarks>
    private readonly SortedDictionary<string, AITool> _tools = new(StringComparer.Ordinal);

    /// <summary>
    /// 已经释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 创建（由 <see cref="McpConnector.OpenSession"/> 调用）
    /// </summary>
    /// <param name="connector">连接器</param>
    /// <param name="caller">调用上下文</param>
    /// <param name="logger">日志</param>
    internal McpToolSession(McpConnector connector, InvocationContext caller, ILogger logger)
    {
        _connector = connector;
        _caller = caller;
        _logger = logger;
    }

    /// <summary>
    /// 登记过的全部工具，按名字的序数次序
    /// </summary>
    /// <remarks>
    /// 放进聊天请求的 <c>ExtraTools</c>；每次读取都是一份新的副本
    /// </remarks>
    public IReadOnlyList<AITool> Tools => [.. _tools.Values];

    /// <summary>
    /// 登记一个服务里要交给模型的工具
    /// </summary>
    /// <remarks>
    /// 只登记，不连接。有一个不合要求就一个都不登记
    /// </remarks>
    /// <param name="endpoint">连接配置</param>
    /// <param name="tools">要交给模型的工具</param>
    /// <exception cref="ArgumentException">名字不合工具名的文法、在会话里重复，对方的工具名为空，或输入 Schema 不是 JSON 对象</exception>
    /// <exception cref="ObjectDisposedException">会话已经释放</exception>
    public void Add(McpEndpoint endpoint, IReadOnlyList<McpToolBinding> tools)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(tools);
        ObjectDisposedException.ThrowIf(_disposed, this);
        // 先全部核对完再登记，不留下登记了一半的工具
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            if (!AIIdentifiers.IsValidToolName(tool.Name))
            {
                throw new ArgumentException($"'{tool.Name}' is not a valid tool name.", nameof(tools));
            }

            // 模型按名字发起调用，重名就分不清该执行哪一个
            if (_tools.ContainsKey(tool.Name) || !names.Add(tool.Name))
            {
                throw new ArgumentException($"The tool '{tool.Name}' has already been added.", nameof(tools));
            }

            if (string.IsNullOrEmpty(tool.RemoteName))
            {
                throw new ArgumentException($"The tool '{tool.Name}' has no remote name.", nameof(tools));
            }

            if (tool.InputSchema.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"The input schema of the tool '{tool.Name}' is not a JSON object.", nameof(tools));
            }
        }

        // 同一个服务分几次登记也共用一条连接
        if (!_servers.TryGetValue(endpoint, out var server))
        {
            server = new McpServerLink(endpoint, _connector, _caller, _logger);
            _servers.Add(endpoint, server);
        }

        foreach (var tool in tools)
        {
            _tools.Add(tool.Name, new McpToolFunction(tool, server));
        }
    }

    /// <summary>
    /// 断开这次回复里连上的服务
    /// </summary>
    /// <remarks>
    /// 还没完的调用随之取消；对方不应答时每个服务至多等 3 秒。可以重复释放
    /// </remarks>
    /// <returns>表示全部断开的任务</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await Task.WhenAll(_servers.Values.Select(static server => server.DisposeAsync().AsTask())).ConfigureAwait(false);
    }
}
