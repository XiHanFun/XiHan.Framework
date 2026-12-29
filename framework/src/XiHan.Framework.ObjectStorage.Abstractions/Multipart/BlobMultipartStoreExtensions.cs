// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Multipart;

/// <summary>
/// 分片上传的单条便捷方法：都转调批量方法
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class BlobMultipartStoreExtensions
{
    /// <summary>
    /// 放弃一个上传并丢弃已上传的分片
    /// </summary>
    /// <remarks>
    /// 上传不存在也成功（幂等）。要放弃多个上传时调批量的 <see cref="IBlobMultipartStore.AbortAsync"/>，不要循环调本方法
    /// </remarks>
    /// <param name="store">分片上传存储</param>
    /// <param name="upload">要放弃的上传</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>放弃成功（上传本来就不存在也算）；存储不可达时为错误</returns>
    public static async ValueTask<Result> AbortAsync(this IBlobMultipartStore store, BlobMultipartUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(upload);
        // 包成一项的批次交给批量方法，取回唯一的那项结果
        var results = await store.AbortAsync([upload], cancellationToken).ConfigureAwait(false);
        return results[0];
    }
}
