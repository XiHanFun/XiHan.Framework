// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.InMemory.Tests.Fixtures;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Caching.InMemory.Tests;

/// <summary>
/// 限流规则经完整管道的行为
/// </summary>
/// <remarks>
/// 中间件的位置、各维度的分区、操作与协议的筛选、配置的核对、与熔断器的配合。规范 RFC-0006「限流」与 RFC-0004「Resilience 阶段」（ADR-0361）。调用前直接写入来源与安全上下文，模拟协议宿主与 Authenticate、Tenant 阶段的产出
/// </remarks>
public sealed class RateLimitingPipelineTests
{
    /// <summary>
    /// 规则的配置节前缀
    /// </summary>
    private const string Rules = "XiHan:Caching:RateLimiting:Rules:";

    [Fact]
    public async Task NoRules_RegistersTheStore_ButNoMiddleware()
    {
        await using var host = await StartAsync();

        var dump = host.App.DescribePipeline();
        Assert.DoesNotContain("RateLimitMiddleware", dump, StringComparison.Ordinal);
        Assert.IsType<InMemoryRateLimitStore>(host.Services.GetRequiredService<IRateLimitStore>());
    }

    [Fact]
    public async Task Rules_PlaceTheMiddlewares_AfterResilience_AndAtTheStartOfAuthorize()
    {
        await using var host = await StartAsync(
            (Rules + "by-address:PartitionBy:0", "address"), (Rules + "by-address:PermitLimit", "10"), (Rules + "by-address:PeriodSeconds", "1"),
            (Rules + "by-user:PartitionBy:0", "principal"), (Rules + "by-user:PermitLimit", "10"), (Rules + "by-user:PeriodSeconds", "1"));

        var lines = host.App.DescribePipeline().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var resilience = Array.IndexOf(lines, "resilience   XiHan.Framework.Kernel.Resilience.ResilienceMiddleware");
        var origin = Array.IndexOf(lines, "resilience   XiHan.Framework.Caching.Abstractions.RateLimiting.RateLimitMiddleware");
        var identity = Array.IndexOf(lines, "authorize    XiHan.Framework.Caching.Abstractions.RateLimiting.IdentityRateLimitMiddleware");
        Assert.True(resilience >= 0 && origin > resilience && identity > origin, string.Join(Environment.NewLine, lines));
    }

    [Fact]
    public async Task AddressRule_LimitsEachAddress_WithTheKernelRateLimitError()
    {
        await using var host = await StartAsync((Rules + "by-address:PartitionBy:0", "address"), (Rules + "by-address:PermitLimit", "2"), (Rules + "by-address:PeriodSeconds", "60"));
        var counter = host.Services.GetRequiredService<TicketCounter>();

        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);
        var limited = await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"));

        // 与内核按操作的限流同一个错误：HTTP 宿主据此返回 429 并写 Retry-After；补充间隔 30 秒
        Assert.Equal(KernelErrors.RateLimited, limited.Error?.Code);
        Assert.Equal(KernelMessages.RateLimited, limited.Error?.MessageKey);
        Assert.Equal(TicketsFeature.Create, limited.Error?.Details?["id"]);
        Assert.Equal(30, limited.Error?.Details?["retryAfter"]);
        Assert.Equal(2, counter.Executions);

