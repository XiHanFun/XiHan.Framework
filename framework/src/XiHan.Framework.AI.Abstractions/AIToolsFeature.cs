// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.AI.Abstractions.Tools;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.AI.Abstractions;

/// <summary>
/// 工具目录特性（<c>role: default</c>）
/// </summary>
/// <remarks>
/// 提供 <c>ai.tools@1</c>——进程内、零外部依赖；启动时构建目录，工具名不合法或重复即启动失败；同时解析提示增强器，校验知识库配置引用的提示词
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class AIToolsFeature : IHostedFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.ai.tools",
        Package = "XiHan.Framework.AI.Abstractions",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Role = ManifestRole.Default,
        Provides = [new CapabilityDeclaration(AICapabilities.Tools, AICapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions { Config = new ConfigContribution(AIOptions.ConfigurationSection) },
        Entry = typeof(AIToolsFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.AddAI(context.Configuration);
    }

    /// <inheritdoc />
    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        // 启动即构建：工具名问题在启动时暴露，而不是第一次聊天时
        services.GetRequiredService<IAIToolCatalog>();
        // 提示增强器创建时校验配置引用的提示词：找不到或渲染不了在启动时失败，而不是第一次检索增强时
        services.GetRequiredService<IRagPromptAugmenter>();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
