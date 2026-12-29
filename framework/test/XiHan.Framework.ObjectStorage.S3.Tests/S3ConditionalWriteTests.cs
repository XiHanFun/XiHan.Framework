// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Listing;
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.ObjectStorage.Abstractions.Stores;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.ObjectStorage.S3.Tests;

/// <summary>
/// 条件写入探测、启动时的配置错误即失败与关闭条件写入
/// </summary>
/// <remarks>
/// 启动时探明不认、被拒绝、缺桶都启动失败（ADR-0089、ADR-0090、ADR-0093）。探测的判定与失败原因用内存替身 <see cref="FakeS3Client"/> 核对，不连服务（启动时连不上之后的后台重试见 <see cref="S3ConditionalWriteRetryTests"/>）；对真实服务的用例在设置 <c>XIHAN_TEST_S3</c>（认条件写入，如 RustFS）或 <c>XIHAN_TEST_S3_UNCONDITIONAL</c>（不认，如 Zenko CloudServer）时执行
/// </remarks>
public sealed class S3ConditionalWriteTests
{
    /// <summary>
    /// 替身里的探测桶
    /// </summary>
    private const string Bucket = "probe";

    /// <summary>
    /// 探测键
    /// </summary>
    private const string Key = S3ConditionalWriteProbe.ProbeKey;

