// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// <c>Http</c> 活动用的 HTTP 客户端（单例，连接池寿命 2 分钟以跟随 DNS 变化）
/// </summary>
/// <remarks>
/// 流程定义里的地址不可信，缺省的客户端过出站地址策略（ADR-0117）。应用可在装配前注册自己的实例替换（如带代理、认证处理器），替换后由应用的客户端决定能连哪里
/// </remarks>
[ApiLevel(Stability.Experimental, "5.0")]
public sealed class WorkflowHttpClient : IDisposable
{
    /// <summary>
    /// 底层客户端
    /// </summary>
    private readonly HttpClient _client;

    /// <summary>
    /// 以过 <paramref name="addresses"/> 的默认处理器创建
    /// </summary>
    /// <param name="addresses">出站地址策略，决定能连哪些地址</param>
    public WorkflowHttpClient(OutboundAddressPolicy addresses)
        : this(CreateClient(addresses))
    {
    }

    /// <summary>
    /// 以给定客户端创建（超时由活动按属性控制，客户端自身的超时应为无限）
    /// </summary>
    /// <param name="client">底层客户端，随本对象一起释放</param>
    public WorkflowHttpClient(HttpClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <summary>
    /// 发送请求，读到响应头即交回
    /// </summary>
    /// <remarks>
    /// 正文由调用方读：<c>Http</c> 活动在同一个时限里读，读到上限即停，不先整体缓冲（ADR-0181）。客户端不另计时：<c>Http</c> 活动把它的超时按引擎的时钟落成令牌、与调用方令牌链接后传进来，令牌触发即以 <see cref="OperationCanceledException"/> 结束，超时与取消由活动按令牌归因（RFC-0021「HTTP 活动的超时与取消」）
    /// </remarks>
    /// <param name="request">要发送的请求，由调用方释放</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>读到响应头的响应，正文还没读，由调用方释放</returns>
    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();

    /// <summary>
    /// 建默认客户端
    /// </summary>
    /// <param name="addresses">出站地址策略，决定能连哪些地址</param>
    /// <returns>不另计时的客户端</returns>
    private static HttpClient CreateClient(OutboundAddressPolicy addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
        addresses.Apply(handler);
        return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
