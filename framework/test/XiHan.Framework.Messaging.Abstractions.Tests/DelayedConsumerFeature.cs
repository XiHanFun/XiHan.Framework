// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.Abstractions.Tests;

/// <summary>
/// 在清单里依赖 <c>messaging.delayed@1</c> 的特性
/// </summary>
/// <remarks>
/// 装配的 Provider 不提供延迟投递时能力解析失败，宿主启动失败（ADR-0366）
/// </remarks>
internal sealed class DelayedConsumerFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = TestManifests.Create("xihan.test.delayed-consumer", requires: ["kernel.hosting@1", "messaging.delayed@1"]);

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
    }
}
