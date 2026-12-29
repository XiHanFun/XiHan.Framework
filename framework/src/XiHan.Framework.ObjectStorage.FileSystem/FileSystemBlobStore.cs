// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Listing;
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.FileSystem;

/// <summary>
/// 文件系统对象存储
/// </summary>
/// <remarks>
/// <c>&lt;root&gt;/&lt;container&gt;/data/&lt;key&gt;</c> 存内容，<c>&lt;root&gt;/&lt;container&gt;/meta/&lt;key&gt;.json</c> 存元数据（键的段按 <see cref="BlobPathEncoding"/> 编码，大小写不敏感的文件系统上仍区分大小写）。写入先落同目录的临时文件再原子替换，读取方要么看到旧对象要么看到完整的新对象；正在读的对象照样能覆盖与删除（Windows 上要求卷支持 POSIX 语义的改名），读取方读完打开时的那一版，进程内的读取拿到的元数据总属于打开的内容（ADR-0241）；ETag 是内容的 SHA-256。配额在进程内计量：<see cref="InitializeAsync"/> 扫描目录得到已用量，之后每次写入与删除更新；多进程共享目录时只是近似。同时是健康项 <see cref="FileSystemObjectStorageFeature.HealthName"/> 的贡献者：已用量达到 <see cref="FileSystemObjectStorageOptions.MaxTotalBytes"/> 即 Degraded。范围读取打开内容文件后定位到起点、只交出该段；分片上传暂存在 <c>&lt;root&gt;/&lt;container&gt;/uploads/&lt;上传标识&gt;/</c>，完成时拼接成临时文件再原子替换（见 <see cref="FileSystemMultipartUploads"/>）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial class FileSystemBlobStore : IBlobStore, IBlobMultipartStore, IHealthContributor
{
    /// <summary>
    /// 内容目录名
    /// </summary>
    private const string DataDirectory = "data";

    /// <summary>
    /// 元数据目录名
    /// </summary>
    private const string MetaDirectory = "meta";

    /// <summary>
    /// 临时文件的名字片段
    /// </summary>
    /// <remarks>
    /// 以 <c>~</c> 开头：键的编码只产出小写字母、数字、<c>._-</c> 与 <c>%XX</c>，对象的文件名里不会出现它，键里写什么都不会被当作临时文件（ADR-0212）。列举时跳过，启动时清掉
    /// </remarks>
    internal const string TemporaryMarker = "~xihan-tmp-";

    /// <summary>
    /// 旧版临时文件的名字片段
    /// </summary>
    /// <remarks>
    /// ADR-0212 之前的写法，后面跟 32 位十六进制。启动时据此清掉旧版崩溃留下的临时文件，列举时跳过没清掉的
    /// </remarks>
    private const string LegacyTemporaryMarker = ".xihan-tmp-";

    /// <summary>
    /// 小写十六进制数字
    /// </summary>
    private static readonly SearchValues<char> _lowerHexDigits = SearchValues.Create("0123456789abcdef");

    /// <summary>
    /// 元数据文件后缀
    /// </summary>
    private const string MetaSuffix = ".json";

    /// <summary>
    /// 选项
    /// </summary>
    private readonly FileSystemObjectStorageOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    /// <remarks>
    /// 元数据的修改时间来自它
    /// </remarks>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 保护配额计量的锁
    /// </summary>
    /// <remarks>
    /// 同时让每个对象的内容与元数据成对变更：提交在锁里换上两者，删除在锁里删掉两者（ADR-0239），并推进 <see cref="_changes"/>。读取平时不进锁，被并发的变更打断时才在锁里重读（ADR-0241）。锁里只有改名、删文件、量长度这几个元数据操作，以及重读时的打开文件与读不超过几 KiB 的元数据，复制内容都在锁外
    /// </remarks>
    private readonly Lock _quota = new();

    /// <summary>
    /// 内容与元数据的变更代数
    /// </summary>
    /// <remarks>
    /// 偶数表示进程内没有成对的变更在进行。提交与删除在配额锁里动内容与元数据之前、之后各加一；读取不进锁，前后读到同一个偶数就说明读的期间没有变更，拿到的元数据与打开的内容属于同一版，否则在锁里重读一次（ADR-0241）
    /// </remarks>
    private long _changes;

    /// <summary>
    /// 卷是否已知不支持 POSIX 语义的替换改名
    /// </summary>
    /// <remarks>
    /// 只在 Windows 上置位，只在配额锁里写。第一次被卷拒绝后记下，此后直接用普通的替换改名，不再每次多两次系统调用（SMB 共享上是两次网络往返）；读取也一律进锁，不让进程内的读取打开着元数据挡住替换
    /// </remarks>
    private bool _withoutPosixRename;

    /// <summary>
    /// 已用字节
    /// </summary>
    /// <remarks>
    /// 负数表示尚未扫描
    /// </remarks>
    private long _usedBytes = -1;

    /// <summary>
    /// 正在写入、尚未提交的字节
    /// </summary>
    /// <remarks>
    /// 写入方边复制边预留，提交时转成已用量，失败时释放；总配额按已用量加预留量判定，并发写入合计也超不过它（ADR-0183）。被总配额拒绝的写入方在判定的同一把锁里退还已预留的部分（ADR-0238）
    /// </remarks>
    private long _reservedBytes;

    /// <summary>
    /// 分片上传的暂存与拼接
    /// </summary>
    private readonly FileSystemMultipartUploads _multipart;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建，尚未扫描已用量
    /// </summary>
    /// <remarks>
    /// 只在包内使用：特性与 Provider 构造后紧接着 <see cref="InitializeAsync"/>，外部经 <see cref="CreateAsync"/> 一步拿到初始化好的存储（ADR-0163）
    /// </remarks>
    /// <param name="options">存储选项：根目录、配额与分片上传的保留期</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    internal FileSystemBlobStore(FileSystemObjectStorageOptions options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger<FileSystemBlobStore>();
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _multipart = new FileSystemMultipartUploads(this, options, clock);
    }

    /// <summary>
    /// 根目录
    /// </summary>
    public string RootPath => _options.RootPath;

    /// <summary>
    /// 创建并初始化
    /// </summary>
    /// <remarks>
    /// 建根目录、扫描已用量并清掉过期的分片上传后才交出：没有扫描过的存储配额从零算起，会放过超额的写入，所以不提供不初始化的公开构造（ADR-0163）。目录无权限或磁盘错误照常抛出；上次崩溃留下的临时文件删不掉时只记警告
    /// </remarks>
    /// <param name="options">存储选项：根目录、配额与分片上传的保留期</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已扫描过用量、可以直接使用的存储</returns>
    public static async Task<FileSystemBlobStore> CreateAsync(FileSystemObjectStorageOptions options, TimeProvider clock, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var store = new FileSystemBlobStore(options, clock, loggerFactory);
        await store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        return store;
    }

    /// <summary>
    /// 已用字节（进程内计量）
    /// </summary>
    /// <remarks>
    /// 未扫描时为 0
    /// </remarks>
    public long UsedBytes
    {
        get
        {
            lock (_quota)
            {
                return Math.Max(_usedBytes, 0);
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ContributorStatus> Check()
    {
        // 已用量达到总配额即 Degraded：此后任何写入都会被 QuotaExceeded 拒绝
        var used = UsedBytes;
        var status = used >= _options.MaxTotalBytes
            ? new ContributorStatus(FileSystemObjectStorageFeature.HealthName, LifecycleState.Degraded)
            {
                Error = Error.Unavailable(ObjectStorageErrors.QuotaExceeded, ObjectStorageMessages.QuotaReached, MessageArguments.Of(("limit", _options.MaxTotalBytes), ("used", used))),
            }
            : new ContributorStatus(FileSystemObjectStorageFeature.HealthName, LifecycleState.Ready);
        return [status with { CheckedAt = _clock.GetUtcNow(), Data = new Dictionary<string, object?>(StringComparer.Ordinal) { ["usedBytes"] = used, ["maxTotalBytes"] = _options.MaxTotalBytes } }];
    }

    /// <summary>
    /// 建根目录并扫描已用量，清掉过期（早于 <see cref="FileSystemObjectStorageOptions.MultipartExpiry"/>）的分片上传
    /// </summary>
    /// <remarks>
    /// 可重复调用，每次重新扫描。已用量含对象内容与未完成上传暂存的分片，并数出未完成的上传（ADR-0184）。内容、元数据与上传目录里上次崩溃留下的临时文件一并清掉（ADR-0212、ADR-0240）。清不掉的临时文件、清不掉或列不出的上传目录各记一条警告后跳过，不影响启动；留下的临时文件仍占磁盘，但不计入已用量
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    internal Task InitializeAsync(CancellationToken cancellationToken)
    {
        // 先保证根目录存在；它下面每个子目录是一个容器，逐个累加用量与未完成的上传数
        Directory.CreateDirectory(_options.RootPath);
        long total = 0;
        var uploads = 0;
        // 每个容器先清过期的上传，再数剩下的分片与上传
        foreach (var container in Directory.EnumerateDirectories(_options.RootPath))
        {
            _multipart.RemoveExpired(container, cancellationToken);
            var (staged, open) = _multipart.Scan(container, cancellationToken);
            total += staged;
            uploads += open;
            // 在判断内容目录之前清：元数据目录的清理不取决于内容目录在不在
            var meta = Path.Combine(container, MetaDirectory);
            RemoveTemporaryMetadata(meta, cancellationToken);
            var data = Path.Combine(container, DataDirectory);
            // 这个容器还没写过对象（可能只有未完成的上传）：没有内容要数
            if (!Directory.Exists(data))
            {
                continue;
            }

            // 内容文件逐个计入用量，顺带清掉崩溃留下的临时文件
            foreach (var file in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 上次崩溃留下的临时文件不是对象：清掉它，删不掉的也不计入用量
                if (IsLeftover(data, meta, file))
                {
                    RemoveTemporary(file);
                    continue;
                }

                total += new FileInfo(file).Length;
            }
        }

        // 扫描结果整体替换已用量，之后由写入与删除增减
        lock (_quota)
        {
            _usedBytes = total;
        }

        // 上传名额同样按盘上实际剩下的重设
        _multipart.ResetOpenCount(uploads);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 清掉元数据目录里上次崩溃留下的临时文件
    /// </summary>
    /// <remarks>
    /// 元数据的临时文件在锁外写好、进配额锁才换上（ADR-0239），进程在两步之间崩溃就留在这里：不计用量、不被列举，不清会无界累积。元数据文件名都是键的编码加 <c>.json</c>，不含 <c>~</c>，也不会以旧版临时文件的十六进制后缀结尾，两种临时文件都直接删，不必像内容目录那样再看有没有元数据文件（ADR-0240）
    /// </remarks>
    /// <param name="meta">一个容器的元数据目录</param>
    /// <param name="cancellationToken">取消令牌</param>
    private void RemoveTemporaryMetadata(string meta, CancellationToken cancellationToken)
    {
        // 还没有元数据目录：没有要清的
        if (!Directory.Exists(meta))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(meta, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 名字是临时文件的样子就删，正式的元数据文件不会命中
            if (IsTemporary(file) || IsLegacyTemporary(file))
            {
                RemoveTemporary(file);
            }
        }
    }

    /// <summary>
    /// 删掉一个没有换上去的临时文件，删不掉就记一条警告
    /// </summary>
    /// <remarks>
    /// 启动时清理上次崩溃留下的，写入结束时收尾都用它。收尾在 <c>finally</c> 里，抛出会盖掉写入本来的错误或取消，还会中断同一批后面的项
    /// </remarks>
    /// <param name="file">临时文件的完整路径；已经换上去或删掉的不做事</param>
    internal void RemoveTemporary(string file)
    {
        // 已经改名成正式的文件，或别的调用先删掉了
        if (!File.Exists(file))
        {
            return;
        }

        try
        {
            File.Delete(file);
        }
        catch (DirectoryNotFoundException)
        {
            // 判断之后整个目录被删掉（分片上传被放弃或过期）：文件也随着没了
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 被占用或没有权限：留在原处等下次启动再删，不影响启动与写入的结果
            LogTemporaryNotRemoved(_logger, Path.GetRelativePath(_options.RootPath, file), exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result<BlobMetadata>>> PutAsync(ContainerName container, IReadOnlyList<BlobUpload> uploads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uploads);
        EnsureInitialized();
        var results = new List<Result<BlobMetadata>>(uploads.Count);
        // 逐项独立执行：一项失败只记在自己的结果上，取消在每项之前检查
        foreach (var upload in uploads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await PutOneAsync(container, upload, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <inheritdoc />
    public ValueTask<Result<BlobContent>> GetAsync(ContainerName container, BlobKey key, CancellationToken cancellationToken)
        => ValueTask.FromResult(Open(container, key, null));

    /// <inheritdoc />
    public ValueTask<Result<BlobContent>> GetAsync(ContainerName container, BlobKey key, BlobRange range, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(range);
        return ValueTask.FromResult(Open(container, key, range));
    }

    /// <inheritdoc />
    public ValueTask<Result<BlobMultipartUpload>> StartAsync(ContainerName container, BlobKey key, BlobPutOptions options, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        return _multipart.StartAsync(container, key, options, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<Result<BlobPart>> UploadPartAsync(BlobMultipartUpload upload, int partNumber, Stream content, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        return _multipart.UploadPartAsync(upload, partNumber, content, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<BlobPart>>> ListPartsAsync(BlobMultipartUpload upload, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        return ValueTask.FromResult(_multipart.ListParts(upload));
    }

    /// <inheritdoc />
    public ValueTask<Result<BlobMetadata>> CompleteAsync(BlobMultipartUpload upload, IReadOnlyList<BlobPart> parts, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        return _multipart.CompleteAsync(upload, parts, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> AbortAsync(IReadOnlyList<BlobMultipartUpload> uploads, CancellationToken cancellationToken)
    {
        BlobMultipart.ValidateUploads(uploads);
        EnsureInitialized();
        var results = new List<Result>(uploads.Count);
        foreach (var upload in uploads)
        {
            // 每一项之前检查取消：已放弃的不恢复，放弃是幂等的，调用方整批重试即可
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(_multipart.Abort(upload));
        }

        return ValueTask.FromResult<IReadOnlyList<Result>>(results);
    }

    /// <summary>
    /// 打开内容
    /// </summary>
    /// <remarks>
    /// 整对象，或定位到范围起点并只交出该段（起点不在对象内时返回 <see cref="ObjectStorageErrors.RangeNotSatisfiable"/>）。先不进锁读元数据并打开内容，读的期间 <see cref="_changes"/> 变了就丢掉、在配额锁里重来，交出的元数据总属于打开的内容。内容由调用方在锁外读，读的期间同一个键照样能被覆盖或删除，读完的是打开时的那一版（ADR-0241）
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="range">要读的字节范围；为 <see langword="null"/> 时读整个对象</param>
    /// <returns>元数据与打开的内容流；不存在、范围无法满足或 IO 失败时为错误</returns>
    private Result<BlobContent> Open(ContainerName container, BlobKey key, BlobRange? range)
    {
        EnsureInitialized();
        try
        {
            // 第一步：不进锁试读一次，记下读之前的变更代数
            var before = Volatile.Read(ref _changes);
            // 此刻没有变更在进行，且卷支持边读边替换，才值得不进锁地试
            if (CanReadWithoutLock(before))
            {
                Result<BlobContent>? attempt = null;
                try
                {
                    attempt = OpenCore(container, key, range);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && Volatile.Read(ref _changes) != before)
                {
                    // 读的期间有变更，异常可能就是它造成的（打开内容时它刚被删掉）：下面在锁里重来
                }

                // 读到了结果：再核对一次代数，没变才可信
                if (attempt is { } opened)
                {
                    // 读的期间没有任何变更：元数据与内容属于同一版，直接交出
                    if (Volatile.Read(ref _changes) == before)
                    {
                        return opened;
                    }

                    // 读元数据与打开内容之间换上或删掉了一对：两者可能不是同一版，丢掉重来
                    if (opened.TryGetValue(out var stale))
                    {
                        stale.Content.Dispose();
                    }
                }
            }

            // 第二步：不能不进锁读，或读的期间被打断，就在锁里再读
            // 提交与删除在这把锁里成对变更内容与元数据（ADR-0239），锁里重来的这一次不会再被打断
            lock (_quota)
            {
                return OpenCore(container, key, range);
            }
        }
        catch (FileNotFoundException)
        {
            // 打开内容时文件已不在：对象不存在
            return NotFound(container, key);
        }
        catch (DirectoryNotFoundException)
        {
            // 连所在目录都没有：容器或前缀从没写过，同样按对象不存在
            return NotFound(container, key);
        }
        catch (IOException exception)
        {
            // 磁盘或共享冲突之类的错误：存储此刻不可用
            return Unavailable(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            // 没有权限访问：存储此刻不可用
            return Unavailable(exception);
        }
    }

    /// <summary>
    /// 读元数据并打开内容
    /// </summary>
    /// <remarks>
    /// 不管锁：调用方核对 <see cref="_changes"/> 或持有配额锁
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="range">要读的字节范围；为 <see langword="null"/> 时读整个对象</param>
    /// <returns>元数据与打开的内容流；不存在或范围无法满足时为错误</returns>
    private Result<BlobContent> OpenCore(ContainerName container, BlobKey key, BlobRange? range)
    {
        // 对象不存在
        if (!ReadMetadataCore(container, key).TryGetValue(out var found))
        {
            return NotFound(container, key);
        }

        // 把请求的范围落到对象的实际长度上；没有范围就是读整个对象
        BlobContentRange? resolved = null;
        if (range is not null)
        {
            // 起点不在对象内：报出起点与对象长度，内容文件不必打开
            if (!range.Resolve(found.Length).TryGetValue(out var within))
            {
                return Error.Validation(ObjectStorageErrors.RangeNotSatisfiable, ObjectStorageMessages.RangeNotSatisfiable, MessageArguments.Of(("offset", range.Offset), ("length", found.Length)));
            }

            resolved = within;
        }

        // 容许删除共享：读的期间覆盖（Windows 上以 POSIX 语义改名）与删除照样进行，这个句柄读完的是打开时的那一版
        var file = new FileStream(DataPath(container, key), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 64 * 1024, resolved is null ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.Asynchronous);
        // 读整个对象：文件流直接交给调用方，由它释放
        if (resolved is null)
        {
            return Result.Success(new BlobContent(found, file));
        }

        // 范围读取：先定位到起点，再用有界流保证只读出这一段
        file.Seek(resolved.Offset, SeekOrigin.Begin);
        return Result.Success(new BlobContent(found, new BoundedReadStream(file, resolved.Length), resolved));
    }

    /// <summary>
    /// 能否不进锁读
    /// </summary>
    /// <remarks>
    /// <paramref name="changes"/> 是读之前的变更代数，偶数才表示没有变更在进行。卷不支持 POSIX 语义的改名时一律进锁：不进锁的读取打开着元数据，会让进程内的替换以拒绝访问失败
    /// </remarks>
    /// <param name="changes">读之前取到的变更代数</param>
    /// <returns>可以不进锁读为真</returns>
    private bool CanReadWithoutLock(long changes) => (changes & 1) == 0 && !Volatile.Read(ref _withoutPosixRename);

    /// <inheritdoc />
    public ValueTask<Result<BlobMetadata>> HeadAsync(ContainerName container, BlobKey key, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        try
        {
            var metadata = ReadMetadata(container, key);
            return ValueTask.FromResult(metadata.TryGetValue(out var found) ? Result.Success(found) : NotFound(container, key));
        }
        catch (IOException exception)
        {
            // 磁盘或共享冲突之类的错误：存储此刻不可用，不能当成不存在
            return ValueTask.FromResult<Result<BlobMetadata>>(Unavailable(exception));
        }
        catch (UnauthorizedAccessException exception)
        {
            // 没有权限访问：存储此刻不可用，不能当成不存在
            return ValueTask.FromResult<Result<BlobMetadata>>(Unavailable(exception));
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<bool>>> DeleteAsync(ContainerName container, IReadOnlyList<BlobKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        EnsureInitialized();
        var results = new List<Result<bool>>(keys.Count);
        // 逐项独立执行：一项失败只记在自己的结果上，取消在每项之前检查
        foreach (var key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(DeleteOne(container, key));
        }

        return ValueTask.FromResult<IReadOnlyList<Result<bool>>>(results);
    }

    /// <inheritdoc />
    public ValueTask<Result<BlobPage>> ListAsync(ContainerName container, BlobQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 页大小越界是调用方可以改正的输入（RFC-0012）：以校验错误返回，不碰磁盘
        if (query.Validate(BlobQuery.Revision) is { IsFailure: true } invalid)
        {
            return ValueTask.FromResult<Result<BlobPage>>(invalid.Error!);
        }

        EnsureInitialized();
        try
        {
            var data = Path.Combine(_options.RootPath, container.Value, DataDirectory);
            var meta = Path.Combine(_options.RootPath, container.Value, MetaDirectory);
            // 这个容器还没写过对象：空页，不是错误
            if (!Directory.Exists(data))
            {
                return ValueTask.FromResult(Result.Success(new BlobPage { Items = [] }));
            }

            // 目录遍历没有顺序保证：先收集全部匹配的键再序数排序，再按续页标记（上一页最后一个键）截取
            var after = query.ContinuationToken is { } token ? DecodeToken(token) : null;
            var keys = new List<string>();
            foreach (var file in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 正在写入或崩溃留下的临时文件不是对象，启动时没删掉的旧版临时文件也不是
                if (IsLeftover(data, meta, file))
                {
                    continue;
                }

                var key = BlobPathEncoding.ToKey(Path.GetRelativePath(data, file));
                // 不符合键文法的文件（外部放入的、保留前缀下的框架对象，ADR-0090）不是本契约的对象，跳过
                if (BlobKey.IsValid(key) && key.StartsWith(query.Prefix, StringComparison.Ordinal) && (after is null || string.CompareOrdinal(key, after) > 0))
                {
                    keys.Add(key);
                }
            }

            keys.Sort(StringComparer.Ordinal);
            // 只为本页的键读元数据；中途被删的会跳过，所以一页可能不足页大小
            var items = new List<BlobMetadata>(Math.Min(keys.Count, query.PageSize));
            foreach (var key in keys.Take(query.PageSize))
            {
                // 列举期间被删除的对象跳过
                if (ReadMetadata(container, new BlobKey(key)).TryGetValue(out var metadata))
                {
                    items.Add(metadata);
                }
            }

            // 匹配的键比一页多：以本页最后一个键作续页标记，下一页从它之后开始
            var next = keys.Count > query.PageSize ? EncodeToken(keys[query.PageSize - 1]) : null;
            return ValueTask.FromResult(Result.Success(new BlobPage { Items = items, ContinuationToken = next }));
        }
        catch (IOException exception)
        {
            // 磁盘或共享冲突之类的错误：整页失败，不给出残缺的结果
            return ValueTask.FromResult<Result<BlobPage>>(Unavailable(exception));
        }
        catch (UnauthorizedAccessException exception)
        {
            // 没有权限访问：整页失败，不给出残缺的结果
            return ValueTask.FromResult<Result<BlobPage>>(Unavailable(exception));
        }
    }

    /// <summary>
    /// 写一个对象
    /// </summary>
    /// <remarks>
    /// 流式复制到临时文件并计算 SHA-256、逐段预留额度，再由 <see cref="CommitAsync"/> 原子替换内容（不覆盖时原子占位）与元数据、把预留转成用量。覆盖时新旧内容同时在盘上，预留按新内容的全长，旧对象的字节到提交时才释放。总配额预留不到即停，已预留的部分在判定时一并退还，并发写入不会同时被拒到一个都写不成（ADR-0238）
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="upload">要写入的对象</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入后的元数据；已存在且不许覆盖、超配额或 IO 失败时为错误</returns>
    private async ValueTask<Result<BlobMetadata>> PutOneAsync(ContainerName container, BlobUpload upload, CancellationToken cancellationToken)
    {
        // 临时文件与内容文件同目录，保证改名在同一个卷上、是原子的
        var dataPath = DataPath(container, upload.Key);
        var metaPath = MetaPath(container, upload.Key);
        var temporary = dataPath + TemporaryMarker + Guid.NewGuid().ToString("N");
        long reserved = 0;
        try
        {
            // 不许覆盖时先查一次，已存在就不必白复制内容；并发下的最终判定在提交时
            if (!upload.Options.Overwrite && ReadMetadata(container, upload.Key).HasValue)
            {
                return Exists(container, upload.Key);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dataPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(metaPath)!);

            long length = 0;
            string etag;
            // 边复制边算 SHA-256，内容只过一遍，不整个装进内存
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024, FileOptions.Asynchronous);
                await using (file.ConfigureAwait(false))
                {
                    var buffer = new byte[64 * 1024];
                    int read;
                    // 每次最多读 64 KiB，读到 0 字节就是内容结束
                    while ((read = await upload.Content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        length += read;
                        // 单对象上限与总配额在复制过程中逐段检查、逐段预留，超限立即停止，不把超限的内容留在磁盘上；
                        // 总配额预留不到时已预留的部分由 TryReserve 当场退还，超过单对象上限的由 finally 释放
                        if (length > _options.MaxBlobBytes || !TryReserve(read, ref reserved))
                        {
                            return QuotaExceeded(length);
                        }

                        hash.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }

                    await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                etag = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            // 提交接手这份预留：成功即转成用量，失败也由它释放
            reserved = 0;
            return await CommitAsync(container, upload.Key, temporary, length, etag, upload.Options.ContentType, upload.Options.Metadata, upload.Options.Overwrite, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException exception)
        {
            // 磁盘写满、路径问题之类：存储此刻不可用
            return Unavailable(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            // 没有权限写：存储此刻不可用
            return Unavailable(exception);
        }
        finally
        {
            // 收尾：退还没交给提交的预留，删掉没换上去的临时文件
            Release(reserved);
            // 提交成功后临时文件已改名，不在原处；还在说明没写成
            RemoveTemporary(temporary);
        }
    }

    /// <summary>
    /// 提交写好的临时内容文件
    /// </summary>
    /// <remarks>
    /// 调用方已为 <paramref name="length"/> 预留了额度，本方法接手：成功转成用量，失败释放。元数据先写到同目录的临时文件，再把内容与元数据依次原子替换上去。写入与分片上传的完成共用。两次替换与记账在配额锁里一并完成，按此刻磁盘上旧内容的实际长度计算差值，并发覆盖与删除同一个键时用量与磁盘一致（ADR-0183）；后换上内容的写入方也后换上元数据，留下的元数据总属于盘上的内容，两个写入方的元数据改名也不会同时替换同一个目标（ADR-0239）。替换经 <see cref="Replace"/>，读取方正打开着旧的内容或元数据时照样换上（ADR-0241）。<paramref name="overwrite"/> 为 <see langword="false"/> 时由文件系统原子判定谁先占住内容路径：Windows 上不替换地改名，其他平台先以独占创建的空文件占位、再把内容原子替换上去；内容文件已存在（并发的另一个写入方先占了位）返回 <see cref="ObjectStorageErrors.BlobExists"/>，不换元数据、不计用量（ADR-0168、ADR-0172）
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="temporary">写好的临时内容文件，与内容文件在同一个卷上</param>
    /// <param name="length">内容的字节数，等于已预留的额度</param>
    /// <param name="etag">内容的 SHA-256（小写十六进制）</param>
    /// <param name="contentType">内容类型</param>
    /// <param name="metadata">自定义元数据</param>
    /// <param name="overwrite">为假时对象已存在即冲突</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>提交后的元数据；不许覆盖而对象已存在时为冲突错误</returns>
    internal async ValueTask<Result<BlobMetadata>> CommitAsync(ContainerName container, BlobKey key, string temporary, long length, string etag, string contentType, IReadOnlyDictionary<string, string> metadata, bool overwrite, CancellationToken cancellationToken)
    {
        // 准备要落盘的元数据，修改时刻取提交这一刻
        var metaPath = MetaPath(container, key);
        var dataPath = DataPath(container, key);
        var document = new BlobMetadataDocument
        {
            Length = length,
            ContentType = contentType,
            ETag = etag,
            LastModified = _clock.GetUtcNow(),
            Metadata = new Dictionary<string, string>(metadata, StringComparer.Ordinal),
        };
        var metaTemporary = metaPath + TemporaryMarker + Guid.NewGuid().ToString("N");
        // 预留是否已在锁里转成用量或退还：换上内容之前的任何失败（含写元数据临时文件时取消）都由 finally 原样释放
        var settled = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(metaPath)!);
            // 写文件是 IO，放在锁外；锁里只有两次改名与记账
            await File.WriteAllBytesAsync(metaTemporary, JsonSerializer.SerializeToUtf8Bytes(document, FileSystemJsonContext.Default.BlobMetadataDocument), cancellationToken).ConfigureAwait(false);
            lock (_quota)
            {
                // 动内容与元数据之前、之后各推进一次代数：这期间不进锁的读取会发现它变了，改在锁里重读（ADR-0241）
                Interlocked.Increment(ref _changes);
                try
                {
                    // 内容先换：不覆盖时要由它原子判定谁占到位，没占到的不能动元数据
                    var exists = ReplaceContent(container, key, temporary, dataPath, length, overwrite);
                    settled = true;
                    // 没占到位：退还预留，原有的内容与元数据都不动
                    if (exists is not null)
                    {
                        _reservedBytes -= length;
                        return exists;
                    }

                    // 元数据紧跟着在同一个临界区里换：锁外换时，先换上内容的写入方可能后换元数据，留下另一个写入方的长度与 ETag；
                    // 两个写入方同时替换同一个元数据文件，Windows 上还会有一个以拒绝访问失败
                    Replace(metaTemporary, metaPath);
                }
                finally
                {
                    // 代数回到偶数：这一对变更已经完成，或已经失败停下
                    Interlocked.Increment(ref _changes);
                }
            }
        }
        finally
        {
            // 收尾：锁里没有结清的预留在这里释放，再清掉元数据临时文件
            // 还没走到换内容那一步，或换内容时抛出：这份预留没有变成用量
            if (!settled)
            {
                Release(length);
            }

            // 没换上去的元数据临时文件不留在盘上（换上去之后它已不在原处）
            RemoveTemporary(metaTemporary);
        }

        return Result.Success(ToMetadata(key, document));
    }

    /// <summary>
    /// 把临时内容文件换上去，并把预留转成用量
    /// </summary>
    /// <remarks>
    /// 调用方持有配额锁。不覆盖且内容文件已存在时返回冲突，不动用量与预留（由调用方释放）；成功为空
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="temporary">写好的临时内容文件</param>
    /// <param name="dataPath">内容文件的路径</param>
    /// <param name="length">新内容的字节数</param>
    /// <param name="overwrite">为假时内容文件已存在即冲突</param>
    /// <returns>成功为 <see langword="null"/>；不许覆盖而内容文件已存在时为冲突错误</returns>
    private Error? ReplaceContent(ContainerName container, BlobKey key, string temporary, string dataPath, long length, bool overwrite)
    {
        // 旧内容按此刻磁盘上的实际长度计：调用方开始写入时读到的元数据可能已被并发的覆盖或删除改掉
        var previous = File.Exists(dataPath) ? new FileInfo(dataPath).Length : 0;
        // 允许覆盖：不管目标在不在，直接原子替换
        if (overwrite)
        {
            Replace(temporary, dataPath);
        }
        else if (OperatingSystem.IsWindows())
        {
            // 不许覆盖且在 Windows 上：靠不替换的改名判定谁先占位
            try
            {
                // 调用方先查过元数据，但查与写之间另一个写入方可能已经写入，要由文件系统原子判定谁先占位
                // Windows 的不替换改名（MoveFileEx 不带 MOVEFILE_REPLACE_EXISTING）是一次原子操作，目标已存在就失败；
                // 不用占位再替换：替换要求目标此刻没有被打开，并发写入方探测占位文件的那一下就让占到位的一方以拒绝访问失败
                File.Move(temporary, dataPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(dataPath))
            {
                // 目标已经存在：另一个写入方先占了位；目标不存在的 IO 失败继续往外抛
                return Exists(container, key);
            }
        }
        else
        {
            // 不许覆盖且在其他平台上：先独占建出空文件占位
            try
            {
                // 不用不替换的移动：.NET 在 Unix 上把它实现为先查目标再改名，两步之间别的写入方能抢先，后到的静默覆盖先到的；
                // 独占创建（O_CREAT | O_EXCL）在本地文件系统上原子，目标已存在就失败
                using (new FileStream(dataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                }
            }
            catch (IOException) when (File.Exists(dataPath))
            {
                // 占位文件已存在：另一个写入方先占了位；目标不存在的 IO 失败继续往外抛
                return Exists(container, key);
            }

            try
            {
                // 占到位的才替换：rename 覆盖本进程刚建的空文件，与目标是否被打开无关；读取方要么看不到对象（元数据还没写），要么看到完整内容
                File.Move(temporary, dataPath, overwrite: true);
            }
            catch
            {
                // 换不上：占位的空文件是自己刚建的，删掉它，否则留下一个空对象、以后不覆盖的写入都说已存在
                File.Delete(dataPath);
                throw;
            }
        }

        // 记账：这份预留转成用量，被替换掉的旧内容同时扣除
        _reservedBytes -= length;
        _usedBytes += length - previous;
        return null;
    }

    /// <summary>
    /// 把 <paramref name="source"/> 改名为 <paramref name="destination"/>，目标存在就原子替换
    /// </summary>
    /// <remarks>
    /// 调用方持有配额锁。读取方打开内容与元数据时都容许删除共享：Unix 的 <c>rename(2)</c> 本来就与目标是否被打开无关；Windows 上以 POSIX 语义改名（<see cref="PosixRename"/>），目标正被打开时照样换上，已打开它的读取方读完旧内容。卷不支持这种改名时（SMB 共享、FAT 等）记一次警告，此后用普通的替换改名，目标正被打开时以拒绝访问失败，与以前相同（ADR-0241）
    /// </remarks>
    /// <param name="source">写好的临时文件</param>
    /// <param name="destination">要替换的目标路径</param>
    private void Replace(string source, string destination)
    {
        // Windows 上先试 POSIX 语义的改名，已知卷不支持就不再试
        if (OperatingSystem.IsWindows() && !_withoutPosixRename)
        {
            // 换上了：正在读旧内容的句柄不受影响
            if (PosixRename.TryReplace(source, destination))
            {
                return;
            }

            // 卷拒绝的是这种改名本身，什么都没动：记下来，这次与以后都退回普通的替换改名
            Volatile.Write(ref _withoutPosixRename, true);
            LogPosixRenameUnsupported(_logger, _options.RootPath);
        }

        // 普通的替换改名：非 Windows 平台，以及不支持 POSIX 语义改名的卷
        File.Move(source, destination, overwrite: true);
    }

    /// <summary>
    /// 与对象内容同目录的新临时文件路径（同一卷上原子替换）
    /// </summary>
    /// <remarks>
    /// 目录不存在时建出
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>还没有创建的临时文件的完整路径</returns>
    internal string TemporaryDataPath(ContainerName container, BlobKey key)
    {
        var dataPath = DataPath(container, key);
        Directory.CreateDirectory(Path.GetDirectoryName(dataPath)!);
        return dataPath + TemporaryMarker + Guid.NewGuid().ToString("N");
    }

    /// <summary>
    /// 是不是临时文件
    /// </summary>
    /// <remarks>
    /// 只看文件名：所在目录（键的前缀段）与根路径里出现同样的文字不算
    /// </remarks>
    /// <param name="path">文件路径</param>
    /// <returns>文件名带临时文件片段为真</returns>
    internal static bool IsTemporary(string path) => Path.GetFileName(path).Contains(TemporaryMarker, StringComparison.Ordinal);

    /// <summary>
    /// 内容目录里的一个文件是不是临时文件
    /// </summary>
    /// <remarks>
    /// 旧版的临时文件名与键的编码会重合，没有元数据文件的才是临时文件（ADR-0212）
    /// </remarks>
    /// <param name="data">容器的内容目录</param>
    /// <param name="meta">容器的元数据目录</param>
    /// <param name="file">内容目录里的文件路径</param>
    /// <returns>是新版或旧版的临时文件为真，是对象的内容为假</returns>
    private static bool IsLeftover(string data, string meta, string file)
        => IsTemporary(file) || (IsLegacyTemporary(file) && !File.Exists(Path.Combine(meta, Path.GetRelativePath(data, file) + MetaSuffix)));

    /// <summary>
    /// 文件名是不是旧版临时文件的样子
    /// </summary>
    /// <remarks>
    /// 以 <c>.xihan-tmp-</c> 加 32 位小写十六进制结尾。键也能写成这个样子，内容目录里调用方还要看有没有元数据文件；元数据文件以 <c>.json</c> 结尾，元数据目录里不必再看（ADR-0240）
    /// </remarks>
    /// <param name="path">文件路径</param>
    /// <returns>文件名以旧版临时文件的后缀结尾为真</returns>
    internal static bool IsLegacyTemporary(string path)
    {
        var name = Path.GetFileName(path.AsSpan());
        // 旧版后缀是 GUID 的 32 位十六进制
        const int Suffix = 32;
        // 比标记加后缀还短或正好相等：前面没有键的部分，不会是临时文件
        if (name.Length <= LegacyTemporaryMarker.Length + Suffix)
        {
            return false;
        }

        // 取出末尾那一段，标记要对得上，其后 32 个字符要全是小写十六进制
        var tail = name[^(LegacyTemporaryMarker.Length + Suffix)..];
        return tail.StartsWith(LegacyTemporaryMarker, StringComparison.Ordinal) && !tail[LegacyTemporaryMarker.Length..].ContainsAnyExcept(_lowerHexDigits);
    }

    /// <summary>
    /// 容器目录
    /// </summary>
    /// <param name="container">容器</param>
    /// <returns>容器目录的完整路径</returns>
    internal string ContainerPath(ContainerName container) => Within(Path.Combine(_options.RootPath, container.Value));

    /// <summary>
    /// 删一个对象
    /// </summary>
    /// <remarks>
    /// 内容与元数据都删，更新用量；返回是否存在过
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>内容文件存在过为真，本来就没有为假；IO 失败时为错误</returns>
    private Result<bool> DeleteOne(ContainerName container, BlobKey key)
    {
        try
        {
            // File.Delete 对不存在的文件不报错，但目录不存在会抛出：先判断存在再删
            var dataPath = DataPath(container, key);
            var metaPath = MetaPath(container, key);
            bool existed;
            // 量长度、删除与记账在配额锁里一并完成：并发的覆盖提交要么在前（量到它的长度），要么在后（看到文件已删）
            lock (_quota)
            {
                // 与提交一样在动内容与元数据前后推进代数，不进锁的读取据此发现两步之间被删（ADR-0241）
                Interlocked.Increment(ref _changes);
                try
                {
                    existed = File.Exists(dataPath);
                    // 内容还在：先量长度再删，扣减的就是它此刻占的字节
                    if (existed)
                    {
                        // 读取方正打开着它也能删（读取都容许删除共享），读取方读完打开时的那一版
                        var length = new FileInfo(dataPath).Length;
                        File.Delete(dataPath);
                        _usedBytes = Math.Max(0, _usedBytes - length);
                    }

                    // 元数据在同一个临界区里删：锁外删时，并发的覆盖能在两步之间换上内容与元数据，
                    // 这里再删掉它的元数据，留下没有元数据的新内容（ADR-0239）
                    if (File.Exists(metaPath))
                    {
                        File.Delete(metaPath);
                    }
                }
                finally
                {
                    // 代数回到偶数：这一对删除已经完成，或已经失败停下
                    Interlocked.Increment(ref _changes);
                }
            }

            return Result.Success(existed);
        }
        catch (IOException exception)
        {
            // 文件正被占用之类：没有删成，存储此刻不可用
            return Unavailable(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            // 没有权限删除：存储此刻不可用
            return Unavailable(exception);
        }
    }

    /// <summary>
    /// 读元数据文件
    /// </summary>
    /// <remarks>
    /// 先不进锁读，读的期间 <see cref="_changes"/> 变了就在配额锁里重读，读到的内容存在与否和元数据属于同一刻：以前不核对，先看内容在不在、再打开元数据的两步之间被删的对象以 <see cref="FileNotFoundException"/> 落成 <see cref="ObjectStorageErrors.StoreUnavailable"/>，列举整页失败（ADR-0241）
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>对象的元数据；对象不存在时为无值</returns>
    internal Maybe<BlobMetadata> ReadMetadata(ContainerName container, BlobKey key)
    {
        var before = Volatile.Read(ref _changes);
        // 第一步：此刻没有变更在进行，不进锁试读一次
        if (CanReadWithoutLock(before))
        {
            try
            {
                var read = ReadMetadataCore(container, key);
                // 读的期间没有任何变更：读到的就是完整的一版
                if (Volatile.Read(ref _changes) == before)
                {
                    return read;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && Volatile.Read(ref _changes) != before)
            {
                // 读的期间有变更，异常可能就是它造成的：下面在锁里重读
            }
        }

        // 第二步：不能不进锁读，或读的期间被打断，就在锁里再读
        // 提交与删除在这把锁里成对变更内容与元数据（ADR-0239），锁里重读的这一次不会再被打断
        lock (_quota)
        {
            return ReadMetadataCore(container, key);
        }
    }

    /// <summary>
    /// 读元数据文件
    /// </summary>
    /// <remarks>
    /// 不管锁：调用方核对 <see cref="_changes"/> 或持有配额锁。元数据不超过几 KiB，读完就关。内容文件在而元数据缺失（外部写入）时按文件信息补一份
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>对象的元数据；内容文件不存在时为无值</returns>
    private Maybe<BlobMetadata> ReadMetadataCore(ContainerName container, BlobKey key)
    {
        var dataPath = DataPath(container, key);
        try
        {
            // 以内容文件为准：没有内容就没有这个对象，哪怕还留着元数据
            if (!File.Exists(dataPath))
            {
                return default;
            }

            var metaPath = MetaPath(container, key);
            // 有元数据文件就用它记下的内容
            if (File.Exists(metaPath))
            {
                BlobMetadataDocument? document = null;
                // 容许删除共享：改名刚换上元数据、还没关掉句柄时那个句柄带着删除权限，不容许删除共享的打开以共享冲突失败（ADR-0239）；
                // 读取不进锁，提交正好替换这个元数据文件时，这个句柄也不挡 POSIX 语义的改名
                using (var file = new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    try
                    {
                        document = JsonSerializer.Deserialize(file, FileSystemJsonContext.Default.BlobMetadataDocument);
                    }
                    catch (JsonException exception)
                    {
                        // 本存储原子替换元数据，写不坏它：是被外部改坏的。内容还在，记一条日志后按没有元数据处理
                        LogMetadataDamaged(_logger, container.Value, key.Value, exception);
                    }
                }

                // 文件内容是 JSON 的 null 或已损坏时当作没有元数据，按下面的文件信息补
                if (document is not null)
                {
                    return ToMetadata(key, document);
                }
            }

            // 没有可用的元数据：长度与修改时刻取自文件，以修改时刻充当 ETag
            var info = new FileInfo(dataPath);
            return new BlobMetadata
            {
                Key = key,
                Length = info.Length,
                ContentType = BlobPutOptions.DefaultContentType,
                ETag = info.LastWriteTimeUtc.Ticks.ToString("x", System.Globalization.CultureInfo.InvariantCulture),
                LastModified = new DateTimeOffset(info.LastWriteTimeUtc),
                Metadata = new Dictionary<string, string>(StringComparer.Ordinal),
            };
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // 两步之间被删掉了（先删内容、后删元数据）：进程内的删除由调用方按代数发现并在锁里重读，
            // 共享目录的另一个进程删的无从核对，按不存在
            return default;
        }
    }

    /// <summary>
    /// 元数据文件 → 元数据
    /// </summary>
    /// <param name="key">对象键</param>
    /// <param name="document">元数据文件的内容</param>
    /// <returns>对外交出的元数据</returns>
    private static BlobMetadata ToMetadata(BlobKey key, BlobMetadataDocument document)
        => new()
        {
            Key = key,
            Length = document.Length,
            ContentType = document.ContentType,
            ETag = document.ETag,
            LastModified = document.LastModified,
            Metadata = document.Metadata,
        };

    /// <summary>
    /// 为将要写入的 <paramref name="bytes"/> 字节预留额度
    /// </summary>
    /// <remarks>
    /// <paramref name="held"/> 是调用方这次写入已经预留的字节。已用量加全部预留量仍在总配额内才预留，并计入 <paramref name="held"/>；预留不到时在同一把锁里退还 <paramref name="held"/> 并清零，调用方不必再释放。返回是否预留成功（ADR-0238）
    /// </remarks>
    /// <param name="bytes">这一段要写的字节数</param>
    /// <param name="held">这次写入已预留的字节；成功时累加，被拒时退还并清零</param>
    /// <returns>预留到为真；总配额不够为假</returns>
    internal bool TryReserve(long bytes, ref long held)
    {
        // 判定与预留在同一把锁内，并发写入合计也超不过总配额
        lock (_quota)
        {
            // 用量尚未扫描时是负数，按 0 计
            if (Math.Max(_usedBytes, 0) + _reservedBytes + bytes > _options.MaxTotalBytes)
            {
                // 被拒的写入方不会再用这份预留，判定的同一个临界区里就退还：留到关掉临时文件之后再退，
                // 同时被拒的几个写入方互相看到对方还没退的额度，单独放得下的那个也一起被拒，谁都写不成；
                // 当场退还之后，争用总配额的写入方只剩一个时它的下一段总能预留到
                _reservedBytes -= held;
                held = 0;
                return false;
            }

            _reservedBytes += bytes;
            held += bytes;
            return true;
        }
    }

    /// <summary>
    /// 把临时文件换到 <paramref name="path"/>，并把它的预留转成用量
    /// </summary>
    /// <remarks>
    /// 调用方已为 <paramref name="length"/> 预留了额度。改名与记账在配额锁里一并完成：目标已存在时按它此刻的实际长度扣减（同一编号、同样内容的分片再传会替换同名文件）。改名失败时释放预留并抛出
    /// </remarks>
    /// <param name="temporary">写好的临时文件</param>
    /// <param name="path">目标路径</param>
    /// <param name="length">临时文件的字节数，等于已预留的额度</param>
    internal void ReplaceCounted(string temporary, string path, long length)
    {
        try
        {
            // 量旧文件、改名与记账在同一把锁内，扣减的一定是被换掉的那个文件
            lock (_quota)
            {
                var previous = File.Exists(path) ? new FileInfo(path).Length : 0;
                File.Move(temporary, path, overwrite: true);
                _reservedBytes -= length;
                _usedBytes += length - previous;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 没换上去：预留没有变成用量，退还后让调用方处理异常
            Release(length);
            throw;
        }
    }

    /// <summary>
    /// 删掉一个计入用量的文件，并扣减它此刻的实际长度
    /// </summary>
    /// <remarks>
    /// 量长度、删除与记账在配额锁里一并完成，并发删除同一个文件只扣一次；文件不存在时什么也不做
    /// </remarks>
    /// <param name="path">要删的文件路径</param>
    internal void DeleteCounted(string path)
    {
        // 查、量、删与记账在同一把锁内，同一个文件不会扣两次
        lock (_quota)
        {
            // 已被别人删掉：它的字节也已由那一方扣过
            if (!File.Exists(path))
            {
                return;
            }

            var length = new FileInfo(path).Length;
            File.Delete(path);
            _usedBytes = Math.Max(0, _usedBytes - length);
        }
    }

    /// <summary>
    /// 释放没有用上的预留
    /// </summary>
    /// <param name="bytes">要释放的字节数；不大于 0 时什么也不做</param>
    internal void Release(long bytes)
    {
        // 没有要退还的：预留已经转成用量或当场退过，不必进锁
        if (bytes <= 0)
        {
            return;
        }

        lock (_quota)
        {
            _reservedBytes -= bytes;
        }
    }

    /// <summary>
    /// 没有扫描过时按空目录起算，让不经宿主直接构造的存储也能用
    /// </summary>
    private void EnsureInitialized()
    {
        // 判断与置零在同一把锁内，不会覆盖掉并发写入刚记下的用量
        lock (_quota)
        {
            // 负数表示从没扫描过：从 0 起算；扫描过的保持不变
            if (_usedBytes < 0)
            {
                _usedBytes = 0;
            }
        }

        Directory.CreateDirectory(_options.RootPath);
    }

    /// <summary>
    /// 内容文件路径
    /// </summary>
    /// <remarks>
    /// 键的段按 <see cref="BlobPathEncoding"/> 编码后映射为子目录。结果必须落在根目录内（键文法已排除 <c>..</c>，这里再守一道）
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>内容文件的完整路径</returns>
    private string DataPath(ContainerName container, BlobKey key) => Within(Path.Combine(_options.RootPath, container.Value, DataDirectory, BlobPathEncoding.ToRelativePath(key)));

    /// <summary>
    /// 元数据文件路径
    /// </summary>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>元数据文件的完整路径</returns>
    private string MetaPath(ContainerName container, BlobKey key) => Within(Path.Combine(_options.RootPath, container.Value, MetaDirectory, BlobPathEncoding.ToRelativePath(key) + MetaSuffix));

    /// <summary>
    /// 路径必须在根目录之内
    /// </summary>
    /// <param name="path">拼出来的路径</param>
    /// <returns>规范化后的完整路径</returns>
    private string Within(string path)
    {
        // 先规范化再比较，路径里的相对段不会绕过检查
        var full = Path.GetFullPath(path);
        // 根路径已去掉结尾分隔符，只有文件系统的根目录（C:\、/）还以分隔符结尾，不能再补一个
        var root = _options.RootPath;
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.Ordinal)
            ? full
            : throw new InvalidOperationException($"Path '{full}' escapes the object storage root '{_options.RootPath}'.");
    }

    /// <summary>
    /// 续页标记：上一页最后一个键的 Base64Url
    /// </summary>
    /// <param name="lastKey">上一页最后一个键</param>
    /// <returns>可以放进 URL 的续页标记</returns>
    private static string EncodeToken(string lastKey) => Convert.ToBase64String(Encoding.UTF8.GetBytes(lastKey)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// 解析续页标记
    /// </summary>
    /// <remarks>
    /// 不合法当作从头开始
    /// </remarks>
    /// <param name="token">调用方传回的续页标记</param>
    /// <returns>上一页最后一个键；标记不合法时为 <see langword="null"/></returns>
    private static string? DecodeToken(string token)
    {
        try
        {
            // 还原成标准 Base64：换回两个字符，并补上编码时去掉的等号
            var padded = token.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - (padded.Length % 4)) % 4);
            return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
        }
        catch (FormatException)
        {
            // 不是本存储发出的标记：从头列起
            return null;
        }
    }

    /// <summary>
    /// 不存在
    /// </summary>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>找不到对象的错误，带容器与键</returns>
    internal static Error NotFound(ContainerName container, BlobKey key)
        => Error.NotFound(ObjectStorageErrors.BlobNotFound, ObjectStorageMessages.BlobNotFound, MessageArguments.Of(("container", container.Value), ("key", key.Value)));

    /// <summary>
    /// 已存在且不允许覆盖
    /// </summary>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <returns>对象已存在的冲突错误，带容器与键</returns>
    internal static Error Exists(ContainerName container, BlobKey key)
        => Error.Conflict(ObjectStorageErrors.BlobExists, ObjectStorageMessages.BlobExists, MessageArguments.Of(("container", container.Value), ("key", key.Value)));

    /// <summary>
    /// 超配额
    /// </summary>
    /// <param name="requested">到被拒时为止这次写入需要的字节数</param>
    /// <returns>超配额的错误，带上限与需要的字节数</returns>
    internal Error QuotaExceeded(long requested)
        => Error.Unavailable(ObjectStorageErrors.QuotaExceeded, ObjectStorageMessages.QuotaExceeded, MessageArguments.Of(("limit", Math.Min(_options.MaxTotalBytes, _options.MaxBlobBytes)), ("requested", requested)));

    /// <summary>
    /// IO 失败
    /// </summary>
    /// <remarks>
    /// IO 异常的消息常带服务器上的完整路径，而这个错误会返回给调用方：<c>reason</c> 只写类型，完整异常只进日志
    /// </remarks>
    /// <param name="exception">异常</param>
    /// <returns>存储不可用的错误，只带异常类型名</returns>
    internal Error Unavailable(Exception exception)
    {
        LogIoFailed(_logger, exception);
        var type = exception.GetType();
        return Error.Unavailable(ObjectStorageErrors.StoreUnavailable, ObjectStorageMessages.StoreUnavailable, MessageArguments.Of(("reason", type.FullName ?? type.Name)));
    }

    /// <summary>
    /// 记下没删干净的分片上传目录
    /// </summary>
    /// <param name="upload">已完成或已过期的上传</param>
    /// <param name="exception">删除时的异常</param>
    internal void ReportStagedPartsLeft(BlobMultipartUpload upload, Exception exception)
        => LogStagedPartsLeft(_logger, upload.UploadId, exception);

    /// <summary>
    /// 记下过期清理跳过的上传目录
    /// </summary>
    /// <param name="directory">清不掉的上传目录；整个容器的上传都列不出时为它们的上级目录</param>
    /// <param name="exception">读清单、列目录或删除时的异常</param>
    internal void ReportUploadNotCleaned(string directory, Exception exception)
        => LogUploadNotCleaned(_logger, Path.GetRelativePath(_options.RootPath, directory), exception);

    /// <summary>
    /// 记下启动扫描时列不出内容、没有计入用量的上传目录
    /// </summary>
    /// <param name="directory">上传目录的完整路径</param>
    /// <param name="exception">列目录时的异常</param>
    internal void ReportUploadNotCounted(string directory, Exception exception)
        => LogUploadNotCounted(_logger, Path.GetRelativePath(_options.RootPath, directory), exception);

    /// <summary>
    /// IO 失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "A file system operation of the blob store failed.")]
    private static partial void LogIoFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 删不掉没有换上去的临时文件
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="file">相对存储根目录的路径</param>
    /// <param name="exception">删除时的异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The temporary file '{File}' left by an unfinished write could not be removed; it stays on disk without counting towards the quota until a later startup removes it.")]
    private static partial void LogTemporaryNotRemoved(ILogger logger, string file, Exception exception);

    /// <summary>
    /// 分片上传已经完成或过期，目录却没删干净
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="upload">上传标识</param>
    /// <param name="exception">删除时的异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The staged parts of the finished or expired upload '{Upload}' could not be removed; the periodic cleanup retries.")]
    private static partial void LogStagedPartsLeft(ILogger logger, string upload, Exception exception);

    /// <summary>
    /// 过期清理跳过了一个清不掉的上传目录
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="directory">相对存储根目录的路径</param>
    /// <param name="exception">读清单、列目录或删除时的异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The cleanup of expired multipart uploads skipped '{Directory}' because it could not be read or removed; a later cleanup retries.")]
    private static partial void LogUploadNotCleaned(ILogger logger, string directory, Exception exception);

    /// <summary>
    /// 启动扫描列不出一个上传目录的内容
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="directory">相对存储根目录的路径</param>
    /// <param name="exception">列目录时的异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The multipart upload directory '{Directory}' could not be listed; its staged parts are not counted towards the quota.")]
    private static partial void LogUploadNotCounted(ILogger logger, string directory, Exception exception);

    /// <summary>
    /// 元数据文件已损坏
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="exception">解析时的异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The metadata file of the blob '{Container}/{Key}' is damaged; its metadata is rebuilt from the content file until the blob is written again.")]
    private static partial void LogMetadataDamaged(ILogger logger, string container, string key, Exception exception);

    /// <summary>
    /// 卷不支持 POSIX 语义的替换改名
    /// </summary>
    /// <remarks>
    /// 每个存储只记一次：此后正被读取的对象覆盖时以拒绝访问失败
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="rootPath">存储的根目录</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The volume under '{RootPath}' does not support replacing a file with POSIX semantics; overwriting a blob while it is being read fails until the reader closes it.")]
    private static partial void LogPosixRenameUnsupported(ILogger logger, string rootPath);
}
