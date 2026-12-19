// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.FileSystem;

/// <summary>
/// 文件系统的分片上传
/// </summary>
/// <remarks>
/// 每次上传一个目录 <c>&lt;container&gt;/uploads/&lt;上传标识&gt;/</c>，<c>manifest.json</c> 记完成后对象的键与写入选项，分片文件名带编号与内容的 SHA-256（<c>00001.&lt;etag&gt;.part</c>），同一编号再传先落新文件再删旧的，所以 ETag 与内容永远对得上。完成时按清单拼接成对象同目录的临时文件，经存储的提交路径原子替换并计入用量，然后删掉上传目录；单片与拼接后的对象都受单对象上限约束
/// 暂存有界（ADR-0184）：分片边写边预留、计入总配额；未完成的上传数不超过 <see cref="FileSystemObjectStorageOptions.MaxMultipartUploads"/>；过期的上传拒绝再传分片与完成，碰到即清掉，存储运行期间发起新上传时也按周期清理
/// </remarks>
/// <param name="store">所属的对象存储，完成时经它提交并共用配额计量</param>
/// <param name="options">存储选项：分片上传的名额、保留期与单对象上限</param>
/// <param name="clock">时钟，判定上传是否过期</param>
internal sealed class FileSystemMultipartUploads(FileSystemBlobStore store, FileSystemObjectStorageOptions options, TimeProvider clock)
{
    /// <summary>
    /// 运行期间清理过期上传的最长间隔
    /// </summary>
    private static readonly TimeSpan _maxSweepInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// 保护上传计数与清理时刻的锁
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 未完成的上传数
    /// </summary>
    private int _open;

    /// <summary>
    /// 下次清理过期上传的时刻
    /// </summary>
    private DateTimeOffset _nextSweep = DateTimeOffset.MinValue;

    /// <summary>
    /// 上传目录名
    /// </summary>
    private const string UploadsDirectory = "uploads";

    /// <summary>
    /// 清单文件名
    /// </summary>
    private const string ManifestFile = "manifest.json";

    /// <summary>
    /// 分片文件后缀
    /// </summary>
    private const string PartSuffix = ".part";

    /// <summary>
    /// 发起
    /// </summary>
    /// <remarks>
    /// 不覆盖且对象已存在即冲突；到了清理周期先清掉过期的上传，再占一个上传名额（满了返回 <see cref="ObjectStorageErrors.QuotaExceeded"/>），建上传目录并原子写入清单
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="putOptions">写入选项，记进清单，完成时按它落成对象</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>上传的句柄；已存在且不许覆盖、名额用完或 IO 失败时为错误</returns>
    public async ValueTask<Result<BlobMultipartUpload>> StartAsync(ContainerName container, BlobKey key, BlobPutOptions putOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(putOptions);
        // 是否占着名额还没交给清单：清单写成之前的任何失败都要把名额让出去
        var claimed = false;
        try
        {
            // 不许覆盖时先查一次，已存在就不必让客户端白传；完成时还会再判一次
            if (!putOptions.Overwrite && store.ReadMetadata(container, key).HasValue)
            {
                return FileSystemBlobStore.Exists(container, key);
            }

            // 顺带清掉过期的上传，让它们占着的名额先腾出来
            SweepIfDue(cancellationToken);
            lock (_gate)
            {
                // 名额在建目录之前占住：并发发起时合计也超不过上限
                if (_open >= options.MaxMultipartUploads)
                {
                    return Error.Unavailable(ObjectStorageErrors.QuotaExceeded, ObjectStorageMessages.UploadsExhausted, MessageArguments.Of(("limit", options.MaxMultipartUploads)));
                }

                _open++;
                claimed = true;
            }

            // 随机标识就是目录名，之后的调用凭它找回这个上传
            var uploadId = Guid.NewGuid().ToString("N");
            var directory = UploadPath(container, uploadId);
            Directory.CreateDirectory(directory);
            var manifest = new MultipartManifestDocument
            {
                Key = key.Value,
                ContentType = putOptions.ContentType,
                Metadata = new Dictionary<string, string>(putOptions.Metadata, StringComparer.Ordinal),
                Overwrite = putOptions.Overwrite,
                StartedAt = clock.GetUtcNow(),
            };
            // 清单先写临时文件再改名：清单在就说明上传完整建好了
            var path = Path.Combine(directory, ManifestFile);
            var temporary = path + FileSystemBlobStore.TemporaryMarker + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(manifest, FileSystemJsonContext.Default.MultipartManifestDocument), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
            // 清单已落盘：名额归这个上传，由放弃、完成或过期清理让出
            claimed = false;
            return Result.Success(new BlobMultipartUpload(container, key, uploadId) { Overwrite = putOptions.Overwrite });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 建目录或写清单失败：上传没有建出来，存储此刻不可用
            return store.Unavailable(exception);
        }
        finally
        {
            // 收尾：成功时标记已清，什么都不做
            if (claimed)
            {
                // 清单没写成：上传没有建出来，名额让出去
                ReleaseSlot();
            }
        }
    }

