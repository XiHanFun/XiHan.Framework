// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.S3;

/// <summary>
/// 探测 S3 兼容服务是否认条件写入
/// </summary>
/// <remarks>
/// 不覆盖写入靠 <c>If-None-Match: *</c> 保证原子（ADR-0089）：不认它的服务上，先 HEAD 再写的两个写入方会让后写的静默覆盖先写的。何时探、结论如何生效由 <see cref="S3ConditionalWriteGate"/> 决定（ADR-0090），这里只做一次探测。探测在 <see cref="S3ObjectStorageOptions.HealthBucket"/> 里对固定的探测键 <see cref="ProbeKey"/> 带条件写入两次，第二次必须被拒（412）；需要时再以同一个键带条件完成一次分片上传，同样必须被拒，被拒的上传随即放弃。探测键写入后不删除：任何一次 412 都证明服务认得条件写入，键已存在时第一次写入就被拒，所以多个实例同时启动、反复启动都得到同一结论，凭据只需要对这一个键的写入权限，桶里只多一个空对象
/// </remarks>
internal static class S3ConditionalWriteProbe
{
    /// <summary>
    /// 探测键
    /// </summary>
    /// <remarks>
    /// 保留前缀（<see cref="BlobKey.ReservedSegment"/>）下的空对象：不在键文法之内，业务写不进，各 Provider 列举时跳过，不混进业务列举（ADR-0090）；可单独授权（如 IAM 策略只放行 <c>arn:aws:s3:::&lt;桶&gt;/.xihan/probe/*</c> 的写入）。名字与 ADR-0089 相同，已在桶里的旧探测键无需迁移
    /// </remarks>
    internal const string ProbeKey = BlobKey.ReservedSegment + "/probe/conditional-write";

    /// <summary>
    /// 发起分片上传的应答没有可用的上传标识时 <c>reason</c> 的文本
    /// </summary>
    /// <remarks>
    /// 固定文本，写明是哪一步，不带应答里的值（ADR-0313）
    /// </remarks>
    internal const string UploadIdMissingReason = "CreateMultipartUpload of '" + ProbeKey + "' returned no usable UploadId";

    /// <summary>
    /// 上传分片的应答没有可用的 ETag 时 <c>reason</c> 的文本
    /// </summary>
    /// <remarks>
    /// 固定文本，写明是哪一步，不带应答里的值（ADR-0322）
    /// </remarks>
    internal const string PartETagMissingReason = "UploadPart of '" + ProbeKey + "' returned no usable ETag";

    /// <summary>
    /// 核对条件写入开启时配置了探测用的桶
    /// </summary>
    /// <remarks>
    /// 没配时抛出 <see cref="ArgumentException"/>（配置错误）：缺省实例装配失败，命名实例由注册表翻译为定义不合法。<paramref name="prefix"/> 是报错用的设置键前缀
    /// </remarks>
    /// <param name="options">存储选项</param>
    /// <param name="prefix">报错时加在键名前面的配置路径；命名实例为空串</param>
    internal static void RequireBucket(S3ObjectStorageOptions options, string prefix)
    {
        if (options.ConditionalWrites && options.HealthBucket is null)
        {
            throw new ArgumentException($"'{prefix}HealthBucket' must name a bucket the credentials can write to: the S3 provider verifies there that the service honours conditional writes (If-None-Match) before writing with Overwrite = false. Set it, or set '{prefix}ConditionalWrites' to 'false' if the application never writes with Overwrite = false.");
        }
    }

