// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 只实现同步释放的特性
/// </summary>
/// <param name="manifest">特性清单</param>
/// <param name="log">事件日志，每个事件写一行 <c>configure:</c> 或 <c>dispose:</c> 加清单 ID</param>
internal sealed class DisposableFeature(Manifest manifest, List<string> log) : IFeature, IDisposable
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = manifest;

    /// <inheritdoc />
    public void Configure(FeatureContext context) => log.Add($"configure:{Manifest.Id}");

    /// <inheritdoc />
    public void Dispose() => log.Add($"dispose:{Manifest.Id}");
}
