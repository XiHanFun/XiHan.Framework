// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using XiHan.Framework.Configuration.Abstractions;

namespace XiHan.Framework.Configuration.Nacos.Tests;

/// <summary>
/// 按服务端选 v1 或 v3 接口（ADR-0374）
/// </summary>
/// <remarks>
/// 探测与按地址记住、写死版本、v3 取配置的应答（不存在、不认得的应答、查询参数）与不阻塞的已知版本。HTTP 桩，不连真实的 Nacos
/// </remarks>
public sealed class NacosApiVersionTests
{
    /// <summary>
    /// 桩里配置的内容
    /// </summary>
    private const string Document = """{"Greeting":"hello"}""";

    /// <summary>
    /// <see cref="Document"/> 的 MD5
    /// </summary>
    private const string DocumentMd5 = "c2d231ffe3913f930fc713f76c0bfbf1";

    /// <summary>
    /// 指向桩的客户端
    /// </summary>
    private static NacosConfigurationClient Client(HttpClient http, NacosApiVersion api = NacosApiVersion.Auto, string group = "DEFAULT_GROUP", string tenant = "")
        => new(new NacosOptions { ServerAddresses = ["https://nacos.test:8848"], ApiVersion = api, Group = group, Tenant = tenant }, http, TimeProvider.System);

    [Theory]
    [InlineData(NacosApiVersion.V1, "/nacos/v1/cs/configs")]
    [InlineData(NacosApiVersion.V3, "/nacos/v3/client/cs/config")]
    public async Task AWrittenApiVersion_SkipsTheProbe(NacosApiVersion api, string configPath)
    {
        using var handler = new NacosStubHandler { Api = api, Content = Document, ContentMd5 = DocumentMd5, SendContentMd5Header = true };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = Client(http, api);

        var document = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();

        Assert.Equal("hello", document.Values["Greeting"]);
        Assert.Equal(0, handler.Probes);
        Assert.Equal([(HttpMethod.Get, configPath)], handler.Requests.ToArray());
    }

