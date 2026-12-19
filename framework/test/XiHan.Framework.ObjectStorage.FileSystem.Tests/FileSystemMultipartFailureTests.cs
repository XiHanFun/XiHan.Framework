// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Testing;

namespace XiHan.Framework.ObjectStorage.FileSystem.Tests;

/// <summary>
/// 分片上传碰上文件权限或占用问题
/// </summary>
/// <remarks>
/// 读不了清单按存储不可用返回；完成之后清理分片失败不改变已经落成的结果；过期的上传删不掉也当作不存在
/// </remarks>
public sealed class FileSystemMultipartFailureTests : IDisposable
{
    /// <summary>
    /// 容器
    /// </summary>
    private static readonly ContainerName _container = new("uploads");

    /// <summary>
    /// 本用例的临时根目录
    /// </summary>
    private readonly TemporaryRoot _root = new();

    /// <summary>
    /// 可以拨动的时钟
    /// </summary>
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero));

    /// <inheritdoc />
    public void Dispose() => _root.Dispose();

    [Fact]
    public async Task UnreadableManifest_IsUnavailable_OnEveryCall()
    {
        // 特权进程不受文件权限约束，造不出读不了的文件
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "A privileged process can read every file.");
        var store = Store(NullLoggerFactory.Instance);
        var upload = (await store.StartAsync(_container, new BlobKey("a"), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();
        var part = (await store.UploadPartAsync(upload, 1, new MemoryStream(new byte[16]), CancellationToken.None)).ValueOrThrow();
        using (Unreadable(Path.Combine(_root.Path, "uploads", "uploads", upload.UploadId, "manifest.json")))
        {
            Assert.Equal(ObjectStorageErrors.StoreUnavailable, (await store.UploadPartAsync(upload, 2, new MemoryStream(new byte[16]), CancellationToken.None)).Error?.Code);
            Assert.Equal(ObjectStorageErrors.StoreUnavailable, (await store.ListPartsAsync(upload, CancellationToken.None)).Error?.Code);
            Assert.Equal(ObjectStorageErrors.StoreUnavailable, (await store.CompleteAsync(upload, [part], CancellationToken.None)).Error?.Code);
            Assert.Equal(ObjectStorageErrors.StoreUnavailable, Assert.Single(await store.AbortAsync([upload], CancellationToken.None)).Error?.Code);
        }

        // 权限恢复之后上传还在，照常完成
        Assert.True((await store.CompleteAsync(upload, [part], CancellationToken.None)).IsSuccess);
    }

    [Fact]
    public async Task CompletedUpload_StaysCompleted_WhenItsPartsCannotBeRemoved()
    {
        var logs = new LogCapture();
        var store = Store(logs);
        var upload = (await store.StartAsync(_container, new BlobKey("a"), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();
        var part = (await store.UploadPartAsync(upload, 1, new MemoryStream(new byte[16]), CancellationToken.None)).ValueOrThrow();

        // 别的程序正读着分片：Windows 上删不掉它，其他平台照样删掉
        var staged = Assert.Single(Directory.GetFiles(Path.Combine(_root.Path, "uploads", "uploads", upload.UploadId), "*.part"));
        await using (new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(16, (await store.CompleteAsync(upload, [part], CancellationToken.None)).ValueOrThrow().Length);
        }

        Assert.True((await store.HeadAsync(_container, new BlobKey("a"), CancellationToken.None)).IsSuccess);
        // 没删掉的留下一条日志，到期清理时删掉
        Assert.Equal(OperatingSystem.IsWindows() ? 1 : 0, logs.Entries.Count(static entry => entry.Level == LogLevel.Warning));
        _clock.Advance(TimeSpan.FromDays(30));
        Assert.True((await store.StartAsync(_container, new BlobKey("b"), BlobPutOptions.Default, CancellationToken.None)).IsSuccess);
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public async Task ExpiredUpload_IsGone_EvenWhenItCannotBeRemoved()
    {
        var store = Store(NullLoggerFactory.Instance);
        var upload = (await store.StartAsync(_container, new BlobKey("a"), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();
        var manifest = Path.Combine(_root.Path, "uploads", "uploads", upload.UploadId, "manifest.json");
        File.SetAttributes(manifest, FileAttributes.ReadOnly);
        _clock.Advance(TimeSpan.FromDays(30));

        Assert.Equal(ObjectStorageErrors.UploadNotFound, (await store.ListPartsAsync(upload, CancellationToken.None)).Error?.Code);

        // 让临时根目录能删干净
        if (File.Exists(manifest))
        {
            File.SetAttributes(manifest, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task VeryLongExpiry_KeepsUploads()
    {
        var store = new FileSystemBlobStore(new FileSystemObjectStorageOptions { RootPath = _root.Path, MultipartExpiry = TimeSpan.MaxValue }, _clock, NullLoggerFactory.Instance);
        var upload = (await store.StartAsync(_container, new BlobKey("a"), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();
        _clock.Advance(TimeSpan.FromDays(3650));

        Assert.True((await store.ListPartsAsync(upload, CancellationToken.None)).IsSuccess);
    }

    [Theory]
    [InlineData("1E300")]
    [InlineData("1E-300")]
    [InlineData("NaN")]
    [InlineData("-1")]
    public void ExpiryHours_OutOfRange_AreRejectedWithTheirKey(string hours)
    {
        var thrown = Assert.Throws<ArgumentException>(() => FileSystemObjectStorageOptions.FromSettings(new Dictionary<string, string> { ["RootPath"] = _root.Path, ["MultipartExpiryHours"] = hours }));

        Assert.Contains("MultipartExpiryHours", thrown.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 保留期为一天的存储
    /// </summary>
    /// <param name="logs">日志</param>
    /// <returns>根目录在临时目录里的存储</returns>
    private FileSystemBlobStore Store(ILoggerFactory logs)
        => new(new FileSystemObjectStorageOptions { RootPath = _root.Path, MultipartExpiry = TimeSpan.FromHours(24) }, _clock, logs);

    /// <summary>
    /// 让当前用户读不了一个文件
    /// </summary>
    /// <param name="path">文件路径</param>
    /// <returns>释放时恢复原来的权限</returns>
    private static Restore Unreadable(string path)
    {
        // Windows 上加一条拒绝读取的规则，其他平台去掉全部权限位
        if (OperatingSystem.IsWindows())
        {
            DenyRead(path, true);
            return new Restore(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    DenyRead(path, false);
                }
            });
        }

        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, mode);
            }
        });
    }

    /// <summary>
    /// 加上或去掉拒绝当前用户读取的规则
    /// </summary>
    /// <param name="path">文件路径</param>
    /// <param name="deny">加上为真，去掉为假</param>
    [SupportedOSPlatform("windows")]
    private static void DenyRead(string path, bool deny)
    {
        var file = new FileInfo(path);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        var security = file.GetAccessControl();
        if (deny)
        {
            security.AddAccessRule(rule);
        }
        else
        {
            security.RemoveAccessRule(rule);
        }

        file.SetAccessControl(security);
    }

    /// <summary>
    /// 释放时执行一个动作
    /// </summary>
    /// <param name="action">要执行的动作</param>
    private sealed class Restore(Action action) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose() => action();
    }
}
