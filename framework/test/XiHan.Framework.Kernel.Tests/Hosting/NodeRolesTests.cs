// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Tests.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Tests.Hosting;

/// <summary>
/// 按节点角色装配
/// </summary>
/// <remarks>
/// 配置的读取、特性的休眠与默认配置下不变的行为（RFC-0002「节点角色」，ADR-0370）
/// </remarks>
public sealed class NodeRolesTests
{
    /// <summary>
    /// 角色列表的配置键
    /// </summary>
    private const string Roles = "XiHan:Hosting:Roles";

    [Fact]
    public void FromConfiguration_WithoutTheSection_IsEveryRole()
    {
        var roles = NodeRoles.FromConfiguration(Hosts.Configuration());

        Assert.True(roles.IsAll);
        Assert.Empty(roles.Roles);
        Assert.True(roles.Has(NodeRoles.Http));
        Assert.True(roles.Has(NodeRoles.Worker));
        Assert.True(roles.Has("reporting"));
        Assert.Equal("*", roles.ToString());
    }

    [Fact]
    public void FromConfiguration_EmptyJsonArray_IsEveryRole()
    {
        // JSON 的空数组在配置里是值为 null 的键：与不写分不出来，按不写处理
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new KeyValuePair<string, string?>(Roles, null)]).Build();

        Assert.True(NodeRoles.FromConfiguration(configuration).IsAll);
    }

    [Fact]
    public void FromConfiguration_ReadsTheListInIndexOrder()
    {
        var roles = NodeRoles.FromConfiguration(Hosts.Configuration(($"{Roles}:1", "worker"), ($"{Roles}:0", "http"), ($"{Roles}:2", "reporting-2")));

        Assert.False(roles.IsAll);
        Assert.Equal(["http", "worker", "reporting-2"], roles.Roles);
        Assert.True(roles.Has(NodeRoles.Http));
        Assert.False(roles.Has("Http"));
        Assert.False(roles.Has("search"));
        Assert.Equal("http, worker, reporting-2", roles.ToString());
    }

    [Fact]
    public void FromConfiguration_AcceptsARoleOfTheMaximumLength()
    {
        var name = "a" + new string('b', NodeRoleName.MaxLength - 1);

        Assert.Equal([name], NodeRoles.FromConfiguration(Hosts.Configuration(($"{Roles}:0", name))).Roles);
    }

    [Theory]
    [InlineData(Roles, "http,worker", "single value")]
    [InlineData(Roles, "", "single value")]
    [InlineData(Roles + ":primary", "http", "has the key 'primary'")]
    [InlineData(Roles + ":0:name", "http", "is a section")]
    [InlineData(Roles + ":0", "Worker", "but was 'Worker'")]
    [InlineData(Roles + ":0", "2nd", "but was '2nd'")]
    [InlineData(Roles + ":0", "back_office", "but was 'back_office'")]
    [InlineData(Roles + ":0", "", "but was ''")]
    public void FromConfiguration_RejectsAMalformedSetting(string key, string value, string expected)
    {
        var exception = Assert.Throws<FrameworkException>(() => NodeRoles.FromConfiguration(Hosts.Configuration((key, value))));

        Assert.Equal(KernelErrors.InvalidNodeRoles, exception.Code);
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
        Assert.Contains($"'{Roles}", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromConfiguration_RejectsARoleOverTheMaximumLength()
    {
        var name = new string('a', NodeRoleName.MaxLength + 1);

        var exception = Assert.Throws<FrameworkException>(() => NodeRoles.FromConfiguration(Hosts.Configuration(($"{Roles}:0", name))));

        Assert.Equal(KernelErrors.InvalidNodeRoles, exception.Code);
    }

    [Fact]
    public void FromConfiguration_RejectsARepeatedRole()
    {
        var exception = Assert.Throws<FrameworkException>(() => NodeRoles.FromConfiguration(Hosts.Configuration(($"{Roles}:0", "http"), ($"{Roles}:1", "worker"), ($"{Roles}:2", "http"))));

        Assert.Equal(KernelErrors.InvalidNodeRoles, exception.Code);
        Assert.Contains($"'{Roles}:2' repeats the node role 'http'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_ChecksItsArguments()
    {
        Assert.Equal(["worker"], NodeRoles.Of("worker").Roles);
        Assert.Throws<ArgumentException>(() => NodeRoles.Of());
        Assert.Throws<ArgumentException>(() => NodeRoles.Of("Worker"));
        Assert.Throws<ArgumentException>(() => NodeRoles.Of("http", "http"));
    }

    [Fact]
    public void Admits_FeaturesWhoseRolesIntersectTheNode()
    {
        var plain = Manifests.Create("xihan.test.plain");
        var jobs = Manifests.Create("xihan.test.jobs") with { NodeRoles = [NodeRoles.Worker, "reporting"] };

        Assert.True(NodeRoles.All.Admits(plain));
        Assert.True(NodeRoles.All.Admits(jobs));
        Assert.True(NodeRoles.Of(NodeRoles.Http).Admits(plain));
        Assert.False(NodeRoles.Of(NodeRoles.Http).Admits(jobs));
        Assert.True(NodeRoles.Of(NodeRoles.Http, "reporting").Admits(jobs));
    }

    [Fact]
    public void Build_WithMalformedRoles_FailsBeforeAnyFeatureIsConfigured()
    {
        var log = new List<string>();
        var feature = new RecordingFeature(Manifests.Create("xihan.test.plain"), log);

        var exception = Assert.Throws<FrameworkException>(() => Hosts.BuildApp(b => b.UseFeature(feature), Hosts.Configuration(($"{Roles}:0", "HTTP"))));

        Assert.Equal(KernelErrors.InvalidNodeRoles, exception.Code);
        Assert.Empty(log);
    }

    [Fact]
    public async Task DefaultConfiguration_StartsEveryFeatureAsBefore()
    {
        var log = new List<string>();
        var jobs = new RecordingFeature(Manifests.Create("xihan.test.jobs") with { NodeRoles = [NodeRoles.Worker] }, log);
        var web = new RecordingFeature(Manifests.Create("xihan.test.web") with { NodeRoles = [NodeRoles.Http] }, log);
        var (provider, app) = Hosts.BuildApp(b => b.UseFeature(jobs).UseFeature(web));
        using var _ = provider;

        await app.StartAsync(CancellationToken.None);
        await app.StopAsync(CancellationToken.None);

        Assert.True(app.NodeRoles.IsAll);
        Assert.Same(app.NodeRoles, provider.GetRequiredService<NodeRoles>());
        Assert.Contains("start:xihan.test.jobs", log);
        Assert.Contains("start:xihan.test.web", log);
        Assert.Contains("stop:xihan.test.jobs", log);
        Assert.All(app.Features, static f => Assert.False(f.IsDormant));
    }

    [Fact]
    public async Task MismatchedHostedFeature_IsConfiguredButNeitherStartedNorStopped()
    {
        var log = new List<string>();
        var seen = new List<NodeRoles>();
        var jobs = new RecordingFeature(Manifests.Create("xihan.test.jobs") with { NodeRoles = [NodeRoles.Worker] }, log) { OnConfigure = ctx => seen.Add(ctx.NodeRoles) };
        var web = new RecordingFeature(Manifests.Create("xihan.test.web") with { NodeRoles = [NodeRoles.Http] }, log);
        var plain = new RecordingFeature(Manifests.Create("xihan.test.plain"), log);
        var (provider, app) = Hosts.BuildApp(b => b.UseFeature(jobs).UseFeature(web).UseFeature(plain), Hosts.Configuration(($"{Roles}:0", NodeRoles.Http)));
        using var _ = provider;

        await app.StartAsync(CancellationToken.None);

        // 只有 http 角色的节点：worker 的特性照常装配、不启动，状态照常走到 Ready，应用就绪
        Assert.Contains("configure:xihan.test.jobs", log);
        Assert.DoesNotContain("start:xihan.test.jobs", log);
        Assert.Contains("start:xihan.test.web", log);
        Assert.Contains("start:xihan.test.plain", log);
        Assert.Equal(LifecycleState.Ready, app.State);
        Assert.True(app.Health().Ready);
        var dormant = app.Features.Single(static f => f.Manifest.Id == "xihan.test.jobs");
        Assert.True(dormant.IsDormant);
        Assert.Equal(LifecycleState.Ready, dormant.State);
        Assert.False(app.Features.Single(static f => f.Manifest.Id == "xihan.test.web").IsDormant);
        Assert.Same(app.NodeRoles, Assert.Single(seen));

        await app.StopAsync(CancellationToken.None);

        Assert.DoesNotContain("stop:xihan.test.jobs", log);
        Assert.Contains("stop:xihan.test.web", log);
        Assert.Equal(LifecycleState.Stopped, app.Features.Single(static f => f.Manifest.Id == "xihan.test.jobs").State);
    }

    [Fact]
    public async Task UseNodeRoles_OverridesTheConfiguration()
    {
        var log = new List<string>();
        var jobs = new RecordingFeature(Manifests.Create("xihan.test.jobs") with { NodeRoles = [NodeRoles.Worker] }, log);
        var (provider, app) = Hosts.BuildApp(b => b.UseFeature(jobs).UseNodeRoles(NodeRoles.Of(NodeRoles.Worker)), Hosts.Configuration(($"{Roles}:0", NodeRoles.Http)));
        using var _ = provider;

        await app.StartAsync(CancellationToken.None);

        Assert.Equal([NodeRoles.Worker], app.NodeRoles.Roles);
        Assert.Contains("start:xihan.test.jobs", log);
    }
}
