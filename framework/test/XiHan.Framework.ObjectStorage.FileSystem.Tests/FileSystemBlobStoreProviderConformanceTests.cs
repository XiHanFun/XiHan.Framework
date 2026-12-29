// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Stores;
using XiHan.Framework.ObjectStorage.Conformance;

namespace XiHan.Framework.ObjectStorage.FileSystem.Tests;

/// <summary>
/// 让 <see cref="FileSystemBlobStoreProvider"/> 跑完整套 <see cref="BlobStoreProviderConformance"/> 用例
/// </summary>
/// <remarks>
/// 两组设置各用临时根目录下的一个子目录
/// </remarks>
public sealed class FileSystemBlobStoreProviderConformanceTests : BlobStoreProviderConformance, IDisposable
{
    /// <summary>
    /// 本用例的临时根目录
    /// </summary>
    private readonly TemporaryRoot _root = new();

    /// <inheritdoc />
    protected override IBlobStoreProvider CreateProvider() => new FileSystemBlobStoreProvider(TimeProvider.System, NullLoggerFactory.Instance);

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string> ValidSettings() => new Dictionary<string, string> { ["RootPath"] = Path.Combine(_root.Path, "a") };

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string> OtherValidSettings() => new Dictionary<string, string> { ["rootpath"] = Path.Combine(_root.Path, "b"), ["MaxBlobBytes"] = "1048576" };

    /// <inheritdoc />
    public void Dispose() => _root.Dispose();
}
