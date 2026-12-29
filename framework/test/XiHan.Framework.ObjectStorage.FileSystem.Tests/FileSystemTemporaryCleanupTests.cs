// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Testing;

namespace XiHan.Framework.ObjectStorage.FileSystem.Tests;

/// <summary>
/// 写入没有成功、临时文件又删不掉
/// </summary>
/// <remarks>
/// 调用方拿到的仍是写入本来的错误，临时文件记一条警告后留给下次启动清理
/// </remarks>
public sealed class FileSystemTemporaryCleanupTests : IDisposable
{
    /// <summary>
    /// 容器
    /// </summary>
    private static readonly ContainerName _container = new("docs");

    /// <summary>
    /// 不许覆盖的写入选项
    /// </summary>
    private static readonly BlobPutOptions _createOnly = new() { Overwrite = false };

    /// <summary>
    /// 本用例的临时根目录
    /// </summary>
    private readonly TemporaryRoot _root = new();

    /// <summary>
    /// 存储记下的日志
    /// </summary>
    private readonly LogCapture _logs = new();

    /// <summary>
    /// 取时刻时可以插入动作的时钟
    /// </summary>
    private readonly CallbackClock _clock = new(DateTimeOffset.UtcNow);

    /// <summary>
    /// 用例结束时恢复成能删
    /// </summary>
    private IDisposable? _restore;

    /// <inheritdoc />
    public void Dispose()
    {
        _restore?.Dispose();
        _root.Dispose();
    }

    [Fact]
    public async Task Put_OverTheQuota_ReportsTheQuota_AndTheRestOfTheBatchIsStillWritten()
    {
        FilePermissions.SkipWhenNotEnforced();
        var store = Store();

        var results = await store.PutAsync(
            _container,
            [
                new BlobUpload(new BlobKey("big/a"), new SecondReadStream(128 * 1024, HoldTemporary), BlobPutOptions.Default),
                new BlobUpload(new BlobKey("small/b"), new MemoryStream(new byte[5]), BlobPutOptions.Default),
            ],
            CancellationToken.None);

        Assert.Equal(ObjectStorageErrors.QuotaExceeded, results[0].Error?.Code);
        Assert.True(results[1].IsSuccess);
        await AssertLeftUntilTheNextStartupAsync(store, usedBytes: 5);
    }

    [Fact]
    public async Task Put_Cancelled_ThrowsTheCancellation()
    {
        FilePermissions.SkipWhenNotEnforced();
        var store = Store();
        using var cancellation = new CancellationTokenSource();
        var content = new SecondReadStream(80 * 1024, () =>
        {
            HoldTemporary();
            cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.PutAsync(_container, new BlobKey("a"), content, BlobPutOptions.Default, cancellation.Token));

        await AssertLeftUntilTheNextStartupAsync(store, usedBytes: 0);
    }

    [Fact]
    public async Task Put_WhenAnotherWriterCameFirst_ReportsTheConflict_EvenIfItsMetadataFileStays()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows permissions can allow creating a file but not deleting it.");
        var store = Store();
        // 查过不存在之后、提交之前，另一个写入方写好了同一个对象
        var content = new SecondReadStream(80 * 1024, () =>
        {
            File.WriteAllBytes(Path.Combine(_root.Path, "docs", "data", "a"), new byte[7]);
            _restore = OperatingSystem.IsWindows() ? FilePermissions.CreateOnly(Path.Combine(_root.Path, "docs", "meta")) : null;
        });

        var result = await store.PutAsync(_container, new BlobKey("a"), content, _createOnly, CancellationToken.None);

        Assert.Equal(ObjectStorageErrors.BlobExists, result.Error?.Code);
        await AssertLeftUntilTheNextStartupAsync(store, usedBytes: 0);
    }

