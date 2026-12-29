// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Logging;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Listing;
using XiHan.Framework.Testing;

namespace XiHan.Framework.ObjectStorage.FileSystem.Tests;

/// <summary>
/// IO 失败的错误（RFC-0012、ADR-0115）
/// </summary>
/// <remarks>
/// IO 异常的消息常带服务器上的完整路径：错误里的 <c>reason</c> 只写异常类型，完整异常进日志
/// </remarks>
public sealed class FileSystemBlobStoreErrorTests : IDisposable
{
    /// <summary>
    /// 存储根目录
    /// </summary>
    private readonly TemporaryRoot _root = new();

    /// <summary>
    /// 为直接提交预留的字节数
    /// </summary>
    private long _reserved;

    /// <inheritdoc />
    public void Dispose() => _root.Dispose();

    [Fact]
    public async Task IoFailure_ReportsOnlyTheExceptionType_AndLogsTheFullException()
    {
        // 容器目录的位置上是一个文件：写入时建目录必然失败，异常消息里带完整路径
        await File.WriteAllTextAsync(Path.Combine(_root.Path, "docs"), "not a directory");
        var logs = new LogCapture();
        var store = await FileSystemBlobStore.CreateAsync(new FileSystemObjectStorageOptions { RootPath = _root.Path }, TimeProvider.System, logs, CancellationToken.None);

        var failed = await store.PutAsync(new ContainerName("docs"), new BlobKey("a.txt"), Encoding.UTF8.GetBytes("hello"), BlobPutOptions.Default, CancellationToken.None);

        var logged = Assert.Single(logs.Entries, static entry => entry.Category == typeof(FileSystemBlobStore).FullName);
        Assert.Equal(LogLevel.Warning, logged.Level);
        Assert.NotNull(logged.Exception);
        Assert.NotNull(failed.Error);
        Assert.Equal(ObjectStorageErrors.StoreUnavailable, failed.Error.Code);
        Assert.Equal(logged.Exception.GetType().FullName, failed.Error.Details?["reason"]);
        Assert.DoesNotContain(_root.Path, failed.Error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("{\"length\":")]
    [InlineData("")]
    [InlineData("[1]")]
    public async Task DamagedMetadata_IsRebuiltFromTheFile_AndLogged(string text)
    {
        var logs = new LogCapture();
        var store = await FileSystemBlobStore.CreateAsync(new FileSystemObjectStorageOptions { RootPath = _root.Path }, TimeProvider.System, logs, CancellationToken.None);
        var container = new ContainerName("docs");
        Assert.True((await store.PutAsync(container, new BlobKey("a.txt"), Encoding.UTF8.GetBytes("hello"), new BlobPutOptions { ContentType = "text/plain" }, CancellationToken.None)).IsSuccess);
        await File.WriteAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(_root.Path, "docs", "meta"))), text);

        // 元数据坏了而内容还在：与没有元数据一样按文件信息补，读得出来也列得出来
        var head = (await store.HeadAsync(container, new BlobKey("a.txt"), CancellationToken.None)).ValueOrThrow();
        Assert.Equal((5L, BlobPutOptions.DefaultContentType), (head.Length, head.ContentType));
        Assert.Contains("'docs/a.txt'", Assert.Single(logs.Entries, static entry => entry.Level == LogLevel.Warning).Message, StringComparison.Ordinal);
        Assert.Equal("a.txt", Assert.Single((await store.ListAsync(container, BlobQuery.All, CancellationToken.None)).ValueOrThrow().Items).Key.Value);
    }

    [Fact]
    public async Task FailedWriteWithoutOverwrite_LeavesNoEmptyBlob()
    {
        var store = await FileSystemBlobStore.CreateAsync(new FileSystemObjectStorageOptions { RootPath = _root.Path }, TimeProvider.System, new LogCapture(), CancellationToken.None);
        var (container, key) = (new ContainerName("docs"), new BlobKey("a.txt"));

        // 占住位之后换不上内容：临时文件不见了
        var missing = store.TemporaryDataPath(container, key);
        Assert.True(store.TryReserve(5, ref _reserved));
        await Assert.ThrowsAnyAsync<IOException>(async () => await store.CommitAsync(container, key, missing, 5, "etag", "text/plain", new Dictionary<string, string>(), overwrite: false, CancellationToken.None));

        Assert.Equal(ObjectStorageErrors.BlobNotFound, (await store.HeadAsync(container, key, CancellationToken.None)).Error?.Code);
        Assert.True((await store.PutAsync(container, key, Encoding.UTF8.GetBytes("hello"), new BlobPutOptions { Overwrite = false }, CancellationToken.None)).IsSuccess);
    }
}
