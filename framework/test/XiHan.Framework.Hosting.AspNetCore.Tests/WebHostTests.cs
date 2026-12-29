// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;
using XiHan.Framework.Security.Abstractions.Authorization;
using XiHan.Framework.Security.InMemory;
using XiHan.Framework.Testing;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Hosting.AspNetCore.Tests;

/// <summary>
/// ASP.NET Core 宿主集成验证
/// </summary>
/// <remarks>
/// 请求头到调用上下文的翻译、Problem Details 回写、探针与应用状态
/// </remarks>
public sealed class WebHostTests
{
    /// <summary>
    /// 捕获最近一次请求的调用上下文，供测试在响应之后断言
    /// </summary>
    private sealed class Captured
    {
        /// <summary>
        /// 最近一次经过管道的调用上下文
        /// </summary>
        /// <remarks>
        /// 尚无请求时为 <c>null</c>
        /// </remarks>
        public InvocationContext? Context { get; set; }
    }

    /// <summary>
    /// 把调用上下文写入 <see cref="Captured"/> 后放行的中间件
    /// </summary>
    private sealed class CaptureMiddleware(Captured captured) : IPipelineMiddleware
    {
        /// <inheritdoc />
        public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
        {
            captured.Context = context;
            return nextStep(context);
        }
    }

    /// <summary>
    /// 用 TestServer 启动一个装配了捕获中间件与若干测试端点的应用
    /// </summary>
    /// <remarks>
    /// 返回应用、客户端与捕获器
    /// </remarks>
    private static async Task<(WebApplication App, HttpClient Client, Captured Captured)> StartAsync(Action<AppBuilder>? extra = null, Action<WebApplication>? beforeXiHan = null)
    {
        var captured = new Captured();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(captured);
        builder.AddXiHan(xihan =>
        {
            // 捕获中间件放在 Tenant 阶段：此时 Ingress 已完成翻译，凭据与授权要求都已进入上下文
            xihan.UseFeature(new StubFeature(TestManifests.Create("xihan.test.web"))
            {
                OnConfigure = context => context.AddMiddleware<CaptureMiddleware>(PipelineStage.Tenant),
            });
            extra?.Invoke(xihan);
        });

        var app = builder.Build();
        beforeXiHan?.Invoke(app);
        app.UseXiHan();
        app.MapXiHanHealth();
        app.MapGet("/ok", () => "ok");
        app.MapGet("/missing", (HttpContext http) =>
        {
            http.FindXiHanContext().ValueOrThrow().SetOutcome(Error.Literal("ORDERS_NOTFOUND_001", "The order does not exist."));
            return Results.Empty;
        });
        app.MapGet("/boom", static string () => throw new InvalidOperationException("boom"));
        app.MapGet("/orders/{id}", static (string id) => id).WithName("orders.get");
        await app.StartAsync();
        return (app, app.GetTestClient(), captured);
    }

