// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Mcp.Server;
using XiHan.Framework.Protocols.Mcp.Tools;
using XiHan.Framework.Protocols.Mcp.Transports;
using XiHan.Framework.Security.InMemory;

namespace XiHan.Framework.Protocols.Mcp.Tests;

/// <summary>
/// MCP 协议适配器
/// </summary>
/// <remarks>
/// tool 名推导与覆盖、生命周期与传输规则、tools/list 的 Schema 与本地化描述、tools/call 经管道执行与失败映射、按契约授权
/// </remarks>
public sealed class McpProtocolTests
{
    /// <summary>
    /// 两个主体：alice 是 editor（可读写订单），bob 是 viewer（只读）
    /// </summary>
    private static readonly (string Key, string Value)[] _security =
    [
        ("XiHan:Security:InMemory:Principals:alice:ApiKey", "dev-alice-key"),
        ("XiHan:Security:InMemory:Principals:alice:Roles", "editor"),
        ("XiHan:Security:InMemory:Principals:bob:ApiKey", "dev-bob-key"),
        ("XiHan:Security:InMemory:Principals:bob:Roles", "viewer"),
        ("XiHan:Security:InMemory:Grants:role:editor", "orders.read,orders.write"),
        ("XiHan:Security:InMemory:Grants:role:viewer", "orders.read"),
    ];

    /// <summary>
    /// 启动测试宿主
    /// </summary>
    /// <remarks>
    /// Minimal 组合（本地化）+ 内存安全 + MCP 适配器 + 订单特性，并注册 tool 描述的消息目录
    /// </remarks>
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(params (string Key, string Value)[] configuration)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(_security.Concat(configuration).Select(static c => new KeyValuePair<string, string?>(c.Key, c.Value)));
        builder.AddXiHan(static xihan => xihan.UseMinimalProfile().UseFeature<InMemorySecurityFeature>().UseFeature<McpProtocolFeature>().UseFeature<OrdersFeature>());
        builder.Services.AddMessageCatalog(MessageCatalog.FromEmbeddedResources("orders", typeof(OrdersFeature)));
        builder.Services.AddSingleton<OriginLog>();
        builder.Services.AddSingleton<CallLog>();

        var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanMcp();
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    [Fact]
    public async Task ToolCall_OverHttp_DropsTheTenantAndPrincipal_TheCallerClaimsInBaggage()
    {
        // HTTP 传输的 Baggage 来自请求头：调用方自报的租户与主体不进上下文（RFC-0003 规则 3、ADR-0121）。stdio 的 --tenant 是本机操作者给的，不受影响
        var (app, client) = await StartAsync();
        await using var _ = app;

        await ResultOf(client, Rpc("tools/call", """{"name":"orders_get","arguments":{"id":"42","page":1}}"""), ("baggage", "xihan.tenant=acme,xihan.principal=mallory,xihan.correlation=c-1"));

        var call = Assert.Single(app.Services.GetRequiredService<CallLog>().Calls);
        Assert.Null(call.Tenant);
        Assert.Equal("c-1", call.Correlation);
    }

