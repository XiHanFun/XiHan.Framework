// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 一个声明了二次验证的操作
/// </summary>
/// <remarks>
/// <c>ledgers.export</c> 要求最近 300 秒内认证过，不带权限码（判定不依赖授予）
/// </remarks>
internal sealed class StepUpFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.test.step-up",
        Package = "XiHan.Framework.Protocols.Http.Tests",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version), new CapabilityRequirement("security.authorization", 1)],
        Entry = typeof(StepUpFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
        => context.AddOperation<OrdersOperation, OrderRequest, OrderReply>(new OperationContract("ledgers.export") { Expose = Expose.Http, StepUpMaxAge = 300 }, OrdersJsonContext.Default.OrderRequest, OrdersJsonContext.Default.OrderReply);
}