    [Fact]
    public async Task StoreOperation_ReportsOnlyTheExceptionType_AndLogsTheFullException()
    {
        const string secret = "s3.internal:9000";
        var logs = new LogCapture();
        var fake = FakeS3Client.Create(Bucket);
        fake.Fault = static _ => new HttpRequestException($"Connection refused by {secret}.");
        var store = new S3BlobStore(fake.AsClient(), Options(), TimeProvider.System, logs);

        var failed = await store.PutAsync(new ContainerName(Bucket), new BlobKey("a.txt"), Encoding.UTF8.GetBytes("a"), BlobPutOptions.Default, CancellationToken.None);

        Assert.Equal(ObjectStorageErrors.StoreUnavailable, failed.Error?.Code);
        Assert.Equal(typeof(HttpRequestException).FullName, failed.Error?.Details?["reason"]);
        Assert.DoesNotContain(secret, failed.Error?.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(Assert.Single(logs.Entries, static entry => entry.Exception is not null && entry.Category == typeof(S3BlobStore).FullName).Exception);
    }

    [Theory]
    [InlineData(true, ObjectStorageErrors.BlobExists)]
    [InlineData(false, ObjectStorageErrors.StoreUnavailable)]
    public async Task ConcurrentConflict_IsExistsOnlyWhenTheBlobIsThere(bool written, string expected)
    {
        var (container, key) = (new ContainerName(Bucket), new BlobKey("a.txt"));
        var fake = FakeS3Client.Create(Bucket);
        var store = new S3BlobStore(fake.AsClient(), Options(), TimeProvider.System, NullLoggerFactory.Instance);
        var upload = (await store.StartAsync(container, key, new BlobPutOptions { Overwrite = false }, CancellationToken.None)).ValueOrThrow();
        var part = (await store.UploadPartAsync(upload, 1, new MemoryStream([1]), CancellationToken.None)).ValueOrThrow();

        // 写入途中碰上别人对同一个键的操作：S3 回 409，对方可能是写进去了，也可能是删掉了
        fake.Fault = request =>
        {
            if (request is not ("PutObject" or "CompleteMultipartUpload"))
            {
                return null;
            }

            if (written)
            {
                fake.Add(Bucket, key.Value);
            }

            return FakeS3Client.ServiceError(HttpStatusCode.Conflict, "ConditionalRequestConflict");
        };

        Assert.Equal(expected, (await store.CompleteAsync(upload, [part], CancellationToken.None)).Error?.Code);
        fake.Remove(Bucket, key.Value);
        Assert.Equal(expected, (await store.PutAsync(container, key, new byte[] { 1 }, new BlobPutOptions { Overwrite = false }, CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public async Task RejectedPartList_ReportsTheCode_NotTheServersText()
    {
        var logs = new LogCapture();
        var fake = FakeS3Client.Create(Bucket);
        var store = new S3BlobStore(fake.AsClient(), Options(), TimeProvider.System, logs);
        fake.Fault = static request => request == "CompleteMultipartUpload" ? FakeS3Client.ServiceError(HttpStatusCode.BadRequest, "InvalidPart") : null;

        var failed = await store.CompleteAsync(new BlobMultipartUpload(new ContainerName(Bucket), new BlobKey("b.bin"), "upload") { Overwrite = true }, [new BlobPart(1, "a", 1)], CancellationToken.None);

        Assert.Equal((ObjectStorageErrors.PartsInvalid, "InvalidPart"), (failed.Error?.Code, failed.Error?.Details?["reason"]));
        Assert.Contains(logs.Entries, static entry => entry.Exception is { Message: "Simulated InvalidPart." });
    }

    [Theory]
    [InlineData(10L, 5L, "bytes=10-14")]
    [InlineData(10L, long.MaxValue, "bytes=10-")]
    [InlineData(long.MaxValue, 1L, "bytes=9223372036854775807-9223372036854775807")]
    public async Task RangedRead_PastTheLargestOffset_ReadsToTheEnd(long offset, long length, string expected)
    {
        var fake = FakeS3Client.Create(Bucket);
        var store = new S3BlobStore(fake.AsClient(), Options(), TimeProvider.System, NullLoggerFactory.Instance);

        await Assert.ThrowsAsync<NotSupportedException>(async () => await store.GetAsync(new ContainerName(Bucket), new BlobKey("a.txt"), new BlobRange(offset, length), CancellationToken.None));

        Assert.Equal(expected, fake.RequestedRange);
    }

    [Fact]
    public async Task Completion_ChecksThePartListLocally_WithTheSharedRules_BeforeAnyRequest()
    {
        var fake = FakeS3Client.Create(Bucket);
        var store = new S3BlobStore(fake.AsClient(), Options(), TimeProvider.System, NullLoggerFactory.Instance);
        var upload = new BlobMultipartUpload(new ContainerName(Bucket), new BlobKey("b.bin"), "upload") { Overwrite = true };

        Assert.Equal(ObjectStorageMessages.PartsEmpty, (await store.CompleteAsync(upload, [], CancellationToken.None)).Error?.MessageKey);
        Assert.Equal(ObjectStorageMessages.PartsUnordered, (await store.CompleteAsync(upload, [new BlobPart(2, "a", 1), new BlobPart(1, "b", 1)], CancellationToken.None)).Error?.MessageKey);
        // 清单里有 null 是编程错误：与文件系统实现一样抛 ArgumentException，原先在这里是 NullReferenceException
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.CompleteAsync(upload, [new BlobPart(1, "a", 1), null!], CancellationToken.None));
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task Probe_PassesOnAServiceThatHonoursConditions_AndKeepsOnlyTheProbeKey()
    {
        var fake = FakeS3Client.Create(Bucket);

        Assert.True((await Probe(fake, multipart: true)).IsSuccess);
        Assert.Equal(["PutObject", "PutObject", "InitiateMultipartUpload", "UploadPart", "CompleteMultipartUpload", "AbortMultipartUpload"], fake.Requests);
        Assert.True(fake.Contains(Bucket, Key));
        Assert.Equal(0, fake.OpenUploads);

        // 再探一次：探测键已在，第一次写入就被拒，即已证明；被拒的分片上传同样放弃
        Assert.True((await Probe(fake, multipart: true)).IsSuccess);
        Assert.Equal(["PutObject", "InitiateMultipartUpload", "UploadPart", "CompleteMultipartUpload", "AbortMultipartUpload"], fake.Requests.Skip(6));
        Assert.Equal(0, fake.OpenUploads);

        // 不提供分片上传时只探单次写入
        Assert.True((await Probe(fake, multipart: false)).IsSuccess);
        Assert.Equal(["PutObject"], fake.Requests.Skip(11));

        // 探测键在保留前缀下：业务键写不进它，列举跳过它（ADR-0090）
        Assert.True(BlobKey.IsReserved(Key));
        Assert.False(BlobKey.IsValid(Key));
    }

    [Fact]
    public async Task Probe_ReportsAServiceThatIgnoresConditions_AsUnsupported()
    {
        var ignoring = FakeS3Client.Create(Bucket);
        ignoring.HonoursPutCondition = false;
        var put = await Probe(ignoring, multipart: true);
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, put.Error?.Code);
        Assert.Equal(ObjectStorageMessages.ConditionalWriteUnsupported, put.Error?.MessageKey);
        Assert.Equal((Bucket, "PutObject"), ((string?)put.Error!.Details!["bucket"], (string?)put.Error.Details["operation"]));
        Assert.Equal(["PutObject", "PutObject"], ignoring.Requests);

        // 单次写入认条件、分片上传的完成不认：分片上传的不覆盖保证不了，同样失败；完成了的上传不必放弃
        var partial = FakeS3Client.Create(Bucket);
        partial.HonoursCompleteCondition = false;
        var complete = await Probe(partial, multipart: true);
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, complete.Error?.Code);
        Assert.Equal("CompleteMultipartUpload", complete.Error!.Details!["operation"]);
        Assert.DoesNotContain("AbortMultipartUpload", partial.Requests);
        Assert.Equal(0, partial.OpenUploads);

        // 服务明说没实现（501）也是不认
        var notImplemented = FakeS3Client.Create(Bucket);
        notImplemented.Fault = static request => request == "PutObject" ? FakeS3Client.ServiceError(HttpStatusCode.NotImplemented, "NotImplemented") : null;
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, (await Probe(notImplemented, multipart: true)).Error?.Code);
    }

    [Fact]
    public async Task Probe_DistinguishesDeniedMissingBucketAndUnreachable()
    {
        // 被拒绝：凭据无效或无权写探测键
        var denied = FakeS3Client.Create(Bucket);
        denied.Fault = static request => request == "PutObject" ? FakeS3Client.ServiceError(HttpStatusCode.Forbidden, "AccessDenied") : null;
        var refused = await Probe(denied, multipart: true);
        Assert.Equal(ObjectStorageErrors.ProbeDenied, refused.Error?.Code);
        Assert.Equal(ObjectStorageMessages.ConditionalWriteProbeDenied, refused.Error?.MessageKey);
        Assert.Equal(("PutObject", "AccessDenied", Key), ((string?)refused.Error!.Details!["operation"], (string?)refused.Error.Details["reason"], (string?)refused.Error.Details["key"]));

        // 被拒的分片上传放弃不了（缺放弃分片上传的权限）同样是被拒绝，报出是哪一步
        var abortDenied = FakeS3Client.Create(Bucket);
        abortDenied.Fault = static request => request == "AbortMultipartUpload" ? FakeS3Client.ServiceError(HttpStatusCode.Forbidden, "AccessDenied") : null;
        var abort = await Probe(abortDenied, multipart: true);
        Assert.Equal(ObjectStorageErrors.ProbeDenied, abort.Error?.Code);
        Assert.Equal("AbortMultipartUpload", abort.Error!.Details!["operation"]);

        // 桶不存在
        var missing = await Probe(FakeS3Client.Create(), multipart: true);
        Assert.Equal(ObjectStorageErrors.BlobNotFound, missing.Error?.Code);
        Assert.Equal(ObjectStorageMessages.ConditionalWriteProbeBucketMissing, missing.Error?.MessageKey);

        // 连不上：网络错误，原因带上是哪一步
        var unreachable = FakeS3Client.Create(Bucket);
        unreachable.Fault = static request => request == "PutObject" ? new HttpRequestException("Connection refused.") : null;
        var down = await Probe(unreachable, multipart: true);
        Assert.Equal(ObjectStorageErrors.StoreUnavailable, down.Error?.Code);
        // 只写步骤与异常类型：SDK 的异常消息可能带端点与桶名，完整异常交给调用方记日志
        Assert.Contains(typeof(HttpRequestException).FullName!, (string?)down.Error!.Details!["reason"], StringComparison.Ordinal);
        Assert.DoesNotContain("Connection refused.", (string?)down.Error.Details["reason"], StringComparison.Ordinal);
        var reported = new List<(string Operation, Exception Exception)>();
        await S3ConditionalWriteProbe.RunAsync(unreachable.AsClient(), Options(), multipart: true, TimeProvider.System, (operation, exception) => reported.Add((operation, exception)), static _ => { }, CancellationToken.None);
        Assert.IsType<HttpRequestException>(Assert.Single(reported).Exception);

        // 分片上传中途出错：尽力放弃上传，报原来的错误
        var broken = FakeS3Client.Create(Bucket);
        broken.Fault = static request => request == "UploadPart" ? new HttpRequestException("Connection reset.") : null;
        Assert.Equal(ObjectStorageErrors.StoreUnavailable, (await Probe(broken, multipart: true)).Error?.Code);
        Assert.Equal("AbortMultipartUpload", broken.Requests[^1]);
        Assert.Equal(0, broken.OpenUploads);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("upload id")]
    public async Task Probe_AnInitiateAnswerWithoutAUsableUploadId_IsAnUnusableAnswer_AndSendsNoPart(string? uploadId)
    {
        // 发起分片上传的应答没有可用的上传标识（ADR-0313）：以前拿着它照样发上传分片，报成上传分片那一步的服务端错误
        var fake = FakeS3Client.Create(Bucket);
        fake.NextUploadId = () => uploadId;
        var reported = new List<string>();
        var initiated = new List<bool>();

        var result = await S3ConditionalWriteProbe.RunAsync(fake.AsClient(), Options(), multipart: true, TimeProvider.System, (operation, _) => reported.Add(operation), initiated.Add, CancellationToken.None);

        // 与其余服务端错误同一类（尚未确认）：reason 写明是发起那一步的应答缺了上传标识，不带应答里的值；没有异常可报
        Assert.Equal(ObjectStorageErrors.StoreUnavailable, result.Error?.Code);
        var reason = (string?)result.Error!.Details!["reason"] ?? string.Empty;
        Assert.Contains("CreateMultipartUpload", reason, StringComparison.Ordinal);
        Assert.Contains("UploadId", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("upload id", reason, StringComparison.Ordinal);
        Assert.Empty(reported);

        // 不发上传分片，也放弃不了（没有标识）；调用方得知发起的应答缺上传标识，据此退避（ADR-0317）
        Assert.Equal(["PutObject", "PutObject", "InitiateMultipartUpload"], fake.Requests);
        Assert.Equal([false], initiated);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\"\"")]
    [InlineData(" ")]
    public async Task Probe_AnUploadPartAnswerWithoutAUsableETag_IsAnUnusableAnswer_AbortsTheUpload_AndSendsNoCompletion(string? etag)
    {
        // 上传分片的应答没有可用的 ETag（ADR-0322）：以前拿空的 ETag 照样发带条件的完成，结论取决于服务先判条件还是先判分片
        var fake = FakeS3Client.Create(Bucket);
        fake.NextPartETag = () => etag;
        var reported = new List<string>();
        var initiated = new List<bool>();

        var result = await S3ConditionalWriteProbe.RunAsync(fake.AsClient(), Options(), multipart: true, TimeProvider.System, (operation, _) => reported.Add(operation), initiated.Add, CancellationToken.None);

        // 与发起缺上传标识一样是尚未确认：reason 写明是上传分片那一步的应答缺了 ETag，不带应答里的值；没有异常可报
        Assert.Equal(ObjectStorageErrors.StoreUnavailable, result.Error?.Code);
        var reason = (string?)result.Error!.Details!["reason"] ?? string.Empty;
        Assert.Equal(S3ConditionalWriteProbe.PartETagMissingReason, reason);
        Assert.Contains("UploadPart", reason, StringComparison.Ordinal);
        Assert.Contains("ETag", reason, StringComparison.Ordinal);
        Assert.Empty(reported);

        // 不发完成；有上传标识，放弃这个上传，不留未完成的上传。发起的应答带着上传标识，不计入缺上传标识的退避（ADR-0317）
        Assert.Equal(["PutObject", "PutObject", "InitiateMultipartUpload", "UploadPart", "AbortMultipartUpload"], fake.Requests);
        Assert.Equal(0, fake.OpenUploads);
        Assert.Equal([true], initiated);
    }

    [Fact]
    public async Task Probe_AFailedAbort_AfterAnUploadPartWithoutAnETag_DoesNotHideTheAnswer()
    {
        // 放弃只是尽力而为：放弃失败时结论仍是上传分片的应答缺 ETag，未完成的上传留给桶的生命周期规则
        var fake = FakeS3Client.Create(Bucket);
        fake.NextPartETag = static () => null;
        fake.Fault = static request => request == "AbortMultipartUpload" ? new HttpRequestException("Connection reset.") : null;

        var result = await S3ConditionalWriteProbe.RunAsync(fake.AsClient(), Options(), multipart: true, TimeProvider.System, static (_, _) => { }, static _ => { }, CancellationToken.None);

        Assert.Equal(S3ConditionalWriteProbe.PartETagMissingReason, (string?)result.Error?.Details!["reason"]);
        Assert.Equal("AbortMultipartUpload", fake.Requests[^1]);
        Assert.DoesNotContain("CompleteMultipartUpload", fake.Requests);
    }

    [Fact]
    public async Task Probe_CreatesTheMissingBucket_WhenEnsureBucketsIsOn_AndReportsADeniedCreation()
    {
        var fake = FakeS3Client.Create();

        Assert.True((await Probe(fake, multipart: false, ensureBuckets: true)).IsSuccess);
        Assert.Equal(["PutObject", "PutBucket", "PutObject", "PutObject"], fake.Requests);

        // 建桶被拒：报出是建桶这一步
        var denied = FakeS3Client.Create();
        denied.Fault = static request => request == "PutBucket" ? FakeS3Client.ServiceError(HttpStatusCode.Forbidden, "AccessDenied") : null;
        var refused = await Probe(denied, multipart: false, ensureBuckets: true);
        Assert.Equal(ObjectStorageErrors.ProbeDenied, refused.Error?.Code);
        Assert.Equal("CreateBucket", refused.Error!.Details!["operation"]);
    }

    [Fact]
    public async Task Probe_TimesOut_AsUnavailable_OnTheInjectedClock()
    {
        var fake = FakeS3Client.Create(Bucket);
        fake.Hang = "PutObject";
        var clock = new FakeTimeProvider();
        var options = Options(TimeSpan.FromSeconds(5));

        var probing = S3ConditionalWriteProbe.RunAsync(fake.AsClient(), options, multipart: true, clock, static (_, _) => { }, static _ => { }, CancellationToken.None).AsTask();
        Assert.False(probing.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(5));
        var result = await probing;

        Assert.Equal(ObjectStorageErrors.StoreUnavailable, result.Error?.Code);
        Assert.Contains("no response within 5 s", (string?)result.Error!.Details!["reason"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_CallerCancellation_Propagates()
    {
        var fake = FakeS3Client.Create(Bucket);
        fake.Hang = "PutObject";
        using var cancellation = new CancellationTokenSource();

        var probing = S3ConditionalWriteProbe.RunAsync(fake.AsClient(), Options(), multipart: true, new FakeTimeProvider(), static (_, _) => { }, static _ => { }, cancellation.Token).AsTask();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probing);
    }

    [Fact]
    public async Task Probe_ConcurrentInstances_AllConcludeTheSame()
    {
        // 多个实例同时启动、共用一个探测键：先到的写入成功，其余第一次就被拒，结论都是"认条件写入"
        var honouring = FakeS3Client.Create(Bucket);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Probe(honouring, multipart: true)));
        Assert.All(results, static r => Assert.True(r.IsSuccess));
        Assert.Equal(0, honouring.OpenUploads);

        var ignoring = FakeS3Client.Create(Bucket);
        ignoring.HonoursPutCondition = false;
        results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Probe(ignoring, multipart: true)));
        Assert.All(results, static r => Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, r.Error?.Code));
    }

    [Fact]
    public async Task Startup_Fails_WhenTheServiceIgnoresConditionalWrites()
    {
        var fake = FakeS3Client.Create(Bucket);
        fake.HonoursPutCondition = false;

        var failed = await Assert.ThrowsAsync<FrameworkException>(() => StartAsync(fake));
        Assert.Equal(KernelErrors.FeatureStartFailed, failed.Code);
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, Assert.IsType<FrameworkException>(failed.InnerException).Code);
    }

    [Fact]
    public async Task Startup_Fails_WhenTheProbeIsDenied_OrTheProbeBucketIsMissing()
    {
        // 被拒绝：配置错误，启动这一刻就报出来（ADR-0093），内层是被拒的错误码，消息带出是哪一步
        var denied = FakeS3Client.Create(Bucket);
        denied.Fault = static request => request == "PutObject" ? FakeS3Client.ServiceError(HttpStatusCode.Forbidden, "AccessDenied") : null;
        var clock = new FakeTimeProvider();
        var logs = new LogCapture();
        var failed = await Assert.ThrowsAsync<FrameworkException>(() => StartAsync(denied, clock, logs));
        Assert.Equal(KernelErrors.FeatureStartFailed, failed.Code);
        var inner = Assert.IsType<FrameworkException>(failed.InnerException);
        Assert.Equal(ObjectStorageErrors.ProbeDenied, inner.Code);
        Assert.Contains("AccessDenied", inner.Message, StringComparison.Ordinal);

        // 不起后台重试：推进时钟不再探测；启动失败本身就是报告，条件写入的状态不另记"后台重试"的日志
        var requests = denied.Requests.Count;
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(requests, denied.Requests.Count);
        Assert.DoesNotContain(logs.Entries, static e => e.Category == typeof(S3ConditionalWriteGate).FullName);

        // 探测桶不存在：同样启动失败，消息指出桶名
        var missing = await Assert.ThrowsAsync<FrameworkException>(() => StartAsync(FakeS3Client.Create(), new FakeTimeProvider()));
        Assert.Equal(KernelErrors.FeatureStartFailed, missing.Code);
        inner = Assert.IsType<FrameworkException>(missing.InnerException);
        Assert.Equal(ObjectStorageErrors.BlobNotFound, inner.Code);

        // 开了 EnsureBuckets：缺桶先建，启动通过
        var ensured = FakeS3Client.Create();
        await using var host = await StartAsync(ensured, ("XiHan:ObjectStorage:S3:EnsureBuckets", "true"));
        Assert.Contains("PutBucket", ensured.Requests);
        Assert.Equal("confirmed", Assert.Single(host.App.Health().Contributions, static c => c.Name == S3ObjectStorageFeature.HealthName).Data["conditionalWrites"]);
    }

    [Fact]
    public async Task NamedStore_IsNotCreated_WhenTheProbeIsDenied_OrTheProbeBucketIsMissing()
    {
        var denied = FakeS3Client.Create(Bucket);
        denied.Fault = static request => request == "PutObject" ? FakeS3Client.ServiceError(HttpStatusCode.Forbidden, "AccessDenied") : null;
        var missing = FakeS3Client.Create();
        var provider = new S3BlobStoreProvider(new FakeTimeProvider(), NullLoggerFactory.Instance, options => options.ServiceUrl == "http://denied:9000" ? denied.AsClient() : missing.AsClient());
        var registry = new BlobStores([provider], TimeProvider.System, NullLoggerFactory.Instance);
        await using (registry)
        {
            // 配置错误在登记实例时就报给调用方：注册表原样返回 Provider 的错误码，不登记
            var refused = await registry.GetOrAddAsync(new BlobStoreDefinition("denied", "s3", new Dictionary<string, string> { ["ServiceUrl"] = "http://denied:9000", ["HealthBucket"] = Bucket, ["AccessKey"] = "key", ["SecretKey"] = "secret" }), CancellationToken.None);
            Assert.Equal(ObjectStorageErrors.ProbeDenied, refused.Error?.Code);
            var absent = await registry.GetOrAddAsync(new BlobStoreDefinition("absent", "s3", new Dictionary<string, string> { ["ServiceUrl"] = "http://missing:9000", ["HealthBucket"] = Bucket, ["AccessKey"] = "key", ["SecretKey"] = "secret" }), CancellationToken.None);
            Assert.Equal(ObjectStorageErrors.BlobNotFound, absent.Error?.Code);
            Assert.Empty(registry.Names);

            // 下次取用重新探测：桶建好后建出
            missing.AddBucket(Bucket);
            Assert.True((await registry.GetOrAddAsync(new BlobStoreDefinition("absent", "s3", new Dictionary<string, string> { ["ServiceUrl"] = "http://missing:9000", ["HealthBucket"] = Bucket, ["AccessKey"] = "key", ["SecretKey"] = "secret" }), CancellationToken.None)).IsSuccess);
            Assert.Equal(["absent"], registry.Names);
        }
    }

    [Fact]
    public async Task Startup_ProbesAlongsideTheFirstHealthCheck()
    {
        var fake = FakeS3Client.Create(Bucket);

        // 条件写入探测与健康项首探并行（S3 连不上时启动只等一个超时）：探测的请求按序，HEAD 只有一次、先后不定
        await using var host = await StartAsync(fake);
        Assert.Equal(["PutObject", "PutObject", "InitiateMultipartUpload", "UploadPart", "CompleteMultipartUpload", "AbortMultipartUpload"], fake.Requests.Where(static r => r != "HeadBucket"));
        Assert.Single(fake.Requests, static r => r == "HeadBucket");
        var status = Assert.Single(host.App.Health().Contributions, static c => c.Name == S3ObjectStorageFeature.HealthName);
        Assert.Equal(LifecycleState.Ready, status.State);
        Assert.Equal("confirmed", status.Data["conditionalWrites"]);
    }

    [Fact]
    public void Assembly_RequiresAProbeBucket_UnlessConditionalWritesAreOff()
    {
        var missing = Assert.Throws<ArgumentException>(static () => Build([new("XiHan:ObjectStorage:S3:ServiceUrl", "http://localhost:9000")]));
        Assert.Contains("'XiHan:ObjectStorage:S3:HealthBucket'", missing.Message, StringComparison.Ordinal);
        Assert.Contains("'XiHan:ObjectStorage:S3:ConditionalWrites'", missing.Message, StringComparison.Ordinal);

        using var provider = Build([new("XiHan:ObjectStorage:S3:ServiceUrl", "http://localhost:9000"), new("XiHan:ObjectStorage:S3:ConditionalWrites", "false")]);
        Assert.False(provider.GetRequiredService<S3ObjectStorageOptions>().ConditionalWrites);
        Assert.Throws<ArgumentException>(static () => S3ObjectStorageOptions.FromSettings(new Dictionary<string, string> { ["ConditionalWrites"] = "maybe" }));
    }

    [Fact]
    public async Task ConditionalWritesOff_SkipsTheProbe_AndRefusesEveryWriteWithoutOverwrite()
    {
        var fake = FakeS3Client.Create(Bucket);

        await using var host = await StartAsync(fake, ("XiHan:ObjectStorage:S3:ConditionalWrites", "false"));
        Assert.Equal(["HeadBucket"], fake.Requests);
        var status = Assert.Single(host.App.Health().Contributions, static c => c.Name == S3ObjectStorageFeature.HealthName);
        Assert.Equal(LifecycleState.Ready, status.State);
        Assert.Equal("disabled", status.Data["conditionalWrites"]);

        // 不覆盖的写入与分片上传一律拒绝，不访问存储；覆盖写入照常
        var store = host.Services.GetRequiredService<IBlobStore>();
        var refused = await store.PutAsync(new ContainerName("media"), new BlobKey("a.txt"), Encoding.UTF8.GetBytes("a"), new BlobPutOptions { Overwrite = false }, CancellationToken.None);
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, refused.Error?.Code);
        Assert.Equal(ObjectStorageMessages.ConditionalWriteDisabled, refused.Error?.MessageKey);
        var multipart = host.Services.GetRequiredService<IBlobMultipartStore>();
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, (await multipart.StartAsync(new ContainerName("media"), new BlobKey("b.bin"), new BlobPutOptions { Overwrite = false }, CancellationToken.None)).Error?.Code);
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, (await multipart.CompleteAsync(new BlobMultipartUpload(new ContainerName("media"), new BlobKey("b.bin"), "upload") { Overwrite = false }, [new BlobPart(1, "etag", 1)], CancellationToken.None)).Error?.Code);
        Assert.Equal(["HeadBucket"], fake.Requests);

        Assert.True((await store.PutAsync(new ContainerName(Bucket), new BlobKey("a.txt"), Encoding.UTF8.GetBytes("a"), BlobPutOptions.Default, CancellationToken.None)).IsSuccess);
        Assert.Equal(["HeadBucket", "PutObject"], fake.Requests);
    }

    [Fact]
    public async Task NamedStore_ProbesOnCreation_CreatesAnUnreachableStore_AndRejectsInvalidDefinitions()
    {
        var registry = new BlobStores([new S3BlobStoreProvider(TimeProvider.System, NullLoggerFactory.Instance, S3TestServer.Addresses)], TimeProvider.System, NullLoggerFactory.Instance);
        await using (registry)
        {
            // 连不上：建实例时的探测失败只是尚未确认，照常建出并登记；不覆盖写入不可用，原因是连不上
            var down = (await registry.GetOrAddAsync(new BlobStoreDefinition("down", "s3", new Dictionary<string, string> { ["ServiceUrl"] = "http://127.0.0.1:1", ["AccessKey"] = "ak", ["SecretKey"] = "sk", ["HealthBucket"] = Bucket }), CancellationToken.None)).ValueOrThrow();
            Assert.Equal(["down"], registry.Names);
            var refused = await down.PutAsync(new ContainerName("media"), new BlobKey("a.txt"), Encoding.UTF8.GetBytes("a"), new BlobPutOptions { Overwrite = false }, CancellationToken.None);
            Assert.Equal(ObjectStorageErrors.ConditionalWriteUnconfirmed, refused.Error?.Code);
            Assert.Equal(ObjectStorageErrors.StoreUnavailable, (string?)refused.Error!.Details!["reason"]);

            // 没配健康桶：定义不合法
            var invalid = await registry.GetOrAddAsync(new BlobStoreDefinition("nobucket", "s3", new Dictionary<string, string> { ["ServiceUrl"] = "http://127.0.0.1:1" }), CancellationToken.None);
            Assert.Equal(ObjectStorageErrors.StoreDefinitionInvalid, invalid.Error?.Code);

            // 关闭条件写入：建实例不发请求
            var unprobed = (await registry.GetOrAddAsync(new BlobStoreDefinition("unprobed", "s3", new Dictionary<string, string> { ["ServiceUrl"] = "http://127.0.0.1:1", ["ConditionalWrites"] = "false", ["AccessKey"] = "ak", ["SecretKey"] = "sk" }), CancellationToken.None)).ValueOrThrow();
            Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, (await unprobed.PutAsync(new ContainerName("media"), new BlobKey("a.txt"), Encoding.UTF8.GetBytes("a"), new BlobPutOptions { Overwrite = false }, CancellationToken.None)).Error?.Code);
        }
    }

    [Fact]
    public async Task RealService_HonoursConditionalWrites_ForDefaultAndNamedStores_AndConcurrentStartups()
    {
        var configuration = S3TestServer.Configuration().ToList();
        var client = S3TestServer.Client();

        // 同一个探测桶上几个实例同时启动：都通过（探测键从不删除，结论与先后无关）
        var fresh = "xihan-probe-" + Guid.NewGuid().ToString("N")[..8];
        S3TestServer.EnsureBucket(client, fresh);
        var concurrent = configuration.Where(static p => !p.Key.EndsWith(":HealthBucket", StringComparison.Ordinal)).Append(new(S3ObjectStorageOptions.ConfigurationSection + ":HealthBucket", fresh)).ToList();
        var hosts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => TestHost.StartAsync(static b => b.UseFeature<S3ObjectStorageFeature>(), concurrent)));
        foreach (var host in hosts)
        {
            await host.DisposeAsync();
        }

        // 桶里只多一个空的探测键（被拒的分片上传随即放弃，替身用例核对；有的兼容服务列未完成上传时不按桶过滤，这里不列）
        var probe = await client.GetObjectMetadataAsync(fresh, Key);
        Assert.Equal(0L, probe.ContentLength);

        // 探测键在保留前缀下，业务列举看不到它（ADR-0090）
        var store = new S3BlobStore(client, S3TestServer.Options(), TimeProvider.System, NullLoggerFactory.Instance);
        Assert.Empty((await store.ListAsync(new ContainerName(fresh), new BlobQuery(), CancellationToken.None)).ValueOrThrow().Items);
        await client.DeleteObjectAsync(fresh, Key);
        await client.DeleteBucketAsync(fresh);

        // 命名实例建出时各探一次
        var registry = new BlobStores([new S3BlobStoreProvider(TimeProvider.System, NullLoggerFactory.Instance, S3TestServer.Addresses)], TimeProvider.System, NullLoggerFactory.Instance);
        await using (registry)
        {
            var settings = new Dictionary<string, string> { ["ServiceUrl"] = S3TestServer.RequireServiceUrl(), ["AccessKey"] = S3TestServer.AccessKey, ["SecretKey"] = S3TestServer.SecretKey, ["HealthBucket"] = S3TestServer.ProbeBucket };
            Assert.True((await registry.GetOrAddAsync(new BlobStoreDefinition("named", "s3", settings), CancellationToken.None)).IsSuccess);
        }
    }

    [Fact]
    public async Task RealService_RejectedCredentialsOrAMissingProbeBucket_FailTheStartup_AndTheNamedStoreCreation()
    {
        var configuration = S3TestServer.Configuration().Where(static p => !p.Key.EndsWith(":SecretKey", StringComparison.Ordinal)).Append(new(S3ObjectStorageOptions.ConfigurationSection + ":SecretKey", "wrong-secret-key")).ToList();

        // 密钥错：服务回 403，配置错误，启动失败（ADR-0093）
        var failed = await Assert.ThrowsAsync<FrameworkException>(() => TestHost.StartAsync(static b => b.UseFeature<S3ObjectStorageFeature>(), configuration));
        Assert.Equal(KernelErrors.FeatureStartFailed, failed.Code);
        Assert.Equal(ObjectStorageErrors.ProbeDenied, Assert.IsType<FrameworkException>(failed.InnerException).Code);

        // 命名实例同理：密钥错、探测桶不存在都不建，注册表原样返回错误码
        var registry = new BlobStores([new S3BlobStoreProvider(TimeProvider.System, NullLoggerFactory.Instance, S3TestServer.Addresses)], TimeProvider.System, NullLoggerFactory.Instance);
        await using (registry)
        {
            var settings = new Dictionary<string, string> { ["ServiceUrl"] = S3TestServer.RequireServiceUrl(), ["AccessKey"] = S3TestServer.AccessKey, ["SecretKey"] = "wrong-secret-key", ["HealthBucket"] = S3TestServer.ProbeBucket };
            Assert.Equal(ObjectStorageErrors.ProbeDenied, (await registry.GetOrAddAsync(new BlobStoreDefinition("denied", "s3", settings), CancellationToken.None)).Error?.Code);
            settings = new Dictionary<string, string> { ["ServiceUrl"] = S3TestServer.RequireServiceUrl(), ["AccessKey"] = S3TestServer.AccessKey, ["SecretKey"] = S3TestServer.SecretKey, ["HealthBucket"] = "xihan-missing-" + Guid.NewGuid().ToString("N")[..8] };
            Assert.Equal(ObjectStorageErrors.BlobNotFound, (await registry.GetOrAddAsync(new BlobStoreDefinition("absent", "s3", settings), CancellationToken.None)).Error?.Code);
            Assert.Empty(registry.Names);
        }
    }

    [Fact]
    public async Task UnconditionalService_FailsTheStartup_AndTheNamedStoreCreation()
    {
        var url = S3TestServer.RequireUnconditionalServiceUrl();
        using (var client = S3ObjectStorageFeature.CreateClient(new S3ObjectStorageOptions { ServiceUrl = url, AccessKey = S3TestServer.AccessKey, SecretKey = S3TestServer.SecretKey }))
        {
            S3TestServer.EnsureBucket(client, S3TestServer.ProbeBucket);
        }

        var failed = await Assert.ThrowsAsync<FrameworkException>(() => TestHost.StartAsync(
            static b => b.UseFeature<S3ObjectStorageFeature>(),
            [
                new(S3ObjectStorageOptions.ConfigurationSection + ":ServiceUrl", url),
                new(S3ObjectStorageOptions.ConfigurationSection + ":AccessKey", S3TestServer.AccessKey),
                new(S3ObjectStorageOptions.ConfigurationSection + ":SecretKey", S3TestServer.SecretKey),
                new(S3ObjectStorageOptions.ConfigurationSection + ":HealthBucket", S3TestServer.ProbeBucket),
            ]));
        var probe = Assert.IsType<FrameworkException>(failed.InnerException);
        Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, probe.Code);

        var registry = new BlobStores([new S3BlobStoreProvider(TimeProvider.System, NullLoggerFactory.Instance, S3TestServer.Addresses)], TimeProvider.System, NullLoggerFactory.Instance);
        await using (registry)
        {
            var settings = new Dictionary<string, string> { ["ServiceUrl"] = url, ["AccessKey"] = S3TestServer.AccessKey, ["SecretKey"] = S3TestServer.SecretKey, ["HealthBucket"] = S3TestServer.ProbeBucket };
            Assert.Equal(ObjectStorageErrors.ConditionalWriteUnavailable, (await registry.GetOrAddAsync(new BlobStoreDefinition("unconditional", "s3", settings), CancellationToken.None)).Error?.Code);
            Assert.Empty(registry.Names);
        }
    }

    /// <summary>
    /// 对替身探测一次
    /// </summary>
    private static async Task<Result> Probe(FakeS3Client fake, bool multipart, bool ensureBuckets = false)
        => await S3ConditionalWriteProbe.RunAsync(fake.AsClient(), Options() with { EnsureBuckets = ensureBuckets }, multipart, TimeProvider.System, static (_, _) => { }, static _ => { }, CancellationToken.None);

    /// <summary>
    /// 以替身的探测桶为健康桶的选项
    /// </summary>
    private static S3ObjectStorageOptions Options(TimeSpan? interval = null)
        => new() { ServiceUrl = "http://localhost:9000", HealthBucket = Bucket, HealthProbeInterval = interval ?? TimeSpan.FromSeconds(15) };

    /// <summary>
    /// 以替身为客户端启动只装 S3 的宿主
    /// </summary>
    private static Task<TestHost> StartAsync(FakeS3Client fake, params (string Key, string Value)[] extra)
        => TestHost.StartAsync(
            static b => b.UseFeature<S3ObjectStorageFeature>(),
            [
                new("XiHan:ObjectStorage:S3:ServiceUrl", "http://localhost:9000"),
                new("XiHan:ObjectStorage:S3:HealthBucket", Bucket),
                .. extra.Select(static e => new KeyValuePair<string, string?>(e.Key, e.Value)),
            ],
            services => services.AddSingleton(fake.AsClient()));

    /// <summary>
    /// 以替身为客户端、以假时钟启动只装 S3 的宿主，日志收进 <paramref name="logs"/>（为空时用缺省日志）
    /// </summary>
    private static Task<TestHost> StartAsync(FakeS3Client fake, FakeTimeProvider clock, LogCapture? logs = null)
        => TestHost.StartAsync(
            static b => b.UseFeature<S3ObjectStorageFeature>(),
            [
                new("XiHan:ObjectStorage:S3:ServiceUrl", "http://localhost:9000"),
                new("XiHan:ObjectStorage:S3:HealthBucket", Bucket),
            ],
            services =>
            {
                services.AddSingleton(fake.AsClient());
                services.AddSingleton<TimeProvider>(clock);
                if (logs is not null)
                {
                    services.AddSingleton<ILoggerFactory>(logs);
                }
            });

    /// <summary>
    /// 只装配不启动，返回容器
    /// </summary>
    private static ServiceProvider Build(IEnumerable<KeyValuePair<string, string?>> configuration)
    {
        var services = new ServiceCollection();
        var builder = new AppBuilder(services, new ConfigurationBuilder().AddInMemoryCollection(configuration).Build());
        builder.UseFeature<S3ObjectStorageFeature>();
        builder.Build();
        return services.BuildServiceProvider();
    }
}
