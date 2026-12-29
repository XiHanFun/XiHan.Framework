// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Primitives.Tests.Manifests;

/// <summary>
/// 清单对象模型的行为：能力声明与依赖的解析、ID 格式、单字段格式校验与跨字段约束
/// </summary>
public sealed class ManifestTests
{
    /// <summary>
    /// <c>capability-requirements.json</c> 中的一条合法用例：输入文本与期望解析出的各部分
    /// </summary>
    private sealed record RequirementCase(string Input, string Id, int Version, bool Optional);

    /// <summary>
    /// <c>capability-requirements.json</c> 向量：合法用例与非法文本
    /// </summary>
    private sealed record RequirementVectors(RequirementCase[] Valid, string[] Invalid);

    /// <summary>
    /// 创建一份字段齐全、格式合法的 Provider 清单，各测试在其上用 <c>with</c> 改出反例
    /// </summary>
    private static Manifest CreateProvider() => new()
    {
        Id = "xihan.caching.inmemory",
        Package = "XiHan.Framework.Caching.InMemory",
        Version = "5.0.0-preview.1",
        Primitives = 1,
        Stability = Stability.Stable,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Default,
        Provides = [new CapabilityDeclaration("caching.local", 1)],
        Requires = [CapabilityRequirement.Parse("kernel.hosting@^1")],
        Contributes = new Contributions
        {
            Pipeline = [new PipelineContribution("XiHan.Framework.Caching.IdempotencyMiddleware", PipelineStage.Idempotency)],
            Config = new ConfigContribution("XiHan:Caching") { Schema = "schemas/caching.schema.json" },
            Health = ["caching.local.capacity"],
        },
        Entry = "XiHan.Framework.Caching.InMemory.InMemoryCachingFeature",
    };

    [Fact]
    public void CapabilityRequirement_Parse_MatchesConformanceVectors()
    {
        var vectors = SpecVectors.Read<RequirementVectors>("primitives", "capability-requirements.json");

        foreach (var expected in vectors.Valid)
        {
            var requirement = CapabilityRequirement.Parse(expected.Input);
            Assert.Equal(expected.Id, requirement.Id);
            Assert.Equal(expected.Version, requirement.Version);
            Assert.Equal(expected.Optional, requirement.Optional);
        }

        Assert.All(vectors.Invalid, static text => Assert.False(CapabilityRequirement.TryParse(text, out _), text));
    }

    [Fact]
    public void CapabilityDeclaration_ParsesAndFormats()
    {
        var declaration = CapabilityDeclaration.Parse("persistence.relational@2");

        Assert.Equal("persistence.relational", declaration.Id);
        Assert.Equal(2, declaration.Version);
        Assert.Equal("persistence.relational@2", declaration.ToString());
        Assert.False(CapabilityDeclaration.TryParse("persistence.relational", out _));
        Assert.False(CapabilityDeclaration.TryParse("persistence.relational@0", out _));
        Assert.True(CapabilityRequirement.Parse("persistence.relational@2").IsSatisfiedBy(declaration));
        Assert.False(CapabilityRequirement.Parse("persistence.relational@1").IsSatisfiedBy(declaration));
    }

    [Fact]
    public void CapabilityId_AndManifestId_ValidateFormat()
    {
        Assert.True(CapabilityId.IsValid("persistence.relational"));
        Assert.False(CapabilityId.IsValid("Persistence.Relational"));
        Assert.Equal("persistence", CapabilityId.DomainOf("persistence.relational"));
        Assert.True(ManifestId.IsValid("xihan.persistence.efcore"));
        Assert.False(ManifestId.IsValid("persistence.efcore"));
    }

    [Fact]
    public void Manifest_Validate_AcceptsWellFormedProvider()
    {
        var manifest = CreateProvider();

        Assert.True(manifest.Validate().IsSuccess);
        Assert.Equal(["onStartup"], manifest.Activation);
    }

