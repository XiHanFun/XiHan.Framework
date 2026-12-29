// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Security.InMemory.Tests;

/// <summary>
/// 示例应用的 appsettings.json 必须能被解析并用于认证
/// </summary>
/// <remarks>
/// 这是 Standard 示例"零外部基础设施运行"的一部分
/// </remarks>
public sealed class SampleConfigurationTests
{
    /// <summary>
    /// 示例应用的 appsettings.json
    /// </summary>
    private static string Locate() => Path.Combine(FrameworkWorkspace.Root, "samples", "SimpleApp", "appsettings.json");

    [Fact]
    public void SimpleAppSettings_LoadPrincipalsAndGrants_AndAuthenticateByApiKey()
    {
        var configuration = new ConfigurationBuilder().AddJsonFile(Locate(), optional: false).Build();

        var options = InMemorySecurityOptions.FromConfiguration(configuration);
        var store = new InMemoryPrincipalStore(options);

        Assert.Contains(options.Principals, static p => p.Id == "alice" && p.Tenant == "acme");
        Assert.Contains(options.Grants, static g => g.Subject.Id == "editor" && g.Permission == "orders.write");
        Assert.Equal("alice", store.FindByApiKey("dev-alice-key").ValueOrThrow().Id);
        Assert.Equal("bob", store.FindByApiKey("dev-bob-key").ValueOrThrow().Id);
        Assert.False(store.FindByApiKey("dev-alice-key ").HasValue);
    }

    [Fact]
    public void SimpleAppSettings_GrantEventDeliveryOnlyToATenantlessServiceAccount()
    {
        var options = InMemorySecurityOptions.FromConfiguration(new ConfigurationBuilder().AddJsonFile(Locate(), optional: false).Build());

        // 事件的 xihantenant 是发送方给的，持有 events.deliver 就能选任意租户（ADR-0121），不能授给租户里的角色
        var grant = Assert.Single(options.Grants, static g => g.Permission == "events.deliver");
        var holder = Assert.Single(options.Principals, p => p.Roles.Contains(grant.Subject.Id));
        Assert.Equal(("relay", "dev-relay-key", null), (holder.Id, holder.ApiKey, holder.Tenant));
    }
}