        // 另一个地址有自己的额度
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.8"))).IsSuccess);
    }

    [Fact]
    public async Task AddressRule_GroupsAnIpv6Client_ByItsSlash64()
    {
        await using var host = await StartAsync((Rules + "by-address:PartitionBy:0", "address"), (Rules + "by-address:PermitLimit", "1"), (Rules + "by-address:PeriodSeconds", "60"));

        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("2001:db8:1:2::1"))).IsSuccess);
        // 同一个 /64 里换个地址也挡得住；别的 /64 不受影响
        Assert.Equal(KernelErrors.RateLimited, (await InvokeAsync(host, TicketsFeature.Create, Http("2001:db8:1:2::ffff"))).Error?.Code);
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("2001:db8:1:3::1"))).IsSuccess);
    }

    [Fact]
    public async Task Operations_AndProtocols_SelectTheCalls()
    {
        await using var host = await StartAsync(
            (Rules + "updates:Operations:0", TicketsFeature.Update), (Rules + "updates:PermitLimit", "1"), (Rules + "updates:PeriodSeconds", "60"));

        // 不在 Operations 里的操作不受限
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);

        // 没有维度：全部调用方共用一个分区
        Assert.True((await InvokeAsync(host, TicketsFeature.Update, Http("203.0.113.7"))).IsSuccess);
        Assert.Equal(KernelErrors.RateLimited, (await InvokeAsync(host, TicketsFeature.Update, Http("203.0.113.8"))).Error?.Code);

        // 缺省的协议只有 http、grpc、mcp：命令行与没有来源的进程内调用不受限
        Assert.True((await InvokeAsync(host, TicketsFeature.Update, new InvocationOrigin { Protocol = InvocationProtocols.CommandLine, Target = TicketsFeature.Update })).IsSuccess);
        Assert.True((await InvokeAsync(host, TicketsFeature.Update, origin: null)).IsSuccess);
    }

    [Fact]
    public async Task PrincipalRule_SkipsAnonymousCalls_AndLimitsEachPrincipal()
    {
        await using var host = await StartAsync((Rules + "by-user:PartitionBy:0", "principal"), (Rules + "by-user:PermitLimit", "1"), (Rules + "by-user:PeriodSeconds", "60"));

        // 匿名调用没有主体：规则不作用
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);

        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"), User("u-1", "Bearer"))).IsSuccess);
        Assert.Equal(KernelErrors.RateLimited, (await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.8"), User("u-1", "Bearer"))).Error?.Code);
        // 别的主体、同一个 ID 的另一种认证方案，各有各的额度
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"), User("u-2", "Bearer"))).IsSuccess);
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"), User("u-1", "ApiKey"))).IsSuccess);
    }

    [Fact]
    public async Task TenantRule_LimitsEachTenant()
    {
        await using var host = await StartAsync((Rules + "by-tenant:PartitionBy:0", "tenant"), (Rules + "by-tenant:PermitLimit", "1"), (Rules + "by-tenant:PeriodSeconds", "60"));

        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"), Tenant("acme"))).IsSuccess);
        Assert.Equal(KernelErrors.RateLimited, (await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.8"), Tenant("acme"))).Error?.Code);
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"), Tenant("globex"))).IsSuccess);
        // 没有租户的调用：规则不作用
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);
    }

    [Fact]
    public async Task RateLimitedCalls_DoNotOpenTheKernelCircuitBreaker()
    {
        await using var host = await StartAsync(
            ("XiHan:Kernel:Resilience:FailureThreshold", "1"),
            (Rules + "by-address:PartitionBy:0", "address"), (Rules + "by-address:PermitLimit", "1"), (Rules + "by-address:PeriodSeconds", "60"));

        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).IsSuccess);
        Assert.Equal(KernelErrors.RateLimited, (await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).Error?.Code);
        Assert.Equal(KernelErrors.RateLimited, (await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.7"))).Error?.Code);
        // 一个调用方用超了额度，熔断器仍然关着，别的调用方照常
        Assert.True((await InvokeAsync(host, TicketsFeature.Create, Http("203.0.113.8"))).IsSuccess);
    }

    [Theory]
    [InlineData("Rules:Bad_Name:PermitLimit", "1")]
    [InlineData("Rules:x:PermitLimit", "1")]
    [InlineData("Rules:x:PermitLimit", "1", "Rules:x:PeriodSeconds", "1", "Rules:x:PartitonBy:0", "address")]
    [InlineData("Rules:x:PermitLimit", "1", "Rules:x:PeriodSeconds", "1", "Rules:x:PartitionBy:0", "ip")]
    [InlineData("Rules:x:PermitLimit", "1", "Rules:x:PeriodSeconds", "1", "Rules:x:PartitionBy", "address")]
    [InlineData("Rules:x:PermitLimit", "1", "Rules:x:PeriodSeconds", "1", "Rules:x:PartitionBy:0", "address", "Rules:x:PartitionBy:1", "address")]
    [InlineData("Rules:x:PermitLimit", "1", "Rules:x:PeriodSeconds", "1", "Rules:x:Operations:0", "Not An Id")]
    [InlineData("Rules:x:PermitLimit", "1", "Rules:x:PeriodSeconds", "1", "Rules:x:Protocols:0", "HTTP")]
    [InlineData("Rules:x:PermitLimit", "2", "Rules:x:PeriodSeconds", "1", "Rules:x:Burst", "3")]
    [InlineData("Rules:x:PermitLimit", "1", "Rules:x:PeriodSeconds", "100000")]
    [InlineData("Unknown", "1")]
    public async Task InvalidConfiguration_FailsTheBuild(params string[] pairs)
    {
        var settings = new (string Key, string Value)[pairs.Length / 2];
        for (var index = 0; index < settings.Length; index++)
        {
            settings[index] = ("XiHan:Caching:RateLimiting:" + pairs[index * 2], pairs[(index * 2) + 1]);
        }

        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(settings));
    }

    /// <summary>
    /// 装配内存缓存与取号操作并启动
    /// </summary>
    private static Task<TestHost> StartAsync(params (string Key, string Value)[] settings)
        => TestHost.StartAsync(
            static b => b.UseFeature<InMemoryCachingFeature>().UseFeature<TicketsFeature>(),
            settings.Select(static pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)));

    /// <summary>
    /// 以给定的来源与安全上下文调用一次取号操作，经完整管道
    /// </summary>
    private static async Task<OperationResponse> InvokeAsync(TestHost host, string operationId, InvocationOrigin? origin, SecurityContext? security = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions(), CancellationToken.None);
        if (origin is not null)
        {
            context.SetOrigin(origin);
        }

        if (security is not null)
        {
            context.SetSecurity(security);
        }

        var request = new OperationRequest(operationId, JsonSerializer.SerializeToUtf8Bytes(new TicketRequest("alice"), TicketsJsonContext.Default.TicketRequest));
        return await scope.ServiceProvider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, request);
    }

    /// <summary>
    /// 从给定地址经 HTTP 进来的调用
    /// </summary>
    private static InvocationOrigin Http(string address) => new() { Protocol = InvocationProtocols.Http, Target = "/tickets", RemoteAddress = address };

    /// <summary>
    /// 已认证主体的安全上下文
    /// </summary>
    private static SecurityContext User(string id, string scheme) => new() { Principal = new Principal(id, scheme), Tenant = null };

    /// <summary>
    /// 匿名调用、带租户的安全上下文
    /// </summary>
    private static SecurityContext Tenant(string id) => new() { Principal = Principal.Anonymous, Tenant = new TenantContext { Id = id } };
}
