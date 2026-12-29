// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Idempotency;
using XiHan.Framework.Caching.Abstractions.Serialization;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Caching.Abstractions.Tests;

/// <summary>
/// <see cref="IdempotencyMiddleware"/> 的单元测试
/// </summary>
/// <remarks>
/// 首次执行与回放、处理中冲突、异常清理、租户与主体隔离、键校验
/// </remarks>
public sealed class IdempotencyMiddlewareTests
{
    /// <summary>
    /// 承载幂等记录的假存储，可直接检查写入的键
    /// </summary>
    private readonly FakeCacheStore _store = new();

    /// <summary>
    /// 使用默认选项的被测中间件
    /// </summary>
    private readonly IdempotencyMiddleware _middleware = new(new IdempotencyOptions());

    /// <summary>
    /// 只注册了 <see cref="ISharedCache"/> 的服务提供者
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 处理器实际执行的次数
    /// </summary>
    private int _executions;

    /// <summary>
    /// 用假存储与反射版序列化器装配共享缓存
    /// </summary>
    public IdempotencyMiddlewareTests()
    {
        _services = new ServiceCollection().AddSingleton<ISharedCache>(new SerializingCache(_store, JsonCacheSerializer.CreateReflectionBased())).BuildServiceProvider();
    }

    /// <summary>
    /// 创建调用上下文
    /// </summary>
    /// <remarks>
    /// <paramref name="key"/> 不为 <see langword="null"/> 时放入幂等键 Baggage，<paramref name="tenant"/> 不为 <see langword="null"/> 时设置租户
    /// </remarks>
    private InvocationContext Context(string? key, string? tenant = null)
    {
        var context = TestInvocationContext.Create(_services, baggage: key is null ? null : new Dictionary<string, string> { [BaggageKeys.IdempotencyKey] = key });
        if (tenant is not null)
        {
            context.SetTenant(new TenantContext { Id = tenant });
        }

        return context;
    }

    /// <summary>
    /// 只计数、不设置结果的处理器
    /// </summary>
    private ValueTask Handler(InvocationContext context)
    {
        _executions++;
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task WithoutKey_PassesThrough_WithoutTouchingStore()
    {
        var context = Context(key: null);

        await _middleware.InvokeAsync(context, Handler);

        Assert.Equal(1, _executions);
        Assert.Empty(_store.Operations);
        Assert.False(IdempotencyMiddleware.WasReplayed(context));
    }

    [Fact]
    public async Task FirstCall_Executes_SecondCall_ReplaysOutcome()
    {
        var failure = Error.Literal("ORDERS_VALIDATION_001", "Insufficient stock.");
        var first = Context("req-1");

        await _middleware.InvokeAsync(first, ctx =>
        {
            _executions++;
            ctx.SetOutcome(failure);
            return ValueTask.CompletedTask;
        });
        var second = Context("req-1");
        await _middleware.InvokeAsync(second, Handler);

        Assert.Equal(1, _executions);
        Assert.Equal(failure.Code, second.FindOutcome().ValueOrThrow().Error?.Code);
        Assert.Equal(failure.Message, second.FindOutcome().ValueOrThrow().Error?.Message);
        Assert.True(IdempotencyMiddleware.WasReplayed(second));
        Assert.False(IdempotencyMiddleware.WasReplayed(first));
        Assert.Equal(1, _store.Count);
        Assert.Contains("idem:-:-:req-1", _store.Operations.Select(static o => o["add:".Length..]));
    }

    [Fact]
    public async Task SuccessfulOutcome_IsReplayedAsSuccess()
    {
        await _middleware.InvokeAsync(Context("req-ok"), Handler);
        var replay = Context("req-ok");

        await _middleware.InvokeAsync(replay, Handler);

        Assert.Equal(1, _executions);
        Assert.True(replay.FindOutcome().ValueOrThrow().IsSuccess);
        Assert.True(IdempotencyMiddleware.WasReplayed(replay));
    }

    [Fact]
    public async Task InProgressMarker_ReturnsConflict_WithoutExecuting()
    {
        await _store.SetAsync(new CacheKey("idem:-:-:busy"), Encoding.UTF8.GetBytes("{\"state\":\"in-progress\"}"), CacheEntryOptions.Default, CancellationToken.None);
        var context = Context("busy");

        await _middleware.InvokeAsync(context, Handler);

        Assert.Equal(0, _executions);
        Assert.Equal(CachingErrors.IdempotentInProgress, context.FindOutcome().ValueOrThrow().Error?.Code);
    }

    [Fact]
    public async Task Exception_ClearsMarker_AndRethrows_SoRetryExecutes()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _middleware.InvokeAsync(Context("boom"), static _ => throw new InvalidOperationException("The handler crashed.")));
        Assert.Equal(0, _store.Count);

        await _middleware.InvokeAsync(Context("boom"), Handler);

