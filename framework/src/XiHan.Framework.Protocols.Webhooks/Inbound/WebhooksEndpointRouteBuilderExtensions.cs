// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
    /// <param name="endpoints">路由构建器</param>
    /// <returns>端点约定构建器，可继续加主机名、限流等约定</returns>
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
    /// <returns>端点约定构建器，可继续加主机名、限流等约定</returns>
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

        // 类型之后的任意子路径也收下，原样记进报文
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
    /// <param name="httpContext">当前请求</param>
    /// <param name="processor">验签、派发与调用的共用流程</param>
    private static async Task HandleAsync(HttpContext httpContext, WebhookProcessor processor)
    {
        var cancellationToken = httpContext.RequestAborted;
        // 应用还没就绪或正在停止：请发送方稍后重试
        if (!processor.App.State.IsServing())
        {
            await WriteProblemAsync(httpContext, Error.Unavailable(KernelErrors.NotServing, KernelMessages.NotServing, MessageArguments.Of(("state", processor.App.State.ToString())))).ConfigureAwait(false);
            return;
        }

        var kind = httpContext.Request.RouteValues["kind"] as string ?? string.Empty;
        // 没有这个类型的接收方：地址写错了，或者没有登记
        if (!processor.Receivers.Find(kind).TryGetValue(out var registration))
        {
            await WriteProblemAsync(httpContext, Error.NotFound(WebhooksErrors.ReceiverUnknown, WebhooksMessages.ReceiverUnknown, MessageArguments.Of(("kind", kind)))).ConfigureAwait(false);
            return;
        }

        // 来源地址在读请求体之前判定：不放行的来源连请求体都不让宿主缓冲
        var services = httpContext.RequestServices;
        var address = RemoteAddressOf(httpContext);
        // 全部钩子都放行才继续，任何一个不放行即拒绝
        foreach (var filter in services.GetServices<IWebhookSourceFilter>())
        {
            if (!await filter.AllowsAsync(kind, address, cancellationToken).ConfigureAwait(false))
            {
                await WriteProblemAsync(httpContext, Error.Denied(WebhooksErrors.AddressDenied, WebhooksMessages.AddressDenied, MessageArguments.Of(("kind", kind)))).ConfigureAwait(false);
                return;
            }
        }

        // 上限由接收方自己定，所以先解析出接收方再读请求体
        var receiver = registration.Resolve(services);
        var body = await HttpInvocation.ReadBodyAsync(httpContext, receiver.MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        // 请求体超过这个接收方的上限：没有写进存储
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
            // 存储写不下：报文没有留底，答复失败请发送方重试
            LogSaveFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WebhooksEndpointRouteBuilderExtensions)), exception, kind, webhook.Id);
            await WriteProblemAsync(httpContext, Error.Unavailable(WebhooksErrors.StoreUnavailable, WebhooksMessages.StoreUnavailable, MessageArguments.Of(("kind", kind)))).ConfigureAwait(false);
            return;
        }

        // 验签的结果由共用流程写回存储，这里只管怎么应答
        var verified = await processor.VerifyAsync(services, receiver, webhook, cancellationToken).ConfigureAwait(false);
        // 验签不过：交给接收方按对方的约定应答，不派发
        if (verified.IsFailure)
        {
            await receiver.WriteAckAsync(httpContext.Response, new WebhookAck { Webhook = webhook, Verified = false, Outcome = verified }, cancellationToken).ConfigureAwait(false);
            return;
        }

        // 先存后应答：放进后台队列就答复成功，处理在后台进行
        if (receiver.Processing == WebhookProcessing.Defer)
        {
            // 放进了队列：报文已经接受，马上应答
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

        // 先处理后应答：在请求内处理完，把处理结果与操作的响应交给接收方应答
        var processed = await processor.ProcessAsync(services, receiver, webhook, attempt: 1, live: true, cancellationToken).ConfigureAwait(false);
        await receiver.WriteAckAsync(httpContext.Response, new WebhookAck { Webhook = webhook, Verified = true, Outcome = processed.Result.Outcome, Response = processed.Response }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 组成原始报文
    /// </summary>
    /// <remarks>
    /// 标识是按接收时刻有序的 UUID v7；头按每个值一项记下，<c>Cookie</c> 不记
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="kind">接收方类型</param>
    /// <param name="body">请求体的原始字节</param>
    /// <param name="address">对端地址；没有时为 <see langword="null"/></param>
    /// <param name="receivedAt">收到报文的时刻，标识也按它生成</param>
    /// <returns>原始报文</returns>
    private static InboundWebhook Capture(HttpContext httpContext, string kind, byte[] body, IPAddress? address, DateTimeOffset receivedAt)
    {
        var request = httpContext.Request;
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var (name, values) in request.Headers)
        {
            // Cookie 与第三方回调无关，不把它留进存储
            if (string.Equals(name, CookieHeader, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var value in values)
            {
                headers.Add(new KeyValuePair<string, string>(name, value ?? string.Empty));
            }
        }

        // 把宿主的路径前缀也算上：有的发送方按完整路径签名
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
    /// <param name="httpContext">当前请求</param>
    /// <returns>对端地址；没有时为 <see langword="null"/></returns>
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
    /// <param name="httpContext">当前请求</param>
    /// <param name="error">拒绝的原因</param>
    private static async Task WriteProblemAsync(HttpContext httpContext, Error error)
    {
        string? detail = null;
        // 没有装配本地化时没有翻译过的说明
        if (httpContext.RequestServices.GetService<IMessageLocalizer>() is { } localizer)
        {
            var locale = localizer.Options.Negotiate(HttpInvocation.AcceptedLocales(httpContext));
            // 消息目录里有这条文案才翻译，并报出实际用的区域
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
        // 先写进缓冲区再一次写出，序列化不在响应流上同步写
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
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="kind">接收方类型</param>
    /// <param name="id">报文标识</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The inbound webhook '{Id}' of kind '{Kind}' could not be saved to the store; it was not verified or processed.")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception, string kind, string id);
}
