// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using ModelContextProtocol.Client;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 到一个外部 MCP 服务的连接
/// </summary>
/// <param name="client">MCP 客户端</param>
/// <param name="http">这条连接自己的 HTTP 客户端</param>
internal sealed class McpConnection(McpClient client, HttpClient http) : IAsyncDisposable
{
    /// <summary>
    /// 断开时最多等多久
    /// </summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(3);

    /// <summary>
    /// MCP 客户端
    /// </summary>
    public McpClient Client { get; } = client;

    /// <summary>
    /// 断开
    /// </summary>
    /// <remarks>
    /// 断开时会告诉对方会话结束，对方不应答也不久等：到时间就关掉 HTTP 客户端，没完的请求随之取消
    /// </remarks>
    /// <returns>表示断开完成的任务</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Client.DisposeAsync().AsTask().WaitAsync(_patience).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException or HttpRequestException or IOException or InvalidOperationException)
        {
            // 要的结果已经拿到，对方没好好告别不影响回复
        }
        finally
        {
            http.Dispose();
        }
    }
}
