// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 登记确认支付操作的测试特性
/// </summary>
internal sealed class PaymentsFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.test.payments",
        Package = "XiHan.Framework.Protocols.Webhooks.Tests",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(PaymentsFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
        => context.AddOperation<ConfirmPaymentOperation, ConfirmPayment, PaymentConfirmed>(
            new OperationContract(ConfirmPaymentOperation.Id) { Expose = Expose.None },
            PaymentsJsonContext.Default.ConfirmPayment,
            PaymentsJsonContext.Default.PaymentConfirmed);
}