    [Fact]
    public void Manifest_RejectsIllFormedFields()
    {
        Assert.Throws<ArgumentException>(() => CreateProvider() with { Id = "caching.inmemory" });
        Assert.Throws<ArgumentException>(() => CreateProvider() with { Version = "5" });
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateProvider() with { Primitives = 0 });
        Assert.Throws<ArgumentException>(() => CreateProvider() with { Activation = ["onBoot"] });
        Assert.Throws<ArgumentException>(() => CreateProvider() with { Activation = ["onStartup", "onOperation:order_lines.*"] });
        Assert.Throws<ArgumentException>(() => CreateProvider() with { Permissions = ["root"] });
        Assert.Throws<ArgumentException>(() => new Binding("Db", "connection:relational"));
        Assert.Throws<ArgumentException>(() => new ConfigContribution("Caching"));
    }

    [Fact]
    public void ConfigContribution_AcceptsDomainSectionAndNestedPascalCaseSubsections()
    {
        Assert.Equal("XiHan:Caching", new ConfigContribution("XiHan:Caching").Section);
        Assert.Equal("XiHan:Caching:Redis", new ConfigContribution("XiHan:Caching:Redis").Section);
        Assert.Equal("XiHan:Plugins:OutOfProcess:Grants", new ConfigContribution("XiHan:Plugins:OutOfProcess:Grants").Section);

        foreach (var invalid in new[] { "XiHan", "XiHan:", "XiHan:Caching:", "XiHan:caching", "XiHan:Caching:redis", "XiHan::Redis", "XiHan:Caching:Redis-Cluster", "Caching:Redis" })
        {
            Assert.Throws<ArgumentException>(() => new ConfigContribution(invalid));
        }
    }

    [Fact]
    public void Manifest_Validate_EnforcesCrossFieldRules()
    {
        var pluginWithoutIsolation = CreateProvider() with { Kind = ManifestKind.Plugin };
        var providerWithPermissions = CreateProvider() with { Permissions = ["net.outbound:api.example.com"] };
        var duplicateProvides = CreateProvider() with { Provides = [new CapabilityDeclaration("caching.local", 1), new CapabilityDeclaration("caching.local", 2)] };
        var plugin = CreateProvider() with
        {
            Id = "xihan.plugins.sample",
            Kind = ManifestKind.Plugin,
            Isolation = PluginIsolation.OutOfProcess,
            Permissions = ["capability:caching.distributed", "fs.read:./data"],
            Activation = ["onOperation:orders.*", "onEvent:orders.created", "onEvent:order_events.*"],
        };

        Assert.True(pluginWithoutIsolation.Validate().IsFailure);
        Assert.True(providerWithPermissions.Validate().IsFailure);
        Assert.True(duplicateProvides.Validate().IsFailure);
        Assert.True(plugin.Validate().IsSuccess);
    }

    [Fact]
    public void Manifest_NodeRoles_DefaultToNoneAndCheckEachRole()
    {
        var longest = "a" + new string('b', NodeRoleName.MaxLength - 1);

        Assert.Empty(CreateProvider().NodeRoles);
        Assert.Equal(["worker", "reporting-2", longest], (CreateProvider() with { NodeRoles = ["worker", "reporting-2", longest] }).NodeRoles);
        foreach (var invalid in new[] { "Worker", "2nd", "back_office", "", " worker", "worker\n", longest + "c" })
        {
            Assert.False(NodeRoleName.IsValid(invalid));
            Assert.Throws<ArgumentException>(() => CreateProvider() with { NodeRoles = [invalid] });
        }

        Assert.False(NodeRoleName.IsValid(null));
        Assert.Throws<ArgumentException>(() => CreateProvider() with { NodeRoles = ["http", "worker", "http"] });
    }

    [Fact]
    public void Manifest_Validate_RejectsNodeRolesOnPlugins()
    {
        var plugin = CreateProvider() with { Id = "xihan.plugins.sample", Kind = ManifestKind.Plugin, Isolation = PluginIsolation.OutOfProcess, NodeRoles = ["worker"] };
        var provider = CreateProvider() with { NodeRoles = ["worker"] };

        var rejected = plugin.Validate();

        Assert.Equal(ManifestMessages.NodeRolesNotAllowed, rejected.Error!.MessageKey);
        Assert.Equal("xihan.plugins.sample", rejected.Error.Details!["id"]);
        Assert.True(provider.Validate().IsSuccess);
    }
}
