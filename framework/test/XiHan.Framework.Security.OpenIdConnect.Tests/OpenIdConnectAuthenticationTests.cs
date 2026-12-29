// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;
using XiHan.Framework.Security.Abstractions.Authorization;
using XiHan.Framework.Security.InMemory;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Security.OpenIdConnect.Tests;

public sealed class OpenIdConnectAuthenticationTests
{
    /// <summary>
    /// 严格选项：校验受众，时钟偏移为零
    /// </summary>
    private static readonly OpenIdConnectOptions _options = new() { Authority = FakeIssuer.Authority, Audience = FakeIssuer.Audience, ClockSkew = TimeSpan.Zero };

    /// <summary>
    /// 用桩签发者组装处理器
    /// </summary>
    /// <remarks>
    /// 时钟可控，缓存实例一并返回供断言
    /// </remarks>
    private static (OpenIdConnectCredentialHandler Handler, OpenIdConnectMetadataCache Cache, FakeTimeProvider Clock) Create(FakeIssuer issuer, OpenIdConnectOptions? options = null)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var cache = new OpenIdConnectMetadataCache(options ?? _options, new HttpClient(issuer), clock, NullLoggerFactory.Instance);
        return (new OpenIdConnectCredentialHandler(options ?? _options, cache), cache, clock);
    }

    /// <summary>
    /// 认证 Bearer 令牌
    /// </summary>
    private static async Task<Result<Principal>> AuthenticateAsync(OpenIdConnectCredentialHandler handler, string token)
        => await handler.AuthenticateAsync(new AuthenticationCredential("Bearer", token), TestInvocationContext.Create());

    [Fact]
    public async Task ValidToken_BecomesPrincipalWithRawClaims_AndMetadataIsFetchedOnce()
    {
        using var issuer = new FakeIssuer();
        var (handler, cache, _) = Create(issuer);

        var principal = (await AuthenticateAsync(handler, issuer.CreateToken(claims: [("role", "editor"), ("role", "auditor"), ("name", "Alice"), ("tenant", "acme")]))).ValueOrThrow();
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);

        Assert.Equal("alice", principal.Id);
        Assert.Equal("Bearer", principal.AuthenticationScheme);
        Assert.True(principal.IsAuthenticated);
        Assert.Equal("Alice", principal.DisplayName);
        Assert.Equal(["editor", "auditor"], principal.ClaimValues("role"));
        Assert.Equal(["acme"], principal.ClaimValues("tenant"));
        Assert.Contains(principal.Claims, static c => c.Key == "iss" && c.Value == FakeIssuer.Authority);
        Assert.Equal(1, issuer.MetadataRequests);
        Assert.Equal(1, issuer.JwksRequests);
        Assert.Equal(FakeIssuer.Authority, cache.Current?.Issuer);
        Assert.Equal(new Uri(FakeIssuer.Authority + "/jwks"), cache.Current?.JwksUri);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("wrong-audience")]
    [InlineData("wrong-issuer")]
    [InlineData("no-subject")]
    [InlineData("foreign-key")]
    [InlineData("garbage")]
    public async Task InvalidTokens_AreDenied(string scenario)
    {
        using var issuer = new FakeIssuer();
        using var foreign = RSA.Create(2048);
        var (handler, _, _) = Create(issuer);
        var token = scenario switch
        {
            "expired" => issuer.CreateToken(lifetime: TimeSpan.FromMinutes(-1)),
            "wrong-audience" => issuer.CreateToken(audience: "other"),
            "wrong-issuer" => issuer.CreateToken(issuer: "https://evil.test"),
            "no-subject" => issuer.CreateToken(subject: null),
            "foreign-key" => issuer.CreateToken(key: new RsaSecurityKey(foreign) { KeyId = "foreign" }),
            _ => "not.a.token",
        };

        var result = await AuthenticateAsync(handler, token);

        Assert.True(result.IsFailure);
        Assert.Equal(SecurityErrors.InvalidCredential, result.Error?.Code);
    }

    [Fact]
    public async Task UnreadableToken_IsDeniedWithoutContactingIssuer()
    {
        using var issuer = new FakeIssuer();
        var (handler, _, _) = Create(issuer);

        var result = await AuthenticateAsync(handler, "not.a.token");

        Assert.Equal(SecurityErrors.InvalidCredential, result.Error?.Code);
        Assert.Equal(0, issuer.MetadataRequests);
    }

    [Fact]
    public async Task UnknownSigningKey_RefreshesOnce_ThenRateLimitsFurtherRefreshes()
    {
        using var issuer = new FakeIssuer();
        var (handler, _, clock) = Create(issuer);
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);

        // 签发者轮换密钥：新 kid 未知 → 按需刷新一次后通过
        issuer.Rotate();
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);
        Assert.Equal(2, issuer.JwksRequests);

        // 最短刷新间隔内再次轮换：不再刷新，令牌被拒
        issuer.Rotate();
        Assert.Equal(SecurityErrors.InvalidCredential, (await AuthenticateAsync(handler, issuer.CreateToken())).Error?.Code);
        Assert.Equal(2, issuer.JwksRequests);

        // 间隔过后再试：刷新并通过
        clock.Advance(_options.MinimumRefreshInterval);
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);
        Assert.Equal(3, issuer.JwksRequests);
    }

    [Fact]
    public async Task CallerThatLeavesDuringTheRefresh_DoesNotWasteIt()
    {
        using var issuer = new FakeIssuer();
        var (handler, cache, _) = Create(issuer);
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);

        // 签发者轮换密钥后，触发刷新的那个调用方在取数途中断开
        var rotated = issuer.Rotate();
        issuer.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var leaving = handler.AuthenticateAsync(new AuthenticationCredential("Bearer", issuer.CreateToken()), TestInvocationContext.Create(cancellationToken: cancellation.Token)).AsTask();
        await WaitUntilAsync(() => issuer.MetadataRequests == 2);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);

        // 取数照常做完：最短间隔内不会再取，别的调用方靠这一次拿到新密钥
        issuer.Hold.SetResult();
        await WaitUntilAsync(() => cache.Current!.SigningKeys.Any(key => key.KeyId == rotated.KeyId));
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);
        Assert.Equal(2, issuer.MetadataRequests);
    }

    /// <summary>
    /// 等到条件成立，最多 10 秒
    /// </summary>
    /// <param name="condition">要等的条件</param>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not met in time.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task IssuerOutage_KeepsCachedKeys_AndRetriesAfterMinimumInterval()
    {
        using var issuer = new FakeIssuer();
        var (handler, cache, clock) = Create(issuer);
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);
        var retrievedAt = cache.Current!.RetrievedAt;

        // 自动刷新到期而签发者下线：沿用旧密钥
        issuer.Offline = true;
        clock.Advance(_options.RefreshInterval);
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);
        Assert.Equal(retrievedAt, cache.Current!.RetrievedAt);

        // 恢复后最短间隔内不重试；间隔过后刷新成功
        issuer.Offline = false;
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);
        Assert.Equal(1, issuer.MetadataRequests);
        clock.Advance(_options.MinimumRefreshInterval);
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken())).IsSuccess);
        Assert.Equal(2, issuer.MetadataRequests);
        Assert.True(cache.Current!.RetrievedAt > retrievedAt);
    }

    [Fact]
    public async Task UnreachableIssuerWithoutCache_IsUnavailable_AndRecoversAfterRetryDelay()
    {
        using var issuer = new FakeIssuer { Offline = true };
        var (handler, cache, clock) = Create(issuer);
        var token = issuer.CreateToken();

        var result = await AuthenticateAsync(handler, token);
        Assert.Equal(SecurityErrors.IssuerUnavailable, result.Error?.Code);
        Assert.Null(cache.Current);

        // 退避期内不再打签发者
        issuer.Offline = false;
        Assert.Equal(SecurityErrors.IssuerUnavailable, (await AuthenticateAsync(handler, token)).Error?.Code);
        Assert.Equal(0, issuer.MetadataRequests);

        clock.Advance(OpenIdConnectMetadataCache.FailureRetryDelay);
        Assert.True((await AuthenticateAsync(handler, token)).IsSuccess);
        Assert.Equal(1, issuer.MetadataRequests);
    }

    [Fact]
    public async Task MalformedDiscoveryDocument_IsUnavailable()
    {
        // 空的 issuer 让发现文档不合法：与网络故障同样按不可用处理，不缓存
        using var issuer = new FakeIssuer { Issuer = "" };
        var (handler, cache, _) = Create(issuer);

        var result = await AuthenticateAsync(handler, issuer.CreateToken(issuer: FakeIssuer.Authority));

        Assert.Equal(SecurityErrors.IssuerUnavailable, result.Error?.Code);
        Assert.Null(cache.Current);
        Assert.Equal(1, issuer.MetadataRequests);
    }

    [Fact]
    public async Task IssuerOverride_ReplacesDiscoveredIssuer()
    {
        using var issuer = new FakeIssuer { Issuer = "https://discovered.test" };
        var (handler, _, _) = Create(issuer, _options with { Issuer = "https://configured.test" });

        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken(issuer: "https://configured.test"))).IsSuccess);
        Assert.Equal(SecurityErrors.InvalidCredential, (await AuthenticateAsync(handler, issuer.CreateToken(issuer: "https://discovered.test"))).Error?.Code);
    }

    [Fact]
    public async Task ConcurrentFirstUse_FetchesMetadataOnce()
    {
        using var issuer = new FakeIssuer();
        var (handler, _, _) = Create(issuer);
        var token = issuer.CreateToken();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AuthenticateAsync(handler, token)));

        Assert.All(results, static r => Assert.True(r.IsSuccess));
        Assert.Equal(1, issuer.MetadataRequests);
        Assert.Equal(1, issuer.JwksRequests);
    }

    [Fact]
    public async Task CancelledCall_IsCancelledThroughTheContextToken_WithoutAskingTheIssuer()
    {
        using var issuer = new FakeIssuer();
        var (handler, cache, _) = Create(issuer);
        var token = issuer.CreateToken();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var cancelled = TestInvocationContext.Create(cancellationToken: cancellation.Token);

        // 令牌只有上下文这一个来源（ADR-0263）：已取消的调用不访问签发者，也不把取消记成签发者不可用
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await handler.AuthenticateAsync(new AuthenticationCredential("Bearer", token), cancelled));
        Assert.Equal(0, issuer.MetadataRequests);
        Assert.Null(cache.Current);

        // 取消没有进入失败退避：下一次调用照常取到元数据
        Assert.True((await AuthenticateAsync(handler, token)).IsSuccess);
        Assert.Equal(1, issuer.MetadataRequests);
    }

    /// <summary>
    /// 受众缺省必须校验
    /// </summary>
    /// <remarks>
    /// 安全审查 S-05（ADR-0180）：原先没配受众就不校验，共用身份提供方时，发给别的应用的令牌也被本 API 接受
    /// </remarks>
    [Fact]
    public async Task Audience_IsRequired_UnlessValidationIsExplicitlyTurnedOff()
    {
        const string Prefix = "XiHan:Security:OpenIdConnect:";
        var withoutAudience = new ConfigurationBuilder().AddInMemoryCollection([new(Prefix + "Authority", FakeIssuer.Authority)]).Build();
        Assert.Throws<ArgumentException>(() => OpenIdConnectOptions.FromConfiguration(withoutAudience));

        // 代码里构造的选项也拦：处理器建不出来
        var coded = new OpenIdConnectOptions { Authority = FakeIssuer.Authority };
        using var issuer = new FakeIssuer();
        Assert.Throws<ArgumentException>(() => new OpenIdConnectCredentialHandler(coded, new OpenIdConnectMetadataCache(coded, new HttpClient(issuer), TimeProvider.System, NullLoggerFactory.Instance)));

        // 显式关掉：发给任何受众的令牌都接受
        var optedOut = new ConfigurationBuilder().AddInMemoryCollection([new(Prefix + "Authority", FakeIssuer.Authority), new(Prefix + "ValidateAudience", "false")]).Build();
        var (handler, _, _) = Create(issuer, OpenIdConnectOptions.FromConfiguration(optedOut) with { ClockSkew = TimeSpan.Zero });
        Assert.True((await AuthenticateAsync(handler, issuer.CreateToken(audience: "another-app"))).IsSuccess);
    }

    [Fact]
    public void Options_FromConfiguration_RequireAuthority_AndHttps_AndParseRest()
    {
        // 用内存键值对构造配置
        static IConfiguration Build(params (string Key, string Value)[] values)
            => new ConfigurationBuilder().AddInMemoryCollection(values.Select(static v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();
        const string Prefix = "XiHan:Security:OpenIdConnect:";

        var options = OpenIdConnectOptions.FromConfiguration(Build(
            (Prefix + "Authority", "https://login.test/realms/shop/"),
            (Prefix + "Audience", "api"),
            (Prefix + "ClockSkewSeconds", "5"),
            (Prefix + "RefreshIntervalSeconds", "600"),
            (Prefix + "MinimumRefreshIntervalSeconds", "30"),
            (Prefix + "BackchannelTimeoutSeconds", "3"),
            (Prefix + "NameClaim", "uid")));
        Assert.Equal("https://login.test/realms/shop/", options.Authority);
        Assert.Null(options.Issuer);
        Assert.Equal("api", options.Audience);
        Assert.True(options.RequireHttpsMetadata);
        Assert.Equal(TimeSpan.FromSeconds(5), options.ClockSkew);
        Assert.Equal(TimeSpan.FromMinutes(10), options.RefreshInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), options.MinimumRefreshInterval);
        Assert.Equal(TimeSpan.FromSeconds(3), options.BackchannelTimeout);
        Assert.Equal("uid", options.NameClaim);
        Assert.Equal(new Uri("https://login.test/realms/shop/.well-known/openid-configuration"), options.ResolveMetadataAddress());

        Assert.Equal(new Uri("https://meta.test/oidc"), OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "https://login.test"), (Prefix + "Audience", "api"), (Prefix + "MetadataAddress", "https://meta.test/oidc"))).ResolveMetadataAddress());
        Assert.Equal(new Uri("http://localhost:8080/.well-known/openid-configuration"), OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "http://localhost:8080"), (Prefix + "Audience", "api"), (Prefix + "RequireHttpsMetadata", "false"))).ResolveMetadataAddress());

        Assert.Throws<ArgumentException>(() => OpenIdConnectOptions.FromConfiguration(Build()));
        Assert.Throws<ArgumentException>(() => OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "not a uri"))));
        Assert.Throws<InvalidOperationException>(() => OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "http://login.test"))));
        Assert.Throws<ArgumentException>(() => OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "https://login.test"), (Prefix + "RequireHttpsMetadata", "maybe"))));
        Assert.Throws<ArgumentException>(() => OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "https://login.test"), (Prefix + "ClockSkewSeconds", "-1"))));
        // 0 在读配置处带着配置键拒绝：原先落到属性里，是不带配置键的 ArgumentOutOfRangeException（ADR-0255）
        Assert.Contains($"'{Prefix}RefreshIntervalSeconds' must be ", Assert.Throws<ArgumentException>(() => OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "https://login.test"), (Prefix + "RefreshIntervalSeconds", "0")))).Message, StringComparison.Ordinal);
        // 时钟偏移仍允许 0；装不进 TimeSpan 的秒数带着配置键拒绝，不是 TimeSpan.FromSeconds 的 OverflowException
        Assert.Equal(TimeSpan.Zero, OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "https://login.test"), (Prefix + "Audience", "api"), (Prefix + "ClockSkewSeconds", "0"))).ClockSkew);
        Assert.Contains($"'{Prefix}BackchannelTimeoutSeconds' must be ", Assert.Throws<ArgumentException>(() => OpenIdConnectOptions.FromConfiguration(Build((Prefix + "Authority", "https://login.test"), (Prefix + "BackchannelTimeoutSeconds", "Infinity")))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Feature_TakesOverAuthentication_WhileInMemoryKeepsAuthorization()
    {
        using var issuer = new FakeIssuer();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemorySecurityFeature>().UseFeature<OpenIdConnectSecurityFeature>().UseFeature(new StubFeature(TestManifests.Create("xihan.app.orders", requires: ["security.authorization@1"]))
            {
                OnConfigure = static ctx => ctx.AddPermission(new PermissionDefinition("orders.read", "读订单")),
            }),
            [
                new("XiHan:Security:OpenIdConnect:Authority", FakeIssuer.Authority),
                new("XiHan:Security:OpenIdConnect:Audience", FakeIssuer.Audience),
                new("XiHan:Security:InMemory:Grants:role:editor", "orders.read"),
            ],
            // 预先注册的缓存替代特性的默认 HTTP 客户端；元数据来自桩签发者
            services => services.AddSingleton(new OpenIdConnectMetadataCache(_options, new HttpClient(issuer), TimeProvider.System, NullLoggerFactory.Instance)));

        Assert.IsType<OpenIdConnectCredentialHandler>(Assert.Single(host.Services.GetServices<ICredentialHandler>()));
        Assert.Equal(1, host.App.DescribePipeline().Split(nameof(AuthenticationMiddleware)).Length - 1);
        Assert.Contains(nameof(AuthorizationMiddleware), host.App.DescribePipeline(), StringComparison.Ordinal);
        Assert.Equal(["security.authentication"], host.App.Graph["xihan.security.openidconnect"].SelectedCapabilities);

        await using var scope = host.Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, CancellationToken.None);
        context.SetCredential(new AuthenticationCredential("Bearer", issuer.CreateToken(claims: [("role", "editor")])));
        context.RequireAuthorization(AuthorizationRequirement.Permission("orders.read"));
        Principal? seen = null;
        var result = await host.App.InvokeAsync(context, ctx =>
        {
            seen = ctx.GetSecurity().Principal;
            return ValueTask.CompletedTask;
        });

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal("alice", seen?.Id);
    }
}
