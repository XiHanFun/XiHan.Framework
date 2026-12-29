// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.Abstractions.Tests;

/// <summary>
/// 只提供 <c>messaging.queue@1</c>、不提供延迟投递的消息 Provider
/// </summary>
/// <remarks>
/// 代理每条都成功、不消费；用来核对没有延迟投递时容器里没有排期入口、依赖它的特性启动失败（ADR-0366）
/// </remarks>
internal sealed class QueueOnlyMessagingFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = TestManifests.Create("xihan.test.queue-only", provides: ["messaging.queue@1"], requires: ["kernel.hosting@1"], kind: ManifestKind.Provider);

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.AddSingleton<IMessageBroker>(new FixedOutcomeBroker(Result.Success()));
        MessagingRegistration.Configure(context);
    }
}
