// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Hosting.AspNetCore.Blobs;

/// <summary>
/// 宿主代收发的预签名地址（能力 <c>objectstorage.presign@1</c>）
/// </summary>
/// <remarks>
/// 给没有原生签名的对象存储（文件系统）装上 <see cref="HostedBlobUrlSigner"/>，地址由应用在路由阶段 <c>MapXiHanBlobs()</c> 映射的端点收发。缺省存储本身能签名（S3）时不要装：两个 Provider 都提供同一能力，按显式 Provider 的选择规则只有一个生效。以文件系统为缺省存储、另装 S3 只用它的命名实例时，要缺省的预签名就装本特性并把 <c>objectstorage.presign</c> 指定给它（S3 与本特性都是显式 Provider；缺省的三个对象存储契约必须同一存储，ADR-0075、ADR-0082）；不用预签名不必装
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class HostedBlobUrlFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.hosting.blob-urls",
        Package = "XiHan.Framework.Hosting.AspNetCore",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(ObjectStorageCapabilities.Presign, ObjectStorageCapabilities.Version)],
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(ObjectStorageCapabilities.Blob, ObjectStorageCapabilities.Version),
        ],
        Contributes = new Contributions { Config = new ConfigContribution(HostedBlobUrlOptions.ConfigurationSection) },
        Entry = typeof(HostedBlobUrlFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 登记文案、选项与签名器；端点收发时总要用签名器
        context.Services.AddMessageCatalog(ObjectStorageMessages.Catalog);
        context.Services.AddSingleton(HostedBlobUrlOptions.FromConfiguration(context.Configuration));
        context.Services.TryAddSingleton<HostedBlobUrlSigner>();
        // 预签名能力由本特性提供时才登记成对外的 IBlobUrlSigner，选了别的提供者就让位
        if (context.Node.IsSelectedFor(ObjectStorageCapabilities.Presign))
        {
            context.Services.TryAddSingleton<IBlobUrlSigner>(static sp => sp.GetRequiredService<HostedBlobUrlSigner>());
        }
    }
}