    [Fact]
    public async Task UploadPart_OverTheQuota_ReportsTheQuota()
    {
        FilePermissions.SkipWhenNotEnforced();
        var store = Store();
        var upload = (await store.StartAsync(_container, new BlobKey("a"), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();

        var part = await store.UploadPartAsync(upload, 1, new SecondReadStream(128 * 1024, HoldTemporary), CancellationToken.None);

        Assert.Equal(ObjectStorageErrors.QuotaExceeded, part.Error?.Code);
        await AssertLeftUntilTheNextStartupAsync(store, usedBytes: 0);
    }

    [Fact]
    public async Task Complete_WhenAnotherWriterCameFirst_ReportsTheConflict_AndKeepsTheUpload()
    {
        FilePermissions.SkipWhenNotEnforced();
        var store = Store();
        var upload = (await store.StartAsync(_container, new BlobKey("a"), _createOnly, CancellationToken.None)).ValueOrThrow();
        var part = (await store.UploadPartAsync(upload, 1, new MemoryStream(new byte[16]), CancellationToken.None)).ValueOrThrow();
        // 拼好之后、提交取时刻的那一下，另一个写入方写好了同一个对象
        var data = Path.Combine(_root.Path, "docs", "data");
        _clock.OnRead = () =>
        {
            if (Temporaries().Any())
            {
                _clock.OnRead = null;
                File.WriteAllBytes(Path.Combine(data, "a"), new byte[7]);
                HoldTemporary();
            }
        };

        var completed = await store.CompleteAsync(upload, [part], CancellationToken.None);

        Assert.Equal(ObjectStorageErrors.BlobExists, completed.Error?.Code);
        Assert.Equal(part, Assert.Single((await store.ListPartsAsync(upload, CancellationToken.None)).ValueOrThrow()));
        await AssertLeftUntilTheNextStartupAsync(store, usedBytes: 16);
    }

    /// <summary>
    /// 断言临时文件记了一条警告、不计入用量，能删之后由下次启动清掉
    /// </summary>
    /// <param name="store">写入失败的存储</param>
    /// <param name="usedBytes">期望的已用字节</param>
    private async Task AssertLeftUntilTheNextStartupAsync(FileSystemBlobStore store, long usedBytes)
    {
        var left = Assert.Single(Temporaries());
        var warning = Assert.Single(_logs.Entries, static entry => entry.Level == LogLevel.Warning);
        Assert.Contains(Path.GetFileName(left), warning.Message, StringComparison.Ordinal);
        Assert.NotNull(warning.Exception);
        Assert.Equal(usedBytes, store.UsedBytes);

        _restore!.Dispose();
        await Store().InitializeAsync(CancellationToken.None);
        Assert.Empty(Temporaries());
    }

    /// <summary>
    /// 让正在写的那个临时文件删不掉
    /// </summary>
    private void HoldTemporary() => _restore = FilePermissions.Undeletable(Assert.Single(Temporaries()));

    /// <summary>
    /// 根目录下此刻的全部临时文件
    /// </summary>
    /// <returns>完整路径</returns>
    private IEnumerable<string> Temporaries() => Directory.EnumerateFiles(_root.Path, "*" + FileSystemBlobStore.TemporaryMarker + "*", SearchOption.AllDirectories);

    /// <summary>
    /// 单对象上限为 100 KiB 的存储
    /// </summary>
    /// <returns>根目录在临时目录里的存储</returns>
    private FileSystemBlobStore Store()
        => new(new FileSystemObjectStorageOptions { RootPath = _root.Path, MaxBlobBytes = 100 * 1024 }, _clock, _logs);

    /// <summary>
    /// 第二次读取之前执行一个动作的内容流
    /// </summary>
    /// <remarks>
    /// 写入方每次读 64 KiB：第二次读取时临时文件已经建出、写了第一段
    /// </remarks>
    /// <param name="length">内容的字节数，大于 64 KiB</param>
    /// <param name="onSecondRead">要执行的动作</param>
    private sealed class SecondReadStream(int length, Action onSecondRead) : MemoryStream(new byte[length])
    {
        /// <summary>
        /// 已经读过几次
        /// </summary>
        private int _reads;

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads == 2)
            {
                onSecondRead();
            }

            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
