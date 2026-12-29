// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Protocols.Http.OpenApi;
using XiHan.Framework.Protocols.Http.Routing;
using XiHan.Framework.Protocols.Http.Tests.Fixtures;
using XiHan.Framework.Security.Abstractions.Authentication;
using XiHan.Framework.Security.InMemory;

namespace XiHan.Framework.Protocols.Http.Tests;

/// <summary>
/// 经 HTTP 调用声明了二次验证的操作
/// </summary>
/// <remarks>
/// 过期是 401 并质询 <c>Bearer error="insufficient_user_authentication", max_age="300"</c>（RFC 9470 §3），正文是 <c>SECURITY_DENIED_007</c> 且详情带 <c>maxAge</c>；模仿身份是 403 <c>SECURITY_DENIED_008</c>、不质询；OpenAPI 带 <c>x-xihan-step-up-max-age</c>（ADR-0365）
/// </remarks>
public sealed class StepUpHttpTests
{
    [Fact]
    public async Task StaleAuthentication_IsUnauthorized_WithTheInsufficientUserAuthenticationChallenge()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        using (var stale = await ExportAsync(client, "ago-1000"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
            Assert.Equal(["Bearer error=\"insufficient_user_authentication\", max_age=\"300\""], stale.Headers.WwwAuthenticate.Select(static h => h.ToString()));
            using var body = JsonDocument.Parse(await stale.Content.ReadAsStringAsync());
            Assert.Equal("SECURITY_DENIED_007", body.RootElement.GetProperty("code").GetString());
            Assert.Equal(300, body.RootElement.GetProperty("details").GetProperty("maxAge").GetInt32());
        }

        using (var fresh = await ExportAsync(client, "ago-10"))
        {
            Assert.True(fresh.IsSuccessStatusCode, $"Expected success, got {(int)fresh.StatusCode}.");
            Assert.Empty(fresh.Headers.WwwAuthenticate);
        }

        await app.StopAsync();
    }

    [Fact]
    public async Task Impersonation_IsForbidden_WithoutAChallenge()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        using var impersonated = await ExportAsync(client, "act-0");
        Assert.Equal(HttpStatusCode.Forbidden, impersonated.StatusCode);
        Assert.Empty(impersonated.Headers.WwwAuthenticate);
        using var body = JsonDocument.Parse(await impersonated.Content.ReadAsStringAsync());
        Assert.Equal("SECURITY_DENIED_008", body.RootElement.GetProperty("code").GetString());
        await app.StopAsync();
    }

    [Fact]
    public async Task OpenApi_CarriesTheMaxAge()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(new Uri("/openapi.json", UriKind.Relative));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/ledgers/{id}:export", out var path), string.Join(", ", paths.EnumerateObject().Select(static p => p.Name)));
        var operation = path.GetProperty("post");
        Assert.Equal(300, operation.GetProperty("x-xihan-step-up-max-age").GetInt32());
        await app.StopAsync();
    }

    /// <summary>
    /// 起一个装了内存授权、二次验证桩处理器与 <c>ledgers.export</c> 的宿主
    /// </summary>
    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<ICredentialHandler, StepUpBearerHandler>();
        builder.AddXiHan(static xihan => xihan.UseFeature<HttpProtocolFeature>().UseFeature<InMemorySecurityFeature>().UseFeature<StepUpFeature>());
        var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanOperations();
        app.MapXiHanOpenApi();
        await app.StartAsync();
        return app;
    }

    /// <summary>
    /// 带给定 Bearer 令牌调用 <c>ledgers.export</c>
    /// </summary>
    private static async Task<HttpResponseMessage> ExportAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ledgers/l1:export") { Content = JsonContent.Create(new { name = "ledger" }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}