    /// <summary>
    /// 探测一次
    /// </summary>
    /// <remarks>
    /// 成功表示服务认条件写入。失败的原因各有错误码：不认 <see cref="ObjectStorageErrors.ConditionalWriteUnavailable"/>，被拒绝（凭据无效或无权写探测键、建桶、放弃上传）<see cref="ObjectStorageErrors.ProbeDenied"/>，桶不存在 <see cref="ObjectStorageErrors.BlobNotFound"/>，连不上、超时、其余服务端错误或服务的应答不合规（发起分片上传的应答没有可用的上传标识，ADR-0313；上传分片的应答没有可用的 ETag，ADR-0322）<see cref="ObjectStorageErrors.StoreUnavailable"/>。调用方的取消原样抛出。单次探测以 <see cref="S3ObjectStorageOptions.HealthProbeInterval"/> 为超时
    /// </remarks>
    /// <param name="client">客户端</param>
    /// <param name="options">选项；<see cref="S3ObjectStorageOptions.HealthBucket"/> 必须有值</param>
    /// <param name="multipart">是否也探测分片上传的完成</param>
    /// <param name="clock">时钟（超时按它计）</param>
    /// <param name="onFailure">探测抛出时收到操作名与完整异常；错误里只写异常类型，由调用方记日志</param>
    /// <param name="onInitiated">发起分片上传有了应答时收到应答里的上传标识是否可用，至多一次；没走到发起或发起抛出时不调用。调用方据此给缺上传标识的应答退避（ADR-0317）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>服务认条件写入为成功；不认、被拒绝、缺桶或连不上时为对应的错误</returns>
    internal static async ValueTask<Result> RunAsync(IAmazonS3 client, S3ObjectStorageOptions options, bool multipart, TimeProvider clock, Action<string, Exception> onFailure, Action<bool> onInitiated, CancellationToken cancellationToken)
    {
        var bucket = options.HealthBucket ?? throw new ArgumentException("The conditional write probe needs a health bucket.", nameof(options));
        // 两个取消来源合成一个令牌：调用方取消，以及单次探测的超时
        using var deadline = new CancellationTokenSource(options.HealthProbeInterval, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var operation = "PutObject";
        // 记录当前请求名：失败时报出是哪一步（写探测键、建桶、分片上传的哪一步）
        void Step(string value) => operation = value;
        try
        {
            // 第一次写入：键不存在时写入成功；已存在（以前探过）时认条件写入的服务返回 412，这就已经证明了
            if (await PutAsync(client, bucket, options.EnsureBuckets, Step, linked.Token).ConfigureAwait(false))
            {
                // 键此刻一定存在（刚写入，探测键从不删除）：第二次写入还成功就是服务忽略了条件
                if (await PutAsync(client, bucket, ensureBucket: false, Step, linked.Token).ConfigureAwait(false))
                {
                    return Unsupported(bucket, "PutObject");
                }
            }

            // 再以探测键带条件完成一次分片上传，验证完成请求也认条件
            if (multipart)
            {
                var completion = await CompleteRefusedAsync(client, bucket, Step, onInitiated, linked.Token).ConfigureAwait(false);
                // 分片这一段没能走完：说不清认不认，错误原样返回
                if (!completion.TryGetValue(out var refused))
                {
                    return completion.Error!;
                }

                // 已存在的键照样完成了：服务忽略了完成请求里的条件
                if (!refused)
                {
                    return Unsupported(bucket, "CompleteMultipartUpload");
                }
            }

            return Result.Success();
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.Forbidden || exception.ErrorCode is "AccessDenied" or "InvalidAccessKeyId" or "SignatureDoesNotMatch")
        {
            // 凭据无效或权限不够：要改配置，重试没有用
            return Error.Denied(ObjectStorageErrors.ProbeDenied, ObjectStorageMessages.ConditionalWriteProbeDenied, MessageArguments.Of(("bucket", bucket), ("key", ProbeKey), ("operation", operation), ("reason", exception.ErrorCode ?? exception.StatusCode.ToString())));
        }
        catch (AmazonS3Exception exception) when (exception.ErrorCode == "NoSuchBucket")
        {
            // 探测桶不存在：要建桶或改配置
            return Error.NotFound(ObjectStorageErrors.BlobNotFound, ObjectStorageMessages.ConditionalWriteProbeBucketMissing, MessageArguments.Of(("bucket", bucket)));
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotImplemented)
        {
            // 服务明说没有实现这个请求（或其中的条件头）：同样保证不了不覆盖
            return Unsupported(bucket, operation);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is AmazonServiceException or AmazonClientException or HttpRequestException or IOException or TimeoutException or OperationCanceledException)
        {
            // 调用方没有取消：取消只可能来自探测超时
            string reason;
            if (exception is OperationCanceledException)
            {
                reason = string.Create(CultureInfo.InvariantCulture, $"{operation} of '{ProbeKey}' got no response within {options.HealthProbeInterval.TotalSeconds} s");
            }
            else
            {
                // SDK 的异常消息可能带端点与桶名：reason 只写类型，完整异常交给调用方记日志
                onFailure(operation, exception);
                reason = $"{operation} of '{ProbeKey}': {exception.GetType().FullName}";
            }

            return Error.Unavailable(ObjectStorageErrors.StoreUnavailable, ObjectStorageMessages.StoreUnavailable, MessageArguments.Of(("reason", reason)));
        }
    }

    /// <summary>
    /// 带条件写入探测键
    /// </summary>
    /// <remarks>
    /// 写入成功返回 <see langword="true"/>，被条件拒绝（412）返回 <see langword="false"/>；桶不存在且允许建桶时建桶后重试一次，其余错误抛出。<paramref name="step"/> 记录当前请求名，供报错
    /// </remarks>
    /// <param name="client">S3 客户端</param>
    /// <param name="bucket">探测用的桶</param>
    /// <param name="ensureBucket">桶不存在时是否建桶后重试</param>
    /// <param name="step">收到当前请求名，供报错</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入成功为真；被条件拒绝为假</returns>
    private static async ValueTask<bool> PutAsync(IAmazonS3 client, string bucket, bool ensureBucket, Action<string> step, CancellationToken cancellationToken)
    {
        // 最多两轮：桶不存在且允许建桶时，建好再写一次
        while (true)
        {
            try
            {
                step("PutObject");
                await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = ProbeKey, ContentBody = string.Empty, IfNoneMatch = "*" }, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                // 键已存在且服务认条件：按约定拒绝了写入
                return false;
            }
            catch (AmazonS3Exception exception) when (ensureBucket && exception.ErrorCode == "NoSuchBucket")
            {
                // 与写入时的 EnsureBuckets 相同：建桶后只重试一次
                ensureBucket = false;
                step("CreateBucket");
                await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 以探测键带条件完成一次分片上传
    /// </summary>
    /// <remarks>
    /// 被条件拒绝（412）返回 <see langword="true"/> 并放弃这个上传（不留未完成的分片上传；服务已自行清掉时不算错）；完成了返回 <see langword="false"/>（服务忽略了条件，探测键被同样为空的内容覆盖，无害）。发起的应答没有可用的上传标识时返回 <see cref="ObjectStorageErrors.StoreUnavailable"/>，不再发后面的请求（ADR-0313）；上传分片的应答没有可用的 ETag 时同样返回它，不发完成，尽力放弃这个上传（ADR-0322）。中途出错时尽力放弃上传，再抛出原来的错误。<paramref name="step"/> 记录当前请求名，供报错；发起有了应答时把上传标识是否可用交给 <paramref name="initiated"/>（ADR-0317）
    /// </remarks>
    /// <param name="client">S3 客户端</param>
    /// <param name="bucket">探测用的桶</param>
    /// <param name="step">收到当前请求名，供报错</param>
    /// <param name="initiated">发起有了应答时收到上传标识是否可用</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>被条件拒绝为真，完成了为假；应答不合规时为错误</returns>
    private static async ValueTask<Result<bool>> CompleteRefusedAsync(IAmazonS3 client, string bucket, Action<string> step, Action<bool> initiated, CancellationToken cancellationToken)
    {
        // 第一步：以探测键发起一次分片上传
        step("CreateMultipartUpload");
        var uploadId = (await client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = ProbeKey }, cancellationToken).ConfigureAwait(false)).UploadId;
        // 服务回了成功却没给当得了句柄的上传标识，是不合规的应答：拿它发上传分片只会报成那一步的错误。同其余服务端错误，
        // 不说明服务认不认条件写入；这个上传放弃不了（没有标识），留给桶的生命周期规则（ADR-0313），重试的退避与次数上限由调用方定（ADR-0317）
        if (!S3BlobStore.IsUsableUploadId(uploadId))
        {
            initiated(false);
            return Error.Unavailable(ObjectStorageErrors.StoreUnavailable, ObjectStorageMessages.StoreUnavailable, MessageArguments.Of(("reason", UploadIdMissingReason)));
        }

        initiated(true);

        // 第二步：传唯一的一片，内容只有一个字节
        try
        {
            step("UploadPart");
            using var content = new MemoryStream([0], writable: false);
            var part = await client.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = ProbeKey, UploadId = uploadId, PartNumber = 1, InputStream = content, PartSize = content.Length }, cancellationToken).ConfigureAwait(false);
            // 上传分片的应答没有可用的 ETag 是不合规的应答：拿空的 ETag 去完成，结论取决于服务先判条件还是先判分片（ADR-0313 待定）。
            // 同发起缺上传标识，按服务端错误返回、尚未确认，不发完成；这次有上传标识，尽力放弃它，不留未完成的上传，所以不另退避（ADR-0322）
            if (!S3BlobStore.IsUsableETag(S3BlobStore.Unquote(part.ETag)))
            {
                await AbortQuietlyAsync(client, bucket, uploadId).ConfigureAwait(false);
                return Error.Unavailable(ObjectStorageErrors.StoreUnavailable, ObjectStorageMessages.StoreUnavailable, MessageArguments.Of(("reason", PartETagMissingReason)));
            }

            step("CompleteMultipartUpload");
            try
            {
                // 唯一的一片就是末片，不受 5 MiB 下限约束；探测键已存在，认条件的服务必须拒绝
                await client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = ProbeKey, UploadId = uploadId, PartETags = [new PartETag(1, part.ETag)], IfNoneMatch = "*" }, cancellationToken).ConfigureAwait(false);
                return Result.Success(false);
            }
            catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                // 被拒：服务认条件完成，往下放弃这个上传
            }
        }
        catch
        {
            // 探测本身出错（501、断连、超时）：尽力放弃上传，放弃的失败不掩盖原来的错误
            await AbortQuietlyAsync(client, bucket, uploadId).ConfigureAwait(false);
            throw;
        }

        // 被拒后的上传仍在：必须放弃，放弃被拒绝时按探测被拒报告（凭据缺少放弃分片上传的权限）
        step("AbortMultipartUpload");
        try
        {
            await client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = ProbeKey, UploadId = uploadId }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception exception) when (exception.ErrorCode == "NoSuchUpload")
        {
            // 服务在拒绝时已经清掉了上传
        }

        return Result.Success(true);
    }

    /// <summary>
    /// 尽力放弃探测的上传
    /// </summary>
    /// <remarks>
    /// 不受探测的超时与调用方取消约束，放弃的失败吞掉：只用在探测已经要以别的结论结束时，未完成的上传留给桶的生命周期规则清理
    /// </remarks>
    /// <param name="client">S3 客户端</param>
    /// <param name="bucket">探测用的桶</param>
    /// <param name="uploadId">要放弃的上传标识</param>
    private static async ValueTask AbortQuietlyAsync(IAmazonS3 client, string bucket, string uploadId)
    {
        try
        {
            await client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = ProbeKey, UploadId = uploadId }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is AmazonServiceException or AmazonClientException or HttpRequestException or IOException or TimeoutException or OperationCanceledException)
        {
            // 尽力而为：放弃的失败不掩盖探测的结论
        }
    }

    /// <summary>
    /// 服务不认条件写入
    /// </summary>
    /// <param name="bucket">探测用的桶</param>
    /// <param name="operation">没有遵守条件的是哪个请求</param>
    /// <returns>服务不认条件写入的错误</returns>
    private static Error Unsupported(string bucket, string operation)
        => Error.Unavailable(ObjectStorageErrors.ConditionalWriteUnavailable, ObjectStorageMessages.ConditionalWriteUnsupported, MessageArguments.Of(("bucket", bucket), ("operation", operation)));
}
