// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Webhooks.Tests;

/// <summary>
/// 接收方登记、类型文法、选项与原始报文的读法
/// </summary>
public sealed class WebhookRegistrationTests
{
    [Theory]
    [InlineData("pay", true)]
    [InlineData("alipay-notify", true)]
    [InlineData("v2", true)]
    [InlineData("Pay", false)]
    [InlineData("2pay", false)]
    [InlineData("pay-", false)]
    [InlineData("pay--notify", false)]
    [InlineData("pay_notify", false)]
    [InlineData("", false)]
    public void Kind_FollowsTheGrammar(string kind, bool valid)
        => Assert.Equal(valid, WebhookKind.IsValid(kind));

    [Fact]
    public void Kind_IsAtMost64Characters()
    {
        Assert.True(WebhookKind.IsValid(new string('a', 64)));
        Assert.False(WebhookKind.IsValid(new string('a', 65)));
    }

    [Fact]
    public void RegisteringTheSameKindTwice_Fails()
    {
        var services = new ServiceCollection().AddWebhookReceiver<SignedReceiver>("pay");

        Assert.Throws<ArgumentException>(() => services.AddWebhookReceiver<EchoReceiver>("pay"));
    }

    [Fact]
    public void RegisteringAnInvalidKind_Fails()
        => Assert.Throws<ArgumentException>(() => new ServiceCollection().AddWebhookReceiver<SignedReceiver>("Pay"));

    [Fact]
    public void Options_HaveDefaults_AndReadConfiguredValues()
    {
        var defaults = WebhooksProtocolOptions.FromConfiguration(new ConfigurationBuilder().Build());
        var configured = WebhooksProtocolOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("XiHan:Protocols:Webhooks:StoreCapacity", "5"),
            new("XiHan:Protocols:Webhooks:DeferredCapacity", "6"),
            new("XiHan:Protocols:Webhooks:MaxReplayBatchSize", "7"),
        ]).Build());

        Assert.Equal((1000, 1000, 100), (defaults.StoreCapacity, defaults.DeferredCapacity, defaults.MaxReplayBatchSize));
        Assert.Equal((5, 6, 7), (configured.StoreCapacity, configured.DeferredCapacity, configured.MaxReplayBatchSize));
    }

    [Theory]
    [InlineData("StoreCapacity", "0")]
    [InlineData("DeferredCapacity", "many")]
    [InlineData("MaxReplayBatchSize", "")]
    public void Options_RejectInvalidValues(string key, string value)
        => Assert.ThrowsAny<ArgumentException>(() => WebhooksProtocolOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection([new("XiHan:Protocols:Webhooks:" + key, value)]).Build()));

    [Fact]
    public void InboundWebhook_ParsesQueryFormAndHeaders()
    {
        var webhook = new InboundWebhook
        {
            Id = "w",
            Kind = "pay",
            Method = "POST",
            Path = "/webhooks/pay",
            QueryString = "?a=1&b=x+y&b=%E4%B8%AD",
            Headers = [new("X-Sig", "one"), new("x-sig", "two"), new("Content-Type", "application/x-www-form-urlencoded")],
            Body = Encoding.UTF8.GetBytes("order=A%2B1&flag&note=hello+world"),
            ReceivedAt = DateTimeOffset.UnixEpoch,
        };

        Assert.Equal([new("a", "1"), new("b", "x y"), new("b", "中")], webhook.ReadQuery());
        Assert.Equal([new("order", "A+1"), new("flag", ""), new("note", "hello world")], webhook.ReadForm());
        Assert.Equal("one, two", webhook.Header("X-SIG").ValueOr("-"));
        Assert.False(webhook.Header("missing").TryGetValue(out _));
        Assert.Equal("application/x-www-form-urlencoded", webhook.ContentType);
    }

    [Fact]
    public void Dispatch_RejectsAnInvalidOperationIdOrBlankTenant()
    {
        Assert.Throws<ArgumentException>(() => WebhookDispatch.Invoke("Not An Id", ReadOnlyMemory<byte>.Empty));
        Assert.Throws<ArgumentException>(() => WebhookDispatch.Ignore with { Tenant = " " });
        Assert.Null(WebhookDispatch.Ignore.OperationId);
    }
}