    /// <summary>
    /// 上传一片
    /// </summary>
    /// <remarks>
    /// 流式落临时文件并算 SHA-256，逐段预留配额（超过单对象上限或总配额即停），改名为带 ETag 的分片文件并计入用量，再删掉同编号的旧版本并扣减
    /// </remarks>
    /// <param name="upload">发起时得到的分片上传</param>
    /// <param name="partNumber">分片编号，越界是编程错误</param>
    /// <param name="content">分片内容流，从当前位置读到末尾，由调用方释放</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已存下的分片；上传不存在、超配额或 IO 失败时为错误</returns>
    public async ValueTask<Result<BlobPart>> UploadPartAsync(BlobMultipartUpload upload, int partNumber, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(content);
        BlobMultipart.ValidatePartNumber(partNumber);
        // 不存在、已完成、已放弃或已过期：都不能再传
        if (Open(upload, out var directory, out _) is { } refused)
        {
            return refused;
        }

        // 临时文件就放在上传目录里，上传被放弃时随目录一起删掉
        var temporary = Path.Combine(directory, partNumber.ToString("D5", CultureInfo.InvariantCulture) + FileSystemBlobStore.TemporaryMarker + Guid.NewGuid().ToString("N"));
        long reserved = 0;
        try
        {
            // 边写盘边算 SHA-256，它就是这一片的 ETag
            long length = 0;
            string etag;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024, FileOptions.Asynchronous);
                await using (file.ConfigureAwait(false))
                {
                    var buffer = new byte[64 * 1024];
                    int read;
                    // 每次最多读 64 KiB，读到 0 字节就是内容结束
                    while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        length += read;
                        // 暂存的分片同样占盘：与对象写入共用总配额，逐段预留；预留不到时已预留的部分当场退还（ADR-0238）
                        if (length > options.MaxBlobBytes || !store.TryReserve(read, ref reserved))
                        {
                            return store.QuotaExceeded(length);
                        }

                        hash.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }

                    await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                etag = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            var path = Path.Combine(directory, PartFileName(partNumber, etag));
            // 改名接手这份预留：成功即转成用量，失败也由它释放
            reserved = 0;
            store.ReplaceCounted(temporary, path, length);
            // 清掉同编号的旧版本，只留刚换上的这一份
            foreach (var stale in Directory.EnumerateFiles(directory, partNumber.ToString("D5", CultureInfo.InvariantCulture) + ".*" + PartSuffix))
            {
                // 文件名里带着 ETag，内容相同时新旧同名，已经被替换，不能删
                if (!string.Equals(stale, path, StringComparison.Ordinal))
                {
                    store.DeleteCounted(stale);
                }
            }

            return Result.Success(new BlobPart(partNumber, etag, length));
        }
        catch (DirectoryNotFoundException)
        {
            // 上传期间被放弃或完成
            return UploadNotFound(upload);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 磁盘或权限问题：存储此刻不可用，上传保留，可以重传这一片
            return store.Unavailable(exception);
        }
        finally
        {
            // 收尾：退还没转成用量的预留，删掉没改名成功的临时文件
            store.Release(reserved);
            // 成功时已改名，不在原处；还在说明没写成
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// 已上传的分片，按编号升序
    /// </summary>
    /// <param name="upload">发起时得到的分片上传</param>
    /// <returns>按编号升序的分片；上传不存在或 IO 失败时为错误</returns>
    public Result<IReadOnlyList<BlobPart>> ListParts(BlobMultipartUpload upload)
    {
        ArgumentNullException.ThrowIfNull(upload);
        // 不存在、已完成、已放弃或已过期：没有分片可列
        if (Open(upload, out var directory, out _) is { } refused)
        {
            return refused;
        }

        try
        {
            return Result.Success<IReadOnlyList<BlobPart>>([.. Parts(directory).Values.OrderBy(static p => p.Part.PartNumber).Select(static p => p.Part)]);
        }
        catch (DirectoryNotFoundException)
        {
            // 列的途中上传被放弃或完成，目录没了
            return UploadNotFound(upload);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 磁盘或权限问题：存储此刻不可用
            return store.Unavailable(exception);
        }
    }

    /// <summary>
    /// 完成
    /// </summary>
    /// <remarks>
    /// 校验清单（非空、严格升序、每片已上传且 ETag 相符、非末片不小于最小分片），校验覆盖选项，为拼出的全长预留配额，拼接后经存储提交，再删上传目录。清单不合法时上传保留
    /// </remarks>
    /// <param name="upload">发起时得到的分片上传</param>
    /// <param name="parts">完成清单，按它的次序拼接</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>拼成的对象的元数据；清单不合法、上传不存在、对象已存在、超配额或 IO 失败时为错误</returns>
    public async ValueTask<Result<BlobMetadata>> CompleteAsync(BlobMultipartUpload upload, IReadOnlyList<BlobPart> parts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        // 清单本身先查，再看上传在不在：与 S3 实现同一个函数、同一个先后，同一份清单在哪个存储上都是同一个错误
        if (BlobMultipart.ValidateParts(parts) is { IsFailure: true } invalid)
        {
            return invalid.Error!;
        }

        // 不存在、已完成、已放弃或已过期：没有东西可以完成
        if (Open(upload, out var directory, out var manifest) is { } refused)
        {
            return refused;
        }

        string? temporary = null;
        long reserved = 0;
        try
        {
            // 第一步：拿清单逐片与盘上的分片核对，同时算出全长
            var uploaded = Parts(directory);
            var files = new List<string>(parts.Count);
            long total = 0;
            for (var index = 0; index < parts.Count; index++)
            {
                var part = parts[index];
                // 没传过这一片，或 ETag 对不上（之后又重传过）：上传保留，改好清单可以再完成
                if (!uploaded.TryGetValue(part.PartNumber, out var found) || !string.Equals(found.Part.ETag, part.ETag, StringComparison.OrdinalIgnoreCase))
                {
                    return Error.Validation(ObjectStorageErrors.PartsInvalid, ObjectStorageMessages.PartUnknown, MessageArguments.Of(("part", part.PartNumber)));
                }

                // 除最后一片外都要达到最小分片大小，与 S3 的规则一致
                if (index < parts.Count - 1 && found.Part.Length < BlobMultipart.MinPartBytes)
                {
                    return Error.Validation(ObjectStorageErrors.PartsInvalid, ObjectStorageMessages.PartTooSmall, MessageArguments.Of(("part", part.PartNumber), ("length", found.Part.Length), ("minimum", BlobMultipart.MinPartBytes)));
                }

                total += found.Part.Length;
                files.Add(found.Path);
            }

            // 第二步：不许覆盖时先看对象在不在，免得白拼一遍；最终判定在提交时
            var key = upload.Key;
            if (!manifest.Overwrite && store.ReadMetadata(upload.Container, key).HasValue)
            {
                return FileSystemBlobStore.Exists(upload.Container, key);
            }

            // 拼接期间分片与拼好的临时文件同时在盘上：为拼出的全长预留，提交时转成用量（ADR-0183）
            if (total > options.MaxBlobBytes || !store.TryReserve(total, ref reserved))
            {
                return store.QuotaExceeded(total);
            }

            // 第三步：按清单次序把各片拼进对象同目录的临时文件，边拼边算整体的 SHA-256
            temporary = store.TemporaryDataPath(upload.Container, key);
            string etag;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024, FileOptions.Asynchronous);
                await using (target.ConfigureAwait(false))
                {
                    var buffer = new byte[64 * 1024];
                    // 逐片追加，次序就是清单的次序
                    foreach (var file in files)
                    {
                        var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        await using (source.ConfigureAwait(false))
                        {
                            int read;
                            // 每次最多读 64 KiB，读到 0 字节就换下一片
                            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                            {
                                hash.AppendData(buffer, 0, read);
                                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            }
                        }
                    }

                    await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                etag = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            // 第四步：交给存储原子提交，内容类型、元数据与是否覆盖都取自发起时的清单
            // 提交接手这份预留：成功即转成用量，失败也由它释放
            reserved = 0;
            var committed = await store.CommitAsync(upload.Container, key, temporary, total, etag, manifest.ContentType, manifest.Metadata, manifest.Overwrite, cancellationToken).ConfigureAwait(false);
            if (committed.IsFailure)
            {
                // 不覆盖的完成被并发写入方抢先：上传保留（与先查到已存在时相同），调用方可以放弃或改为覆盖重传
                return committed;
            }

            // 第五步：对象已经落成，删掉上传目录并让出名额
            try
            {
                RemoveUpload(directory);
            }
            catch (DirectoryNotFoundException)
            {
                // 同时有别的调用删掉了目录：没有剩下的了
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 分片正被占用之类：对象已经写成，不能报成失败；没删掉的由过期清理再删
                store.ReportStagedPartsLeft(upload, exception);
            }

            return committed;
        }
        catch (DirectoryNotFoundException)
        {
            // 途中上传被放弃或清理，目录没了
            return UploadNotFound(upload);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 磁盘或权限问题：存储此刻不可用
            return store.Unavailable(exception);
        }
        finally
        {
            // 收尾：退还没交给提交的预留，删掉没提交成功的拼接文件
            store.Release(reserved);
            // 提交成功后已改名，不在原处；还在说明没提交成功
            if (temporary is not null && File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// 放弃
    /// </summary>
    /// <remarks>
    /// 删掉上传目录、扣减暂存的分片并让出名额；不存在也成功
    /// </remarks>
    /// <param name="upload">要放弃的上传</param>
    /// <returns>放弃成功，上传本来就不存在也算；IO 失败时为错误</returns>
    public Result Abort(BlobMultipartUpload upload)
    {
        ArgumentNullException.ThrowIfNull(upload);
        if (Open(upload, out var directory, out _) is { } refused)
        {
            // 已经不存在：放弃是幂等的，按成功返回；读不了清单时没有放弃成，原样返回错误
            return refused.Code == ObjectStorageErrors.UploadNotFound ? Result.Success() : refused;
        }

        try
        {
            RemoveUpload(directory);
            return Result.Success();
        }
        catch (DirectoryNotFoundException)
        {
            // 同时有别的调用删掉了目录：结果一样是放弃
            return Result.Success();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 磁盘或权限问题：没有删干净，存储此刻不可用，可以再放弃一次
            return store.Unavailable(exception);
        }
    }

    /// <summary>
    /// 清掉一个容器里发起时间早于 <see cref="FileSystemObjectStorageOptions.MultipartExpiry"/> 的上传
    /// </summary>
    /// <remarks>
    /// 清单损坏或缺失的按目录修改时间判断；暂存的分片从用量里扣掉，有清单的让出名额。清不掉的目录（被占用、没有权限）记一条警告后跳过，留给以后的清理
    /// </remarks>
    /// <param name="containerPath">容器目录的完整路径</param>
    /// <param name="cancellationToken">取消令牌</param>
    public void RemoveExpired(string containerPath, CancellationToken cancellationToken)
    {
        var uploads = Path.Combine(containerPath, UploadsDirectory);
        // 这个容器没有发起过分片上传
        if (!Directory.Exists(uploads))
        {
            return;
        }

        // 逐个上传目录判断，过期的整个删掉
        foreach (var directory in Directory.EnumerateDirectories(uploads))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // 早于保留期的不会再有人来完成，连同暂存的分片一起清掉
                if (IsExpired(StartedAt(directory)))
                {
                    RemoveUpload(directory);
                }
            }
            catch (DirectoryNotFoundException)
            {
                // 别的调用先删掉了
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 读不了清单或删不掉：跳过这一个接着清其余的，不让清理带着发起或启动一起失败
                store.ReportUploadNotCleaned(directory, exception);
            }
        }
    }

    /// <summary>
    /// 数一个容器里未完成上传暂存的分片字节与上传数
    /// </summary>
    /// <remarks>
    /// 启动扫描用；顺手删掉上次崩溃留下的临时分片文件。列不出内容的上传目录记一条警告，它的分片不计入用量
    /// </remarks>
    /// <param name="containerPath">容器目录的完整路径</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>暂存分片的总字节数与未完成的上传数</returns>
    public (long StagedBytes, int OpenUploads) Scan(string containerPath, CancellationToken cancellationToken)
    {
        var uploads = Path.Combine(containerPath, UploadsDirectory);
        // 这个容器没有发起过分片上传
        if (!Directory.Exists(uploads))
        {
            return (0, 0);
        }

        long staged = 0;
        var open = 0;
        // 逐个上传目录统计
        foreach (var directory in Directory.EnumerateDirectories(uploads))
        {
            // 有清单才算一个占着名额的上传；没有清单的是没建成的残留
            if (File.Exists(Path.Combine(directory, ManifestFile)))
            {
                open++;
            }

            try
            {
                staged += ScanParts(directory, cancellationToken);
            }
            catch (UnauthorizedAccessException exception)
            {
                // 没有权限列出这一个目录：不让它挡住整个存储启动，警告里说明它没有计入用量
                store.ReportUploadNotCounted(directory, exception);
            }
        }

        return (staged, open);
    }

    /// <summary>
    /// 数一个上传目录里分片的字节，顺手删掉临时文件
    /// </summary>
    /// <param name="directory">上传目录的完整路径</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>分片的总字节数</returns>
    private static long ScanParts(string directory, CancellationToken cancellationToken)
    {
        long staged = 0;
        // 分片计入用量，临时文件顺手删掉
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 上传目录里的文件名都由本实现起，旧版与新版的临时文件都可以直接删
            if (FileSystemBlobStore.IsTemporary(file) || FileSystemBlobStore.IsLegacyTemporary(file))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // 删不掉的留在原处：临时文件不计用量，过期清理会连同目录再删，仍删不掉时由它记警告
                }
            }
            else if (file.EndsWith(PartSuffix, StringComparison.Ordinal))
            {
                // 正式的分片：占着盘，计入用量；清单文件不计
                staged += new FileInfo(file).Length;
            }
        }

