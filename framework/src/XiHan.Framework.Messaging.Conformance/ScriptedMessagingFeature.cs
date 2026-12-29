// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Messaging.Conformance;

/// <summary>
/// 提供 <c>messaging.queue@1</c> 的脚本代理特性，供发件箱套件装配发件箱特性
/// </summary>
/// <remarks>
/// 发件箱特性依赖一个消息 Provider；套件只看发件箱自己的行为（健康项数积压），代理逐项成功、不消费，不引入别的 Provider 包
/// </remarks>
internal sealed class ScriptedMessagingFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.messaging.conformance",
        Package = "XiHan.Framework.Messaging.Conformance",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(MessagingCapabilities.Queue, MessagingCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(ScriptedMessagingFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.TryAddSingleton<IMessageBroker>(new ScriptedOutboxBroker(static (_, envelopes) => ScriptedOutboxBroker.Succeeded(envelopes)));
        MessagingRegistration.Configure(context);
    }
}
