// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.MultiTenancy.Abstractions;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.MultiTenancy.Database.Tenants;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.MultiTenancy.Database.Tests;

/// <summary>
/// 对着真实的 SQLite验证 <see cref="TenantRecord"/> 的映射
/// </summary>
/// <remarks>
/// <c>Persistence.SqlSugar</c>，应用自注册客户端。写入 → 另一个宿主读取 → 属性 JSON 往返 → Tenant 阶段解析与分片 → 改与删
/// </remarks>
public sealed class SqliteTenantStoreTests
{
    [Fact]
    public async Task Upsert_Find_List_Remove_RoundTripThroughSqlite()
    {
        await using var database = new SqliteDatabase();
        var writer = await database.StartHostAsync();
        var acme = new TenantInfo
        {
            Id = "acme",
            DisplayName = "Acme Corp",
            Properties = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [TenantShardKeys.ConnectionString] = "Host=acme;Database=acme",
                [TenantShardKeys.DatabaseProvider] = "PostgreSQL",
                [TenantShardKeys.PropertyPrefix + "schema"] = "acme",
                ["Tier"] = "gold",
                ["tier"] = "lower",
                ["Region"] = "华东",
            },
        };
        var dormant = new TenantInfo { Id = "dormant-01", IsEnabled = false };
        await TenantHosts.SeedAsync(writer, [acme, dormant]);

        // 另一个宿主从同一个文件读：显示名、禁用标记与属性 JSON（含大小写不同的键与非 ASCII 值）都经真实数据库往返
        var reader = await database.StartHostAsync();
        var store = reader.Services.GetRequiredService<ITenantStore>();
        var found = (await store.FindAsync("acme", CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.Equal("Acme Corp", found.DisplayName);
        Assert.True(found.IsEnabled);
        Assert.Equal(acme.Properties.OrderBy(static p => p.Key, StringComparer.Ordinal), found.Properties.OrderBy(static p => p.Key, StringComparer.Ordinal));
        var dormantFound = (await store.FindAsync("dormant-01", CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.False(dormantFound.IsEnabled);
        Assert.Null(dormantFound.DisplayName);
        Assert.Empty(dormantFound.Properties);
        // 租户 ID 只用小写：大写形式不合文法，找不到小写的那个租户（ADR-0196）
        Assert.False((await store.FindAsync("Dormant-01", CancellationToken.None)).ValueOrThrow().HasValue);
        Assert.Equal(["acme", "dormant-01"], (await store.ListAsync(new TenantQuery(), CancellationToken.None)).ValueOrThrow().Items.Select(static t => t.Id));

        // Tenant 阶段解析到数据库里的租户，并把从属性推出的分片写进调用上下文
        TenantContext? tenant = null;
        TenantShard? shard = null;
        var ok = await reader.InvokeAsync(ctx =>
        {
            tenant = ctx.GetSecurity().Tenant;
            shard = ctx.FindTenantShard().ValueOrThrow();
            return ValueTask.CompletedTask;
        }, baggage: new Dictionary<string, string> { [BaggageKeys.Tenant] = "acme" });
        Assert.True(ok.IsSuccess, ok.ToString());
        Assert.Equal("Acme Corp", tenant?.DisplayName);
        Assert.Equal("Host=acme;Database=acme", shard?.ConnectionString);
        Assert.Equal("postgresql", shard?.Provider);
        Assert.Equal("acme", shard?.Properties["schema"]);
        var disabled = await reader.InvokeAsync(static _ => ValueTask.CompletedTask, baggage: new Dictionary<string, string> { [BaggageKeys.Tenant] = "dormant-01" });
        Assert.Equal(MultiTenancyErrors.Disabled, disabled.Error?.Code);

        // 写宿主改与删并提交后，读宿主的缓存还是旧值，失效后才看到
        var written = await writer.InvokeAsync(async context =>
        {
            var records = context.Services.GetRequiredService<TenantRecordStore>();
            Assert.All(await records.UpsertAsync([acme with { DisplayName = "Acme 2" }], context.CancellationToken), static r => Assert.True(r.IsSuccess, r.ToString()));
            Assert.All(await records.RemoveAsync(["dormant-01"], context.CancellationToken), static r => Assert.True(r.IsSuccess, r.ToString()));
        });
        Assert.True(written.IsSuccess, written.ToString());
        Assert.Equal("Acme Corp", (await store.FindAsync("acme", CancellationToken.None)).ValueOrThrow().ValueOrThrow().DisplayName);
        await reader.Services.GetRequiredService<DatabaseTenantStore>().InvalidateAllAsync(CancellationToken.None);
        Assert.Equal("Acme 2", (await store.FindAsync("acme", CancellationToken.None)).ValueOrThrow().ValueOrThrow().DisplayName);
        Assert.False((await store.FindAsync("dormant-01", CancellationToken.None)).ValueOrThrow().HasValue);
        Assert.Equal(["acme"], (await store.ListAsync(new TenantQuery(), CancellationToken.None)).ValueOrThrow().Items.Select(static t => t.Id));
    }
}
