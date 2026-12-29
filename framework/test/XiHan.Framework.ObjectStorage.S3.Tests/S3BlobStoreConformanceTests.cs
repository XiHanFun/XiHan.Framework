// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Amazon.S3.Model;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Conformance;

namespace XiHan.Framework.ObjectStorage.S3.Tests;

/// <summary>
/// 让 <see cref="S3BlobStore"/> 对真实的 S3 兼容服务跑完整套 <see cref="BlobStoreConformance"/> 用例
/// </summary>
/// <remarks>
/// 未设置 <c>XIHAN_TEST_S3</c> 时跳过
/// </remarks>
public sealed class S3BlobStoreConformanceTests : BlobStoreConformance
{
    /// <inheritdoc />
    protected override ValueTask<IBlobStore> CreateStoreAsync() => ValueTask.FromResult<IBlobStore>(S3TestServer.CreateStore(Container.Value));

    /// <inheritdoc />
    /// <remarks>
    /// 经共享客户端直接写对象（与条件写入探测写探测键的方式相同）
    /// </remarks>
    protected override async Task PlantOutsideContractAsync(ContainerName container, string key, byte[] content)
    {
        using var body = new MemoryStream(content, writable: false);
        await S3TestServer.Client().PutObjectAsync(new PutObjectRequest { BucketName = container.Value, Key = key, InputStream = body });
    }
}
