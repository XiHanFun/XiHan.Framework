// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Pipeline;

namespace XiHan.Framework.Caching.Abstractions.Tests;

/// <summary>
/// 限流的配置、规则与判定
/// </summary>
/// <remarks>
/// 规范 RFC-0006「限流」（ADR-0361）：配置显式读取、未知的键与非法值拒绝；规则名的文法；不放行的错误与内核按操作的限流相同
/// </remarks>
public sealed class RateLimitingOptionsTests
{
    [Fact]
    public void FromConfiguration_ReadsTheRules_InOrdinalOrder_WithTheDefaults()
    {
        var options = RateLimitingOptions.FromConfiguration(Configuration(
            ("Rules:sign-in:PartitionBy:0", "operation"), ("Rules:sign-in:PartitionBy:1", "address"),
            ("Rules:sign-in:Operations:0", "identity.sign-in"), ("Rules:sign-in:Protocols:0", "http"),
            ("Rules:sign-in:PermitLimit", "10"), ("Rules:sign-in:PeriodSeconds", "60"), ("Rules:sign-in:Burst", "5"),
            ("Rules:all:PermitLimit", "100"), ("Rules:all:PeriodSeconds", "1")));

        Assert.Equal(["all", "sign-in"], options.Rules.Select(static rule => rule.Name));
        var all = options.Rules[0];
        Assert.Equal(RateLimitDimensions.None, all.PartitionBy);
        Assert.Null(all.Operations);
        Assert.Same(RateLimitRule.DefaultProtocols, all.Protocols);
        Assert.Equal(100, all.Limit.Burst);
        Assert.False(all.UsesIdentity);

        var signIn = options.Rules[1];
        Assert.Equal(RateLimitDimensions.Operation | RateLimitDimensions.Address, signIn.PartitionBy);
        Assert.Equal(["identity.sign-in"], signIn.Operations!);
        Assert.Equal(["http"], signIn.Protocols);
        Assert.Equal(new RateLimit(10, TimeSpan.FromSeconds(60), 5), signIn.Limit);
    }

    [Fact]
    public void FromConfiguration_WithoutTheSection_HasNoRules()
        => Assert.Empty(RateLimitingOptions.FromConfiguration(Configuration()).Rules);

    [Fact]
    public void InvalidLimit_NamesTheRule()
    {
        var exception = Assert.Throws<ArgumentException>(() => RateLimitingOptions.FromConfiguration(Configuration(("Rules:x:PermitLimit", "2"), ("Rules:x:PeriodSeconds", "1"), ("Rules:x:Burst", "3"))));
        Assert.Contains("'XiHan:Caching:RateLimiting:Rules:x'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rules_WithTheSameName_AreRejected()
    {
        var limit = new RateLimit(1, TimeSpan.FromSeconds(1));
        Assert.Throws<ArgumentException>(() => new RateLimitingOptions { Rules = [new RateLimitRule("a", limit), new RateLimitRule("a", limit)] });
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("sign-in", true)]
    [InlineData("v2-api", true)]
    [InlineData("", false)]
    [InlineData("Sign-in", false)]
    [InlineData("2fa", false)]
    [InlineData("sign--in", false)]
    [InlineData("sign-", false)]
    [InlineData("sign_in", false)]
    public void RuleNames_FollowTheGrammar(string name, bool valid)
    {
        Assert.Equal(valid, RateLimitRule.IsValidName(name));
        Assert.True(RateLimitRule.IsValidName(new string('a', RateLimitRule.MaxNameLength)));
        Assert.False(RateLimitRule.IsValidName(new string('a', RateLimitRule.MaxNameLength + 1)));
    }

    [Fact]
    public void Rule_RejectsUndefinedDimensions_EmptyOperations_AndEmptyProtocols()
    {
        var limit = new RateLimit(1, TimeSpan.FromSeconds(1));
        Assert.Throws<ArgumentException>(() => new RateLimitRule("Bad", limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RateLimitRule("a", limit) { PartitionBy = (RateLimitDimensions)16 });
        Assert.Throws<ArgumentException>(() => new RateLimitRule("a", limit) { Operations = new HashSet<string>() });
        Assert.Throws<ArgumentException>(() => new RateLimitRule("a", limit) { Protocols = new HashSet<string>() });
        Assert.True(new RateLimitRule("a", limit) { PartitionBy = RateLimitDimensions.Tenant }.UsesIdentity);
        Assert.Equal([InvocationProtocols.Grpc, InvocationProtocols.Http, InvocationProtocols.Mcp], RateLimitRule.DefaultProtocols.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void DeniedDecision_IsTheKernelRateLimitError_WithWholeSeconds()
    {
        var denied = new RateLimitDecision { IsAllowed = false, Remaining = 0, RetryAfter = TimeSpan.FromMilliseconds(1500), ResetAfter = TimeSpan.FromSeconds(3) };

        var error = denied.ToError("orders.get");
        Assert.Equal(KernelErrors.RateLimited, error.Code);
        Assert.Equal(KernelMessages.RateLimited, error.MessageKey);
        Assert.Equal("orders.get", error.Details?["id"]);
        // 向上取整，至少 1 秒
        Assert.Equal(2, error.Details?["retryAfter"]);
        Assert.Equal(1, (denied with { RetryAfter = TimeSpan.FromTicks(1) }).ToError("orders.get").Details?["retryAfter"]);
    }

    [Fact]
    public void AllowedDecision_HasNoError_AndNegativeValuesAreRejected()
    {
        var allowed = new RateLimitDecision { IsAllowed = true, Remaining = 1, RetryAfter = TimeSpan.Zero, ResetAfter = TimeSpan.FromSeconds(1) };
        Assert.Throws<InvalidOperationException>(() => allowed.ToError("orders.get"));
        Assert.Throws<ArgumentOutOfRangeException>(() => allowed with { Remaining = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => allowed with { RetryAfter = TimeSpan.FromTicks(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => allowed with { ResetAfter = TimeSpan.FromTicks(-1) });
    }

    /// <summary>
    /// <c>XiHan:Caching:RateLimiting</c> 下的内存配置
    /// </summary>
    private static IConfiguration Configuration(params (string Key, string Value)[] settings)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(static pair => new KeyValuePair<string, string?>(RateLimitingOptions.ConfigurationSection + ":" + pair.Key, pair.Value)))
            .Build();
}
