// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Protocols.Webhooks.Storage;
using XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Webhooks.Tests;

/// <summary>
/// 来源地址钩子与存储写不下（<c>spec/protocol/webhooks.md</c>「端点」第 3、5 步）
/// </summary>
public sealed class WebhookSourceTests
{
    [Fact]
    public async Task SourceFilter_RejectsOtherAddresses_BeforeReadingTheBody()
    {
        await using var host = await WebhookHost.StartAsync(static services => services.AddWebhookSourceFilter<AddressAllowList>());

        var denied = await SendAsync(host, IPAddress.Parse("10.0.0.2"), "I-9");

        Assert.Equal(StatusCodes.Status403Forbidden, denied.Response.StatusCode);
        Assert.Equal(WebhooksErrors.AddressDenied, CodeOf(denied));
        Assert.Empty(host.Store.Saved);
    }

    [Fact]
    public async Task SourceFilter_SeesTheMappedIPv4Address_AndTheCallCarriesIt()
    {
        await using var host = await WebhookHost.StartAsync(static services => services.AddWebhookSourceFilter<AddressAllowList>());

        var allowed = await SendAsync(host, IPAddress.Parse("::ffff:10.0.0.1"), "J-10");

        Assert.Equal(StatusCodes.Status200OK, allowed.Response.StatusCode);
        Assert.Equal("10.0.0.1", host.Store.Last.RemoteAddress);
        Assert.Equal("10.0.0.1", Assert.Single(host.Ledger.Calls).RemoteAddress);
    }

    [Fact]
    public async Task StoreThatCannotSave_IsUnavailable_AndNothingIsProcessed()
    {
        await using var host = await WebhookHost.StartAsync(static services => services.AddSingleton<IInboundWebhookStore, BrokenStore>());

        var response = await host.PostAsync("pay", "text/plain", "K-11");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(WebhooksErrors.StoreUnavailable, await WebhookHost.CodeOf(response));
        Assert.Empty(host.Ledger.Calls);
    }

    /// <summary>
    /// 以指定的对端地址发一条签过名的文本报文
    /// </summary>
    private static Task<HttpContext> SendAsync(WebhookHost host, IPAddress address, string body)
        => host.App.GetTestServer().SendAsync(context =>
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = "/webhooks/pay";
            context.Request.ContentType = "text/plain";
            context.Request.Headers[SignedReceiver.SignatureHeader] = SignedReceiver.Sign(bytes);
            context.Request.Body = new MemoryStream(bytes);
            context.Connection.RemoteIpAddress = address;
        });

    /// <summary>
    /// 读响应里 Problem Details 的错误码
    /// </summary>
    private static string CodeOf(HttpContext context)
    {
        Assert.Equal("application/problem+json", context.Response.ContentType);
        using var problem = JsonDocument.Parse(context.Response.Body);
        return problem.RootElement.GetProperty("code").GetString()!;
    }
}
