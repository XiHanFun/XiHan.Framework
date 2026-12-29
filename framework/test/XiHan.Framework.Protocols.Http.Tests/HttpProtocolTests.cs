// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Http.OpenApi;
using XiHan.Framework.Protocols.Http.Routing;
using XiHan.Framework.Protocols.Http.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Http.Tests;

/// <summary>
/// HTTP 协议适配器
/// </summary>
/// <remarks>
/// 路由推导与覆盖、前缀、路由值/请求体/查询串绑定、成功状态码、失败的 Problem Details、不发布的操作、OpenAPI 文档与权限扩展
/// </remarks>
public sealed class HttpProtocolTests
{
    /// <summary>
    /// 启动测试宿主
    /// </summary>
    /// <remarks>
    /// 返回映射的端点数
    /// </remarks>
    private static async Task<(WebApplication App, HttpClient Client, int Mapped)> StartAsync(params (string Key, string Value)[] configuration)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(configuration.Select(static c => new KeyValuePair<string, string?>(c.Key, c.Value)));
        builder.AddXiHan(static xihan => xihan.UseFeature<HttpProtocolFeature>().UseFeature<OrdersFeature>());

        var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanOperations();
        app.MapXiHanOpenApi();
        await app.StartAsync();
        var mapped = ((IEndpointRouteBuilder)app).DataSources.SelectMany(static source => source.Endpoints).Count(static endpoint => endpoint.Metadata.GetMetadata<OperationDescriptor>() is not null);
        return (app, app.GetTestClient(), mapped);
    }

    /// <summary>
    /// 解析响应为订单回复
    /// </summary>
    private static async Task<OrderReply> ReplyOf(HttpResponseMessage response)
        => JsonSerializer.Deserialize(await response.Content.ReadAsByteArrayAsync(), OrdersJsonContext.Default.OrderReply)!;

    /// <summary>
    /// JSON 请求体
    /// </summary>
    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>
    /// 以订单请求（含 id）描述一个操作
    /// </summary>
    private static OperationDescriptor<OrdersOperation, OrderRequest, OrderReply> Describe(string id) => Describe(new OperationContract(id));

    /// <summary>
    /// 以订单请求（含 id）描述一个给定契约的操作
    /// </summary>
    private static OperationDescriptor<OrdersOperation, OrderRequest, OrderReply> Describe(OperationContract contract)
        => new OperationDescriptor<OrdersOperation, OrderRequest, OrderReply>(contract, "xihan.test.orders", OrdersJsonContext.Default.OrderRequest, OrdersJsonContext.Default.OrderReply);

    /// <summary>
    /// 以报表请求（不含 id）描述一个操作
    /// </summary>
    private static OperationDescriptor<OrderReportOperation, OrderReportRequest, OrderReply> DescribeReport(string id)
        => new OperationDescriptor<OrderReportOperation, OrderReportRequest, OrderReply>(new OperationContract(id), "xihan.test.orders", OrdersJsonContext.Default.OrderReportRequest, OrdersJsonContext.Default.OrderReply);

    /// <summary>
    /// 读 Problem Details 的错误码
    /// </summary>
    private static async Task<string> CodeOf(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.GetProperty("code").GetString()!;
    }

    [Fact]
    public void Convention_DerivesRoutesFromOperationIds()
    {
        Assert.Equal("POST /orders", HttpRouteConvention.Derive(new OperationContract("orders.create"), hasIdentifier: false).ToString());
        Assert.Equal("GET /orders/{id}", HttpRouteConvention.Derive(new OperationContract("orders.get"), hasIdentifier: true).ToString());
        Assert.Equal("GET /order-lines", HttpRouteConvention.Derive(new OperationContract("order-lines.list"), hasIdentifier: false).ToString());
        Assert.Equal("PUT /orders/{id}", HttpRouteConvention.Derive(new OperationContract("orders.update"), hasIdentifier: true).ToString());
        Assert.Equal("DELETE /orders/{id}", HttpRouteConvention.Derive(new OperationContract("orders.delete"), hasIdentifier: true).ToString());
        // create / list 恒为集合级；get / update / delete 的请求没有 id 时落在集合（或单例资源）上
        Assert.Equal("POST /orders", HttpRouteConvention.Derive(new OperationContract("orders.create"), hasIdentifier: true).ToString());
        Assert.Equal("GET /orders", HttpRouteConvention.Derive(new OperationContract("orders.list"), hasIdentifier: true).ToString());
        Assert.Equal("GET /profile", HttpRouteConvention.Derive(new OperationContract("profile.get"), hasIdentifier: false).ToString());
        Assert.Equal("PUT /profile", HttpRouteConvention.Derive(new OperationContract("profile.update"), hasIdentifier: false).ToString());
        Assert.Equal("DELETE /cache", HttpRouteConvention.Derive(new OperationContract("cache.delete"), hasIdentifier: false).ToString());
        // 自定义动词：请求含 id 走实例级，不含走集合级
        Assert.Equal("POST /orders/{id}:cancel", HttpRouteConvention.Derive(new OperationContract("orders.cancel"), hasIdentifier: true).ToString());
        Assert.Equal("POST /orders:export", HttpRouteConvention.Derive(new OperationContract("orders.export"), hasIdentifier: false).ToString());
        // GET / DELETE 不读请求体：请求带嵌套对象时 get / list / delete 改用 POST 自定义动词，create / update 不受影响
        Assert.Equal("POST /orders:list", HttpRouteConvention.Derive(new OperationContract("orders.list"), hasIdentifier: true, hasNestedFields: true).ToString());
        Assert.Equal("POST /orders/{id}:get", HttpRouteConvention.Derive(new OperationContract("orders.get"), hasIdentifier: true, hasNestedFields: true).ToString());
        Assert.Equal("POST /orders:delete", HttpRouteConvention.Derive(new OperationContract("orders.delete"), hasIdentifier: false, hasNestedFields: true).ToString());
        Assert.Equal("PUT /orders/{id}", HttpRouteConvention.Derive(new OperationContract("orders.update"), hasIdentifier: true, hasNestedFields: true).ToString());
        Assert.Equal("POST /orders", HttpRouteConvention.Derive(new OperationContract("orders.create"), hasIdentifier: false, hasNestedFields: true).ToString());
        // 声明只读的自定义动词与 get 同规则：只有标量字段走 GET（集合级或实例级），带嵌套对象仍是 POST；没声明的自定义动词照旧 POST
        Assert.Equal("GET /departments:tree", HttpRouteConvention.Derive(new OperationContract("departments.tree") { IsReadOnly = true }, hasIdentifier: false).ToString());
        Assert.Equal("GET /departments/{id}:tree", HttpRouteConvention.Derive(new OperationContract("departments.tree") { IsReadOnly = true }, hasIdentifier: true).ToString());
        Assert.Equal("GET /users:list-online", HttpRouteConvention.Derive(new OperationContract("users.list-online") { IsReadOnly = true }, hasIdentifier: false).ToString());
        Assert.Equal("POST /users:list-online", HttpRouteConvention.Derive(new OperationContract("users.list-online") { IsReadOnly = true }, hasIdentifier: false, hasNestedFields: true).ToString());
        Assert.Equal("POST /departments:tree", HttpRouteConvention.Derive(new OperationContract("departments.tree"), hasIdentifier: false).ToString());
        Assert.Equal(201, HttpRouteConvention.SuccessStatusCode(new OperationContract("orders.create")));
        Assert.Equal(200, HttpRouteConvention.SuccessStatusCode(new OperationContract("orders.get")));
    }

    [Fact]
    public void Route_ParsesAndValidates()
    {
        var route = HttpRoute.Parse("post /orders:export");

        Assert.Equal("POST", route.Method);
        Assert.Equal("/orders:export", route.Template);
        Assert.Throws<ArgumentException>(static () => HttpRoute.Parse("/orders"));
        Assert.Throws<ArgumentException>(static () => new HttpRoute("HEAD", "/orders"));
        Assert.Throws<ArgumentException>(static () => new HttpRoute("GET", "orders"));
        // 模板本身 ASP.NET Core 解析不了：带着模板报出，配置里写错的在读配置时就失败
        Assert.Contains("'/orders/{id'", Assert.Throws<ArgumentException>(static () => HttpRoute.Parse("GET /orders/{id")).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(static () => new HttpProtocolOptions { RoutePrefix = "api/" });
        Assert.Throws<ArgumentException>(() => new HttpProtocolOptions { Routes = new Dictionary<string, HttpRoute> { ["Bad"] = route } });

        var options = new HttpProtocolOptions { RoutePrefix = "/api", Routes = new Dictionary<string, HttpRoute> { ["orders.export"] = route } };
        Assert.Equal("POST /api/orders:export", options.RouteFor(Describe("orders.export")).ToString());
        Assert.Equal("GET /api/orders/{id}", options.RouteFor(Describe("orders.get")).ToString());
    }

    [Fact]
    public void DeclaredRoute_ReplacesTheConvention_AndYieldsToConfiguration()
    {
        var options = new HttpProtocolOptions { RoutePrefix = "/api", Routes = new Dictionary<string, HttpRoute> { ["orders.export"] = HttpRoute.Parse("PATCH /orders/exports") } };

        // 写了方法的整条照用；只写模板的方法照约定：create 是 POST，get 是 GET，声明只读的自定义动词是 GET
        Assert.Equal("PUT /api/orders/{id}/done", options.RouteFor(Describe(new OperationContract("orders.complete") { HttpRoute = "put /orders/{id}/done" })).ToString());
        Assert.Equal("POST /api/open/v1/orders", options.RouteFor(Describe(new OperationContract("orders.create") { HttpRoute = "/open/v1/orders" })).ToString());
        Assert.Equal("GET /api/open/v1/order", options.RouteFor(Describe(new OperationContract("orders.get") { HttpRoute = "/open/v1/order" })).ToString());
        Assert.Equal("GET /api/open/v1/order-tree", options.RouteFor(Describe(new OperationContract("orders.tree") { IsReadOnly = true, HttpRoute = "/open/v1/order-tree" })).ToString());
        // 部署配置的覆盖优先于代码里的声明（ADR-0388）
        Assert.Equal("PATCH /api/orders/exports", options.RouteFor(Describe(new OperationContract("orders.export") { HttpRoute = "/open/v1/exports" })).ToString());
        // 约定推导本身不看声明
        Assert.Equal("POST /orders/{id}:export", HttpRouteConvention.Derive(Describe(new OperationContract("orders.export") { HttpRoute = "/open/v1/exports" })).ToString());
        // 契约收下的方法与 HttpRoute 的一致
        Assert.All(HttpRoute.Methods, static method => Assert.Equal($"{method} /orders", new HttpProtocolOptions().RouteFor(Describe(new OperationContract("orders.export") { HttpRoute = $"{method} /orders" })).ToString()));
    }

    [Fact]
    public async Task DeclaredRoutes_AreServed_AndPublishedInOpenApi()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection([new("XiHan:Protocols:Http:RoutePrefix", "/api")]);
        builder.AddXiHan(static xihan => xihan.UseFeature<HttpProtocolFeature>().UseFeature<DeclaredRouteFeature>());
        await using var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanOperations();
        app.MapXiHanOpenApi();
        await app.StartAsync();
        using var client = app.GetTestClient();

        // 只写了模板、没有 {id} 段：GET，全部字段走查询串
        var found = await ReplyOf(await client.GetAsync("/api/open/v1/find-order?id=42&page=3"));
        Assert.Equal(("open-v1.find-order", "42", 3), (found.Operation, found.Id, found.Page));
        // 写了方法与参数：路由值进请求，成功状态码仍按动词（create 201，其余 200）
        var completed = await client.PutAsync("/api/orders/7/done", Json("""{"reason":"late"}"""));
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal(("orders.complete", "7", "late"), (await ReplyOf(completed)).Let(static r => (r.Operation, r.Id, r.Reason)));
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/open/v1/place-order", Json("""{"name":"widget"}"""))).StatusCode);
        // 声明是替换：推导的那条路由没有了
        HttpStatusCode[] unrouted = [HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed];
        Assert.Contains((await client.GetAsync("/api/open-v1/42:find-order")).StatusCode, unrouted);
        Assert.Contains((await client.PostAsync("/api/orders/7:complete", Json("{}"))).StatusCode, unrouted);

        // 文档里是同一张路由表
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi.json"));
        var paths = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(static path => path.Value.EnumerateObject().Select(method => $"{method.Name.ToUpperInvariant()} {path.Name} {method.Value.GetProperty("operationId").GetString()}"))
            .Order(StringComparer.Ordinal);
        Assert.Equal(["GET /api/open/v1/find-order open-v1.find-order", "POST /api/open/v1/place-order orders.create", "PUT /api/orders/{id}/done orders.complete"], paths);
    }

    [Fact]
    public void DeclaredRoute_TakenByAnotherOperation_IsAConflict()
    {
        var options = new HttpProtocolOptions();
        var derived = Describe(new OperationContract("orders.create") { Expose = Expose.Http });
        var declared = Describe(new OperationContract("orders.place") { Expose = Expose.Http, HttpRoute = "/orders" });

        // 声明的路由撞上推导的、撞上声明的，都与两条推导的路由相撞同一个错误
        Assert.Equal(HttpErrors.DuplicateRoute, OperationEndpointDataSource.RouteConflictOf(options, [derived], [declared])?.Code);
        Assert.Equal(HttpErrors.DuplicateRoute, OperationEndpointDataSource.RouteConflictOf(options, [], [declared, Describe(new OperationContract("orders.submit") { Expose = Expose.Http, HttpRoute = "POST /orders" })])?.Code);
        Assert.Null(OperationEndpointDataSource.RouteConflictOf(options, [derived], [Describe(new OperationContract("orders.submit") { Expose = Expose.Http, HttpRoute = "PUT /orders" })]));
    }

    [Theory]
    [InlineData("GET /orders/{id}", "GET /orders/{no}", true)]
    [InlineData("GET /orders/{id}", "GET /Orders/{id}", true)]
    [InlineData("GET /orders/{id:int}", "GET /orders/{no:int}", true)]
    [InlineData("GET /orders/{id}:tree", "GET /orders/{no}:tree", true)]
    [InlineData("GET /orders/{id:int}", "GET /orders/{no:alpha}", false)]
    [InlineData("GET /orders/{id}", "GET /orders/{no}/lines", false)]
    [InlineData("GET /orders/{id}", "GET /orders/recent", false)]
    [InlineData("GET /orders/{id}", "GET /orders/{*path}", false)]
    [InlineData("GET /orders/{id}", "POST /orders/{id}", false)]
    public void Routes_ThatMatchTheSameRequests_AreAConflict(string existing, string added, bool conflicts)
    {
        var options = new HttpProtocolOptions();

        // 只差参数名或大小写的两条路由，启动时不报就要等请求来了才报匹配不唯一（500）
        var conflict = OperationEndpointDataSource.RouteConflictOf(options, [Describe(new OperationContract("orders.find") { HttpRoute = existing })], [Describe(new OperationContract("orders.look") { HttpRoute = added })]);

        Assert.Equal(conflicts ? HttpErrors.DuplicateRoute : null, conflict?.Code);
        Assert.Equal(conflicts ? added : null, conflict?.Details?["route"]);
    }

    [Fact]
    public async Task QueryAndRouteValues_BindByPropertyType()
    {
        var (app, client, _) = await StartAsync();
        await using var host = app;

        // 布尔、数值枚举、长整数数组（单值）与整数都按属性类型写入；查询串的属性名不分大小写
        var listed = await client.GetAsync("/order-filters?Active=true&state=1&ids=5&page=2");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var filter = JsonSerializer.Deserialize(await listed.Content.ReadAsByteArrayAsync(), OrdersJsonContext.Default.OrderFilterRequest)!;
        Assert.True(filter.Active);
        Assert.Equal(OrderState.Closed, filter.State);
        Assert.Equal([5L], filter.Ids ?? []);
        Assert.Equal(2, filter.Page);

        // DELETE 不读请求体：路由里的 id 写成长整数，查询串的布尔与多值数组照样绑定
        var deleted = await client.DeleteAsync("/order-filters/9007199254740993?active=false&ids=1&ids=2");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var removal = JsonSerializer.Deserialize(await deleted.Content.ReadAsByteArrayAsync(), OrdersJsonContext.Default.OrderFilterRequest)!;
        Assert.Equal(9007199254740993L, removal.Id);
        Assert.False(removal.Active);
        Assert.Equal([1L, 2L], removal.Ids ?? []);

        // 分页请求（嵌套对象）的 list 走 POST /order-searches:list，整个请求对象作请求体
        var searched = await client.PostAsync("/order-searches:list", Json("""{"page":{"index":2,"size":10},"keyword":"a"}"""));
        Assert.Equal(HttpStatusCode.OK, searched.StatusCode);
        var search = JsonSerializer.Deserialize(await searched.Content.ReadAsByteArrayAsync(), OrdersJsonContext.Default.OrderSearchRequest)!;
        Assert.Equal((2, 10, "a"), (search.Page!.Index, search.Page.Size, search.Keyword));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/order-searches")).StatusCode);

        // 解析不了的值按字符串写入，由反序列化报出载荷不合法
        Assert.Equal("KERNEL_VALIDATION_001", await CodeOf(await client.GetAsync("/order-filters?active=maybe")));
    }

    [Fact]
    public void DuplicateRoutes_FailAtMapping()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddXiHan(static xihan => xihan.UseFeature<HttpProtocolFeature>().UseFeature<ThingsFeature>());
        var app = builder.Build();

        // things.list 与无 id 的 things.get 都推导为 GET /things：映射时报冲突而不是留给路由匹配
        var exception = Assert.Throws<FrameworkException>(() => app.MapXiHanOperations());
        Assert.Equal(HttpErrors.DuplicateRoute, exception.Code);
        Assert.Contains("GET /things", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CollectionVerb_RoutesWithoutIdentifier()
    {
        Assert.True(HttpRouteConvention.HasIdentifier(Describe("orders.cancel")));
        Assert.False(HttpRouteConvention.HasIdentifier(DescribeReport("orders.report")));
        Assert.Equal("POST /orders/{id}:cancel", HttpRouteConvention.Derive(Describe("orders.cancel")).ToString());
        Assert.Equal("POST /orders:report", HttpRouteConvention.Derive(DescribeReport("orders.report")).ToString());
        // 没有类型化元数据的描述（插件代理）看 Schema：声明了 id 走实例级，否则集合级
        Assert.True(HttpRouteConvention.HasIdentifier(new SchemaOnlyDescriptor("orders.cancel", OrdersFeature.OrderSchema)));
        Assert.False(HttpRouteConvention.HasIdentifier(new SchemaOnlyDescriptor("orders.report", new OperationSchema("""{"type":"object","properties":{"name":{"type":"string"}}}""", """{"type":"object"}"""))));
        Assert.False(HttpRouteConvention.HasIdentifier(new SchemaOnlyDescriptor("orders.report", schema: null)));
        Assert.Equal("POST /orders:report", HttpRouteConvention.Derive(new SchemaOnlyDescriptor("orders.report", schema: null)).ToString());
        // 嵌套字段：序列化元数据判对象与对象集合，标量集合不算；插件代理看 Schema 的 $ref / object
        Assert.False(HttpRouteConvention.HasNestedFields(Describe("orders.list")));
        Assert.True(HttpRouteConvention.HasNestedFields(OrdersJsonContext.Default.OrderSearchRequest));
        Assert.True(HttpRouteConvention.HasNestedFields(new SchemaOnlyDescriptor("orders.list", new OperationSchema("""{"type":"object","properties":{"page":{"$ref":"#/$defs/Page"}}}""", """{"type":"object"}"""))));
        Assert.True(HttpRouteConvention.HasNestedFields(new SchemaOnlyDescriptor("orders.list", new OperationSchema("""{"type":"object","properties":{"lines":{"type":"array","items":{"type":["object","null"]}}}}""", """{"type":"object"}"""))));
        Assert.False(HttpRouteConvention.HasNestedFields(new SchemaOnlyDescriptor("orders.list", new OperationSchema("""{"type":"object","properties":{"tags":{"type":"array","items":{"type":"string"}}}}""", """{"type":"object"}"""))));
        // $ref 按 $defs 里的定义判定：指向字符串枚举这类标量定义的不算嵌套，指向对象定义的算
        Assert.False(HttpRouteConvention.HasNestedFields(new SchemaOnlyDescriptor("orders.list", new OperationSchema("""{"type":"object","properties":{"status":{"anyOf":[{"$ref":"#/$defs/Status"},{"type":"null"}]},"kinds":{"type":"array","items":{"$ref":"#/$defs/Status"}}},"$defs":{"Status":{"type":"string","enum":["Open"]}}}""", """{"type":"object"}"""))));
        Assert.True(HttpRouteConvention.HasNestedFields(new SchemaOnlyDescriptor("orders.list", new OperationSchema("""{"type":"object","properties":{"page":{"$ref":"#/$defs/Page"}},"$defs":{"Page":{"type":"object","properties":{"size":{"type":"integer"}}}}}""", """{"type":"object"}"""))));

        var (app, client, _) = await StartAsync(("XiHan:Protocols:Http:RoutePrefix", "/api"));
        await using var host = app;

        // 请求不含 id 的自定义动词只有集合级路径；实例级路径不存在
        var reply = await ReplyOf(await client.PostAsync("/api/orders:report?page=3", Json("""{"name":"weekly"}""")));
        Assert.Equal("orders.report", reply.Operation);
        Assert.Equal("weekly", reply.Name);
        Assert.Equal(3, reply.Page);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/orders/1:report", Json("{}"))).StatusCode);

        // OpenAPI 里集合级动词没有路径参数
        using var document = JsonDocument.Parse(await (await client.GetAsync("/openapi.json")).Content.ReadAsStringAsync());
        var report = document.RootElement.GetProperty("paths").GetProperty("/api/orders:report").GetProperty("post");
        Assert.Equal("orders.report", report.GetProperty("operationId").GetString());
        Assert.False(report.TryGetProperty("parameters", out var parameters) && parameters.EnumerateArray().Any(static p => p.GetProperty("in").GetString() == "path"));
    }

    [Fact]
    public async Task ConventionsOnTheReturnedBuilder_ApplyToEveryOperationEndpoint_AndNothingElse()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddXiHan(static xihan => xihan.UseFeature<HttpProtocolFeature>().UseFeature<OrdersFeature>());
        await using var app = builder.Build();
        app.UseXiHan();
        var marker = new ConventionMarker();
        // 约定在映射之后才加：端点构建时应用，仍要作用到每个操作端点
        app.MapXiHanOperations().WithMetadata(marker);
        app.MapXiHanOpenApi();
        await app.StartAsync();

        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(static source => source.Endpoints).ToList();
        var operations = endpoints.Where(static endpoint => endpoint.Metadata.GetMetadata<OperationDescriptor>() is not null).ToList();
        Assert.Equal(OrdersFeature.HttpOperations.Length, operations.Count);
        Assert.All(operations, endpoint => Assert.Same(marker, endpoint.Metadata.GetMetadata<ConventionMarker>()));
        Assert.All(endpoints.Except(operations), static endpoint => Assert.Null(endpoint.Metadata.GetMetadata<ConventionMarker>()));

        // 组的前缀为空：路由模板不变
        Assert.Equal(HttpStatusCode.Created, (await app.GetTestClient().PostAsync("/orders?page=1", Json("""{"name":"widget"}"""))).StatusCode);
    }

    [Fact]
    public async Task Endpoints_BindRouteBodyAndQuery_AndReturnJson()
    {
        var (app, client, mapped) = await StartAsync(("XiHan:Protocols:Http:Routes:orders.export", "POST /orders:export"));
        await using var _ = app;
        Assert.Equal(OrdersFeature.HttpOperations.Length, mapped);

        // orders.create 与 orders.get 带 Schema（page 必填），Validate 阶段会校验，所以请求都带上 page
        var created = await client.PostAsync("/orders?page=1", Json("""{"name":"widget"}"""));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("application/json", created.Content.Headers.ContentType!.MediaType);
        var reply = await ReplyOf(created);
        Assert.Equal("orders.create", reply.Operation);
        Assert.Equal("widget", reply.Name);

        var got = await client.GetAsync("/orders/42?page=1");
        Assert.Equal(HttpStatusCode.OK, got.StatusCode);
        Assert.Equal(("orders.get", "42"), (await ReplyOf(got)).Let(static r => (r.Operation, r.Id)));

        var listed = await ReplyOf(await client.GetAsync("/orders?page=2&tags=a&tags=b"));
        Assert.Equal("orders.list", listed.Operation);
        Assert.Equal(2, listed.Page);
        Assert.Equal(["a", "b"], listed.Tags);

        // 路由值优先于请求体：请求体里的 id 被 URL 里的 7 覆盖
        var cancelled = await ReplyOf(await client.PostAsync("/orders/7:cancel", Json("""{"id":"9","reason":"late"}""")));
        Assert.Equal(("orders.cancel", "7", "late"), (cancelled.Operation, cancelled.Id, cancelled.Reason));

        var updated = await ReplyOf(await client.PutAsync("/orders/3", Json("""{"name":"n"}""")));
        Assert.Equal(("orders.update", "3", "n"), (updated.Operation, updated.Id, updated.Name));
        Assert.Equal("orders.delete", (await ReplyOf(await client.DeleteAsync("/orders/3"))).Operation);

        // 配置覆盖的路由
        var exported = await client.PostAsync("/orders:export", Json("{}"));
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Equal("orders.export", (await ReplyOf(exported)).Operation);
    }

    [Fact]
    public async Task RateLimitedOperation_Answers429_WithRetryAfterFromTheDetails()
    {
        var (app, client, _) = await StartAsync(("XiHan:Kernel:Resilience:Operations:orders.get:PermitLimit", "1"), ("XiHan:Kernel:Resilience:Operations:orders.get:WindowSeconds", "60"));
        await using var _ = app;

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/orders/42?page=1")).StatusCode);
        var rejected = await client.GetAsync("/orders/42?page=1");

        // 以前是 503 且不带 Retry-After：网关与客户端把调用方自己用超的额度当成服务故障
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("KERNEL_UNAVAILABLE_002", await CodeOf(rejected));
        using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        var retryAfter = problem.RootElement.GetProperty("details").GetProperty("retryAfter").GetInt32();
        Assert.InRange(retryAfter, 1, 60);
        Assert.Equal(TimeSpan.FromSeconds(retryAfter), rejected.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task PartitionedRateLimit_Answers429_WithRetryAfter()
    {
        // 缓存子系统的规则中间件给出的拒绝与内核按操作的限流同一个错误码，HTTP 映射照样是 429 并写 Retry-After（RFC-0006「限流」，ADR-0361）
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(
        [
            new("XiHan:Caching:RateLimiting:Rules:orders:Operations:0", "orders.get"),
            new("XiHan:Caching:RateLimiting:Rules:orders:PermitLimit", "1"),
            new("XiHan:Caching:RateLimiting:Rules:orders:PeriodSeconds", "60"),
        ]);
        builder.AddXiHan(static xihan => xihan.UseFeature<HttpProtocolFeature>().UseFeature<InMemoryCachingFeature>().UseFeature<OrdersFeature>());
        await using var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanOperations();
        await app.StartAsync();
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/orders/42?page=1")).StatusCode);
        var rejected = await client.GetAsync("/orders/42?page=1");

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("KERNEL_UNAVAILABLE_002", await CodeOf(rejected));
        Assert.Equal(TimeSpan.FromSeconds(60), rejected.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task Failures_BecomeProblemDetails_AndUnexposedOperationsAreNotMapped()
    {
        var (app, client, _) = await StartAsync();
        await using var _ = app;

        Assert.Equal("KERNEL_VALIDATION_001", await CodeOf(await client.PostAsync("/orders", Json("not json"))));
        Assert.Equal("KERNEL_VALIDATION_001", await CodeOf(await client.PostAsync("/orders", Json("[1]"))));
        var rejected = await client.PostAsync("/orders?page=1", Json("""{"name":"fail"}"""));
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Equal("ORDERS_CONFLICT_001", await CodeOf(rejected));

        // 只给 MCP 的与内部的操作没有端点；推导的自定义动词路由在没有覆盖时需要 {id}
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/orders/1:secret", Json("{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/orders/1:audit", Json("{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/orders:export", Json("{}"))).StatusCode);
    }

    [Fact]
    public async Task OpenApi_DescribesRoutesParametersBodiesAndComponents()
    {
        var (app, client, _) = await StartAsync(("XiHan:Protocols:Http:RoutePrefix", "/api"));
        await using var host = app;

        var response = await client.GetAsync("/openapi.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal("3.1.0", root.GetProperty("openapi").GetString());

        // GET /api/orders/{id}：id 是路径参数，其余属性是查询参数，required 来自 Schema
        var get = root.GetProperty("paths").GetProperty("/api/orders/{id}").GetProperty("get");
        Assert.Equal("orders.get", get.GetProperty("operationId").GetString());
        var parameters = get.GetProperty("parameters").EnumerateArray().ToDictionary(static p => p.GetProperty("name").GetString()!, static p => p);
        Assert.Equal("path", parameters["id"].GetProperty("in").GetString());
        Assert.Equal("query", parameters["page"].GetProperty("in").GetString());
        Assert.True(parameters["page"].GetProperty("required").GetBoolean());
        Assert.False(parameters["name"].GetProperty("required").GetBoolean());
        Assert.False(get.TryGetProperty("requestBody", out _));

        // POST /api/orders：请求体是提升了 $defs 的 Schema，201 响应带响应 Schema，错误响应引用 ProblemDetails
        var post = root.GetProperty("paths").GetProperty("/api/orders").GetProperty("post");
        var body = post.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        Assert.Equal("#/components/schemas/Line", body.GetProperty("properties").GetProperty("line").GetProperty("$ref").GetString());
        Assert.False(body.TryGetProperty("$defs", out _));
        Assert.Equal("OrderReply", post.GetProperty("responses").GetProperty("201").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("title").GetString());
        Assert.Equal("#/components/schemas/ProblemDetails", post.GetProperty("responses").GetProperty("default").GetProperty("content").GetProperty("application/problem+json").GetProperty("schema").GetProperty("$ref").GetString());
        var schemas = root.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("ProblemDetails", out var problem));
        // 扩展成员：字段级 errors（字段 → 字符串数组）与标量 details
        Assert.Equal("array", problem.GetProperty("properties").GetProperty("errors").GetProperty("additionalProperties").GetProperty("type").GetString());
        Assert.Equal("object", problem.GetProperty("properties").GetProperty("details").GetProperty("type").GetString());
        Assert.Equal("sku", schemas.GetProperty("Line").GetProperty("required")[0].GetString());

        // 没有 Schema 的操作也发布，只是没有请求体与响应 Schema
        var cancel = root.GetProperty("paths").GetProperty("/api/orders/{id}:cancel").GetProperty("post");
        Assert.Equal("orders.cancel", cancel.GetProperty("operationId").GetString());
        Assert.False(cancel.TryGetProperty("requestBody", out _));
        Assert.False(root.GetProperty("paths").TryGetProperty("/api/orders/{id}:audit", out _));
    }

    [Fact]
    public void OpenApi_WritesPermissionAndPolicyExtensions_AndPermissionComponents()
    {
        var permissions = new PermissionRegistry();
        var registry = new OperationRegistry(permissions);
        // 三种契约：按权限码、按策略、无授权要求；orders.export 引用了没登记的权限码；只给 MCP 的与内部的操作不进文档，它们引用的权限码也不算被引用
        registry.Add(Describe(new OperationContract("orders.create") { Expose = Expose.Http, Permission = "orders.write" })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.list") { Expose = Expose.Http, Policy = "authenticated" })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.get") { Expose = Expose.Http })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.export") { Expose = Expose.Http, Permission = "orders.export" })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.secret") { Expose = Expose.Mcp, Permission = "orders.secret" })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.audit") { Stability = Stability.Internal, Expose = Expose.All, Permission = "orders.audit" })).ThrowIfFailure();
        permissions.Add("xihan.test.orders", new PermissionDefinition("orders.write", "Place orders", "Create orders for the current tenant.")).ThrowIfFailure();
        // 登记了但没有任何 HTTP 操作引用：授权界面仍需要它
        permissions.Add("xihan.test.orders", new PermissionDefinition("orders.read", "Read orders")).ThrowIfFailure();

        using var document = JsonDocument.Parse(OpenApiDocumentBuilder.Build(registry, new HttpProtocolOptions(), permissions, "Orders", "1.0"));
        var paths = document.RootElement.GetProperty("paths");
        var create = paths.GetProperty("/orders").GetProperty("post");
        Assert.Equal("orders.write", create.GetProperty("x-xihan-permission").GetString());
        Assert.False(create.TryGetProperty("x-xihan-policy", out _));
        var list = paths.GetProperty("/orders").GetProperty("get");
        Assert.Equal("authenticated", list.GetProperty("x-xihan-policy").GetString());
        Assert.False(list.TryGetProperty("x-xihan-permission", out _));
        var get = paths.GetProperty("/orders/{id}").GetProperty("get");
        Assert.False(get.TryGetProperty("x-xihan-permission", out _));
        Assert.False(get.TryGetProperty("x-xihan-policy", out _));

        // 收录范围 = 被引用 ∪ 登记，键按序数排序；登记的带 displayName 与（非空的）description，只被引用的只有 code
        var components = document.RootElement.GetProperty("components").GetProperty("x-xihan-permissions");
        Assert.Equal(["orders.export", "orders.read", "orders.write"], components.EnumerateObject().Select(static p => p.Name));
        var write = components.GetProperty("orders.write");
        Assert.Equal(("orders.write", "Place orders", "Create orders for the current tenant."), (write.GetProperty("code").GetString(), write.GetProperty("displayName").GetString(), write.GetProperty("description").GetString()));
        var read = components.GetProperty("orders.read");
        Assert.Equal("Read orders", read.GetProperty("displayName").GetString());
        Assert.False(read.TryGetProperty("description", out _));
        var export = components.GetProperty("orders.export");
        Assert.Equal("orders.export", export.GetProperty("code").GetString());
        Assert.Equal(["code"], export.EnumerateObject().Select(static p => p.Name));

        // 没有注册表时只按引用写，每条只有 code
        using var unregistered = JsonDocument.Parse(OpenApiDocumentBuilder.Build(registry, new HttpProtocolOptions(), permissions: null, "Orders", "1.0"));
        var referencedOnly = unregistered.RootElement.GetProperty("components").GetProperty("x-xihan-permissions");
        Assert.Equal(["orders.export", "orders.write"], referencedOnly.EnumerateObject().Select(static p => p.Name));
        Assert.Equal(["code"], referencedOnly.GetProperty("orders.write").EnumerateObject().Select(static p => p.Name));
    }

    [Fact]
    public void OpenApi_MarksDeprecatedOperations_WithTheStandardField()
    {
        var registry = new OperationRegistry(new PermissionRegistry());
        // 五个级别各一个：只有 Deprecated 带标准的 deprecated，Internal 不进文档
        registry.Add(Describe(new OperationContract("orders.create") { Expose = Expose.Http, Stability = Stability.Deprecated })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.get") { Expose = Expose.Http })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.list") { Expose = Expose.Http, Stability = Stability.Preview })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.delete") { Expose = Expose.Http, Stability = Stability.Experimental })).ThrowIfFailure();
        registry.Add(Describe(new OperationContract("orders.audit") { Expose = Expose.Http, Stability = Stability.Internal })).ThrowIfFailure();

        using var document = JsonDocument.Parse(OpenApiDocumentBuilder.Build(registry, new HttpProtocolOptions(), permissions: null, "Orders", "1.0"));
        var paths = document.RootElement.GetProperty("paths");

        // 弃用的操作：标准字段是 JSON 布尔 true，稳定性扩展照旧
        var deprecated = paths.GetProperty("/orders").GetProperty("post");
        Assert.Equal(JsonValueKind.True, deprecated.GetProperty("deprecated").ValueKind);
        Assert.Equal("Deprecated", deprecated.GetProperty("x-xihan-stability").GetString());

        // 其余级别不写这个字段（缺省即 false），不写成 false
        var stable = paths.GetProperty("/orders/{id}").GetProperty("get");
        Assert.False(stable.TryGetProperty("deprecated", out _));
        Assert.False(stable.TryGetProperty("x-xihan-stability", out _));
        var preview = paths.GetProperty("/orders").GetProperty("get");
        Assert.False(preview.TryGetProperty("deprecated", out _));
        Assert.Equal("Preview", preview.GetProperty("x-xihan-stability").GetString());
        var experimental = paths.GetProperty("/orders/{id}").GetProperty("delete");
        Assert.False(experimental.TryGetProperty("deprecated", out _));
        Assert.Equal("Experimental", experimental.GetProperty("x-xihan-stability").GetString());
        Assert.False(paths.TryGetProperty("/orders/{id}:audit", out _));
    }

    [Fact]
    public async Task RoutePrefix_AppliesToEveryOperation()
    {
        var (app, client, _) = await StartAsync(("XiHan:Protocols:Http:RoutePrefix", "/api"));
        await using var _ = app;

        Assert.Equal("orders.get", (await ReplyOf(await client.GetAsync("/api/orders/1?page=1"))).Operation);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/orders/1")).StatusCode);
    }

    /// <summary>
    /// 经约定加到端点上的标记元数据
    /// </summary>
    private sealed class ConventionMarker;
}
