// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Inbound;

/// <summary>
/// 入站 Webhook 端点
/// </summary>
/// <remarks>
/// <c>GET</c> / <c>POST</c> <c>{prefix}/{kind}/{**subpath}</c>：按类型找到接收方，来源地址钩子放行后有界地读请求体，原始报文写进存储，接收方验签，再按处理方式派发并以服务身份调用内部操作，最后由接收方按对方的格式应答（<c>spec/protocol/webhooks.md</c>）。端点不经宿主的内核管道：不认 <c>Authorization</c> 与 <c>Cookie</c>，交给接收方之前的拒绝由端点自己写成 Problem Details
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static partial class WebhooksEndpointRouteBuilderExtensions
{
    /// <summary>
    /// 缺省的路由前缀
    /// </summary>
    public const string DefaultPrefix = "/webhooks";

    /// <summary>
    /// 端点名
    /// </summary>
    public const string EndpointName = "xihan.protocols.webhooks";

    /// <summary>
    /// 不进原始报文的请求头
    /// </summary>
    /// <remarks>
    /// 端点不认 Cookie，浏览器带来的会话不该落进存储
    /// </remarks>
    private const string CookieHeader = "Cookie";

    /// <summary>
    /// 在 <see cref="DefaultPrefix"/> 下映射入站端点
    /// </summary>
    /// <remarks>
    /// 同 <see cref="MapXiHanWebhooks(IEndpointRouteBuilder, string)"/>
    /// </remarks>
    public static IEndpointConventionBuilder MapXiHanWebhooks(this IEndpointRouteBuilder endpoints)
        => MapXiHanWebhooks(endpoints, DefaultPrefix);

    /// <summary>
    /// 映射入站端点
    /// </summary>
    /// <remarks>
    /// 需要 <see cref="WebhooksProtocolFeature"/> 已装配。端点带 <see cref="PipelineBypassMetadata"/>，挂 <c>RequireXiHan*</c> 即启动失败（<c>SECURITY_VALIDATION_008</c>）：发送方没有本系统的凭据，身份只由接收方验签确定。宿主要再加限制时用 ASP.NET Core 的约定（主机名、限流等）或来源地址钩子。
    /// 本节点没有 <see cref="NodeRoles.Http"/> 角色时不映射，返回不含端点的路由组（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <param name="prefix">路由前缀，以 <c>/</c> 开头、不以 <c>/</c> 结尾</param>
    public static IEndpointConventionBuilder MapXiHanWebhooks(this IEndpointRouteBuilder endpoints, string prefix)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        if (!prefix.StartsWith('/') || (prefix.Length > 1 && prefix.EndsWith('/')))
        {
            throw new ArgumentException($"The webhook route prefix '{prefix}' must start with '/' and must not end with '/'.", nameof(prefix));
        }

        var processor = endpoints.ServiceProvider.GetService<WebhookProcessor>()
            ?? throw new FrameworkException(KernelErrors.InvalidAppState, "MapXiHanWebhooks() requires the webhooks protocol feature; add UseFeature<WebhooksProtocolFeature>() to the application.");
        // 装配错误在每个节点上都报出，之后才看角色：没有 http 角色的节点返回空的路由组
        if (!endpoints.ServiceProvider.GetRequiredService<NodeRoles>().Has(NodeRoles.Http))
        {
            return endpoints.MapGroup(string.Empty);
        }

        var pattern = prefix.TrimEnd('/') + "/{kind}/{**subpath}";
        var builder = endpoints.MapMethods(pattern, [HttpMethods.Get, HttpMethods.Post], httpContext => HandleAsync(httpContext, processor)).WithName(EndpointName);
        return PipelineBypassMetadata.BypassXiHanPipeline(builder);
    }

    /// <summary>
    /// 端点处理
    /// </summary>
    /// <remarks>
    /// 判定顺序：服务状态 → 接收方 → 来源地址 → 请求体上限 → 写进存储 → 验签 → 处理。前四步与写不下的拒绝不知道报文真伪，写成 Problem Details；之后交给接收方应答
    /// </remarks>
    private static async Task HandleAsync(HttpContext httpContext, WebhookProcessor processor)
    {
        var cancellationToken = httpContext.RequestAborted;
        if (!processor.App.State.IsServing())
        {
            await WriteProblemAsync(httpContext, Error.Unavailable(KernelErrors.NotServing, KernelMessages.NotServing, MessageArguments.Of(("state", processor.App.State.ToString())))).ConfigureAwait(false);
            return;
        }

        var kind = httpContext.Request.RouteValues["kind"] as string ?? string.Empty;
        if (!processor.Receivers.Find(kind).TryGetValue(out var registration))
        {
            await WriteProblemAsync(httpContext, Error.NotFound(WebhooksErrors.ReceiverUnknown, WebhooksMessages.ReceiverUnknown, MessageArguments.Of(("kind", kind)))).ConfigureAwait(false);
            return;
        }

        // 来源地址在读请求体之前判定：不放行的来源连请求体都不让宿主缓冲
        var services = httpContext.RequestServices;
        var address = RemoteAddressOf(httpContext);
        foreach (var filter in services.GetServices<IWebhookSourceFilter>())
        {
            if (!await filter.AllowsAsync(kind, address, cancellationToken).ConfigureAwait(false))
            {
                await WriteProblemAsync(httpContext, Error.Denied(WebhooksErrors.AddressDenied, WebhooksMessages.AddressDenied, MessageArguments.Of(("kind", kind)))).ConfigureAwait(false);
                return;
            }
        }

        var receiver = registration.Resolve(services);
        var body = await HttpInvocation.ReadBodyAsync(httpContext, receiver.MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (!body.TryGetValue(out var bytes))
        {
            await WriteProblemAsync(httpContext, Error.Validation(WebhooksErrors.BodyTooLarge, WebhooksMessages.BodyTooLarge, MessageArguments.Of(("kind", kind), ("max", receiver.MaxBodyBytes)))).ConfigureAwait(false);
            return;
        }

        var webhook = Capture(httpContext, kind, bytes, address, processor.Clock.GetUtcNow());

        // 先写下再验签：伪造与验签失败的报文也留在存储里供排查；写不下时不验签、不处理，让发送方重试
        try
        {
            await services.GetRequiredService<IInboundWebhookStore>().SaveAsync(webhook, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogSaveFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WebhooksEndpointRouteBuilderExtensions)), exception, kind, webhook.Id);
            await WriteProblemAsync(httpContext, Error.Unavailable(WebhooksErrors.StoreUnavailable, WebhooksMessages.StoreUnavailable, MessageArguments.Of(("kind", kind)))).ConfigureAwait(false);
            return;
        }

        var verified = await processor.VerifyAsync(services, receiver, webhook, cancellationToken).ConfigureAwait(false);
        if (verified.IsFailure)
        {
            await receiver.WriteAckAsync(httpContext.Response, new WebhookAck { Webhook = webhook, Verified = false, Outcome = verified }, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (receiver.Processing == WebhookProcessing.Defer)
        {
            if (processor.TryDefer(registration, webhook))
            {
                await receiver.WriteAckAsync(httpContext.Response, new WebhookAck { Webhook = webhook, Verified = true, Deferred = true, Outcome = Result.Success() }, cancellationToken).ConfigureAwait(false);
                return;
            }

            // 队列满：报文没有被接受，记成处理失败并按失败应答，发送方稍后重试
            var full = Error.Unavailable(WebhooksErrors.DeferredFull, WebhooksMessages.DeferredFull, MessageArguments.Of(("kind", kind), ("capacity", processor.Options.DeferredCapacity)));
            await processor.RecordProcessingAsync(services, webhook, new WebhookProcessingResult { Outcome = full, Attempt = 1, ProcessedAt = processor.Clock.GetUtcNow() }).ConfigureAwait(false);
            await receiver.WriteAckAsync(httpContext.Response, new WebhookAck { Webhook = webhook, Verified = true, Outcome = full }, cancellationToken).ConfigureAwait(false);
            return;
        }

        var processed = await processor.ProcessAsync(services, receiver, webhook, attempt: 1, live: true, cancellationToken).ConfigureAwait(false);
        await receiver.WriteAckAsync(httpContext.Response, new WebhookAck { Webhook = webhook, Verified = true, Outcome = processed.Result.Outcome, Response = processed.Response }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 组成原始报文
    /// </summary>
    /// <remarks>
    /// 标识是按接收时刻有序的 UUID v7；头按每个值一项记下，<c>Cookie</c> 不记
    /// </remarks>
    private static InboundWebhook Capture(HttpContext httpContext, string kind, byte[] body, IPAddress? address, DateTimeOffset receivedAt)
    {
        var request = httpContext.Request;
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var (name, values) in request.Headers)
        {
            if (string.Equals(name, CookieHeader, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var value in values)
            {
                headers.Add(new KeyValuePair<string, string>(name, value ?? string.Empty));
            }
        }

        var path = request.PathBase.Add(request.Path).Value;
        return new InboundWebhook
        {
            Id = Guid.CreateVersion7(receivedAt).ToString("N"),
            Kind = kind,
            Method = request.Method,
            Path = string.IsNullOrEmpty(path) ? "/" : path,
            Subpath = request.RouteValues["subpath"] as string ?? string.Empty,
            QueryString = request.QueryString.Value ?? string.Empty,
            Headers = headers,
            Body = body,
            RemoteAddress = address?.ToString(),
            ReceivedAt = receivedAt,
        };
    }

    /// <summary>
    /// 连接的对端地址
    /// </summary>
    /// <remarks>
    /// 宿主在端点之前启用转发头处理时为改写后的客户端地址；IPv4 映射的 IPv6 还原为 IPv4
    /// </remarks>
    private static IPAddress? RemoteAddressOf(HttpContext httpContext)
    {
        var address = httpContext.Connection.RemoteIpAddress;
        return address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
    }

    /// <summary>
    /// 把交给接收方之前的拒绝写成 RFC 9457 Problem Details
    /// </summary>
    /// <remarks>
    /// 状态由错误码的 KIND 映射；装配了本地化时 <c>detail</c> 按 <c>Accept-Language</c> 协商的区域翻译并带 <c>Content-Language</c>。端点不经内核管道，没有调用上下文：trace-id 取宿主当前的 Activity
    /// </remarks>
    private static async Task WriteProblemAsync(HttpContext httpContext, Error error)
    {
        string? detail = null;
        if (httpContext.RequestServices.GetService<IMessageLocalizer>() is { } localizer)
        {
            var locale = localizer.Options.Negotiate(HttpInvocation.AcceptedLocales(httpContext));
            if (localizer.Resolve(error, locale).TryGetValue(out var localized))
            {
                detail = localized.Text;
                httpContext.Response.Headers.ContentLanguage = localized.Locale;
            }
        }

        var traceId = Activity.Current?.TraceId.ToHexString() ?? string.Empty;
        var problem = ProblemResponse.FromError(error, httpContext.Request.Path.ToString(), traceId, detail);
        httpContext.Response.StatusCode = problem.Status;
        httpContext.Response.ContentType = "application/problem+json";
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            problem.WriteTo(writer);
        }

        await httpContext.Response.Body.WriteAsync(buffer.WrittenMemory, httpContext.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// 记录存储写不下收到的报文
    /// </summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "The inbound webhook '{Id}' of kind '{Kind}' could not be saved to the store; it was not verified or processed.")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception, string kind, string id);
}