    [Fact]
    public async Task V3_KnownVersion_ComparesTheMd5_WithoutListening()
    {
        // 3.x 没有 HTTP 的监听接口：带已知版本取一次配置、比 MD5，相同返回无值，不同返回新文档
        using var handler = new NacosStubHandler { Api = NacosApiVersion.V3, Content = Document, ContentMd5 = DocumentMd5, SendContentMd5Header = true };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = Client(http);

        var first = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.Equal(DocumentMd5, first.Version);
        Assert.False((await client.FetchAsync("orders", first.Version, CancellationToken.None)).ValueOrThrow().HasValue);

        handler.Content = """{"Greeting":"bye"}""";
        handler.ContentMd5 = "0123456789abcdef0123456789abcdef";
        var second = (await client.FetchAsync("orders", first.Version, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.Equal(("bye", "0123456789abcdef0123456789abcdef"), (second.Values["Greeting"], second.Version));

        Assert.Equal(3, handler.Fetches);
        Assert.Empty(handler.ListenedMd5);
        Assert.Equal(1, handler.Probes);
    }

    [Fact]
    public async Task V3_MissingConfig_IsNotFound_WhetherAnswered200Or404()
    {
        // 3.3 对不存在的配置答 HTTP 200 + code 20004；也认 404 + 20004
        using var handler = new NacosStubHandler { Api = NacosApiVersion.V3, Exists = false };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = Client(http);
        Assert.Equal(ConfigurationErrors.NamespaceNotFound, (await client.FetchAsync("orders", null, CancellationToken.None)).Error?.Code);
        Assert.Equal(ConfigurationErrors.NamespaceNotFound, (await client.FetchAsync("orders", DocumentMd5, CancellationToken.None)).Error?.Code);

        handler.FailFetch = (HttpStatusCode.NotFound, """{"code":20004,"data":null,"message":"resource not found"}""");
        Assert.Equal(ConfigurationErrors.NamespaceNotFound, (await client.FetchAsync("orders", null, CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public async Task V3_Against2x_IsUnavailable_NotNotFound()
    {
        // 写死 V3 却连到 2.x：404 没有 v3 信封，是接口不存在而不是配置不存在
        using var handler = new NacosStubHandler { Api = NacosApiVersion.V1, Content = Document };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = Client(http, NacosApiVersion.V3);

        var failed = await client.FetchAsync("orders", null, CancellationToken.None);

        Assert.Equal(ConfigurationErrors.RemoteUnavailable, failed.Error?.Code);
        Assert.Contains("404", failed.Error!.Details!["reason"]!.ToString()!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"code":30000,"data":null,"message":"server error, token=leaked"}""", "30000")]
    [InlineData(HttpStatusCode.OK, "<html>leaked</html>", "not a Nacos v3 result")]
    [InlineData(HttpStatusCode.OK, """{"code":0,"data":{"md5":"leaked"},"message":"success"}""", "code 0")]
    [InlineData(HttpStatusCode.Forbidden, """{"code":10001,"message":"access denied","data":"leaked"}""", "403")]
    public async Task V3_AnswersOtherThanAConfig_AreUnavailable_WithoutTheBody(HttpStatusCode status, string body, string expected)
    {
        using var handler = new NacosStubHandler { Api = NacosApiVersion.V3, FailFetch = (status, body) };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = Client(http);

        var failed = await client.FetchAsync("orders", null, CancellationToken.None);

        Assert.Equal(ConfigurationErrors.RemoteUnavailable, failed.Error?.Code);
        var reason = failed.Error!.Details!["reason"]!.ToString()!;
        Assert.Contains(expected, reason, StringComparison.Ordinal);
        Assert.DoesNotContain("leaked", reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DEFAULT_GROUP", "", "?dataId=orders&groupName=DEFAULT_GROUP")]
    [InlineData("订单 组", "dev/1", "?dataId=orders&groupName=%E8%AE%A2%E5%8D%95%20%E7%BB%84&namespaceId=dev%2F1")]
    public async Task V3_Query_CarriesGroupNameAndNamespaceId(string group, string tenant, string query)
    {
        // v3 的参数名是 groupName 与 namespaceId（v1 是 group 与 tenant）；公共命名空间不传
        using var handler = new NacosStubHandler { Api = NacosApiVersion.V3, Content = Document };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = Client(http, NacosApiVersion.V3, group, tenant);

        _ = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();

        Assert.Equal(query, Assert.Single(handler.FetchQueries));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "busy")]
    [InlineData(HttpStatusCode.Forbidden, "blocked by the gateway")]
    [InlineData(HttpStatusCode.OK, "<html>console</html>")]
    public async Task Probe_ThatCannotTell_IsUnavailable_AndIsTriedAgain(HttpStatusCode status, string body)
    {
        // 不是 404、也不是 v3 信封的应答说明不了版本（例如网关把未知路径都答成首页）：这一次按不可达，结果不记住
        using var handler = new NacosStubHandler { Api = NacosApiVersion.V3, Content = Document, FailProbe = (status, body) };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = Client(http);

        var failed = await client.FetchAsync("orders", null, CancellationToken.None);
        Assert.Equal(ConfigurationErrors.RemoteUnavailable, failed.Error?.Code);
        Assert.Contains("ApiVersion", failed.Error!.Details!["reason"]!.ToString()!, StringComparison.Ordinal);
        Assert.Equal(0, handler.Fetches);

        handler.FailProbe = null;
        Assert.Equal("hello", (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow().Values["Greeting"]);
        Assert.Equal(2, handler.Probes);
    }

    [Fact]
    public async Task Probe_IsRememberedPerAddress()
    {
        // 升级中的集群可能一台 2.x、一台 3.x：每个地址各自探测一次，换地址时按那台的版本取
        using var v2 = new NacosStubHandler { Api = NacosApiVersion.V1, Content = Document, ContentMd5 = DocumentMd5, SendContentMd5Header = true };
        using var v3 = new NacosStubHandler { Api = NacosApiVersion.V3, Content = Document, ContentMd5 = DocumentMd5, SendContentMd5Header = true };
        using var router = new NacosHostRouter(new Dictionary<string, NacosStubHandler> { ["a.test"] = v2, ["b.test"] = v3 });
        using var http = new HttpClient(router, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://a.test:8848", "https://b.test:8848"] }, http, TimeProvider.System);

        Assert.Equal(DocumentMd5, (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow().Version);
        router.Down.Add("a.test");
        Assert.Equal(DocumentMd5, (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow().Version);
        router.Down.Clear();
        Assert.False((await client.FetchAsync("orders", DocumentMd5, CancellationToken.None)).ValueOrThrow().HasValue);

        Assert.Equal((1, 1), (v2.Probes, v3.Probes));
        Assert.Equal((1, 1), (v2.Fetches, v3.Fetches));
        Assert.Equal([DocumentMd5], v2.ListenedMd5);
    }

    [Theory]
    [InlineData(NacosApiVersion.V1)]
    [InlineData(NacosApiVersion.V3)]
    public async Task Login_AnAnswerThatIsNotJson_IsUnavailable_NotAnException(NacosApiVersion api)
    {
        // 以前登录应答不是 JSON 时 JsonException 从 FetchAsync 漏出去
        using var handler = new NacosStubHandler { Api = api, Content = Document, FailLogin = (HttpStatusCode.OK, "<html>login</html>") };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://nacos.test:8848"], UserName = "nacos", Password = "secret" }, http, TimeProvider.System);

        var failed = await client.FetchAsync("orders", null, CancellationToken.None);

        Assert.Equal(ConfigurationErrors.RemoteUnavailable, failed.Error?.Code);
        Assert.Contains("no access token", failed.Error!.Details!["reason"]!.ToString()!, StringComparison.Ordinal);
    }
}
