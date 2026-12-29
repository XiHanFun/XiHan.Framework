// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Primitives.Tests.Invocation;

/// <summary>
/// <see cref="InvocationContext"/> 与 <see cref="BaggageKeys"/> 的行为
/// </summary>
/// <remarks>
/// Trace 格式、Baggage 键校验、派生上下文的共享语义与截止时间计算
/// </remarks>
public sealed class InvocationContextTests
{
    /// <summary>
    /// 合法的 W3C trace-id 样例
    /// </summary>
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    /// <summary>
    /// 合法的 W3C parent-id 样例
    /// </summary>
    private const string SpanId = "00f067aa0ba902b7";

    /// <summary>
    /// <c>baggage-keys.json</c> 向量：格式合法、格式非法与已登记的键
    /// </summary>
    /// <param name="WellFormed">格式合法的键</param>
    /// <param name="IllFormed">格式非法的键</param>
    /// <param name="Registered">已登记的键</param>
    /// <param name="Values">值能否进入调用上下文，由 <see cref="BaggageValueVectorTests"/> 回放</param>
    private sealed record BaggageVectors(string[] WellFormed, string[] IllFormed, string[] Registered, JsonElement Values);

    /// <summary>
    /// 不提供任何服务的提供器，满足上下文的必填成员
    /// </summary>
    private sealed class EmptyServices : IServiceProvider
    {
        /// <summary>
        /// 总是返回 <see langword="null"/>
        /// </summary>
        public object? GetService(Type serviceType) => null;
    }

    /// <summary>
    /// 创建一个字段合法的上下文
    /// </summary>
    /// <remarks>
    /// 各参数缺省时用样例值
    /// </remarks>
    private static InvocationContext Create(
        DateTimeOffset? deadline = null,
        IReadOnlyDictionary<string, string>? baggage = null,
        string traceId = TraceId,
        string spanId = SpanId) => new()
    {
        CancellationToken = CancellationToken.None,
        Deadline = deadline,
        TraceId = traceId,
        SpanId = spanId,
        Baggage = baggage ?? new Dictionary<string, string>(StringComparer.Ordinal),
        Services = new EmptyServices(),
    };

    [Fact]
    public void BaggageKeys_MatchConformanceVectors()
    {
        var vectors = SpecVectors.Read<BaggageVectors>("primitives", "baggage-keys.json");

        Assert.All(vectors.WellFormed, static key => Assert.True(BaggageKeys.IsWellFormed(key), key));
        Assert.All(vectors.IllFormed, static key => Assert.False(BaggageKeys.IsWellFormed(key), key));
        Assert.Equal(vectors.Registered, BaggageKeys.Registered);
        Assert.All(vectors.Registered, static key => Assert.True(BaggageKeys.IsRegistered(key), key));
    }

    [Fact]
    public void TraceAndSpanId_MustBeW3CHex()
    {
        Assert.Throws<ArgumentException>(() => Create(traceId: "ABC"));
        Assert.Throws<ArgumentException>(() => Create(spanId: "00f067aa0ba902b"));
    }

    [Fact]
    public void Baggage_RejectsIllFormedKeys()
    {
        Assert.Throws<ArgumentException>(() => Create(baggage: new Dictionary<string, string>(StringComparer.Ordinal) { ["tenant"] = "t-1" }));
    }

    [Fact]
    public void WithBaggage_DerivesContextSharingItems()
    {
        var context = Create();
        context.Items["marker"] = 1;

        var derived = context.WithBaggage(BaggageKeys.Tenant, "t-42");

        Assert.True(derived.TryGetBaggage(BaggageKeys.Tenant, out var tenant));
        Assert.Equal("t-42", tenant);
        Assert.False(context.TryGetBaggage(BaggageKeys.Tenant, out _));
        Assert.Same(context.Items, derived.Items);
        Assert.Equal(TraceId, derived.TraceId);
        Assert.Throws<ArgumentException>(() => context.WithBaggage("tenant", "t-42"));
    }

    [Fact]
    public void WithCancellation_DerivesContextWithNewTokenSharingItems()
    {
        using var cancellation = new CancellationTokenSource();
        var context = Create(baggage: new Dictionary<string, string>(StringComparer.Ordinal) { [BaggageKeys.Tenant] = "t-1" });

        var derived = context.WithCancellation(cancellation.Token);

        Assert.Equal(cancellation.Token, derived.CancellationToken);
        Assert.Same(context.Items, derived.Items);
        Assert.Same(context.Baggage, derived.Baggage);
        Assert.Equal(TraceId, derived.TraceId);
    }

    [Fact]
    public void Deadline_DrivesExpiryAndRemainingTime()
    {
        var now = new DateTimeOffset(2026, 10, 21, 0, 0, 0, TimeSpan.Zero);
        var context = Create(deadline: now.AddSeconds(30));

        Assert.False(context.IsExpired(now));
        Assert.Equal(TimeSpan.FromSeconds(30), context.RemainingTime(now));
        Assert.True(context.IsExpired(now.AddSeconds(30)));
        Assert.Equal(TimeSpan.Zero, context.RemainingTime(now.AddMinutes(1)));
        Assert.Null(Create().RemainingTime(now));
        Assert.False(Create().IsExpired(now));
    }

    [Fact]
    public void Baggage_IsCopiedAtConstruction_SoTheCallerCannotChangeItLater()
    {
        // 校验之后调用方再改原字典：既能绕过键格式校验，也会改到已经建好、可能已在别处使用的上下文
        var source = new Dictionary<string, string>(StringComparer.Ordinal) { ["xihan.locale"] = "zh-CN" };
        var context = Create(baggage: source);

        source["xihan.locale"] = "en-US";
        source["not a key"] = "x";

        Assert.Equal("zh-CN", context.Baggage["xihan.locale"]);
        Assert.Single(context.Baggage);
    }

    [Fact]
    public async Task Items_SharedByDerivedContexts_TolerateConcurrentWriters()
    {
        // 派生上下文共享同一个 Items：并行的分支各自写入时不能弄坏它
        var root = Create();
        var derived = Enumerable.Range(0, 8).Select(index => root.WithCancellation(new CancellationTokenSource().Token)).ToList();

        await Task.WhenAll(derived.Select((context, index) => Task.Run(() =>
        {
            for (var i = 0; i < 2000; i++)
            {
                context.Items[(index, i)] = i;
            }
        })));

        Assert.Equal(8 * 2000, root.Items.Count);
    }
}