    [Fact]
    public async Task ConventionsOnTheHealthBuilder_ApplyToTheThreeProbes_AndNothingElse()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddXiHan(static xihan => xihan.UseFeature(new StubFeature(TestManifests.Create("xihan.test.web"))));
        await using var app = builder.Build();
        app.UseXiHan();
        var marker = new object();
        // 约定在映射之后才加：端点构建时应用，仍要作用到三个探针
        app.MapXiHanHealth().WithMetadata(marker);
        app.MapXiHanHealthDetails();
        app.MapGet("/ok", () => "ok");
        await app.StartAsync();

        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(static source => source.Endpoints).ToList();
        var probes = endpoints.Where(endpoint => endpoint.Metadata.Contains(marker)).Select(static endpoint => ((RouteEndpoint)endpoint).RoutePattern.RawText).Order(StringComparer.Ordinal).ToList();
        // 组的前缀为空：路由模板不变；详情端点与应用自己的端点不带这个约定
        Assert.Equal(["/health/live", "/health/ready", "/health/startup"], probes);
        Assert.Equal(HttpStatusCode.OK, (await app.GetTestClient().GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task EndpointMetadata_BecomesAuthorizationRequirement()
    {
        var (app, client, captured) = await StartAsync(
            static xihan => xihan.UseFeature<InMemorySecurityFeature>().UseFeature(new StubFeature(TestManifests.Create("xihan.test.orders", requires: ["security.authorization@1"]))
            {
                OnConfigure = static ctx => ctx.AddPermission(new PermissionDefinition("orders.read", "Read orders")),
            }),
            static web => web.MapGet("/secure", () => "secure").RequireXiHanPermission("orders.read"));
        await using var _ = app;

        // 端点上的要求在 Authorize 之前进入上下文（捕获在 Tenant 阶段），再由授权判定：匿名调用被拒
        var response = await client.GetAsync("/secure");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal([AuthorizationRequirement.Permission("orders.read")], captured.Context!.GetAuthorizationRequirements());
    }

    [Fact]
    public async Task AuthorizationHeader_BecomesCredential_WithoutInterpretation()
    {
        var (app, client, captured) = await StartAsync();
        await using var _ = app;

        var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer abc.def.ghi");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(captured.Context);
        var credential = captured.Context.FindCredential().ValueOrThrow();
        Assert.Equal("Bearer", credential.Scheme);
        Assert.Equal("abc.def.ghi", credential.Value);
        Assert.False(captured.Context.GetSecurity().Principal.IsAuthenticated);

        var anonymous = await client.GetAsync("/ok");
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        Assert.False(captured.Context!.FindCredential().HasValue);
    }

    [Fact]
    public async Task Request_FlowsThroughKernelPipelineWithTraceAndBaggage()
    {
        var (app, client, captured) = await StartAsync();
        await using var _ = app;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.Add("traceparent", "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01");
        request.Headers.Add("baggage", "xihan.correlation=c-42,ignored=1,xihan.locale=zh-CN;prop=x");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync());
        Assert.NotNull(captured.Context);
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", captured.Context.TraceId);
        Assert.Equal("00f067aa0ba902b7", captured.Context.SpanId);
        Assert.Equal("c-42", captured.Context.Baggage[BaggageKeys.Correlation]);
        Assert.Equal("zh-CN", captured.Context.Baggage[BaggageKeys.Locale]);
        Assert.False(captured.Context.Baggage.ContainsKey("ignored"));
    }

    [Fact]
    public async Task Origin_RecordsMethodPathAndClient_HonouringForwardedHeaders()
    {
        var (app, _, captured) = await StartAsync(beforeXiHan: static web => web.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor }));
        await using var _ = app;
        var server = app.GetTestServer();

        // 直连：方法与路径（含 PathBase，不含查询串）、连接对端地址（IPv4 映射的 IPv6 还原为 IPv4）、User-Agent 与 Referer
        await server.SendAsync(static http =>
        {
            http.Request.Method = HttpMethods.Get;
            http.Request.PathBase = "/app";
            http.Request.Path = "/ok";
            http.Request.QueryString = new QueryString("?token=secret");
            http.Request.Headers.UserAgent = "probe/1.0";
            http.Request.Headers.Referer = "https://admin.test/users";
            http.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.7");
        });
        Assert.Equal(
            new InvocationOrigin { Protocol = InvocationProtocols.Http, Target = "GET /app/ok", RemoteAddress = "203.0.113.7", UserAgent = "probe/1.0", Referer = "https://admin.test/users", Route = "/ok" },
            captured.Context!.FindOrigin().ValueOrThrow());

