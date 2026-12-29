// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Messaging.InMemory;

/// <summary>
/// 内存消息的能力包入口
/// </summary>
/// <remarks>
/// 默认提供 <c>messaging.queue@1</c> 与 <c>messaging.delayed@1</c>（<see cref="InMemoryMessageScheduler"/>，ADR-0366）；启动时消费全部订阅主题，停止时等待进行中的投递结束
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class InMemoryMessagingFeature : IHostedFeature
{
    /// <summary>
    /// 健康项名：每主题的有界队列是否都还有余量
    /// </summary>
    public const string HealthName = "messaging.inmemory.capacity";

    /// <summary>
    /// 启动后取得的运行时
    /// </summary>
    /// <remarks>
    /// 停止时用它结束消费
    /// </remarks>
    private MessagingRuntime? _runtime;

    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.messaging.inmemory",
        Package = "XiHan.Framework.Messaging.InMemory",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Default,
        Provides = [new CapabilityDeclaration(MessagingCapabilities.Queue, MessagingCapabilities.Version), new CapabilityDeclaration(MessagingCapabilities.Delayed, MessagingCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions
        {
            Config = new ConfigContribution("XiHan:Messaging"),
            Health = [HealthName],
        },
        Entry = typeof(InMemoryMessagingFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 本子系统错误码的多语言目录；同名目录只注册一次，多个 Provider 同时装配也不重复
        context.Services.AddMessageCatalog(MessagingMessages.Catalog);
        context.Services.AddSingleton(InMemoryMessagingOptions.FromConfiguration(context.Configuration));
        context.Services.AddSingleton<InMemoryMessageBroker>();
        context.Services.TryAddSingleton<IMessageBroker>(static sp => sp.GetRequiredService<InMemoryMessageBroker>());
        // 代理自己就是健康项的贡献者：它持有各主题的队列，直接看排队条数
        context.Services.AddSingleton<IHealthContributor>(static sp => sp.GetRequiredService<InMemoryMessageBroker>());
        // 延迟投递：排期到期后交给同一个代理发布；先于公共装配注册，公共装配据此登记排期入口
        context.Services.AddSingleton<InMemoryMessageScheduler>();
        context.Services.TryAddSingleton<IDelayedMessageBroker>(static sp => sp.GetRequiredService<InMemoryMessageScheduler>());
        MessagingRegistration.Configure(context);
    }

    /// <inheritdoc />
    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        _runtime = services.GetRequiredService<MessagingRuntime>();
        await _runtime.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 没有启动过就没有运行时，不用停
        if (_runtime is not null)
        {
            await _runtime.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
