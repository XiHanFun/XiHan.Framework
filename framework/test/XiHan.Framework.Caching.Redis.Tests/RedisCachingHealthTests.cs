// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Caching.Redis.Tests;

/// <summary>
/// 健康项 <c>caching.redis.connection</c>
/// </summary>
/// <remarks>
/// 选项里的探测间隔解析；真实 Redis 可用时宿主启动后条目 Ready（未设置 <c>XIHAN_TEST_REDIS</c> 时跳过）
/// </remarks>
public sealed class RedisCachingHealthTests
{
    [Fact]
    public void Options_ParseHealthProbeInterval_AndRejectNonPositive()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("XiHan:Caching:Redis:Configuration", "localhost:6379"),
            new("XiHan:Caching:Redis:HealthProbeIntervalSeconds", "2.5"),
        ]).Build();

        Assert.Equal(TimeSpan.FromSeconds(2.5), RedisCachingOptions.FromConfiguration(configuration, default).HealthProbeInterval);
        Assert.Equal(TimeSpan.FromSeconds(15), new RedisCachingOptions { Configuration = "localhost:6379" }.HealthProbeInterval);
        Assert.Throws<ArgumentException>(() => RedisCachingOptions.FromConfiguration(
            new ConfigurationBuilder().AddInMemoryCollection([new("XiHan:Caching:Redis:Configuration", "localhost:6379"), new("XiHan:Caching:Redis:HealthProbeIntervalSeconds", "0")]).Build(),
            default));
    }

    [Fact]
    public async Task Health_ReportsConnectionReady_AgainstARealServer()
    {
        var configuration = RedisTestServer.RequireConfiguration();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryCachingFeature>().UseFeature<RedisCachingFeature>(),
            [new("XiHan:Caching:Redis:Configuration", configuration), new("XiHan:Caching:Redis:KeyPrefix", $"xihan-test:{Guid.NewGuid():N}:")]);

        var health = host.App.Health();
        var status = Assert.Single(health.Contributions, static c => c.Name == RedisCachingFeature.HealthName);
        Assert.Equal(LifecycleState.Ready, status.State);
        Assert.Null(status.Error);
        Assert.True(health.Ready);
    }

    [Fact]
    public async Task Health_IsReady_WhenTheBindingSuppliesThePassword_AgainstARealServer()
    {
        // 连接串里的密码换成错的，正确的密码只由绑定 cache 的属性给出：能连上说明绑定凭据覆盖了配置节（RFC-0016）
        var real = StackExchange.Redis.ConfigurationOptions.Parse(RedisTestServer.RequireConfiguration());
        var password = real.Password;
        Assert.SkipWhen(string.IsNullOrEmpty(password), "This test needs a password-protected Redis in XIHAN_TEST_REDIS.");
        real.Password = "wrong-password";
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryCachingFeature>().UseFeature<RedisCachingFeature>(),
            [new("XiHan:Caching:Redis:Configuration", real.ToString(includePassword: true)), new("XiHan:Bindings:cache:password", password), new("XiHan:Caching:Redis:KeyPrefix", $"xihan-test:{Guid.NewGuid():N}:")]);

        var status = Assert.Single(host.App.Health().Contributions, static c => c.Name == RedisCachingFeature.HealthName);
        Assert.Equal(LifecycleState.Ready, status.State);
        Assert.Null(status.Error);
    }
}
