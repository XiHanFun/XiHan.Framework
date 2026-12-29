// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.MultiTenancy.Abstractions;
using XiHan.Framework.MultiTenancy.Abstractions.Resolution;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.MultiTenancy.InMemory;

/// <summary>
/// 内存多租户的能力包入口
/// </summary>
/// <remarks>
/// 默认提供 <c>multitenancy.context@1</c> 与 <c>multitenancy.sharding@1</c>，只为被选中的能力注册：租户上下文是租户存储、解析器（先声明后 Baggage）、Tenant 阶段中间件与健康项 <see cref="HealthName"/>（租户存储满时 Degraded），分片是从租户存储推出分片的解析器
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class InMemoryMultiTenancyFeature : IFeature
{
    /// <summary>
    /// 健康项名：租户存储是否还有余量
    /// </summary>
    public const string HealthName = "multitenancy.inmemory.capacity";

    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.multitenancy.inmemory",
        Package = "XiHan.Framework.MultiTenancy.InMemory",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Default,
        Provides =
        [
            new CapabilityDeclaration(MultiTenancyCapabilities.Context, MultiTenancyCapabilities.Version),
            new CapabilityDeclaration(MultiTenancyCapabilities.Sharding, MultiTenancyCapabilities.Version),
        ],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions
        {
            Pipeline = [new PipelineContribution(typeof(TenantResolutionMiddleware).FullName!, PipelineStage.Tenant)],
            Config = new ConfigContribution("XiHan:MultiTenancy"),
            Health = [HealthName],
        },
        Entry = typeof(InMemoryMultiTenancyFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 本子系统错误码的多语言目录；同名目录只注册一次，多个 Provider 同时装配也不重复
        context.Services.AddMessageCatalog(MultiTenancyMessages.Catalog);
        context.Services.AddSingleton(MultiTenancyOptions.FromConfiguration(context.Configuration));
        // 只为被选中的能力注册：另有显式 Provider 提供租户上下文时，存储、解析器、健康项与中间件都归它（同类型中间件在管道里只能出现一次），
        // 本包若仍被选中提供分片，分片解析器从那个 Provider 的 ITenantStore 推出分片
        if (context.Node.IsSelectedFor(MultiTenancyCapabilities.Context))
        {
            context.Services.AddSingleton(InMemoryMultiTenancyOptions.FromConfiguration(context.Configuration));
            context.Services.AddSingleton<InMemoryTenantStore>();
            context.Services.TryAddSingleton<ITenantStore>(static sp => sp.GetRequiredService<InMemoryTenantStore>());
            context.Services.TryAddSingleton<ITenantAdministration>(static sp => new InMemoryTenantAdministration(sp.GetRequiredService<InMemoryTenantStore>(), sp.GetService<ITenantShardResolver>()));
            // 存储自己就是健康项的贡献者：直接看租户数与容量
            context.Services.AddSingleton<IHealthContributor>(static sp => sp.GetRequiredService<InMemoryTenantStore>());
            // 解析器的注册顺序就是解析顺序：先信已认证主体的声明，再看调用方自报的 Baggage，防止自报租户覆盖身份里的租户
            context.Services.AddSingleton<ITenantResolver, ClaimTenantResolver>();
            context.Services.AddSingleton<ITenantResolver, BaggageTenantResolver>();
            context.AddMiddleware<TenantResolutionMiddleware>(PipelineStage.Tenant);
        }

        // 分片能力被选中时，从租户属性推出分片；应用自己的分片 Provider 顶替本包时这里不注册
        if (context.Node.IsSelectedFor(MultiTenancyCapabilities.Sharding))
        {
            context.Services.TryAddSingleton<ITenantShardResolver, TenantStoreShardResolver>();
        }

        // 管道外的作用域经它显式绑定分片（ADR-0057）；没有分片解析器时按租户绑定成功且不绑定
        context.Services.TryAddScoped(static sp => new TenantShardScope(sp.GetService<ITenantShardResolver>()));
    }
}
