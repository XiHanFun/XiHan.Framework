// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 连接外部 MCP 服务
/// </summary>
/// <remarks>
/// 单例，线程安全。用官方 SDK 走 Streamable HTTP，协议版本由它与对方协商；不声明任何客户端能力，对方不能反过来调用模型或向用户提问
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class McpConnector
{
    /// <summary>
    /// HTTP 处理器工厂
    /// </summary>
    private readonly IHttpMessageHandlerFactory _handlers;

    /// <summary>
    /// 时间源
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 会话的日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 向对方报的客户端名与版本
    /// </summary>
    private readonly Implementation _client;

    /// <summary>
    /// 创建（由 <see cref="McpClientFeature"/> 登记）
    /// </summary>
    /// <param name="handlers">HTTP 处理器工厂</param>
    /// <param name="clock">时间源</param>
    /// <param name="loggers">日志工厂</param>
    /// <param name="environment">宿主环境，取应用名；没有宿主时为 <see langword="null"/></param>
    internal McpConnector(IHttpMessageHandlerFactory handlers, TimeProvider clock, ILoggerFactory loggers, IHostEnvironment? environment)
    {
        _handlers = handlers;
        _clock = clock;
        _logger = loggers.CreateLogger<McpToolSession>();
        _client = new Implementation { Name = string.IsNullOrWhiteSpace(environment?.ApplicationName) ? FrameworkInfo.Name : environment.ApplicationName, Version = ApplicationVersion() };
    }

    /// <summary>
    /// 连上一个服务，读出它的全部工具
    /// </summary>
    /// <remarks>
    /// 没连上不是失败的调用：原因写在结果里。整个过程共用配置的时限
    /// </remarks>
    /// <param name="endpoint">连接配置</param>
    /// <param name="caller">调用上下文，取取消令牌与区域</param>
    /// <returns>工具清单，或没连上的原因</returns>
    /// <exception cref="OperationCanceledException">调用方取消了</exception>
    public async Task<McpToolListing> ListToolsAsync(McpEndpoint endpoint, InvocationContext caller)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(caller);
        var started = _clock.GetTimestamp();
        using var timer = StartTimer(endpoint);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller.CancellationToken, timer.Token);
        try
        {
            var connection = await ConnectAsync(endpoint, deadline.Token).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var tools = await connection.Client.ListToolsAsync(cancellationToken: deadline.Token).ConfigureAwait(false);
                return new McpToolListing
                {
                    Tools = [.. tools.Select(static tool => tool.ProtocolTool).Select(static tool => new McpRemoteTool(tool.Name, tool.Description, tool.InputSchema, tool.Annotations?.ReadOnlyHint == true))],
                    ServerName = connection.Client.ServerInfo?.Name,
                    ServerVersion = connection.Client.ServerInfo?.Version,
                    Elapsed = _clock.GetElapsedTime(started),
                };
            }
        }
        catch (Exception exception) when (!caller.CancellationToken.IsCancellationRequested)
        {
            // 超时与对方报的错都算没连上；只有调用方自己取消才往外抛
            return new McpToolListing
            {
                FailureReason = IsTimeout(exception, timer) ? caller.Localize(AIMessages.McpTimeout, MessageArguments.Of(("seconds", Seconds(endpoint)))) : endpoint.ReasonOf(exception),
                Elapsed = _clock.GetElapsedTime(started),
            };
        }
    }

    /// <summary>
    /// 开一个会话，给一次回复用
    /// </summary>
    /// <remarks>
    /// 只是准备，不连接；用完要释放
    /// </remarks>
    /// <param name="caller">调用上下文，交给模型的文案按它的区域翻译</param>
    /// <returns>还没有工具的会话</returns>
    public McpToolSession OpenSession(InvocationContext caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return new McpToolSession(this, caller, _logger);
    }

    /// <summary>
    /// 连上一个服务
    /// </summary>
    /// <remarks>
    /// 连不上、对方拒绝或超时都抛出异常
    /// </remarks>
    /// <param name="endpoint">连接配置</param>
    /// <param name="cancellationToken">取消令牌，时限由调用处放在里面</param>
    /// <returns>连接，用完要断开</returns>
    internal async Task<McpConnection> ConnectAsync(McpEndpoint endpoint, CancellationToken cancellationToken)
    {
        // 处理器链由工厂管理、各条连接共用，断开时只关自己这一层
        var http = new HttpClient(new McpEndpointHandler(endpoint) { InnerHandler = _handlers.CreateHandler(McpClientFeature.HttpClientName) }, disposeHandler: false) { Timeout = endpoint.Timeout };
        try
        {
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions
                {
                    Endpoint = endpoint.Address,
                    Name = endpoint.Name,
                    TransportMode = HttpTransportMode.StreamableHttp,
                    // 只发请求等结果，不另开一条长连接听对方的通知
                    EnableStandaloneGetStream = false,
                    ConnectionTimeout = endpoint.Timeout,
                },
                http);
            var options = new McpClientOptions { ClientInfo = _client, InitializationTimeout = endpoint.Timeout };
            // SDK 失败时会先向对方结束会话再报错，不等它：到时限就返回
            var client = await McpClient.CreateAsync(transport, options, cancellationToken: cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            return new McpConnection(client, http);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 开始一次调用的计时
    /// </summary>
    /// <param name="endpoint">连接配置</param>
    /// <returns>到时限即取消的令牌源</returns>
    internal CancellationTokenSource StartTimer(McpEndpoint endpoint) => new(endpoint.Timeout, _clock);

    /// <summary>
    /// 这次失败是不是因为到了时限
    /// </summary>
    /// <remarks>
    /// 调用方的取消要先排除。HttpClient 与 SDK 的时限和计时器一样长，可能先触发，它们报的是取消或 <see cref="TimeoutException"/>
    /// </remarks>
    /// <param name="exception">异常</param>
    /// <param name="timer">这次调用的计时</param>
    /// <returns>到了时限为真</returns>
    internal static bool IsTimeout(Exception exception, CancellationTokenSource timer)
        => timer.IsCancellationRequested || exception is OperationCanceledException or TimeoutException;

    /// <summary>
    /// 文案里的时限
    /// </summary>
    /// <param name="endpoint">连接配置</param>
    /// <returns>秒数，不足一秒按一秒</returns>
    internal static int Seconds(McpEndpoint endpoint) => Math.Max(1, (int)endpoint.Timeout.TotalSeconds);

    /// <summary>
    /// 应用的版本
    /// </summary>
    /// <remarks>
    /// 入口程序集的信息版本去掉构建元数据，没有时取程序集版本，都取不到为 <c>0.0.0</c>；与 MCP 服务端报的版本取法相同
    /// </remarks>
    /// <returns>版本文本</returns>
    private static string ApplicationVersion()
    {
        var entry = Assembly.GetEntryAssembly();
        var informational = entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        // 信息版本形如 1.2.3+提交哈希，只留加号前面的部分
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+', StringComparison.Ordinal);
            return plus > 0 ? informational[..plus] : informational;
        }

        return entry?.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
