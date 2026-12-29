// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Configuration.Abstractions;
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Configuration.Nacos.Tests;

/// <summary>
/// Nacos Provider 独有的行为
/// </summary>
/// <remarks>
/// 选项解析与绑定、文档展平、格式不合法的错误、properties 格式、版本即内容 MD5 与地址的上下文路径（HTTP 桩）、接进配置构建器与自建客户端的释放、特性在宿主里的装配。一致性套件覆盖的通用行为不在此重复
/// </remarks>
public sealed class NacosConfigurationTests
{
    /// <summary>
    /// 用键值对构造内存配置
    /// </summary>
    private static IConfiguration Build(params (string Key, string Value)[] values)
        => new ConfigurationBuilder().AddInMemoryCollection(values.Select(static v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void GroupsAndTenantsWithALoneSurrogate_FailAtStartup()
    {
        // 分组与命名空间 ID 进取配置的查询串与监听请求的正文，按宽松的 UTF-8 编码：两套配置取到同一份文档（ADR-0321）
        var binding = Maybe.Some(new BindingValue { Name = "nacos", Type = "configuration:remote", Value = "http://bound:8848", Properties = new Dictionary<string, string>() });
        Assert.Throws<ArgumentException>(() => NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:Group", "orders\uD800")), binding));
        Assert.Throws<ArgumentException>(() => NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:Tenant", "dev\uDC00")), binding));
        Assert.Throws<ArgumentException>(static () => new NacosOptions { ServerAddresses = ["http://a:8848"], Tenant = "\uDE00\uD83D" });
        var ok = NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:Group", "orders😀"), ("XiHan:Configuration:Nacos:Tenant", "dev😀")), binding);
        Assert.Equal(("orders😀", "dev😀"), (ok.Group, ok.Tenant));
    }

    [Fact]
    public void Options_FromConfiguration_ParsesAndRejectsInvalid()
    {
        var binding = Maybe.Some(new BindingValue { Name = "nacos", Type = "configuration:remote", Value = "http://bound:8848", Properties = new Dictionary<string, string>() });
        var bound = NacosOptions.FromConfiguration(Build(), binding);
        Assert.Equal(["http://bound:8848"], bound.ServerAddresses);
        Assert.Equal("DEFAULT_GROUP", bound.Group);
        Assert.Equal(string.Empty, bound.Tenant);
        Assert.Equal(NacosConfigFormat.Json, bound.Format);
        Assert.Equal(TimeSpan.FromSeconds(30), bound.LongPollTimeout);

        var configured = NacosOptions.FromConfiguration(Build(
            ("XiHan:Configuration:Nacos:ServerAddresses", "http://a:8848, http://b:8848;http://c:8848"),
            ("XiHan:Configuration:Nacos:Group", "orders"),
            ("XiHan:Configuration:Nacos:Tenant", "dev"),
            ("XiHan:Configuration:Nacos:UserName", "nacos"),
            ("XiHan:Configuration:Nacos:Password", "secret"),
            ("XiHan:Configuration:Nacos:Format", "properties"),
            ("XiHan:Configuration:Nacos:ApiVersion", "v3"),
            ("XiHan:Configuration:Nacos:LongPollTimeoutSeconds", "5"),
            ("XiHan:Configuration:Nacos:RequestTimeoutSeconds", "2.5")), binding);
        // 两者都给时取绑定的地址；绑定没给凭据属性，用户名、密码等其余键照读配置节
        Assert.Equal(["http://bound:8848"], configured.ServerAddresses);
        Assert.Equal(["http://a:8848", "http://b:8848", "http://c:8848"], NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:ServerAddresses", "http://a:8848, http://b:8848;http://c:8848"))).ServerAddresses);
        Assert.Equal(("orders", "dev", "nacos", "secret"), (configured.Group, configured.Tenant, configured.UserName, configured.Password));
        Assert.Equal(NacosConfigFormat.Properties, configured.Format);
        Assert.Equal(NacosApiVersion.V3, configured.ApiVersion);
        Assert.Equal(NacosApiVersion.Auto, bound.ApiVersion);
        Assert.Equal(TimeSpan.FromSeconds(5), configured.LongPollTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2.5), configured.RequestTimeout);

        Assert.Throws<ArgumentException>(() => NacosOptions.FromConfiguration(Build(), default));
        Assert.Throws<ArgumentException>(static () => NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:ServerAddresses", "nacos:8848"))));
        Assert.Throws<ArgumentException>(static () => NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:ServerAddresses", "http://a:8848"), ("XiHan:Configuration:Nacos:Format", "yaml"))));
        // 数字枚举、装不进 TimeSpan 的秒数与空串都带着配置键拒绝（ADR-0255）：空串原先当作没写
        foreach (var (key, value) in new[] { ("Format", "1"), ("Format", ""), ("ApiVersion", "3"), ("ApiVersion", "v2"), ("ApiVersion", ""), ("LongPollTimeoutSeconds", "Infinity"), ("RequestTimeoutSeconds", "0"), ("RequestTimeoutSeconds", " "), ("AllowInsecureHttp", "yes"), ("AllowInsecureHttp", "") })
        {
            var thrown = Assert.Throws<ArgumentException>(() => NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:ServerAddresses", "http://a:8848"), ($"XiHan:Configuration:Nacos:{key}", value))));
            Assert.Contains($"'XiHan:Configuration:Nacos:{key}' must be ", thrown.Message, StringComparison.Ordinal);
        }

        Assert.Throws<ArgumentException>(static () => new NacosOptions { ServerAddresses = [] });
        Assert.Throws<ArgumentOutOfRangeException>(static () => new NacosOptions { ServerAddresses = ["http://a:8848"], ApiVersion = (NacosApiVersion)2 });
    }

    [Fact]
    public void Options_BindingCredentials_OverrideUserNameAndPassword_ItemByItem()
    {
        var configuration = Build(
            ("XiHan:Configuration:Nacos:ServerAddresses", "http://cfg:8848"),
            ("XiHan:Configuration:Nacos:UserName", "nacos"),
            ("XiHan:Configuration:Nacos:Password", "from-config"));

        // 绑定只给凭据：地址仍来自配置节，用户名与密码取绑定的
        var credentials = Maybe.Some(new BindingValue { Name = "nacos", Type = "configuration:remote", Value = null, Properties = new Dictionary<string, string> { ["username"] = "ops", ["password"] = "secret" } });
        var options = NacosOptions.FromConfiguration(configuration, credentials);
        Assert.Equal(["http://cfg:8848"], options.ServerAddresses);
        Assert.Equal(("ops", "secret"), (options.UserName, options.Password));

        // 逐项：只给密码、用户名空白时用户名照读配置节
        var passwordOnly = Maybe.Some(new BindingValue { Name = "nacos", Type = "configuration:remote", Value = null, Properties = new Dictionary<string, string> { ["username"] = " ", ["password"] = "secret" } });
        var partial = NacosOptions.FromConfiguration(configuration, passwordOnly);
        Assert.Equal(("nacos", "secret"), (partial.UserName, partial.Password));

        // 配置节没有凭据时，绑定的凭据照样生效
        var bindingOnly = NacosOptions.FromConfiguration(Build(("XiHan:Configuration:Nacos:ServerAddresses", "http://cfg:8848")), credentials);
        Assert.Equal(("ops", "secret"), (bindingOnly.UserName, bindingOnly.Password));
    }

    [Fact]
    public void Parser_FlattensJson_AndParsesProperties()
    {
        var json = NacosDocumentParser.Parse("""{"Greeting":"hello","Nested":{"Count":2,"On":true},"List":["a","b"],"Empty":null}""", NacosConfigFormat.Json);
        Assert.Equal("hello", json["Greeting"]);
        Assert.Equal("2", json["Nested:Count"]);
        Assert.Equal("True", json["Nested:On"]);
        Assert.Equal("a", json["List:0"]);
        Assert.Equal("b", json["List:1"]);
        Assert.True(json.ContainsKey("Empty"));
        Assert.Null(json["Empty"]);

        var properties = NacosDocumentParser.Parse("# comment\n! another\nGreeting = hello\nNested.Count:2\nflag\n", NacosConfigFormat.Properties);
        Assert.Equal("hello", properties["Greeting"]);
        Assert.Equal("2", properties["Nested:Count"]);
        Assert.Equal(string.Empty, properties["flag"]);

        Assert.Throws<FormatException>(static () => NacosDocumentParser.Parse("not json", NacosConfigFormat.Json));
        Assert.Throws<FormatException>(static () => NacosDocumentParser.Parse("[1,2]", NacosConfigFormat.Json));
        Assert.Throws<FormatException>(static () => NacosDocumentParser.Parse("=value", NacosConfigFormat.Properties));
    }

    [Theory]
    [InlineData(NacosConfigFormat.Json, """{"Name":"a","Name":"b"}""", "Name")]
    [InlineData(NacosConfigFormat.Json, """{"Name":"a","name":"b"}""", "name")]
    [InlineData(NacosConfigFormat.Json, """{"A":{"B":1},"a:b":2}""", "a:b")]
    [InlineData(NacosConfigFormat.Properties, "name=a\nname=b\n", "name")]
    [InlineData(NacosConfigFormat.Properties, "a.b=1\nA.B:2\n", "A:B")]
    public void Parser_RejectsAKeyThatAppearsTwice_InsteadOfKeepingTheLastOne(NacosConfigFormat format, string content, string key)
    {
        // 规范 RFC-0014「Nacos Provider」的「文档格式」（ADR-0286）：展平后的键不区分大小写，同一个键出现两次时文档不合法。以前悄悄取后一个，前一处改了不生效也看不出原因
        var exception = Assert.Throws<FormatException>(() => NacosDocumentParser.Parse(content, format));
        Assert.Contains($"'{key}'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parser_KeepsKeysThatOnlyShareAParent()
    {
        // 重复按展平后的键判断：上一层只差大小写、叶子不同的不算重复，值与对象同名的展平成两个键
        var nested = NacosDocumentParser.Parse("""{"a":{"b":"1"},"A":{"c":"2"}}""", NacosConfigFormat.Json);
        Assert.Equal(("1", "2"), (nested["a:b"], nested["a:c"]));
        var mixed = NacosDocumentParser.Parse("""{"a":"1","a":{"b":"2"}}""", NacosConfigFormat.Json);
        Assert.Equal(("1", "2"), (mixed["a"], mixed["a:b"]));
    }

    [Theory]
    [InlineData("""{"a":"\ud800"}""")]
    [InlineData("""{"\udc00":1}""")]
    public void Parser_RejectsALoneSurrogateEscape_AsAnInvalidDocument(string content)
    {
        // 落单的代理项转义要到取文本时才被发现，那时抛的是 InvalidOperationException；以前它不被当成格式错误，会从客户端漏出去、被算成远端不可达
        Assert.Throws<FormatException>(() => NacosDocumentParser.Parse(content, NacosConfigFormat.Json));
    }

    [Fact]
    public async Task Fetch_ADocumentWithAnEmptyKey_IsAValidationError_NotAnException()
    {
        // JSON 顶层的成员名是空串时展平出空的键。以前它留到构造文档时才被发现，ArgumentException 从 FetchAsync 漏出去
        Assert.Throws<FormatException>(static () => NacosDocumentParser.Parse("""{"":"root"}""", NacosConfigFormat.Json));

        using var handler = new NacosStubHandler { Content = """{"":"root","Name":"orders"}""" };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["http://nacos.test:8848"] }, http, TimeProvider.System);
        var fetched = await client.FetchAsync("orders", null, CancellationToken.None);
        Assert.Equal(ConfigurationErrors.DocumentInvalid, fetched.Error?.Code);
    }

    [Fact]
    public void Parser_ReportsAnEmptyKeyByLineNumber_WithoutTheValue()
    {
        // 原因会进错误的详情与日志：键为空的那一行分隔符之后是配置的值，只报行号
        var exception = Assert.Throws<FormatException>(static () => NacosDocumentParser.Parse("a=1\n# note\n = hunter2\n", NacosConfigFormat.Properties));
        Assert.Contains("Line 3", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_InvalidDocument_IsValidationError_AndPropertiesFormatWorks()
    {
        var dataId = "xihan-test-" + Guid.NewGuid().ToString("N")[..8];
        await NacosTestServer.PublishRawAsync(dataId, "this is not json", "text", CancellationToken.None);
        using var json = NacosConfigurationClient.Create(NacosTestServer.Options());
        var invalid = await json.FetchAsync(dataId, null, CancellationToken.None);
        Assert.Equal(ConfigurationErrors.DocumentInvalid, invalid.Error?.Code);

        await NacosTestServer.PublishRawAsync(dataId, "Greeting=hello\nNested.Count=2\n", "properties", CancellationToken.None);
        using var properties = NacosConfigurationClient.Create(NacosTestServer.Options(NacosConfigFormat.Properties));
        var document = (await properties.FetchAsync(dataId, null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.Equal("hello", document.Values["Greeting"]);
        Assert.Equal("2", document.Values["Nested:Count"]);
    }

    [Theory]
    [InlineData(true, NacosApiVersion.V1)]
    [InlineData(false, NacosApiVersion.V1)]
    [InlineData(true, NacosApiVersion.V3)]
    [InlineData(false, NacosApiVersion.V3)]
    public async Task Fetch_VersionIsTheContentMd5_SoListeningRecognisesIt(bool header, NacosApiVersion api)
    {
        // Nacos 按 UTF-8 计算内容 MD5，监听时拿报来的值逐字比较；期望值由独立工具算出，含非 ASCII 字符以覆盖编码
        const string Document = """{"Greeting":"你好"}""";
        const string DocumentMd5 = "f54abb65c17e7fa3db719d8636acdc25";
        // 服务端给出 MD5 是常态（v1 的 Content-MD5 头由 HttpClient 归入内容头，v3 的 data.md5），没有时（如经过去掉头的代理）客户端自己算
        using var handler = new NacosStubHandler { Api = api, Content = Document, ContentMd5 = DocumentMd5, SendContentMd5Header = header };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["http://nacos.test:8848"] }, http, TimeProvider.System);

        var document = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.Equal(DocumentMd5, document.Version);
        Assert.Equal("你好", document.Values["Greeting"]);

        // 以这个版本取值：v1 监听时服务端认出未变化、不再取整份文档；v3 没有监听接口，取一次比较 MD5
        var unchanged = await client.FetchAsync("orders", document.Version, CancellationToken.None);
        Assert.False(unchanged.ValueOrThrow().HasValue);
        Assert.Equal(api == NacosApiVersion.V1 ? new[] { DocumentMd5 } : [], handler.ListenedMd5);
        Assert.Equal(api == NacosApiVersion.V1 ? 1 : 2, handler.Fetches);
    }

    [Fact]
    public async Task Fetch_ContentMd5Header_IsTakenAsIs()
    {
        // 响应头给出的值原样作版本，不按内容重算
        using var handler = new NacosStubHandler { Content = """{"Greeting":"hello"}""", ContentMd5 = "0123456789abcdef0123456789abcdef", SendContentMd5Header = true };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["http://nacos.test:8848"] }, http, TimeProvider.System);

        var document = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();

        Assert.Equal("0123456789abcdef0123456789abcdef", document.Version);
    }

    [Theory]
    [InlineData("http://nacos.test:8848", "/nacos", NacosApiVersion.V1)]
    [InlineData("http://nacos.test:8848/", "/nacos", NacosApiVersion.V1)]
    [InlineData("http://nacos.test:8848/nacos", "/nacos", NacosApiVersion.V1)]
    [InlineData("http://nacos.test:8848/config", "/config", NacosApiVersion.V1)]
    [InlineData("http://gateway.test/config-center/nacos/", "/config-center/nacos", NacosApiVersion.V1)]
    [InlineData("http://nacos.test:8848", "/nacos", NacosApiVersion.V3)]
    [InlineData("http://nacos.test:8848/config", "/config", NacosApiVersion.V3)]
    [InlineData("http://gateway.test/config-center/nacos/", "/config-center/nacos", NacosApiVersion.V3)]
    public async Task Requests_GoUnderTheContextPathOfTheAddress(string address, string contextPath, NacosApiVersion api)
    {
        // 地址的路径是上下文路径（Nacos 改过 contextPath，或经网关挂在前缀下），没有路径时用缺省的 /nacos；探测、登录、取配置、监听都接在它后面
        using var handler = new NacosStubHandler { Api = api, ContextPath = contextPath, Content = """{"Greeting":"hello"}""", ContentMd5 = "c2d231ffe3913f930fc713f76c0bfbf1", SendContentMd5Header = true };
        using var http = new HttpClient(handler, disposeHandler: false);
        // 替身地址是 http：带凭据时要显式允许（ADR-0220）
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = [address], UserName = "nacos", Password = "secret", AllowInsecureHttp = true }, http, TimeProvider.System);

        var document = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.Equal("hello", document.Values["Greeting"]);
        Assert.False((await client.FetchAsync("orders", document.Version, CancellationToken.None)).ValueOrThrow().HasValue);

        // 先不带凭据探测版本（只一次），再按探出的版本登录与取值：2.x 是 v1 的取配置与长轮询监听，3.x 是两次 v3 的取配置
        var probe = (HttpMethod.Get, contextPath + "/v3/admin/core/state/liveness");
        Assert.Equal(
            api == NacosApiVersion.V1
                ? new (HttpMethod Method, string Path)[] { probe, (HttpMethod.Post, contextPath + "/v1/auth/login"), (HttpMethod.Get, contextPath + "/v1/cs/configs"), (HttpMethod.Post, contextPath + "/v1/cs/configs/listener") }
                : [probe, (HttpMethod.Post, contextPath + "/v3/auth/user/login"), (HttpMethod.Get, contextPath + "/v3/client/cs/config"), (HttpMethod.Get, contextPath + "/v3/client/cs/config")],
            handler.Requests.ToArray());
    }

    [Fact]
    public void AddXiHanNacos_DisposesTheClientItCreated_WithTheConfigurationRoot()
    {
        var handlers = new List<NacosStubHandler>();
        var builder = new ConfigurationBuilder().AddXiHanNacosCore(
            new NacosOptions { ServerAddresses = ["http://nacos.test:8848"] },
            new RemoteConfigurationOptions("orders") { Prefix = "Orders", PollInterval = null },
            () =>
            {
                var handler = new NacosStubHandler { Content = """{"Greeting":"hello"}""", ContentMd5 = "c2d231ffe3913f930fc713f76c0bfbf1", SendContentMd5Header = true };
                handlers.Add(handler);
                return handler;
            });

        // 每次构建各建一个客户端，归各自的配置根所有
        var first = builder.Build();
        var second = builder.Build();
        Assert.Equal("hello", first["Orders:Greeting"]);
        Assert.Equal("hello", second["Orders:Greeting"]);
        Assert.Equal(2, handlers.Count);
        Assert.False(handlers[0].Disposed);

        // 配置根释放时自建的客户端（连同它的 HTTP 客户端）一并释放，另一个配置根的不受影响
        ((IDisposable)first).Dispose();
        Assert.True(handlers[0].Disposed);
        Assert.False(handlers[1].Disposed);
        ((IDisposable)second).Dispose();
        Assert.True(handlers[1].Disposed);
    }

    [Fact]
    public async Task ConfigurationBuilder_LoadsDocument_UnderPrefix()
    {
        var dataId = "xihan-test-" + Guid.NewGuid().ToString("N")[..8];
        await NacosTestServer.PublishAsync(dataId, new Dictionary<string, string?> { ["Greeting"] = "hello" }, CancellationToken.None);

        var configuration = new ConfigurationBuilder()
            .AddXiHanNacos(NacosTestServer.Options(), new RemoteConfigurationOptions(dataId) { Prefix = "Orders", PollInterval = null })
            .Build();

        Assert.Equal("hello", configuration["Orders:Greeting"]);
    }

    [Fact]
    public async Task Feature_RegistersClient_AsRemoteConfiguration()
    {
        var url = NacosTestServer.RequireServiceUrl();
        // 开了鉴权的服务（3.x 缺省开启）要带凭据，测试容器只开了 http（ADR-0220）
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<NacosConfigurationFeature>(), [
            new("XiHan:Configuration:Nacos:ServerAddresses", url),
            new("XiHan:Configuration:Nacos:UserName", NacosTestServer.UserName),
            new("XiHan:Configuration:Nacos:Password", NacosTestServer.Password),
            new("XiHan:Configuration:Nacos:AllowInsecureHttp", "true")]);

        Assert.Contains("xihan.configuration.nacos", host.App.DescribeGraph(), StringComparison.Ordinal);
        var client = Assert.IsType<NacosConfigurationClient>(host.Services.GetRequiredService<IRemoteConfigurationClient>());
        Assert.Equal(ConfigurationErrors.NamespaceNotFound, (await client.FetchAsync("xihan-test-missing-" + Guid.NewGuid().ToString("N")[..8], null, CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public void Load_ServerThatDoesNotAnswerWithinTheLoadTimeout_FailsTheRequiredSource()
    {
        // 请求超时远长于加载超时：取消先到客户端，客户端按契约返回无值，仍须按加载超时失败；两者相等时请求超时可能先到
        var errors = new List<Error>();
        var builder = new ConfigurationBuilder().AddXiHanNacosCore(
            new NacosOptions { ServerAddresses = ["https://nacos.test:8848"], ApiVersion = NacosApiVersion.V1, RequestTimeout = TimeSpan.FromSeconds(30) },
            new RemoteConfigurationOptions("orders") { PollInterval = null, LoadTimeout = TimeSpan.FromMilliseconds(200), OnError = errors.Add },
            static () => new SilentHandler());

        var thrown = Assert.Throws<FrameworkException>(() => builder.Build());

        Assert.Equal(ConfigurationErrors.RemoteUnavailable, thrown.Code);
        Assert.Equal("load timeout", Assert.Single(errors).Details?["reason"]);
    }

    [Fact]
    public async Task Fetch_UnreachableServer_IsUnavailable()
    {
        using var client = NacosConfigurationClient.Create(new NacosOptions { ServerAddresses = ["http://127.0.0.1:1"], RequestTimeout = TimeSpan.FromSeconds(2) });

        var result = await client.FetchAsync("anything", null, CancellationToken.None);

        Assert.Equal(ConfigurationErrors.RemoteUnavailable, result.Error?.Code);
    }

    /// <summary>
    /// 一直不作答、直到请求被取消的处理器
    /// </summary>
    private sealed class SilentHandler : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage();
        }
    }
}
