// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.AI.Abstractions.Tests.Fixtures;

/// <summary>
/// 登记四个回显操作
/// </summary>
/// <remarks>
/// <c>echoes.create</c>（AI + HTTP，带 Schema）、<c>echoes.rename</c>（AI，无 Schema）、<c>echoes.secret</c>（只 HTTP）、<c>echoes.audit</c>（Internal）
/// </remarks>
internal sealed class EchoFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.test.echoes",
        Package = "XiHan.Framework.AI.Abstractions.Tests",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(EchoFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        Add(context, new OperationContract("echoes.create") { Expose = Expose.Ai | Expose.Http }, new OperationSchema(EchoOperation.RequestSchema, EchoOperation.ResponseSchema));
        Add(context, new OperationContract("echoes.rename") { Expose = Expose.Ai });
        Add(context, new OperationContract("echoes.secret") { Expose = Expose.Http });
        Add(context, new OperationContract("echoes.audit") { Stability = Stability.Internal, Expose = Expose.All });
    }

    /// <summary>
    /// 登记一个回显操作
    /// </summary>
    private static void Add(FeatureContext context, OperationContract contract, OperationSchema? schema = null)
        => context.AddOperation<EchoOperation, EchoRequest, EchoResponse>(contract, EchoJsonContext.Default.EchoRequest, EchoJsonContext.Default.EchoResponse, schema);
}
