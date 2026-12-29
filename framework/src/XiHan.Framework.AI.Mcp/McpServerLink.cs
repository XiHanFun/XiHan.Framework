// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 一次会话里对一个外部 MCP 服务的调用
/// </summary>
/// <param name="endpoint">连接配置</param>
/// <param name="connector">连接器</param>
/// <param name="caller">调用上下文</param>
/// <param name="logger">日志</param>
internal sealed partial class McpServerLink(McpEndpoint endpoint, McpConnector connector, InvocationContext caller, ILogger logger) : IAsyncDisposable
{
    /// <summary>
    /// 同一时刻只由一个调用去连
    /// </summary>
    /// <remarks>
    /// 释放时拿到之后不再放开，之后没有调用能再连上
    /// </remarks>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 释放时取消还没完的调用
    /// </summary>
    private readonly CancellationTokenSource _closing = new();

    /// <summary>
    /// 连上之后的连接
    /// </summary>
    private McpConnection? _connection;

    /// <summary>
    /// 这次会话里已经连失败过
    /// </summary>
    private bool _unreachable;

    /// <summary>
    /// 调用一个工具
    /// </summary>
    /// <param name="tool">登记的工具</param>
    /// <param name="arguments">模型给的参数</param>
    /// <param name="cancellationToken">驱动它的聊天调用的取消令牌：调用方取消，或 Provider 超时</param>
    /// <returns>交给模型的内容：成功是文字，失败是 <c>{"error","message"}</c></returns>
    public async ValueTask<object> CallAsync(McpToolBinding tool, AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        // 每次调用一份时限，第一次调用连同连接一起算
        using var timer = connector.StartTimer(endpoint);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token, _closing.Token);
        try
        {
            // 前面已经连失败过，直接告诉模型，不让提问的人再等一遍
            if (await ConnectAsync(deadline.Token).ConfigureAwait(false) is not { } connection)
            {
                return CallFailed(tool);
            }

            var result = await connection.Client.CallToolAsync(tool.RemoteName, new Dictionary<string, object?>(arguments, StringComparer.Ordinal), cancellationToken: deadline.Token).ConfigureAwait(false);
            var text = McpText.Of(result);
            // 对方说工具没有执行成：原因照样交给模型，它可能改了参数再试；没说原因的给统一的文案
            if (result.IsError == true)
            {
                return text.Length > 0 ? Failure(AIErrors.McpToolFailed, Fit(text)) : CallFailed(tool);
            }

            return text.Length > 0 ? Fit(text) : caller.Localize(AIMessages.McpResultEmpty);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // 聊天调用自己停了：不当成工具失败，SDK 报的是别的异常时也换成取消
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (McpProtocolException exception)
        {
            // 对方按协议拒绝了这次调用（如参数不对），原因对模型有用
            var reason = endpoint.ReasonOf(exception);
            LogCallFailed(logger, tool.Name, endpoint.Name, reason);
            return Failure(AIErrors.McpToolFailed, reason);
        }
        catch (Exception exception) when (!_closing.IsCancellationRequested && McpConnector.IsTimeout(exception, timer))
        {
            LogCallTimedOut(logger, tool.Name, endpoint.Name, endpoint.Timeout);
            return Failure(AIErrors.McpToolTimeout, caller.Localize(AIMessages.McpCallTimeout, MessageArguments.Of(("name", tool.RemoteName), ("seconds", McpConnector.Seconds(endpoint)))));
        }
        catch (Exception exception)
        {
            // 连不上、断线、对方返回错误页等：细节只进日志，模型只需要知道没调成
            LogCallFailed(logger, tool.Name, endpoint.Name, endpoint.ReasonOf(exception));
            return CallFailed(tool);
        }
    }

    /// <summary>
    /// 断开
    /// </summary>
    /// <returns>表示断开完成的任务</returns>
    public async ValueTask DisposeAsync()
    {
        // 先取消没完的调用，再等正在连的那一个退出来：不然它可能在释放之后才连上，没人去断开
        await _closing.CancelAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 取这次会话里的连接，还没连就去连
    /// </summary>
    /// <param name="cancellationToken">取消令牌，带着这次调用的时限</param>
    /// <returns>连接；前面已经连失败过为 <see langword="null"/>，这次连不上即抛出</returns>
    private async Task<McpConnection?> ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connection is null && !_unreachable)
            {
                // 先当作连不上，连上了再改回来：抛出的路径不用逐个处理
                _unreachable = true;
                _connection = await connector.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
                _unreachable = false;
            }

            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 抹掉密钥，过长的截断
    /// </summary>
    /// <param name="text">对方返回的文字</param>
    /// <returns>能交给模型的文字</returns>
    private string Fit(string text)
    {
        // 先抹再截：密钥被截成半截就认不出来了；截断的地方告诉模型后面还有
        var redacted = endpoint.Redact(text);
        return redacted.Length <= McpToolSession.MaxResultLength ? redacted : McpText.Clip(redacted, McpToolSession.MaxResultLength) + caller.Localize(AIMessages.McpResultTruncated);
    }

    /// <summary>
    /// 没调成，原因不告诉模型
    /// </summary>
    /// <param name="tool">登记的工具</param>
    /// <returns><c>{"error","message"}</c></returns>
    private JsonElement CallFailed(McpToolBinding tool)
        => Failure(AIErrors.McpToolFailed, caller.Localize(AIMessages.McpCallFailed, MessageArguments.Of(("name", tool.RemoteName))));

    /// <summary>
    /// 交给模型的失败，形状与操作工具失败时相同
    /// </summary>
    /// <param name="code">错误码</param>
    /// <param name="message">原因</param>
    /// <returns><c>{"error","message"}</c></returns>
    private static JsonElement Failure(string code, string message)
        => JsonElement.Parse(new JsonObject { ["error"] = code, ["message"] = message }.ToJsonString());

    /// <summary>
    /// 记一次没调成
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="tool">交给模型的工具名</param>
    /// <param name="server">服务的名字</param>
    /// <param name="reason">抹掉密钥的原因</param>
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Calling the tool {Tool} of the MCP server {Server} failed: {Reason}")]
    private static partial void LogCallFailed(ILogger logger, string tool, string server, string reason);

    /// <summary>
    /// 记一次超时
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="tool">交给模型的工具名</param>
    /// <param name="server">服务的名字</param>
    /// <param name="timeout">时限</param>
    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The tool {Tool} of the MCP server {Server} did not respond within {Timeout}")]
    private static partial void LogCallTimedOut(ILogger logger, string tool, string server, TimeSpan timeout);
}