        Assert.Equal(1, _executions);
    }

    [Fact]
    public async Task CallerCancelsAfterTheHandlerCompletes_TheOutcomeIsStillRecorded()
    {
        using var caller = new CancellationTokenSource();
        var first = TestInvocationContext.Create(_services, baggage: new Dictionary<string, string> { [BaggageKeys.IdempotencyKey] = "late" }, cancellationToken: caller.Token);

        // 处理器已经做完副作用，调用方这时断开
        await _middleware.InvokeAsync(first, async context =>
        {
            await Handler(context);
            await caller.CancelAsync();
        });

        // 修复前写回结果被取消、「处理中」标记留到过期，过期后的重试会再执行一次
        var retry = Context("late");
        await _middleware.InvokeAsync(retry, Handler);
        Assert.Equal(1, _executions);
        Assert.True(IdempotencyMiddleware.WasReplayed(retry));
        Assert.True(retry.FindOutcome().ValueOrThrow().IsSuccess);
    }

    [Fact]
    public async Task Scope_SeparatesTenantsAndPrincipals()
    {
        await _middleware.InvokeAsync(Context("shared", tenant: "t1"), Handler);
        await _middleware.InvokeAsync(Context("shared", tenant: "t2"), Handler);
        await _middleware.InvokeAsync(Context("shared", tenant: "t1"), Handler);

        var principal = Context("shared", tenant: "t1");
        principal.SetSecurity(new SecurityContext { Principal = new Principal("user-7", "test"), Tenant = new TenantContext { Id = "t1" } });
        await _middleware.InvokeAsync(principal, Handler);

        Assert.Equal(3, _executions);
        Assert.NotNull(_store["idem:t1:-:shared"]);
        Assert.NotNull(_store["idem:t2:-:shared"]);
        Assert.NotNull(_store["idem:t1:6.user-7:shared"]);
    }

    [Fact]
    public async Task PrincipalsWithColons_DoNotShareRecords()
    {
        // 修之前作用域键是 idem:租户:主体:键，主体 a:b 配键 c 与主体 a 配键 b:c 拼出同一个键，后者回放前者的结果（ADR-0205）
        var first = Context("c");
        first.SetSecurity(new SecurityContext { Principal = new Principal("a:b", "test"), Tenant = null });
        var second = Context("b:c");
        second.SetSecurity(new SecurityContext { Principal = new Principal("a", "test"), Tenant = null });

        await _middleware.InvokeAsync(first, Handler);
        await _middleware.InvokeAsync(second, Handler);

        Assert.Equal(2, _executions);
        Assert.False(IdempotencyMiddleware.WasReplayed(second));
    }

    [Fact]
    public async Task InvalidKey_IsRejected_WithoutExecuting()
    {
        var context = Context("has space");

        await _middleware.InvokeAsync(context, Handler);

        Assert.Equal(0, _executions);
        Assert.Equal(CachingErrors.InvalidKey, context.FindOutcome().ValueOrThrow().Error?.Code);
    }

    [Fact]
    public async Task KeyWithALoneSurrogate_IsRejected_WithoutExecuting()
    {
        // 宽松编码把孤立的代理项换成 U+FFFD：后端里 a\uD800 与 a� 是同一条记录，第二个调用会回放第一个的结果（ADR-0316）
        var lone = Context("a\uD800");
        await _middleware.InvokeAsync(lone, Handler);
        Assert.Equal(0, _executions);
        var error = lone.FindOutcome().ValueOrThrow().Error;
        Assert.Equal(CachingErrors.InvalidKey, error?.Code);
        Assert.Equal(CachingMessages.InvalidIdempotencyKey, error?.MessageKey);

        // 成对的代理项是平面以外的字符，照常去重
        await _middleware.InvokeAsync(Context("a\U0001F600"), Handler);
        Assert.Equal(1, _executions);
        Assert.NotNull(_store["idem:-:-:a\U0001F600"]);
    }

    [Fact]
    public async Task ScopedKey_IsLimitedByUtf8Bytes()
    {
        // 匿名、无租户时作用域键是 idem:-:-: 加幂等键，前缀 9 字节：幂等键最多 503 字节
        var fits = string.Concat(Enumerable.Repeat("键", 167)) + "kk";
        var over = string.Concat(Enumerable.Repeat("键", 168));
        Assert.Equal((503, 504), (Encoding.UTF8.GetByteCount(fits), Encoding.UTF8.GetByteCount(over)));

        var accepted = Context(fits);
        await _middleware.InvokeAsync(accepted, Handler);
        Assert.Equal(1, _executions);
        Assert.NotNull(_store["idem:-:-:" + fits]);

        // 168 个码元远没到 512，UTF-8 编码后拼出 513 字节：按校验错误拒绝，不执行处理器
        var rejected = Context(over);
        await _middleware.InvokeAsync(rejected, Handler);
        Assert.Equal(1, _executions);
        Assert.Equal(CachingErrors.InvalidKey, rejected.FindOutcome().ValueOrThrow().Error?.Code);
    }

    [Fact]
    public void IdempotencyRecord_RoundTripsOutcomes()
    {
        Assert.True(IdempotencyRecord.From(Result.Success()).ToResult().IsSuccess);
        Assert.False(IdempotencyRecord.From(Result.Success()).IsInProgress);
        Assert.True(IdempotencyRecord.InProgress.IsInProgress);

        var restored = IdempotencyRecord.From(Error.Literal("ORDERS_NOTFOUND_001", "The order does not exist.")).ToResult();
        Assert.Equal("ORDERS_NOTFOUND_001", restored.Error?.Code);
        Assert.Equal("The order does not exist.", restored.Error?.Message);
    }
}