    /// <summary>
    /// 一条 JSON-RPC 请求
    /// </summary>
    private static string Rpc(string method, string? parameters = null, int id = 1)
        => parameters is null
            ? $$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}"}"""
            : $$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{parameters}}}""";

    /// <summary>
    /// 发一条消息到 /mcp，返回状态码与正文
    /// </summary>
    private static async Task<(HttpStatusCode Status, string Text)> PostAsync(HttpClient client, string json, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// 解析为独立的 JSON 元素
    /// </summary>
    private static JsonElement Root(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// 发请求并取成功响应的 <c>result</c>
    /// </summary>
    private static async Task<JsonElement> ResultOf(HttpClient client, string json, params (string Name, string Value)[] headers)
    {
        var (status, text) = await PostAsync(client, json, headers);
        Assert.Equal(HttpStatusCode.OK, status);
        var root = Root(text);
        Assert.False(root.TryGetProperty("error", out _), text);
        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        return root.GetProperty("result");
    }

    /// <summary>
    /// 断言一条消息得到 JSON-RPC 错误：HTTP 状态、错误码与 <c>data.code</c> 里的框架错误码
    /// </summary>
    private static async Task<JsonElement> AssertErrorAsync(HttpClient client, string json, HttpStatusCode status, int code, string errorCode)
    {
        var (actual, text) = await PostAsync(client, json);
        Assert.Equal(status, actual);
        var error = Root(text).GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetInt32());
        Assert.Equal(errorCode, error.GetProperty("data").GetProperty("code").GetString());
        return Root(text);
    }

    [Fact]
    public async Task HttpEntry_RejectsBrowserOriginsThatAreNotAllowed()
    {
        var (app, client) = await StartAsync(("XiHan:Protocols:Mcp:AllowedOrigins:0", "https://console.example.com"));
        await using var _ = app;

        // 修之前任意网页发来的请求都能调用匿名 tool（ADR-0199）
        var (denied, text) = await PostAsync(client, Rpc("ping"), ("Origin", "https://evil.example"));
        Assert.Equal(HttpStatusCode.Forbidden, denied);
        Assert.Equal(McpErrors.OriginDenied, ErrorCodeOf(text));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(client, Rpc("ping"), ("Origin", "null"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(client, Rpc("ping"), ("Origin", "https://console.example.com.evil.example"))).Status);

        // 源按 scheme://host[:port] 比较，不分大小写、缺省端口省略；不带 Origin 的客户端不受影响
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, Rpc("ping"), ("Origin", "https://CONSOLE.example.com:443"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, Rpc("ping"))).Status);
    }

    [Fact]
    public async Task HttpEntry_RequiresJsonContent()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;

        // 浏览器的简单请求用 text/plain：修之前照常执行（ADR-0199）
        using var plain = new StringContent(Rpc("ping"), Encoding.UTF8, "text/plain");
        var (status, text) = await SendAsync(client, plain);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
        Assert.Equal(McpErrors.ContentTypeInvalid, ErrorCodeOf(text));

        using var json = new StringContent(Rpc("ping"), Encoding.UTF8, "Application/JSON");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, json)).Status);
    }

    [Fact]
    public async Task HttpEntry_BoundsTheRequestBody()
    {
        var (app, client) = await StartAsync(("XiHan:Protocols:Mcp:MaxRequestBodyBytes", "64"));
        await using var _ = app;
        var large = Encoding.UTF8.GetBytes($$$"""{"jsonrpc":"2.0","id":1,"method":"ping","params":{"pad":"{{{new string('x', 100)}}}"}}""");

        // 修之前整个读进内存，只受 Kestrel 的 30 MB 限制（ADR-0199）；声明了长度与没有声明长度的都拦住
        using var sized = new ByteArrayContent(large);
        sized.Headers.ContentType = new("application/json");
        var (status, text) = await SendAsync(client, sized);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Equal(McpErrors.BodyTooLarge, ErrorCodeOf(text));
        using var unsized = new UnsizedContent(large);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SendAsync(client, unsized)).Status);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, Rpc("ping"))).Status);
    }

    /// <summary>
    /// 没过 JSON 文本共同检查的请求体
    /// </summary>
    /// <remarks>
    /// 名字与正文的字节：字符串里非法的 UTF-8、method / id / arguments 里转义出的孤立代理项、各层重复的成员、嵌套超过 64 层
    /// </remarks>
    public static TheoryData<string, byte[]> BodiesFailingTheJsonTextCheck => new()
    {
        { "invalid UTF-8 in arguments", [.. "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"orders_get\",\"arguments\":{\"id\":\"7"u8, 0xED, 0xA0, 0x80, .. "\",\"page\":1}}}"u8] },
        { "invalid UTF-8 in method", [.. "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"pi"u8, 0xFF, .. "ng\"}"u8] },
        { "lone surrogate in method", """{"jsonrpc":"2.0","id":1,"method":"\ud800"}"""u8.ToArray() },
        { "lone surrogate in id", """{"jsonrpc":"2.0","id":"\udc00","method":"ping"}"""u8.ToArray() },
        { "lone surrogate in arguments", """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"orders_get","arguments":{"id":"\ud800","page":1}}}"""u8.ToArray() },
        { "duplicate id", """{"jsonrpc":"2.0","id":1,"id":2,"method":"ping"}"""u8.ToArray() },
        { "duplicate tool name", """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"orders_list","name":"orders_get","arguments":{"id":"7","page":1}}}"""u8.ToArray() },
        { "duplicate argument", """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"orders_get","arguments":{"id":"7","id":"8","page":1}}}"""u8.ToArray() },
        { "65 levels", Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"orders_get","arguments":{"id":"7","page":1,"x":""" + new string('[', 62) + new string(']', 62) + "}}}") },
    };

    [Theory]
    [MemberData(nameof(BodiesFailingTheJsonTextCheck))]
    public async Task HttpEntry_ABodyFailingTheJsonTextCheck_IsAParseError_AndRunsNoTool(string name, byte[] body)
    {
        // 正文整条过 RFC-0001「JSON 文本」的检查（protocol/mcp.md「操作映射」，ADR-0331）：修之前字符串里非法的 UTF-8 与 method / id 里的孤立代理项是 500 的 Problem Details，
        // 重复的成员取最后一个照常执行，arguments 里的问题到 Validate 阶段才成为 isError 结果；超过 64 层本来就是解析错误
        var (app, client) = await StartAsync();
        await using var _ = app;
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new("application/json");

        var (status, text) = await SendAsync(client, content);

        Assert.True(status == HttpStatusCode.BadRequest, $"{name}: {(int)status} {text}");
        var root = Root(text);
        Assert.Equal(-32700, root.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(McpErrors.InvalidMessage, ErrorCodeOf(text));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("id").ValueKind);
        Assert.Empty(app.Services.GetRequiredService<CallLog>().Calls);
    }

    [Fact]
    public async Task HttpEntry_SixtyFourLevels_AndARealReplacementCharacter_PassTheJsonTextCheck()
    {
        // 64 层（消息对象是第 1 层）与本来就是 U+FFFD 的字符、代理对都是合法的 JSON 文本，照常执行
        var (app, client) = await StartAsync();
        await using var _ = app;

        var deep = await ResultOf(client, """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"orders_get","arguments":{"id":"7","page":1,"x":""" + new string('[', 61) + new string(']', 61) + "}}}");
        var text = await ResultOf(client, Rpc("tools/call", """{"name":"orders_get","arguments":{"id":"�😀","page":1}}"""));

        Assert.Equal("7", deep.GetProperty("structuredContent").GetProperty("id").GetString());
        Assert.Equal("�😀", text.GetProperty("structuredContent").GetProperty("id").GetString());
    }

    [Theory]
    [InlineData("https://console.example.com/path")]
    [InlineData("console.example.com")]
    [InlineData("ftp://console.example.com")]
    [InlineData("null")]
    [InlineData("*")]
    public void AllowedOrigins_MustBeOrigins(string origin)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("XiHan:Protocols:Mcp:AllowedOrigins:0", origin)]).Build();

        Assert.Throws<ArgumentException>(() => McpProtocolOptions.FromConfiguration(configuration));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("many")]
    [InlineData("")]
    public void MaxRequestBodyBytes_ThatIsNotAPositiveInteger_FailsNamingTheConfigurationKey(string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("XiHan:Protocols:Mcp:MaxRequestBodyBytes", value)]).Build();

        var thrown = Assert.Throws<ArgumentException>(() => McpProtocolOptions.FromConfiguration(configuration));

        Assert.Equal($"'XiHan:Protocols:Mcp:MaxRequestBodyBytes' must be a positive integer, but was '{value}'.", thrown.Message);
    }

    /// <summary>
    /// 以给定内容发到 /mcp，返回状态码与正文
    /// </summary>
    private static async Task<(HttpStatusCode Status, string Text)> SendAsync(HttpClient client, HttpContent content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = content };
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// JSON-RPC 错误里的框架错误码
    /// </summary>
    private static string? ErrorCodeOf(string text) => Root(text).GetProperty("error").GetProperty("data").GetProperty("code").GetString();

    /// <summary>
    /// 不声明长度的 JSON 请求体
    /// </summary>
    /// <remarks>
    /// 按分块传输发出，服务端只能边读边计数
    /// </remarks>
    private sealed class UnsizedContent : HttpContent
    {
        /// <summary>
        /// 请求体
        /// </summary>
        private readonly byte[] _body;

        /// <summary>
        /// 以给定字节创建
        /// </summary>
        public UnsizedContent(byte[] body)
        {
            _body = body;
            Headers.ContentType = new("application/json");
        }

        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(_body, 0, _body.Length);

        /// <inheritdoc />
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public void ToolNames_FollowConvention_AndOptionsOverride()
    {
        Assert.Equal("orders_create", McpToolNameConvention.Derive(new OperationContract("orders.create")));
        Assert.Equal("order-lines_list", McpToolNameConvention.Derive(new OperationContract("order-lines.list")));
        Assert.True(McpToolName.IsValid("orders_create"));
        Assert.False(McpToolName.IsValid("orders.create"));
        Assert.False(McpToolName.IsValid(new string('a', McpToolName.MaxLength + 1)));
        Assert.Throws<ArgumentException>(static () => new McpProtocolOptions { Tools = new Dictionary<string, string> { ["orders.create"] = "bad name" } });
        Assert.Throws<ArgumentException>(static () => new McpProtocolOptions { Tools = new Dictionary<string, string> { ["Bad"] = "fine" } });

        var options = new McpProtocolOptions { Tools = new Dictionary<string, string> { ["orders.create"] = "place_order" } };
        Assert.Equal("place_order", options.ToolNameFor(new OperationContract("orders.create")));
        Assert.Equal("orders_get", options.ToolNameFor(new OperationContract("orders.get")));

        Assert.Equal(new McpToolAnnotations { ReadOnly = true, Idempotent = true }, McpToolAnnotations.For(new OperationContract("orders.get")));
        Assert.Equal(new McpToolAnnotations
        {
            Destructive = true,
            Idempotent = true,
        }, McpToolAnnotations.For(new OperationContract("orders.delete")));
        Assert.Equal(new McpToolAnnotations(), McpToolAnnotations.For(new OperationContract("orders.create")));
        Assert.Equal(new McpToolAnnotations { Destructive = true }, McpToolAnnotations.For(new OperationContract("orders.export")));
        // 声明只读的非标准动词（树形查询、查询变体）与 get / list 同样只读且幂等
        Assert.Equal(new McpToolAnnotations
        {
            ReadOnly = true,
            Idempotent = true,
        }, McpToolAnnotations.For(new OperationContract("departments.tree") { IsReadOnly = true }));
        Assert.Equal(new McpToolAnnotations
        {
            ReadOnly = true,
            Idempotent = true,
        }, McpToolAnnotations.For(new OperationContract("users.list-online") { IsReadOnly = true }));
        Assert.Equal(new McpToolAnnotations { Destructive = true }, McpToolAnnotations.For(new OperationContract("departments.tree")));
    }

    [Fact]
    public async Task DuplicateToolNames_FailAtStartup()
    {
        var exception = await Assert.ThrowsAsync<FrameworkException>(static () => StartAsync(("XiHan:Protocols:Mcp:Tools:orders.cancel", "orders_get")));
        Assert.Equal(McpErrors.DuplicateToolName, exception.Code);
    }

    [Fact]
    public async Task Lifecycle_InitializePingNotifications_AndTransportRules()
    {
        var (app, client) = await StartAsync(("XiHan:Protocols:Mcp:ServerName", "Orders"), ("XiHan:Protocols:Mcp:Instructions", "Use the orders tools."));
        await using var host = app;

        var initialized = await ResultOf(client, Rpc("initialize", """{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"test","version":"1"}}"""));
        Assert.Equal(McpServer.ProtocolVersion, initialized.GetProperty("protocolVersion").GetString());
        Assert.Equal("Orders", initialized.GetProperty("serverInfo").GetProperty("name").GetString());
        // 缺省是应用（入口程序集）的版本，不是框架版本（ADR-0209）
        var application = System.Reflection.Assembly.GetEntryAssembly()!.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];
        Assert.Equal(application, initialized.GetProperty("serverInfo").GetProperty("version").GetString());
        Assert.False(initialized.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
        Assert.Equal("Use the orders tools.", initialized.GetProperty("instructions").GetString());

        // 通知与客户端的响应不答复
        var (accepted, empty) = await PostAsync(client, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.Equal(HttpStatusCode.Accepted, accepted);
        Assert.Equal(string.Empty, empty);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(client, """{"jsonrpc":"2.0","id":9,"result":{}}""")).Status);

        var pong = await ResultOf(client, Rpc("ping", id: 7));
        Assert.Equal(JsonValueKind.Object, pong.ValueKind);
        Assert.Empty(pong.EnumerateObject());

        // 协议版本头：当前版本放行，其他版本 400
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, Rpc("ping"), (McpServer.ProtocolVersionHeader, McpServer.ProtocolVersion))).Status);
        var (rejected, text) = await PostAsync(client, Rpc("ping"), (McpServer.ProtocolVersionHeader, "2024-11-05"));
        Assert.Equal(HttpStatusCode.BadRequest, rejected);
        Assert.Equal(McpErrors.UnsupportedVersion, Root(text).GetProperty("error").GetProperty("data").GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.GetAsync("/mcp")).StatusCode);

        // 不合法的消息 400，其余 JSON-RPC 错误 200；id 原样回写，无 id 可用时为 null
        var parse = await AssertErrorAsync(client, "not json", HttpStatusCode.BadRequest, -32700, McpErrors.InvalidMessage);
        Assert.Equal(JsonValueKind.Null, parse.GetProperty("id").ValueKind);
        await AssertErrorAsync(client, """{"jsonrpc":"1.0","id":1,"method":"ping"}""", HttpStatusCode.BadRequest, -32600, McpErrors.InvalidMessage);
        await AssertErrorAsync(client, """{"jsonrpc":"2.0","id":null,"method":"ping"}""", HttpStatusCode.BadRequest, -32600, McpErrors.InvalidMessage);
        await AssertErrorAsync(client, """{"jsonrpc":"2.0","id":1,"method":"ping","params":[]}""", HttpStatusCode.BadRequest, -32600, McpErrors.InvalidMessage);
        var unknown = await AssertErrorAsync(client, Rpc("resources/list", id: 3), HttpStatusCode.OK, -32601, McpErrors.UnknownMethod);
        Assert.Equal(3, unknown.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task ToolsList_PublishesExposedOperations_WithSchemasAndLocalizedText()
    {
        var (app, client) = await StartAsync(("XiHan:Protocols:Mcp:Tools:orders.cancel", "cancel_order"));
        await using var host = app;

        var result = await ResultOf(client, Rpc("tools/list"), ("Accept-Language", "zh-CN"));
        var tools = result.GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(["cancel_order", "order-notes_list", "orders_create", "orders_delete", "orders_get", "orders_list", "orders_update"], tools.Select(static t => t.GetProperty("name").GetString()));
        var byName = tools.ToDictionary(static t => t.GetProperty("name").GetString()!, static t => t);

        // 带 Schema 的操作：inputSchema 原样（含 $defs），响应为对象时给 outputSchema；描述按 Accept-Language
        var create = byName["orders_create"];
        Assert.Equal("OrderRequest", create.GetProperty("inputSchema").GetProperty("title").GetString());
        Assert.True(create.GetProperty("inputSchema").GetProperty("$defs").TryGetProperty("Line", out _));
        Assert.Equal("OrderReply", create.GetProperty("outputSchema").GetProperty("title").GetString());
        Assert.Equal("按名称下单。", create.GetProperty("description").GetString());
        Assert.False(create.TryGetProperty("title", out _));
        var createHints = create.GetProperty("annotations");
        Assert.False(createHints.GetProperty("readOnlyHint").GetBoolean());
        Assert.False(createHints.GetProperty("destructiveHint").GetBoolean());
        Assert.False(createHints.GetProperty("idempotentHint").GetBoolean());

        var get = byName["orders_get"];
        Assert.Equal("读取订单", get.GetProperty("title").GetString());
        Assert.Equal("按标识读取一笔订单。", get.GetProperty("description").GetString());
        Assert.True(get.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.True(get.GetProperty("annotations").GetProperty("idempotentHint").GetBoolean());

        // 没有 Schema 的操作：输入为空对象 Schema，没有输出 Schema 与描述
        var list = byName["orders_list"];
        Assert.Equal("object", list.GetProperty("inputSchema").GetProperty("type").GetString());
        Assert.False(list.TryGetProperty("outputSchema", out _));
        Assert.False(list.TryGetProperty("description", out _));
        // 资源段带连字符的操作（order-notes.list）：tool 名保留连字符（order-notes_list），描述按 order_notes.list.description 取——键的首段允许下划线
        Assert.Equal("列出订单附带的备注。", byName["order-notes_list"].GetProperty("description").GetString());
        Assert.True(byName["orders_delete"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());

        // 默认区域回退到英文
        var english = await ResultOf(client, Rpc("tools/list"));
        Assert.Equal("Place an order by name.", english.GetProperty("tools").EnumerateArray().Single(static t => t.GetProperty("name").GetString() == "orders_create").GetProperty("description").GetString());
    }

    [Fact]
    public async Task ToolsCall_ExecutesThroughThePipeline_AndMapsFailures()
    {
        var (app, client) = await StartAsync();
        await using var host = app;

        var got = await ResultOf(client, Rpc("tools/call", """{"name":"orders_get","arguments":{"id":"42","page":2,"tags":["a","b"]}}"""), ("User-Agent", "probe/1.0"), ("Referer", "https://admin.test/orders"));
        // 子调用的来源记 MCP 与 tool 名，User-Agent 与来源页沿用外层 HTTP 请求
        var origin = Assert.Single(app.Services.GetRequiredService<OriginLog>().Origins);
        Assert.Equal((InvocationProtocols.Mcp, "orders_get", "probe/1.0", "https://admin.test/orders"), (origin?.Protocol, origin?.Target, origin?.UserAgent, origin?.Referer));
        Assert.False(got.TryGetProperty("isError", out _));
        var content = got.GetProperty("content")[0];
        Assert.Equal("text", content.GetProperty("type").GetString());
        var structured = got.GetProperty("structuredContent");
        Assert.Equal("orders.get", structured.GetProperty("operation").GetString());
        Assert.Equal("42", structured.GetProperty("id").GetString());
        Assert.Equal(2, structured.GetProperty("page").GetInt32());
        Assert.Equal(["a", "b"], structured.GetProperty("tags").EnumerateArray().Select(static t => t.GetString()));
        // 文本内容就是响应 JSON
        Assert.Equal("orders.get", Root(content.GetProperty("text").GetString()!).GetProperty("operation").GetString());

        // 缺省参数等价于空对象
        var listed = await ResultOf(client, Rpc("tools/call", """{"name":"orders_list"}"""));
        Assert.Equal("orders.list", listed.GetProperty("structuredContent").GetProperty("operation").GetString());

        // 操作失败是 tool 结果而不是协议错误
        var failed = await ResultOf(client, Rpc("tools/call", """{"name":"orders_get","arguments":{"name":"fail","page":1}}"""));
        Assert.True(failed.GetProperty("isError").GetBoolean());
        Assert.StartsWith("ORDERS_CONFLICT_001: ", failed.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.False(failed.TryGetProperty("structuredContent", out _));

        // 参数不符合 tool 公布的 Schema（page 要整数）由内核 Validate 阶段判定，同样是 tool 结果
        var invalid = await ResultOf(client, Rpc("tools/call", """{"name":"orders_get","arguments":{"page":"many"}}"""));
        Assert.True(invalid.GetProperty("isError").GetBoolean());
        Assert.StartsWith("KERNEL_VALIDATION_003: ", invalid.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);

        // 协议错误：未登记的 tool（含只给 HTTP 的与内部的）、非对象参数、缺 name
        await AssertErrorAsync(client, Rpc("tools/call", """{"name":"orders_secret"}"""), HttpStatusCode.OK, -32602, McpErrors.UnknownTool);
        await AssertErrorAsync(client, Rpc("tools/call", """{"name":"orders_audit"}"""), HttpStatusCode.OK, -32602, McpErrors.UnknownTool);
        await AssertErrorAsync(client, Rpc("tools/call", """{"name":"orders_get","arguments":[1]}"""), HttpStatusCode.OK, -32602, McpErrors.InvalidArguments);
        await AssertErrorAsync(client, Rpc("tools/call", """{"arguments":{}}"""), HttpStatusCode.OK, -32602, McpErrors.InvalidMessage);
    }

    [Fact]
    public async Task ToolsCall_AuthorizesByContract()
    {
        var (app, client) = await StartAsync();
        await using var host = app;
        var create = Rpc("tools/call", """{"name":"orders_create","arguments":{"name":"widget","page":1}}""");

        var anonymous = await ResultOf(client, create);
        Assert.True(anonymous.GetProperty("isError").GetBoolean());
        Assert.StartsWith("SECURITY_DENIED_", anonymous.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);

        var alice = await ResultOf(client, create, ("Authorization", "ApiKey dev-alice-key"));
        Assert.Equal("orders.create", alice.GetProperty("structuredContent").GetProperty("operation").GetString());

        var bob = await ResultOf(client, create, ("Authorization", "ApiKey dev-bob-key"));
        Assert.True(bob.GetProperty("isError").GetBoolean());
        Assert.StartsWith("SECURITY_DENIED_004: ", bob.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);

        // 凭据无效：外层管道在解析 JSON-RPC 之前就拒绝整个请求，认证失败是 401 并质询被拒的方案
        using var invalid = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(Rpc("ping"), Encoding.UTF8, "application/json") };
        invalid.Headers.TryAddWithoutValidation("Authorization", "ApiKey nope");
        using var rejected = await client.SendAsync(invalid);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(["ApiKey"], rejected.Headers.WwwAuthenticate.Select(static h => h.ToString()));
        Assert.Equal("SECURITY_DENIED_003", Root(await rejected.Content.ReadAsStringAsync()).GetProperty("code").GetString());
    }

    /// <summary>
    /// 插件在服务端建立之后登记的一个只给 MCP 的操作
    /// </summary>
    private static OperationDescriptor<OrdersOperation, OrderRequest, OrderReply> DescribePlugin(string id)
        => new(new OperationContract(id) { Expose = Expose.Mcp }, "xihan.test.plugin", OrdersJsonContext.Default.OrderRequest, OrdersJsonContext.Default.OrderReply);

    /// <summary>
    /// <c>tools/list</c> 的结果里有没有这个 tool
    /// </summary>
    private static bool Lists(JsonElement result, string name)
        => result.GetProperty("tools").EnumerateArray().Any(tool => tool.GetProperty("name").GetString() == name);

    [Fact]
    public async Task Tools_FollowTheRegistry_AfterTheServerIsBuilt()
    {
        // ADR-0251：tools/list 与 tools/call 按处理这条消息时的登记表
        var (app, client) = await StartAsync();
        await using var host = app;
        var registry = app.Services.GetRequiredService<OperationRegistry>();
        Assert.False(Lists(await ResultOf(client, Rpc("tools/list")), "widgets_get"));

        Assert.True(registry.AddRange("xihan.test.plugin", [DescribePlugin("widgets.get")], []).IsSuccess);
        Assert.True(Lists(await ResultOf(client, Rpc("tools/list")), "widgets_get"));
        var called = await ResultOf(client, Rpc("tools/call", """{"name":"widgets_get","arguments":{"id":"7"}}"""));
        Assert.False(called.TryGetProperty("isError", out _));
        Assert.Equal("widgets.get", called.GetProperty("structuredContent").GetProperty("operation").GetString());

        // 撤回之后不再是 tool；服务端不推送变化，listChanged 仍为 false
        Assert.Equal(1, registry.RemoveOwnedBy("xihan.test.plugin"));
        Assert.False(Lists(await ResultOf(client, Rpc("tools/list")), "widgets_get"));
        var (status, text) = await PostAsync(client, Rpc("tools/call", """{"name":"widgets_get","arguments":{"id":"7"}}"""));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(McpErrors.UnknownTool, ErrorCodeOf(text));
        var initialized = await ResultOf(client, Rpc("initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}"""));
        Assert.False(initialized.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
    }

    [Fact]
    public async Task ToolNameConflicts_AfterTheServerIsBuilt_RejectTheWholeGroup()
    {
        // 用覆盖造出冲突：与已有的 orders_get 同名、组内两个同名；覆盖的名字在读配置时就核对，不合法的只能是推导出的（超过 64 个字符）
        var (app, _) = await StartAsync(
            ("XiHan:Protocols:Mcp:Tools:widgets.get", "orders_get"),
            ("XiHan:Protocols:Mcp:Tools:widgets.create", "widgets_any"),
            ("XiHan:Protocols:Mcp:Tools:widgets.update", "widgets_any"));
        await using var host = app;
        var registry = app.Services.GetRequiredService<OperationRegistry>();

        var withExisting = registry.AddRange("xihan.test.plugin", [DescribePlugin("widgets.get"), DescribePlugin("widgets.delete")], []);
        Assert.Equal(McpErrors.DuplicateToolName, withExisting.Error?.Code);
        Assert.Equal(McpMessages.ToolNameDuplicate, withExisting.Error?.MessageKey);
        Assert.False(registry.Find("widgets.delete").HasValue);

        var inGroup = registry.AddRange("xihan.test.plugin", [DescribePlugin("widgets.create"), DescribePlugin("widgets.update")], []);
        Assert.Equal(McpErrors.DuplicateToolName, inGroup.Error?.Code);

        var invalid = registry.AddRange("xihan.test.plugin", [DescribePlugin(new string('w', 61) + ".get")], []);
        Assert.Equal(McpErrors.InvalidToolName, invalid.Error?.Code);
        Assert.Equal(McpMessages.ToolNameInvalid, invalid.Error?.MessageKey);

        // 被拒的都没有进登记表，不冲突的照常登记
        Assert.True(registry.AddRange("xihan.test.plugin", [DescribePlugin("widgets.delete")], []).IsSuccess);
    }
}
