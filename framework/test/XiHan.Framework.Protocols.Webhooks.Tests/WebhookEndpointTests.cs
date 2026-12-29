// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Webhooks.Tests;

/// <summary>
/// 同步派发的端点流程（<c>spec/protocol/webhooks.md</c>「端点」「处理方式」「应答」）
/// </summary>
/// <remarks>
/// 表单、JSON、原始文本三种请求体都按原始字节收下、交给接收方；超限、验签失败、处理失败各自的应答；内部调用的服务身份与来源
/// </remarks>
public sealed class WebhookEndpointTests
{
    [Theory]
    [InlineData("application/x-www-form-urlencoded", "order=A-1&amount=12.5", "A-1")]
    [InlineData("application/json", "{\"order\":\"B-2\",\"amount\":3}", "B-2")]
    [InlineData("text/plain", "  C-3\n", "C-3")]
    public async Task EachBodyKind_IsVerifiedDispatchedAndAcknowledged(string contentType, string body, string order)
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay", contentType, body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("success", await response.Content.ReadAsStringAsync());
        var call = Assert.Single(host.Ledger.Calls);
        Assert.Equal(order, call.Order);
        var saved = host.Store.Last;
        Assert.Equal(body, Encoding.UTF8.GetString(saved.Body.Span));
        Assert.Equal(contentType, saved.ContentType);
        var record = await host.Store.RecordAsync(saved.Id);
        Assert.True(record.Verification!.Outcome.IsSuccess);
        Assert.True(record.Processing!.Outcome.IsSuccess);
        Assert.Equal(1, record.Processing.Attempt);
        Assert.Equal("payments.confirm", record.Processing.OperationId);
        Assert.Equal(order, record.Processing.BusinessKey);
    }

    [Fact]
    public async Task WorkerOnlyNode_DoesNotMapTheEndpoint()
    {
        // 只有 worker 角色的节点不接入站请求（ADR-0370），装配照常
        await using var host = await WebhookHost.StartAsync(configuration: ("XiHan:Hosting:Roles:0", "worker"));

        var response = await host.PostAsync("pay", "text/plain", "W-1");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(host.Ledger.Calls);
    }

    [Fact]
    public async Task InternalCall_RunsAsServicePrincipal_WithWebhookOriginAndCorrelation()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay", "text/plain", "D-4");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(host.Ledger.Calls);
        Assert.Equal("pay", call.PrincipalId);
        Assert.Equal(WebhookIdentity.Scheme, call.Scheme);
        Assert.Equal(InvocationProtocols.Webhooks, call.Protocol);
        Assert.Equal("pay", call.Target);
        Assert.Equal(host.Store.Last.Id, call.Correlation);
        Assert.True(call.PlatformCall);
    }

    [Fact]
    public async Task Credentials_AreIgnored_AndCookiesAreNotStored()
    {
        await using var host = await WebhookHost.StartAsync();
        var bytes = Encoding.UTF8.GetBytes("E-5");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/pay") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
        request.Headers.Add(SignedReceiver.SignatureHeader, SignedReceiver.Sign(bytes));
        request.Headers.Add("Authorization", "Bearer not-a-token");
        request.Headers.Add("Cookie", "session=browser");

        var response = await host.Client.SendAsync(request);

        // Authorization 不交给认证：无效的 Bearer 不会变成 401
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("pay", Assert.Single(host.Ledger.Calls).PrincipalId);
        var saved = host.Store.Last;
        Assert.DoesNotContain(saved.Headers, static header => string.Equals(header.Key, "Cookie", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Bearer not-a-token", saved.Header("Authorization").ValueOr(string.Empty));
    }

    [Fact]
    public async Task BodyOverTheReceiverLimit_IsRejected_BeforeStoringOrVerifying()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay", "text/plain", new string('x', 2048));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(WebhooksErrors.BodyTooLarge, await WebhookHost.CodeOf(response));
        Assert.Empty(host.Store.Saved);
        Assert.Empty(host.Ledger.Calls);
    }

    [Fact]
    public async Task InvalidSignature_IsAnsweredInTheReceiversFormat_AndRecordedWithoutProcessing()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay", "text/plain", "F-6", signature: "forged");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid signature", await response.Content.ReadAsStringAsync());
        Assert.Empty(host.Ledger.Calls);
        var record = await host.Store.RecordAsync(host.Store.Last.Id);
        Assert.Equal(WebhooksErrors.SignatureInvalid, record.Verification!.Outcome.Error!.Code);
        Assert.Null(record.Processing);
    }

    [Fact]
    public async Task FailedOperation_IsAnsweredAsFailure_AndRecorded()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay", "text/plain", "fail");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("fail:" + ConfirmPaymentOperation.FailureCode, await response.Content.ReadAsStringAsync());
        var record = await host.Store.RecordAsync(host.Store.Last.Id);
        Assert.True(record.Verification!.Outcome.IsSuccess);
        Assert.Equal(ConfirmPaymentOperation.FailureCode, record.Processing!.Outcome.Error!.Code);
        Assert.Equal("payments.confirm", record.Processing.OperationId);
    }

    [Fact]
    public async Task FailedDispatch_DoesNotInvokeTheOperation()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay", "text/plain", "reject");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("fail:" + SignedReceiver.RejectCode, await response.Content.ReadAsStringAsync());
        Assert.Empty(host.Ledger.Calls);
        var record = await host.Store.RecordAsync(host.Store.Last.Id);
        Assert.Equal(SignedReceiver.RejectCode, record.Processing!.Outcome.Error!.Code);
        Assert.Null(record.Processing.OperationId);
    }

    [Fact]
    public async Task IgnoredWebhook_IsAcknowledged_WithoutInvokingAnOperation()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay", "text/plain", "ignore");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(host.Ledger.Calls);
        var record = await host.Store.RecordAsync(host.Store.Last.Id);
        Assert.True(record.Processing!.Outcome.IsSuccess);
        Assert.Null(record.Processing.OperationId);
        Assert.Equal("ignore", record.Processing.BusinessKey);
    }

    [Fact]
    public async Task GetHandshake_EchoesTheChallenge_AndPassesTheSubpath()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.Client.GetAsync("/webhooks/echo/merchant-a/7?token=handshake&echostr=hello%20world");
        var plain = await host.Client.GetAsync("/webhooks/echo?token=handshake&echostr=x");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("merchant-a/7|hello world", await response.Content.ReadAsStringAsync());
        Assert.Equal("|x", await plain.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownKind_IsNotFound()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("nobody", "text/plain", "G-7");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(WebhooksErrors.ReceiverUnknown, await WebhookHost.CodeOf(response));
        Assert.Empty(host.Store.Saved);
    }
}
