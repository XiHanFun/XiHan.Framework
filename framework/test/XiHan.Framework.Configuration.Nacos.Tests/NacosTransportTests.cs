// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using XiHan.Framework.Configuration.Abstractions;

namespace XiHan.Framework.Configuration.Nacos.Tests;

/// <summary>
/// 凭据与令牌怎样送到 Nacos、失败原因里有什么（ADR-0220）
/// </summary>
/// <remarks>
/// 令牌不进查询串（会进访问日志）；带凭据的非本机 http 要显式允许；失败原因不带响应正文
/// </remarks>
public sealed class NacosTransportTests
{
    [Theory]
    [InlineData(NacosApiVersion.V1)]
    [InlineData(NacosApiVersion.V3)]
    public async Task Token_TravelsInTheAuthorizationHeader_NotTheQueryString(NacosApiVersion api)
    {
        using var handler = new NacosStubHandler { Api = api, Content = """{"Greeting":"hello"}""", ContentMd5 = "c2d231ffe3913f930fc713f76c0bfbf1", SendContentMd5Header = true };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://nacos.test:8848"], UserName = "nacos", Password = "secret" }, http, TimeProvider.System);

        var document = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.False((await client.FetchAsync("orders", document.Version, CancellationToken.None)).ValueOrThrow().HasValue);

        // 取配置与监听（v3 是第二次取配置）都带 Bearer 头，查询串里没有令牌
        Assert.Equal(2, handler.Credentials.Count);
        Assert.All(handler.Credentials, static sent =>
        {
            Assert.Equal("Bearer stub-token", sent.Authorization);
            Assert.DoesNotContain("accessToken", sent.Query, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Theory]
    [InlineData(NacosApiVersion.V1, HttpStatusCode.Forbidden, true)]
    [InlineData(NacosApiVersion.V1, HttpStatusCode.Unauthorized, false)]
    [InlineData(NacosApiVersion.V3, HttpStatusCode.Forbidden, true)]
    [InlineData(NacosApiVersion.V3, HttpStatusCode.Unauthorized, false)]
    public async Task ATokenTheServerRevoked_IsReplacedWithinTheSameFetch(NacosApiVersion api, HttpStatusCode denied, bool listening)
    {
        using var handler = new NacosStubHandler { Api = api, RequiresToken = denied, Content = """{"Greeting":"hello"}""", ContentMd5 = "c2d231ffe3913f930fc713f76c0bfbf1", SendContentMd5Header = true };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://nacos.test:8848"], UserName = "nacos", Password = "secret" }, http, TimeProvider.System);
        var version = (await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().ValueOrThrow().Version;

        // 服务端重启或换了密钥：先前的令牌离到期还早，但已经不认了
        handler.Token = "second-token";
        var fetched = (await client.FetchAsync("orders", listening ? version : null, CancellationToken.None)).ValueOrThrow();

        Assert.Equal(!listening, fetched.HasValue);
        Assert.Equal(2, handler.Logins);
        Assert.Equal(["Bearer stub-token", "Bearer stub-token", "Bearer second-token"], handler.Credentials.Select(static sent => sent.Authorization));

        // 换来的令牌接着用，不再登录
        Assert.True((await client.FetchAsync("orders", null, CancellationToken.None)).ValueOrThrow().HasValue);
        Assert.Equal(2, handler.Logins);
    }

    [Theory]
    [InlineData(true, 2, 2)]
    [InlineData(false, 0, 1)]
    public async Task ARequestThatStaysDenied_LogsInAgainOnce_ThenFails(bool credentials, int logins, int fetches)
    {
        using var handler = new NacosStubHandler { FailFetch = (HttpStatusCode.Forbidden, "authorization failed!") };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://nacos.test:8848"], UserName = credentials ? "nacos" : null, Password = credentials ? "secret" : null }, http, TimeProvider.System);

        var result = await client.FetchAsync("orders", null, CancellationToken.None);

        // 令牌是新的仍被拒绝：是没有权限，不再反复登录；没有凭据的根本不登录
        Assert.Equal(ConfigurationErrors.RemoteUnavailable, result.Error?.Code);
        Assert.Contains("403", result.Error?.Details?["reason"]?.ToString(), StringComparison.Ordinal);
        Assert.Equal(logins, handler.Logins);
        Assert.Equal(fetches, handler.Fetches);
    }

    [Theory]
    [InlineData("http://nacos.test:8848", false, true)]
    [InlineData("http://nacos.test:8848", true, false)]
    [InlineData("https://nacos.test:8848", false, false)]
    [InlineData("http://localhost:8848", false, false)]
    [InlineData("http://127.0.0.1:8848", false, false)]
    public void Credentials_OverNonLoopbackHttp_RequireAnExplicitOptIn(string address, bool allowInsecureHttp, bool rejected)
    {
        using var http = new HttpClient();
        var options = new NacosOptions { ServerAddresses = [address], UserName = "nacos", Password = "secret", AllowInsecureHttp = allowInsecureHttp };
        if (rejected)
        {
            var exception = Assert.Throws<ArgumentException>(() => new NacosConfigurationClient(options, http, TimeProvider.System));
            Assert.Contains(address, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
        }
        else
        {
            using var client = new NacosConfigurationClient(options, http, TimeProvider.System);
        }

        // 没有凭据时 http 照常
        using var anonymous = new NacosConfigurationClient(new NacosOptions { ServerAddresses = [address] }, http, TimeProvider.System);
    }

    [Theory]
    [InlineData(NacosApiVersion.V1)]
    [InlineData(NacosApiVersion.V3)]
    public async Task FailureReason_CarriesTheStatus_ButNotTheResponseBody(NacosApiVersion api)
    {
        using var handler = new NacosStubHandler { Api = api, FailFetch = (HttpStatusCode.Forbidden, "user nacos has no permission on dataId orders, token=leaked") };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://nacos.test:8848"] }, http, TimeProvider.System);

        var failed = await client.FetchAsync("orders", null, CancellationToken.None);

        Assert.Equal(ConfigurationErrors.RemoteUnavailable, failed.Error?.Code);
        var reason = failed.Error!.Details!["reason"]!.ToString()!;
        Assert.Contains("403", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("leaked", reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(NacosApiVersion.V1)]
    [InlineData(NacosApiVersion.V3)]
    public async Task BodyThatNeverArrives_TimesOut_AndTheNextAddressIsTried(NacosApiVersion api)
    {
        using var stalled = new NacosStubHandler { Api = api, StallFetchBody = true };
        using var healthy = new NacosStubHandler { Api = api, Content = """{"Greeting":"hello"}""" };
        using var http = new HttpClient(new NacosHostRouter(new Dictionary<string, NacosStubHandler> { ["a.test"] = stalled, ["b.test"] = healthy }));
        var timeout = TimeSpan.FromMilliseconds(300);

        // 只有一台，响应头到了、正文不来：按请求超时算不可达，修复前一直挂着
        using var alone = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://a.test:8848"], RequestTimeout = timeout }, http, TimeProvider.System);
        var failed = await alone.FetchAsync("orders", null, TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(ConfigurationErrors.RemoteUnavailable, failed.Error?.Code);
        Assert.Contains("timed out", failed.Error!.Details!["reason"]!.ToString()!, StringComparison.Ordinal);

        // 还有另一台：与连不上一样换下一个地址
        using var pair = new NacosConfigurationClient(new NacosOptions { ServerAddresses = ["https://a.test:8848", "https://b.test:8848"], RequestTimeout = timeout }, http, TimeProvider.System);
        var document = (await pair.FetchAsync("orders", null, TestContext.Current.CancellationToken)).ValueOrThrow().ValueOrThrow();
        Assert.Equal("hello", document.Values["Greeting"]);
    }
}