        return staged;
    }

    /// <summary>
    /// 按启动扫描的结果重设未完成的上传数
    /// </summary>
    /// <param name="open">启动扫描数出的未完成上传数</param>
    public void ResetOpenCount(int open)
    {
        // 与占名额、让名额用同一把锁
        lock (_gate)
        {
            _open = open;
        }
    }

    /// <summary>
    /// 到了清理周期就清掉全部容器里过期的上传
    /// </summary>
    /// <remarks>
    /// 周期取 <see cref="FileSystemObjectStorageOptions.MultipartExpiry"/> 与一小时中较短的；并发发起时只有一个调用去清理。列不出上传的容器记一条警告后跳过
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    private void SweepIfDue(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        // 判断与推后下次时刻在同一把锁内，同时发起的几个调用只有一个会去清理
        lock (_gate)
        {
            // 还没到清理周期
            if (now < _nextSweep)
            {
                return;
            }

            _nextSweep = now + (options.MultipartExpiry < _maxSweepInterval ? options.MultipartExpiry : _maxSweepInterval);
        }

        // 根目录还没建出来：没有容器要清
        if (!Directory.Exists(options.RootPath))
        {
            return;
        }

        foreach (var container in Directory.EnumerateDirectories(options.RootPath))
        {
            try
            {
                RemoveExpired(container, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 列不出这个容器的上传：接着清别的容器，触发清理的那次发起照常进行
                store.ReportUploadNotCleaned(Path.Combine(container, UploadsDirectory), exception);
            }
        }
    }

    /// <summary>
    /// 删掉一个上传目录
    /// </summary>
    /// <remarks>
    /// 先在锁里删清单并让出名额（并发的放弃、完成与清理只有一个能让出），之后的调用看不到这个上传；再逐个删分片并扣减用量，最后删目录。删清单之后才落进来的分片随目录删掉、不扣减，用量只会多算不会少算
    /// </remarks>
    /// <param name="directory">上传目录的完整路径</param>
    private void RemoveUpload(string directory)
    {
        var manifest = Path.Combine(directory, ManifestFile);
        // 第一步：删清单，上传从此不存在；判断与删除在同一把锁内，名额只让一次
        lock (_gate)
        {
            // 清单已不在：名额已由别的调用让出，这里只帮着删剩下的文件
            if (File.Exists(manifest))
            {
                File.Delete(manifest);
                _open = Math.Max(0, _open - 1);
            }
        }

        // 第二步：逐个删分片，把它们的字节从用量里扣掉
        foreach (var part in Directory.EnumerateFiles(directory, "*" + PartSuffix))
        {
            store.DeleteCounted(part);
        }

        // 第三步：目录连同剩下的临时文件一起删掉
        Directory.Delete(directory, recursive: true);
    }

    /// <summary>
    /// 让出一个上传名额
    /// </summary>
    private void ReleaseSlot()
    {
        lock (_gate)
        {
            _open = Math.Max(0, _open - 1);
        }
    }

    /// <summary>
    /// 发起时刻早于保留期即过期
    /// </summary>
    /// <remarks>
    /// 比较已经过去的时长，不从此刻往前减：保留期很长时减出来的时刻会早于能表示的最早时刻
    /// </remarks>
    /// <param name="startedAt">上传的发起时刻</param>
    /// <returns>已经超过保留期为真</returns>
    private bool IsExpired(DateTimeOffset startedAt) => clock.GetUtcNow() - startedAt > options.MultipartExpiry;

    /// <summary>
    /// 打开一个存在且没有过期的上传
    /// </summary>
    /// <remarks>
    /// 标识是本实现发出的格式、目录与清单都在、清单的键就是上传的键。过期的上传当作不存在并就地清掉：再传分片与完成都被拒绝，暂存的分片立即释放（ADR-0184）。没有权限读清单时说不清在不在，按存储不可用返回
    /// </remarks>
    /// <param name="upload">要打开的分片上传</param>
    /// <param name="directory">上传目录的完整路径；标识不合法时为空串</param>
    /// <param name="manifest">读出的清单；返回错误时为 <see langword="null"/>，不要使用</param>
    /// <returns>打开了为 <see langword="null"/>；上传不存在、过期或与句柄不符时为找不到上传，读不了清单时为存储不可用</returns>
    private Error? Open(BlobMultipartUpload upload, out string directory, out MultipartManifestDocument manifest)
    {
        directory = string.Empty;
        manifest = null!;
        // 标识会拼进路径：只认本实现发出的 32 位小写十六进制，别的一律当作不存在
        if (upload.UploadId.Length != 32 || !upload.UploadId.All(char.IsAsciiHexDigitLower))
        {
            return UploadNotFound(upload);
        }

        directory = UploadPath(upload.Container, upload.UploadId);
        var path = Path.Combine(directory, ManifestFile);
        // 没有清单：没发起过，或已经完成、放弃
        if (!File.Exists(path))
        {
            return UploadNotFound(upload);
        }

        try
        {
            var document = JsonSerializer.Deserialize(File.ReadAllBytes(path), FileSystemJsonContext.Default.MultipartManifestDocument);
            // 清单记的键与句柄不同：句柄被改过，不能把分片拼到别的键上
            if (document is null || !string.Equals(document.Key, upload.Key.Value, StringComparison.Ordinal))
            {
                return UploadNotFound(upload);
            }

            // 没过保留期：可以用
            if (!IsExpired(document.StartedAt))
            {
                manifest = document;
                return null;
            }
        }
        catch (DirectoryNotFoundException)
        {
            // 读取时目录刚好被别的调用删掉
            return UploadNotFound(upload);
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            // 清单读不出来或已损坏：当作不存在，等过期清理删掉
            return UploadNotFound(upload);
        }
        catch (UnauthorizedAccessException exception)
        {
            // 没有权限读清单：上传可能还在，不能说它不存在
            return store.Unavailable(exception);
        }

        try
        {
            // 已过保留期：就地清掉，之后与不存在一样
            RemoveUpload(directory);
        }
        catch (DirectoryNotFoundException)
        {
            // 同时有别的调用删掉了目录
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 没删掉也一样算过期，留给周期清理再删
            store.ReportStagedPartsLeft(upload, exception);
        }

        return UploadNotFound(upload);
    }

    /// <summary>
    /// 上传目录里的分片：按编号取最近写入的那一版
    /// </summary>
    /// <param name="directory">上传目录的完整路径</param>
    /// <returns>编号到分片及其文件路径的映射</returns>
    private static Dictionary<int, (BlobPart Part, string Path)> Parts(string directory)
    {
        var parts = new Dictionary<int, (BlobPart Part, string Path, DateTime Written)>();
        // 逐个分片文件解析出编号与 ETag
        foreach (var file in Directory.EnumerateFiles(directory, "*" + PartSuffix))
        {
            var segments = Path.GetFileName(file).Split('.');
            // 文件名不是「编号.ETag.part」的样子：不是本实现写的分片，跳过
            if (segments.Length != 3 || !int.TryParse(segments[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > BlobMultipart.MaxPartNumber)
            {
                continue;
            }

            var info = new FileInfo(file);
            // 同一编号有两份：重传后旧文件还没来得及删，取写入时间最晚的
            if (!parts.TryGetValue(number, out var current) || info.LastWriteTimeUtc > current.Written)
            {
                parts[number] = (new BlobPart(number, segments[1], info.Length), file, info.LastWriteTimeUtc);
            }
        }

        return parts.ToDictionary(static p => p.Key, static p => (p.Value.Part, p.Value.Path));
    }

    /// <summary>
    /// 上传的发起时间：读清单，读不到按目录修改时间
    /// </summary>
    /// <param name="directory">上传目录的完整路径</param>
    /// <returns>发起时刻；清单读不到或已损坏时为目录的修改时刻</returns>
    private static DateTimeOffset StartedAt(string directory)
    {
        try
        {
            var path = Path.Combine(directory, ManifestFile);
            // 清单在且读得出来：以它记下的发起时刻为准
            if (File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllBytes(path), FileSystemJsonContext.Default.MultipartManifestDocument) is { } manifest)
            {
                return manifest.StartedAt;
            }
        }
        catch (JsonException)
        {
            // 清单损坏：按目录时间判断
        }

        return new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory), TimeSpan.Zero);
    }

    /// <summary>
    /// 上传目录
    /// </summary>
    /// <param name="container">容器</param>
    /// <param name="uploadId">上传标识，调用方已核对过格式或刚刚生成</param>
    /// <returns>上传目录的完整路径</returns>
    private string UploadPath(ContainerName container, string uploadId) => Path.Combine(store.ContainerPath(container), UploadsDirectory, uploadId);

    /// <summary>
    /// 分片文件名：五位编号、内容的 SHA-256、后缀
    /// </summary>
    /// <param name="partNumber">分片编号</param>
    /// <param name="etag">分片内容的 SHA-256（小写十六进制）</param>
    /// <returns>不带目录的文件名</returns>
    private static string PartFileName(int partNumber, string etag) => partNumber.ToString("D5", CultureInfo.InvariantCulture) + "." + etag + PartSuffix;

    /// <summary>
    /// 上传不存在或已结束
    /// </summary>
    /// <param name="upload">找不到的分片上传</param>
    /// <returns>上传不存在的错误，带容器、键与上传标识</returns>
    private static Error UploadNotFound(BlobMultipartUpload upload)
        => Error.NotFound(ObjectStorageErrors.UploadNotFound, ObjectStorageMessages.UploadNotFound, MessageArguments.Of(("container", upload.Container.Value), ("key", upload.Key.Value), ("upload", upload.UploadId)));
}
