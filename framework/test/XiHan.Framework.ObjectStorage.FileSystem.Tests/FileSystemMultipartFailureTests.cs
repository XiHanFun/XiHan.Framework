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
/// 读不了清单按存储不可用返回；完成之后清理分片失败不改变已经落成的结果；过期的上传删不掉也当作不存在；过期清理跳过删不掉的目录，不影响发起新上传与启动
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

    [Theory]
    [InlineData("manifest.json")]
    [InlineData("*.part")]
    [InlineData("*~xihan-tmp-*")]
    public async Task PeriodicCleanup_SkipsTheUploadItCannotRemove(string held)
    {
        SkipWhenPermissionsDoNotApply();
        var logs = new LogCapture();
        var store = Store(logs);
        var stuck = await ExpiredUploadsAsync(store);
        using (Undeletable(stuck, held))
        {
            // 到了清理周期：删不掉的那个只记警告，其余的照样清掉，这次发起不受影响
            var started = (await store.StartAsync(_container, new BlobKey("new"), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();

            Assert.Equal(new[] { Path.GetFileName(stuck), started.UploadId }.Order(StringComparer.Ordinal), UploadIds());
            var warning = Assert.Single(logs.Entries, static entry => entry.Level == LogLevel.Warning);
            Assert.Contains(Path.GetFileName(stuck), warning.Message, StringComparison.Ordinal);
            Assert.NotNull(warning.Exception);
        }

        // 能删了：下一个清理周期删掉。清单已经没了的按目录的修改时间判断，那是真实时钟的时刻，改成过期的
        Directory.SetLastWriteTimeUtc(stuck, _clock.GetUtcNow().UtcDateTime.AddDays(-30));
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.True((await store.StartAsync(_container, new BlobKey("later"), BlobPutOptions.Default, CancellationToken.None)).IsSuccess);
        Assert.False(Directory.Exists(stuck));
    }

    [Theory]
    [InlineData("manifest.json")]
    [InlineData("*.part")]
    [InlineData("*~xihan-tmp-*")]
    public async Task Startup_SkipsTheExpiredUploadItCannotRemove(string held)
    {
        SkipWhenPermissionsDoNotApply();
        var stuck = await ExpiredUploadsAsync(Store(NullLoggerFactory.Instance));
        using (Undeletable(stuck, held))
        {
            var logs = new LogCapture();
            var store = Store(logs);
            await store.InitializeAsync(CancellationToken.None);

            // 其余的照样清掉；删不掉的留着，剩下的分片计入用量
            Assert.Equal([Path.GetFileName(stuck)], UploadIds());
            Assert.Equal(Directory.GetFiles(stuck, "*.part").Sum(static file => new FileInfo(file).Length), store.UsedBytes);
            var warning = Assert.Single(logs.Entries, static entry => entry.Level == LogLevel.Warning);
            Assert.Contains(Path.GetFileName(stuck), warning.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PeriodicCleanup_SkipsTheUploadWhoseManifestCannotBeRead()
    {
        SkipWhenPermissionsDoNotApply();
        var logs = new LogCapture();
        var store = Store(logs);
        var stuck = await ExpiredUploadsAsync(store);
        using (Unreadable(Path.Combine(stuck, "manifest.json")))
        {
            // 说不清它过没过期：留着，其余的照样清掉
            var started = (await store.StartAsync(_container, new BlobKey("new"), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();

            Assert.Equal(new[] { Path.GetFileName(stuck), started.UploadId }.Order(StringComparer.Ordinal), UploadIds());
            Assert.Single(logs.Entries, static entry => entry.Level == LogLevel.Warning);
        }
    }

    [Fact]
    public async Task PeriodicCleanup_SkipsTheContainerItCannotList()
    {
        SkipWhenPermissionsDoNotApply();
        var logs = new LogCapture();
        var store = Store(logs);
        await ExpiredUploadsAsync(store);
        using (Unreadable(Path.Combine(_root.Path, "uploads", "uploads")))
        {
            // 列不出别的容器的上传，不影响在这个容器里发起
            Assert.True((await store.StartAsync(new ContainerName("other"), new BlobKey("new"), BlobPutOptions.Default, CancellationToken.None)).IsSuccess);
            Assert.Single(logs.Entries, static entry => entry.Level == LogLevel.Warning);
        }

        Assert.Equal(3, UploadIds().Count());
    }

    [Fact]
    public async Task Startup_SkipsTheUploadItCannotList()
    {
        SkipWhenPermissionsDoNotApply();
        var first = Store(NullLoggerFactory.Instance);
        var stuck = await ExpiredUploadsAsync(first);
        Assert.True((await first.PutAsync(_container, new BlobKey("object"), new MemoryStream(new byte[5]), BlobPutOptions.Default, CancellationToken.None)).IsSuccess);
        using (Unreadable(stuck))
        {
            var logs = new LogCapture();
            var store = Store(logs);
            await store.InitializeAsync(CancellationToken.None);

            // 列不出的那个不计入用量，对象照常计入
            Assert.Equal([Path.GetFileName(stuck)], UploadIds());
            Assert.Equal(5, store.UsedBytes);
            Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(Path.GetFileName(stuck), StringComparison.Ordinal));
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
    /// 特权进程不受文件权限约束，造不出删不掉、读不了的文件：跳过
    /// </summary>
    private static void SkipWhenPermissionsDoNotApply()
        => Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "A privileged process is not bound by file permissions.");

    /// <summary>
    /// 发起三个上传，各传一片、留一个临时文件，再让它们全部过期
    /// </summary>
    /// <param name="store">存储</param>
    /// <returns>列目录时排在最前面的那个上传目录：它删不掉时，后面的还没轮到</returns>
    private async Task<string> ExpiredUploadsAsync(FileSystemBlobStore store)
    {
        for (var index = 0; index < 3; index++)
        {
            var upload = (await store.StartAsync(_container, new BlobKey("expired-" + index), BlobPutOptions.Default, CancellationToken.None)).ValueOrThrow();
            Assert.True((await store.UploadPartAsync(upload, 1, new MemoryStream(new byte[16]), CancellationToken.None)).IsSuccess);
            await File.WriteAllBytesAsync(Path.Combine(_root.Path, "uploads", "uploads", upload.UploadId, "00002" + FileSystemBlobStore.TemporaryMarker + Guid.NewGuid().ToString("N")), new byte[8]);
        }

        _clock.Advance(TimeSpan.FromDays(30));
        return Directory.EnumerateDirectories(Path.Combine(_root.Path, "uploads", "uploads")).First();
    }

    /// <summary>
    /// 容器里还在的上传目录名，按序数排序
    /// </summary>
    /// <returns>上传标识</returns>
    private IEnumerable<string> UploadIds()
        => Directory.GetDirectories(Path.Combine(_root.Path, "uploads", "uploads")).Select(static directory => Path.GetFileName(directory)).Order(StringComparer.Ordinal);

    /// <summary>
    /// 让一个上传目录删不掉
    /// </summary>
    /// <param name="directory">上传目录</param>
    /// <param name="held">Windows 上被别的程序占用的文件；其他平台上占用不妨碍删除，改为去掉目录的写权限</param>
    /// <returns>释放时恢复成能删</returns>
    private static IDisposable Undeletable(string directory, string held)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(Assert.Single(Directory.GetFiles(directory, held)), FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        var mode = File.GetUnixFileMode(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(directory, mode);
            }
        });
    }

    /// <summary>
    /// 让当前用户读不了一个文件，或列不出一个目录
    /// </summary>
    /// <param name="path">文件或目录的路径</param>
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
    /// <param name="path">文件或目录的路径；对目录来说读取就是列出内容</param>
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
