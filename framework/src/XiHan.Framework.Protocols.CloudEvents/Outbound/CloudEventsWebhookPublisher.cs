// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.CloudEvents.Inbound;

namespace XiHan.Framework.Protocols.CloudEvents.Outbound;

/// <summary>
/// 出站 Webhook 发布者
/// </summary>
/// <remarks>
/// 把信封以 CloudEvents（binary 或 structured）POST 到主题配置的 URL（<c>XiHan:Protocols:CloudEvents:Webhooks:&lt;主题&gt;</c>）；批量发布多条时用 batch 内容模式一次 POST，响应对整批生效。作为具体类型注册，不替换消息代理的 <see cref="IMessagePublisher"/>；非 2xx、连接失败与超时都是 UNAVAILABLE，由调用方决定重试（例如经发件箱）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class CloudEventsWebhookPublisher : IMessagePublisher
{
    /// <summary>
    /// 使用的命名 HttpClient
    /// </summary>
    /// <remarks>
    /// 应用可按此名配置超时、重试与基地址。主处理器缺省是过出站地址策略（<see cref="OutboundAddressPolicy"/>）、不写追踪上下文头（<see cref="CloudEventsProtocolOptions.PropagateTraceContext"/>）的 <see cref="SocketsHttpHandler"/>；调连接参数用 <c>UseSocketsHttpHandler</c> 配置同一个处理器，整个替换主处理器则由替换后的处理器决定能连哪里、是否传播
    /// </remarks>
    public const string HttpClientName = "xihan.protocols.cloudevents";

    /// <summary>
    /// HttpClient 工厂
    /// </summary>
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly CloudEventsProtocolOptions _options;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="httpClientFactory">按名取 HttpClient 的工厂</param>
    /// <param name="options">协议选项，取各主题的 Webhook 地址与出站内容模式</param>
    /// <param name="loggerFactory">日志工厂</param>
    public CloudEventsWebhookPublisher(IHttpClientFactory httpClientFactory, CloudEventsProtocolOptions options, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger<CloudEventsWebhookPublisher>();
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        TopicName.Validate(topic);
        ArgumentNullException.ThrowIfNull(envelope);
        // 主题没有配置 Webhook 地址：没有地方可发
        if (!_options.Webhooks.TryGetValue(topic, out var url))
        {
            return WebhookMissing(topic);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        CloudEventsHttpBinding.Write(envelope, request, _options.Outbound);
        return await SendAsync(request, topic, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> PublishManyAsync(string topic, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken)
    {
        TopicName.Validate(topic);
        ArgumentNullException.ThrowIfNull(envelopes);
        // 空集合：不发请求
        if (envelopes.Count == 0)
        {
            return [];
        }

        // 单条沿用配置的 binary / structured 模式；多条用 batch 内容模式一次 POST（接收方须支持 application/cloudevents-batch+json），一个响应对整批生效
        if (envelopes.Count == 1)
        {
            return [await PublishAsync(topic, envelopes[0], cancellationToken).ConfigureAwait(false)];
        }

        // 主题没有配置 Webhook 地址：整批每一项都是同一个错误
        if (!_options.Webhooks.TryGetValue(topic, out var url))
        {
            return Repeat(WebhookMissing(topic), envelopes.Count);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        CloudEventsHttpBinding.WriteBatch(envelopes, request);
        return Repeat(await SendAsync(request, topic, cancellationToken).ConfigureAwait(false), envelopes.Count);
    }

    /// <summary>
    /// 发送请求：2xx 成功，其余状态码为 Webhook 失败，连不上或超时为不可达
    /// </summary>
    /// <remarks>
    /// 结果只看状态码：读到响应头即判定，响应体一个字节也不读，接收方返回的正文再大也不进内存（ADR-0188）。调用方的令牌取消时照常抛出 <see cref="OperationCanceledException"/>（ADR-0379）
    /// </remarks>
    /// <param name="request">已经写好事件的请求，由调用方释放</param>
    /// <param name="topic">主题，用于错误与日志</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>2xx 为成功；其余状态码、连不上或超时为失败</returns>
    private async Task<Result> SendAsync(HttpRequestMessage request, string topic, CancellationToken cancellationToken)
    {
        try
        {
            // 不缓冲响应体：释放响应时连接随之中止或回池
            using var response = await _httpClientFactory.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? Result.Success()
                : Error.Unavailable(CloudEventsErrors.WebhookFailed, CloudEventsMessages.WebhookFailed, MessageArguments.Of(("topic", topic), ("status", (int)response.StatusCode)));
        }
        catch (HttpRequestException exception)
        {
            // 地址被策略拒绝时写拒绝的类型，运维一眼能看出不是对方的问题
            var type = exception.InnerException is OutboundAddressDeniedException denied ? denied.GetType() : exception.GetType();
            return Unreachable(topic, exception, type);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // 调用方没有取消却被取消：HttpClient.Timeout 到期（TaskCanceledException，内部异常是 TimeoutException）或处理器自己放弃了请求，
            // 与连不上一样是可恢复的失败；调用方取消时过滤条件不成立，照常抛出
            var type = exception.InnerException is TimeoutException timeout ? timeout.GetType() : exception.GetType();
            return Unreachable(topic, exception, type);
        }
    }

    /// <summary>
    /// 记下完整异常并构造 Webhook 不可达的错误
    /// </summary>
    /// <remarks>
    /// 连接与超时异常的消息常带订阅方的主机与端口：<c>reason</c> 只写 <paramref name="reason"/> 的类型全名，完整异常只进日志（ADR-0115）
    /// </remarks>
    /// <param name="topic">主题</param>
    /// <param name="exception">异常</param>
    /// <param name="reason">写进错误的异常类型</param>
    /// <returns>Webhook 不可达的错误</returns>
    private Error Unreachable(string topic, Exception exception, Type reason)
    {
        LogWebhookUnreachable(_logger, topic, exception);
        return Error.Unavailable(CloudEventsErrors.WebhookUnreachable, CloudEventsMessages.WebhookUnreachable, MessageArguments.Of(("topic", topic), ("reason", reason.FullName ?? reason.Name)));
    }

    /// <summary>
    /// 构造主题没有配置 Webhook 的错误
    /// </summary>
    /// <param name="topic">主题</param>
    /// <returns>找不到的错误，带上主题</returns>
    private static Error WebhookMissing(string topic) => Error.NotFound(CloudEventsErrors.WebhookMissing, CloudEventsMessages.WebhookMissing, MessageArguments.Of(("topic", topic)));

    /// <summary>
    /// 同一结果重复给每一项（一次 POST 的响应对整批生效）
    /// </summary>
    /// <param name="result">整批共用的结果</param>
    /// <param name="count">项数，与入参等长</param>
    /// <returns>每一项都是同一结果</returns>
    private static Result[] Repeat(Result result, int count)
    {
        var results = new Result[count];
        Array.Fill(results, result);
        return results;
    }

    /// <summary>
    /// Webhook 连不上或超时
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="topic">主题</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The CloudEvents webhook of topic '{Topic}' could not be reached or did not answer in time.")]
    private static partial void LogWebhookUnreachable(ILogger logger, string topic, Exception exception);
}
