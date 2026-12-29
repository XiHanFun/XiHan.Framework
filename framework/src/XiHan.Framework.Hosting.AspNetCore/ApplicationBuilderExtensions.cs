// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Hosting.AspNetCore.Health;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Validation;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;
using XiHan.Framework.Security.Abstractions.Authorization;

namespace XiHan.Framework.Hosting.AspNetCore;

/// <summary>
/// ASP.NET Core 管道与端点的接入点
/// </summary>
/// <remarks>
/// <c>AddXiHan()</c> 由内核的 <c>IHostApplicationBuilder</c> 扩展提供
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static partial class ApplicationBuilderExtensions
{
    /// <summary>
    /// 让其余 ASP.NET Core 管道在内核管道内执行
    /// </summary>
    /// <remarks>
    /// 请求头翻译为调用上下文，端点元数据上的 <see cref="AuthorizationRequirement"/> 与 <see cref="OperationDescriptor"/> 进入上下文（带 <see cref="OperationPayloadBinder"/> 时先绑定载荷），失败结果在响应未开始时以 Problem Details 回写（装配了本地化时 <c>detail</c> 按调用方区域翻译）；成功时用端点元数据上的 <see cref="OperationResponseWriter"/> 在管道结束之后写出：操作端点放下的响应在 Transaction 阶段提交之后才写出（ADR-0375），端点没有执行（幂等回放）时写出上下文里的响应，响应写不出时与端点里写不出一样以 <c>KERNEL_UNEXPECTED_001</c> 的 Problem Details 结束、记一条 Error 日志（ADR-0357）；应用未就绪时返回 503。带 <see cref="PipelineBypassMetadata"/> 的端点（含探针）不经过内核管道。宿主建请求管道时（路由已全部映射）核对端点元数据上的授权要求引用的策略都存在，引用了不存在的策略或未登记的权限码即启动失败（<c>SECURITY_VALIDATION_004</c>，ADR-0080）。放在路由之后
    /// </remarks>
    /// <param name="app">应用构建器</param>
    /// <returns>传入的应用构建器，供链式调用</returns>
    public static IApplicationBuilder UseXiHan(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var xihan = app.ApplicationServices.GetRequiredService<App>();
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ApplicationBuilderExtensions));

        return app.Use(next =>
        {
            // 中间件工厂在宿主建请求管道时执行一次：此刻 Map* 都已调用完、UseEndpoints 已把数据源交给路由，
            // 在这里核对端点上的授权要求，引用了不存在的策略就让宿主启动失败，而不是等到调用时才 404
            EndpointRequirementCheck.Verify(app);
            return httpContext => InvokeAsync(httpContext, next, xihan, logger);
        });
    }

    /// <summary>
    /// 一次请求经过内核管道
    /// </summary>
    /// <param name="httpContext">当前请求</param>
    /// <param name="next">其余的 ASP.NET Core 管道</param>
    /// <param name="xihan">应用实例</param>
    /// <param name="logger">日志</param>
    private static async Task InvokeAsync(HttpContext httpContext, RequestDelegate next, App xihan, ILogger logger)
    {
        // 标注了绕过元数据的端点（探针、静态资源等）直接放行，应用未就绪时也要能访问
        if (httpContext.GetEndpoint()?.Metadata.GetMetadata<PipelineBypassMetadata>() is not null)
        {
            await next(httpContext).ConfigureAwait(false);
            return;
        }

        // 未处于服务状态时还没有调用上下文，trace-id 留空
        if (!xihan.State.IsServing())
        {
            await WriteProblemAsync(httpContext, Error.Unavailable(KernelErrors.NotServing, KernelMessages.NotServing, MessageArguments.Of(("state", xihan.State.ToString()))), traceId: string.Empty, context: null).ConfigureAwait(false);
            return;
        }

        var context = HttpInvocation.CreateContext(httpContext);
        // 端点上的要求全部带进上下文：组与端点各自加的约定都算，与操作契约的要求叠加判定（ADR-0174）
        if (httpContext.GetEndpoint() is { } routed)
        {
            foreach (var requirement in routed.Metadata.GetOrderedMetadata<AuthorizationRequirement>())
            {
                context.RequireAuthorization(requirement);
            }

            // 端点的守卫据此确认要求已经交给 Authorize 阶段（ADR-0175）
            EndpointRequirementGuard.MarkEvaluated(httpContext);
        }

        // 操作端点把描述与载荷绑定挂在元数据上：进入管道前把描述放进上下文（Authorize 阶段按契约判定）；
        // 载荷不在这里读，只放一个来源，Validate 阶段（Authorize 之后）才读请求体：匿名、无权限或被限流的调用不会让宿主缓冲请求体（ADR-0176）。
        // 读取失败（请求体不是 JSON、超过上限等）是调用的失败结果，与其他失败一样写成 Problem Details
        var endpoint = httpContext.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<OperationDescriptor>() is { } operation)
        {
            context.SetOperation(operation);
            // 端点带载荷绑定时只登记来源，读取推迟到 Validate 阶段
            if (endpoint.Metadata.GetMetadata<OperationPayloadBinder>() is { } binder)
            {
                context.SetOperationPayloadSource(cancellationToken => binder(httpContext, cancellationToken));
            }
        }

        // 其余 ASP.NET Core 管道作为内核管道的 Handle 阶段执行；端点通过上下文设置结果，异常由内核翻译为失败结果
        var outcome = await xihan.InvokeAsync(context, async _ => await next(httpContext).ConfigureAwait(false)).ConfigureAwait(false);

        // 管道成功结束（Transaction 阶段的派发与提交都已完成）：操作端点的成功响应到这里才写出，提交失败的调用不会先收到成功（ADR-0375）
        if (outcome.IsSuccess
            && !httpContext.Response.HasStarted
            && endpoint?.Metadata.GetMetadata<OperationResponseWriter>() is { } writer
            && context.FindOperation().TryGetValue(out var executed)
            && PendingOperationResponse.Find(context).TryGetValue(out var pending))
        {
            await writer(httpContext, executed, pending, context.CancellationToken).ConfigureAwait(false);
            return;
        }

        // 管道成功结束而端点没有执行（Idempotency 阶段回放了首次调用的结果与响应，Handle 没有执行）：按端点的约定写出上下文里的响应
        if (outcome.IsSuccess
            && !httpContext.Response.HasStarted
            && endpoint?.Metadata.GetMetadata<OperationResponseWriter>() is { } replayWriter
            && context.FindOperation().TryGetValue(out var replayed)
            && context.FindOperationResponse().TryGetValue(out var response))
        {
            ReadOnlyMemory<byte> payload;
            try
            {
                payload = replayed.EncodeResponse(response);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // 回放的响应在管道之后编码，写不出的异常不经内核的异常翻译：照端点在 Handle 阶段写不出的结果写成 Problem Details，
                // 只记一条日志，带操作 ID、调用与错误码，不带响应的内容（RFC-0011 规则 5，ADR-0329、ADR-0357）
                var failure = Error.Unexpected(KernelErrors.Unexpected, KernelMessages.UnhandledException, null, exception is FrameworkException framework ? framework.ToError() : null);
                LogUnwritableReplay(logger, exception, replayed.Id, context.TraceId, failure.Code);
                await WriteProblemAsync(httpContext, failure, context.TraceId, context).ConfigureAwait(false);
                return;
            }

            await replayWriter(httpContext, replayed, payload, context.CancellationToken).ConfigureAwait(false);
            return;
        }

        // 响应已开始写出时无法再改状态码与正文，只能保留端点已写的内容
        if (outcome.IsFailure && !httpContext.Response.HasStarted)
        {
            await WriteProblemAsync(httpContext, outcome.Error!, context.TraceId, context).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 映射探针端点
    /// </summary>
    /// <remarks>
    /// <c>{prefix}/startup</c>、<c>{prefix}/ready</c>、<c>{prefix}/live</c>。通过返回 200，否则 503；探针不经过内核管道
    /// <c>prefix</c> 取 <c>"/health"</c>
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <returns>作用于三个探针的约定构建器</returns>
    public static IEndpointConventionBuilder MapXiHanHealth(this IEndpointRouteBuilder endpoints)
        => MapXiHanHealth(endpoints, "/health");

    /// <summary>
    /// 映射探针端点
    /// </summary>
    /// <remarks>
    /// <c>{prefix}/startup</c>、<c>{prefix}/ready</c>、<c>{prefix}/live</c>。通过返回 200，否则 503；探针不经过内核管道，所以只给状态，特性与贡献条目的详情由 <see cref="MapXiHanHealthDetails(IEndpointRouteBuilder)"/> 给出（ADR-0209）。返回的约定构建器作用于这三个探针（如 <c>RequireHost</c>、限流豁免），不影响别的端点
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <param name="prefix">探针路径的前缀</param>
    /// <returns>作用于三个探针的约定构建器</returns>
    public static IEndpointConventionBuilder MapXiHanHealth(this IEndpointRouteBuilder endpoints, string prefix)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(prefix);
        var xihan = endpoints.ServiceProvider.GetRequiredService<App>();

        // 三个探针映射进一个空前缀的路由组并返回它：路由模板不变，加在返回值上的约定只作用于它们（与 MapXiHanOperations 同一做法，ADR-0144）
        var group = endpoints.MapGroup(string.Empty);
        PipelineBypassMetadata.BypassXiHanPipeline(group.MapGet(prefix + "/startup", httpContext => WriteHealthAsync(httpContext, xihan, static h => h.Started, detailed: false)));
        PipelineBypassMetadata.BypassXiHanPipeline(group.MapGet(prefix + "/ready", httpContext => WriteHealthAsync(httpContext, xihan, static h => h.Ready, detailed: false)));
        PipelineBypassMetadata.BypassXiHanPipeline(group.MapGet(prefix + "/live", httpContext => WriteHealthAsync(httpContext, xihan, static h => h.Live, detailed: false)));
        return group;
    }

    /// <summary>
    /// 在 <c>/health/details</c> 映射健康详情端点
    /// </summary>
    /// <remarks>
    /// 同 <see cref="MapXiHanHealthDetails(IEndpointRouteBuilder, string)"/>
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <returns>作用于详情端点的约定构建器</returns>
    public static IEndpointConventionBuilder MapXiHanHealthDetails(this IEndpointRouteBuilder endpoints)
        => MapXiHanHealthDetails(endpoints, "/health/details");

    /// <summary>
    /// 映射健康详情端点
    /// </summary>
    /// <remarks>
    /// <c>GET {pattern}</c> 写出各特性与贡献条目的状态、描述与数据，就绪时 200，否则 503。它经内核管道，返回的约定构建器能加访问要求（如 <c>RequireXiHanPermission</c>），应用未就绪时与其他端点一样是 503。详情会暴露装配了哪些特性与 Provider，不要匿名开放（ADR-0209）
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <param name="pattern">详情端点的路由模板</param>
    /// <returns>作用于详情端点的约定构建器</returns>
    public static IEndpointConventionBuilder MapXiHanHealthDetails(this IEndpointRouteBuilder endpoints, string pattern)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var xihan = endpoints.ServiceProvider.GetRequiredService<App>();
        return endpoints.MapGet(pattern, httpContext => WriteHealthAsync(httpContext, xihan, static h => h.Ready, detailed: true));
    }

    /// <summary>
    /// 取应用健康快照，按探针谓词写出 200 或 503 以及 <see cref="HealthResponse"/> 正文
    /// </summary>
    /// <remarks>
    /// <paramref name="detailed"/> 为假（探针）时只写状态：探针不经管道，谁都能访问，特性与贡献条目的描述和数据会告诉访问者装配了什么
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="app">应用实例</param>
    /// <param name="probe">从健康快照判断探针是否通过</param>
    /// <param name="detailed">是否写出各特性与贡献条目的详情</param>
    private static Task WriteHealthAsync(HttpContext httpContext, App app, Func<HealthSnapshot, bool> probe, bool detailed)
    {
        // 取一次快照，状态码与正文都出自它，前后一致
        var snapshot = app.Health();
        var pass = probe(snapshot);
        var response = new HealthResponse
        {
            Status = pass ? "pass" : "fail",
            State = snapshot.State.ToString(),
            Features = !detailed ? null : snapshot.Features.Select(static f => new FeatureHealth
            {
                Id = f.Manifest.Id,
                State = f.State.ToString(),
                Error = f.Error?.Code,
            }).ToList(),
            Contributions = !detailed ? null : snapshot.Contributions.Select(static c => new FeatureHealth
            {
                Id = c.Name,
                State = c.State.ToString(),
                Error = c.Error?.Code,
                Description = c.Description,
                CheckedAt = c.CheckedAt,
                DurationMs = c.Duration?.TotalMilliseconds,
                Data = c.Data.Count > 0 ? c.Data : null,
            }).ToList(),
        };

        httpContext.Response.StatusCode = pass ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
        return httpContext.Response.WriteAsJsonAsync(response, HostingJsonContext.Default.HealthResponse, cancellationToken: httpContext.RequestAborted);
    }

    /// <summary>
    /// 把错误写成 RFC 9457 Problem Details 响应，状态码由错误码的 KIND 段映射
    /// </summary>
    /// <remarks>
    /// 装配了本地化时 <c>detail</c> 与字段级 <c>errors</c> 按调用方区域翻译并带 <c>Content-Language</c>
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="error">要写出的错误</param>
    /// <param name="traceId">调用的 trace-id；还没有调用上下文时为空字符串</param>
    /// <param name="context">调用上下文</param>
    private static async Task WriteProblemAsync(HttpContext httpContext, Error error, string traceId, InvocationContext? context)
    {
        string? detail = null;
        Func<SchemaViolation, string>? translate = null;

        // 本地化是可选能力：没有装配时 detail 就是代码里的英文消息，字段级错误就是违规的原因文本
        if (httpContext.RequestServices.GetService<IMessageLocalizer>() is { } localizer)
        {
            // 有调用上下文时区域已在 Ingress 协商进 Baggage；未就绪的 503 还没有上下文，直接从 Accept-Language 协商
            var locale = context is not null ? localizer.Options.Resolve(context) : localizer.Options.Negotiate(HttpInvocation.AcceptedLocales(httpContext));
            // Content-Language 标的是文案实际命中的区域（可能是回退链上的区域），不是请求的区域；自由文本错误没有区域可标
            if (localizer.Resolve(error, locale).TryGetValue(out var localized))
            {
                detail = localized.Text;
                httpContext.Response.Headers.ContentLanguage = localized.Locale;
            }

            // 字段级错误与 detail 走同一通道：有消息键的违规按同一区域翻译，没有键（应用自校验的文案）或目录没有时用原因文本
            translate = violation => violation.MessageKey is { } key && localizer.Resolve(key, locale, violation.Arguments).TryGetValue(out var text) ? text.Text : violation.Reason;
        }

        var problem = ProblemResponse.FromError(error, httpContext.Request.Path.ToString(), traceId, detail, translate);
        httpContext.Response.StatusCode = problem.Status;
        httpContext.Response.ContentType = "application/problem+json";
        // 429 与 503 按错误详情的 retryAfter 写 Retry-After：标准的 HTTP 客户端与重试库只认这个头，读不到 details（ADR-0360）
        if (ProblemResponse.RetryAfterSecondsOf(error, problem.Status) is { } retryAfter)
        {
            httpContext.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
        }

        // 401 带质询：凭据无效时质询被拒的方案（Bearer 带 error="invalid_token"），没有凭据时质询全部已装配的方案
        if (problem.Status == StatusCodes.Status401Unauthorized)
        {
            var presented = context?.FindCredential() ?? Maybe.None<AuthenticationCredential>();
            var schemes = httpContext.RequestServices.GetServices<ICredentialHandler>().Select(static h => h.Scheme);
            foreach (var challenge in AuthenticationChallenge.For(error, presented, schemes))
            {
                httpContext.Response.Headers.Append(HeaderNames.WWWAuthenticate, challenge);
            }
        }
        // 手写序列化：details 的值是运行期才知道类型的标量，不经源生成上下文的 object 分发
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            problem.WriteTo(writer);
        }

        await httpContext.Response.Body.WriteAsync(buffer.WrittenMemory, httpContext.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// 记录幂等回放时写不出的响应
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="operation">操作 ID</param>
    /// <param name="traceId">调用的 trace-id</param>
    /// <param name="code">写给调用方的错误码</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The replayed response of operation '{Operation}' could not be written; invocation '{TraceId}' ends with '{Code}'.")]
    private static partial void LogUnwritableReplay(ILogger logger, Exception exception, string operation, string traceId, string code);
}
