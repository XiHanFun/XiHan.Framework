// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.AI.OpenAI.Tests.Fixtures;

/// <summary>
/// 一个暴露给 AI 的回显操作 <c>echoes.create</c>
/// </summary>
internal sealed class EchoFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.test.echoes",
        Package = "XiHan.Framework.AI.OpenAI.Tests",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(EchoFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
        => context.AddOperation<EchoOperation, EchoRequest, EchoResponse>(
            new OperationContract("echoes.create") { Expose = Expose.Ai },
            EchoJsonContext.Default.EchoRequest,
            EchoJsonContext.Default.EchoResponse,
            new OperationSchema("""{"type":"object","properties":{"text":{"type":"string"},"repeat":{"type":"integer"}},"required":["text"]}""", """{"type":"object","properties":{"echo":{"type":"string"}}}"""));
}