        // 经反向代理：宿主在 UseXiHan() 之前 UseForwardedHeaders()，远端地址是转发头里的客户端；没有的头为 null
        await server.SendAsync(static http =>
        {
            http.Request.Method = HttpMethods.Get;
            http.Request.Path = "/ok";
            http.Request.Headers["X-Forwarded-For"] = "198.51.100.9";
            http.Connection.RemoteIpAddress = IPAddress.Loopback;
        });
        Assert.Equal(
            new InvocationOrigin { Protocol = InvocationProtocols.Http, Target = "GET /ok", RemoteAddress = "198.51.100.9", Route = "/ok" },
            captured.Context!.FindOrigin().ValueOrThrow());
    }

    [Fact]
    public async Task Origin_CarriesTheMatchedEndpointsRouteAndName()
    {
        var (app, client, captured) = await StartAsync();
        await using var _ = app;

        // 命名的路由端点：模板与名字进来源，目标仍是实际路径；普通端点据此在 Observe 阶段被识别
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/orders/42")).StatusCode);
        var named = captured.Context!.FindOrigin().ValueOrThrow();
        Assert.Equal(("GET /orders/42", "/orders/{id}", "orders.get"), (named.Target, named.Route, named.EndpointName));

        // 没有命名的端点只有模板；没有匹配到端点（404）两者都没有
        await client.GetAsync("/ok");
        Assert.Equal(("/ok", (string?)null), (captured.Context!.FindOrigin().ValueOrThrow().Route, captured.Context!.FindOrigin().ValueOrThrow().EndpointName));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/nowhere")).StatusCode);
        var unmatched = captured.Context!.FindOrigin().ValueOrThrow();
        Assert.Equal(("GET /nowhere", (string?)null, (string?)null), (unmatched.Target, unmatched.Route, unmatched.EndpointName));
    }

    [Fact]
    public async Task FailureOutcome_IsWrittenAsProblemDetails()
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        var response = await client.GetAsync("/missing");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ORDERS_NOTFOUND_001", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal("urn:xihan:error:ORDERS_NOTFOUND_001", problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(404, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(32, problem.RootElement.GetProperty("traceId").GetString()!.Length);
    }

    [Fact]
    public async Task UnhandledException_BecomesInternalServerErrorProblem()
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        var response = await client.GetAsync("/boom");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("KERNEL_UNEXPECTED_001", problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ExpiredDeadlineHeader_ReturnsGatewayTimeout()
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.Add(HttpInvocation.DeadlineHeader, DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture));
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("KERNEL_TIMEOUT_001", problem.RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("2020-01-01 00:00:00Z")]
    [InlineData("2020-01-01T00:00:00")]
    [InlineData("2020-01-01T00:00Z")]
    [InlineData("2020-01-01")]
    [InlineData("2020-01-01T00:00:00+0000")]
    [InlineData("Wed, 01 Jan 2020 00:00:00 GMT")]
    [InlineData("01/01/2020 00:00:00")]
    public async Task DeadlineHeaderOutsideTheGrammar_IsTreatedAsAbsent(string value)
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        // 修之前通用的日期解析把这些都读成一个已经过去的时刻，调用以 504 结束；按规则 8 的文法读不出，当作没有这个头（ADR-0276、ADR-0278）
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.TryAddWithoutValidation(HttpInvocation.DeadlineHeader, value);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task RepeatedDeadlineHeader_IsTreatedAsAbsent()
    {
        var (app, client, captured) = await StartAsync();
        await using var _ = app;

        // 单值头出现两次：两个值以逗号并成一个文本，逗号不在文法里，哪一个都不取
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.TryAddWithoutValidation(HttpInvocation.DeadlineHeader, "2020-01-01T00:00:00Z");
        request.Headers.TryAddWithoutValidation(HttpInvocation.DeadlineHeader, "2020-01-01T00:00:00Z");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(captured.Context!.Deadline);
    }

    [Fact]
    public async Task ExpiredGrpcTimeoutHeader_ReturnsGatewayTimeout()
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        // 1 纳秒的相对超时在构造上下文时就已过期；xihan-deadline 缺失时才看 grpc-timeout
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.Add(HttpInvocation.GrpcTimeoutHeader, "1n");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("KERNEL_TIMEOUT_001", problem.RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(HttpInvocation.GrpcTimeoutHeader, "99999999H")]
    [InlineData(HttpInvocation.DeadlineHeader, "9999-12-31T23:59:59Z")]
    [InlineData(HttpInvocation.GrpcTimeoutHeader, "1200H")]
    public async Task FarDeadlines_RunTheCall_InsteadOfFailingWithA500(string header, string value)
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        // 修之前：grpc-timeout 的八位小时数溢出 DateTimeOffset，超过约 49.7 天的截止时间让定时器构造抛出，调用都以 500 结束（ADR-0203）
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.Add(header, value);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task HealthEndpoints_ReflectApplicationState()
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        foreach (var probe in new[] { "/health/startup", "/health/ready", "/health/live" })
        {
            var response = await client.GetAsync(probe);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("pass", body.RootElement.GetProperty("status").GetString());
            Assert.Equal("Ready", body.RootElement.GetProperty("state").GetString());
            // 探针只给状态：修之前匿名访问者能读到全部特性、贡献条目与它们的描述和数据（ADR-0209）
            Assert.False(body.RootElement.TryGetProperty("features", out var features), features.ToString());
            Assert.False(body.RootElement.TryGetProperty("contributions", out var contributions), contributions.ToString());
        }

        // 只停内核应用、不停 TestServer：探针应报 503，普通端点应被 UseXiHan 拦下返回 503
        await app.Services.GetRequiredService<App>().StopAsync(CancellationToken.None);

        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        var blocked = await client.GetAsync("/ok");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
    }

    [Fact]
    public void Baggage_RoundTripsThroughHeaderFormat()
    {
        var baggage = new Dictionary<string, string>(StringComparer.Ordinal) { [BaggageKeys.Tenant] = "t 42", [BaggageKeys.Correlation] = "a=b" };

        var header = HttpInvocation.FormatBaggage(baggage);
        var parsed = HttpInvocation.ParseBaggage(header);

        Assert.Equal("t 42", parsed[BaggageKeys.Tenant]);
        Assert.Equal("a=b", parsed[BaggageKeys.Correlation]);
        Assert.Empty(HttpInvocation.ParseBaggage(null));
    }

    [Fact]
    public async Task Baggage_IdempotencyKeysThatDifferOnlyInALoneSurrogate_AreNotWrittenAsTheSameHeader()
    {
        var (app, client, captured) = await StartAsync();
        await using var _ = app;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ok")).StatusCode);

        // 幂等键不按值约束拒绝（留给 Idempotency 阶段），派生得出；宽松的百分号编码把两个都写成 k%EF%BF%BD，下游读到的是同一个键（ADR-0321）
        var first = captured.Context!.WithBaggage(BaggageKeys.IdempotencyKey, "k\uD800");
        var second = captured.Context.WithBaggage(BaggageKeys.IdempotencyKey, "k\uDBFF");
        Assert.Equal(Uri.EscapeDataString("k\uD800"), Uri.EscapeDataString("k\uDBFF"));
        Assert.Throws<ArgumentException>(() => HttpInvocation.FormatBaggage(first.Baggage));
        Assert.Throws<ArgumentException>(() => HttpInvocation.FormatBaggage(second.Baggage));
        Assert.Throws<ArgumentException>(() => HttpInvocation.FormatBaggage(new Dictionary<string, string>(StringComparer.Ordinal) { [BaggageKeys.Correlation] = "\uDE00\uD83D" }));

        // 成对的代理项照常编码，读回来是同一个值；进程内用的未登记键不写出，也就不核对
        var pair = HttpInvocation.FormatBaggage(new Dictionary<string, string>(StringComparer.Ordinal) { [BaggageKeys.IdempotencyKey] = "k😀", ["xihan.local-note"] = "x\uD800" });
        Assert.Equal("k😀", HttpInvocation.ParseBaggage(pair)[BaggageKeys.IdempotencyKey]);
    }

    [Fact]
    public async Task Baggage_KeepsOnlyRegisteredKeys_InboundAndOutbound()
    {
        var (app, client, captured) = await StartAsync();
        await using var _ = app;

        // 入站：格式合法但未登记的 xihan. 键与别的系统的键都不进上下文（RFC-0003 规则 3，与插件协议、消息扩展属性一致）
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.Add("baggage", "xihan.correlation=c-1,xihan.custom=x,xihan.locale=zh-CN,other=1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
        Assert.Equal(new Dictionary<string, string> { [BaggageKeys.Correlation] = "c-1", [BaggageKeys.Locale] = "zh-CN" }, captured.Context!.Baggage);
        Assert.False(HttpInvocation.ParseBaggage("xihan.custom=x").ContainsKey("xihan.custom"));

        // 出站：进程内用的未登记键不写进 baggage 头
        var inProcess = captured.Context.WithBaggage("xihan.custom", "x");
        Assert.Equal("x", inProcess.Baggage["xihan.custom"]);
        Assert.Equal("xihan.correlation=c-1,xihan.locale=zh-CN", HttpInvocation.FormatBaggage(inProcess.Baggage));
    }

    [Fact]
    public void ProblemResponse_MapsKindsToStatusCodes()
    {
        Assert.Equal(400, ProblemResponse.StatusCodeFor(Error.Literal("ORDERS_VALIDATION_001", "x")));
        Assert.Equal(401, ProblemResponse.StatusCodeFor(Error.Literal("SECURITY_DENIED_001", "x")));
        Assert.Equal(403, ProblemResponse.StatusCodeFor(Error.Literal("SECURITY_DENIED_002", "x")));
        // 凭据无效 / 过期 / 签名不符也是认证失败：401（RFC 6750 §3.1），不是 403
        Assert.Equal(401, ProblemResponse.StatusCodeFor(Error.Literal("SECURITY_DENIED_003", "x")));
        Assert.Equal(403, ProblemResponse.StatusCodeFor(Error.Literal("SECURITY_DENIED_004", "x")));
        Assert.Equal(403, ProblemResponse.StatusCodeFor(Error.Literal("ORDERS_DENIED_001", "x")));
        Assert.Equal(409, ProblemResponse.StatusCodeFor(Error.Literal("ORDERS_CONFLICT_001", "x")));
        Assert.Equal(503, ProblemResponse.StatusCodeFor(Error.Literal("ORDERS_UNAVAILABLE_001", "x")));
        // 限流是调用方用超了额度：429（RFC 6585）；并发上限与熔断是服务端暂时接不住：仍是 503
        Assert.Equal(429, ProblemResponse.StatusCodeFor(Error.Literal("KERNEL_UNAVAILABLE_002", "x")));
        Assert.Equal(503, ProblemResponse.StatusCodeFor(Error.Literal("KERNEL_UNAVAILABLE_003", "x")));
        Assert.Equal(503, ProblemResponse.StatusCodeFor(Error.Literal("KERNEL_UNAVAILABLE_004", "x")));
        Assert.Equal(504, ProblemResponse.StatusCodeFor(Error.Literal("KERNEL_TIMEOUT_001", "x")));
        Assert.Equal(500, ProblemResponse.StatusCodeFor(Error.Literal("KERNEL_HOSTING_004", "x")));
        // 需要二次验证是 401（RFC 9470），代为操作的身份不满足二次验证是 403（ADR-0365）
        Assert.Equal(401, ProblemResponse.StatusCodeFor(Error.Literal("SECURITY_DENIED_007", "x")));
        Assert.Equal(403, ProblemResponse.StatusCodeFor(Error.Literal("SECURITY_DENIED_008", "x")));
    }

    [Fact]
    public async Task RetryAfter_IsWrittenFromTheDetails_OnlyOn429And503()
    {
        var (app, client, _) = await StartAsync(beforeXiHan: static web =>
        {
            MapFailure(web, "/limited", Error.Literal("KERNEL_UNAVAILABLE_002", "Rate limited.", RetryAfter(7)));
            MapFailure(web, "/open", Error.Literal("KERNEL_UNAVAILABLE_004", "Circuit open.", RetryAfter(30L)));
            MapFailure(web, "/fraction", Error.Literal("ORDERS_UNAVAILABLE_001", "Busy.", RetryAfter(2.5d)));
            MapFailure(web, "/plain", Error.Literal("ORDERS_UNAVAILABLE_001", "Busy."));
            MapFailure(web, "/negative", Error.Literal("ORDERS_UNAVAILABLE_001", "Busy.", RetryAfter(-1)));
            MapFailure(web, "/text", Error.Literal("ORDERS_UNAVAILABLE_001", "Busy.", RetryAfter("soon")));
            MapFailure(web, "/conflict", Error.Literal("ORDERS_CONFLICT_001", "Taken.", RetryAfter(5)));
        });
        await using var _ = app;

        var limited = await client.GetAsync("/limited");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), limited.Headers.RetryAfter?.Delta);
        var open = await client.GetAsync("/open");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, open.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), open.Headers.RetryAfter?.Delta);
        // Retry-After 只能写整秒：不足一秒的部分向上取整，不让客户端提前重试
        Assert.Equal(TimeSpan.FromSeconds(3), (await client.GetAsync("/fraction")).Headers.RetryAfter?.Delta);

        // 没有、为负、不是数字的 retryAfter 不写头；429 与 503 之外的状态码即使带了也不写
        foreach (var path in new[] { "/plain", "/negative", "/text", "/conflict" })
        {
            var response = await client.GetAsync(path);
            Assert.Null(response.Headers.RetryAfter);
            Assert.False(response.Headers.Contains("Retry-After"), path);
        }
    }

    /// <summary>
    /// 映射一个把调用结果设成给定失败的端点
    /// </summary>
    private static void MapFailure(WebApplication web, string pattern, Error error)
        => web.MapGet(pattern, (HttpContext http) =>
        {
            http.FindXiHanContext().ValueOrThrow().SetOutcome(error);
            return Results.Empty;
        });

    /// <summary>
    /// 只带 <c>retryAfter</c> 的错误细节
    /// </summary>
    private static Dictionary<string, object?> RetryAfter(object? value) => new(StringComparer.Ordinal) { ["retryAfter"] = value };

    [Fact]
    public void AuthenticationChallenge_NamesTheRejectedScheme_OrEveryRegisteredScheme()
    {
        string[] schemes = ["Bearer", "ApiKey", "bearer"];
        var invalid = Error.Literal("SECURITY_DENIED_003", "x");
        var anonymous = Error.Literal("SECURITY_DENIED_001", "x");

        // 凭据无效：只质询被拒的方案；Bearer 带 invalid_token（方案名按处理器登记的写法），其他方案只写名字
        Assert.Equal(["Bearer error=\"invalid_token\""], AuthenticationChallenge.For(invalid, Maybe.Some(new AuthenticationCredential("bearer", "expired")), schemes));
        Assert.Equal(["ApiKey"], AuthenticationChallenge.For(invalid, Maybe.Some(new AuthenticationCredential("ApiKey", "nope")), schemes));

        // 没有凭据：逐个质询已装配的方案（去重、不带错误码）；没有方案就没有质询
        Assert.Equal(["Bearer", "ApiKey"], AuthenticationChallenge.For(anonymous, Maybe.None<AuthenticationCredential>(), schemes));
        Assert.Empty(AuthenticationChallenge.For(anonymous, Maybe.None<AuthenticationCredential>(), []));

        // 不是认证失败（无权限、业务错误）不质询
        Assert.Empty(AuthenticationChallenge.For(Error.Literal("SECURITY_DENIED_004", "x"), Maybe.Some(new AuthenticationCredential("Bearer", "t")), schemes));
        Assert.True(ProblemResponse.IsAuthenticationFailure(invalid));
        Assert.False(ProblemResponse.IsAuthenticationFailure(Error.Literal("SECURITY_DENIED_002", "x")));
    }

    [Fact]
    public void StepUpChallenges_FollowTheVectors()
    {
        // 回放 step-up.json 的质询样例：只质询出示的方案，Bearer 带 RFC 9470 的参数（ADR-0365）
        var vectors = SpecVectors.Read<StepUpVectors>("security", "step-up.json");
        Assert.NotEmpty(vectors.Challenges);
        foreach (var c in vectors.Challenges)
        {
            var error = Error.Denied("SECURITY_DENIED_007", "security.step_up.required", MessageArguments.Of(("maxAge", c.MaxAge)));
            Assert.True(new[] { c.Challenge }.SequenceEqual(AuthenticationChallenge.For(error, Maybe.Some(new AuthenticationCredential(c.Presented, "t")), c.Schemes)), c.Name);
        }

        // 详情里的整数经线上还原可能是 long 或 double，照样写出；不是整数时不写 max_age
        Assert.Equal(["Bearer error=\"insufficient_user_authentication\", max_age=\"60\""], AuthenticationChallenge.For(Error.Literal("SECURITY_DENIED_007", "x", new Dictionary<string, object?> { ["maxAge"] = 60d }), Maybe.Some(new AuthenticationCredential("Bearer", "t")), ["Bearer"]));
        Assert.Equal(["Bearer error=\"insufficient_user_authentication\""], AuthenticationChallenge.For(Error.Literal("SECURITY_DENIED_007", "x", new Dictionary<string, object?> { ["maxAge"] = 1.5d }), Maybe.Some(new AuthenticationCredential("Bearer", "t")), ["Bearer"]));
        Assert.True(ProblemResponse.IsStepUpRequired(Error.Literal("SECURITY_DENIED_007", "x")));
        Assert.False(ProblemResponse.IsStepUpRequired(Error.Literal("SECURITY_DENIED_008", "x")));
    }

    /// <summary>
    /// 一条质询样例
    /// </summary>
    private sealed record StepUpChallenge(string Name, string Presented, string[] Schemes, int MaxAge, string Challenge);

    /// <summary>
    /// 一次判定样例（这里不回放，只为严格读取认得这个成员）
    /// </summary>
    private sealed record StepUpEvaluation(string Name, bool Authenticated, string[] AuthTime, string[] Actor, long Now, int MaxAge, bool Satisfied = false, string? Code = null);

    /// <summary>
    /// <c>step-up.json</c> 的内容
    /// </summary>
    private sealed record StepUpVectors(StepUpEvaluation[] Evaluations, StepUpChallenge[] Challenges);
}
