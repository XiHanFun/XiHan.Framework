// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Multipart;

/// <summary>
/// 一次进行中的分片上传
/// </summary>
/// <remarks>
/// 应用要跨请求续传时持久化这四项，之后原样构造回来交给 <see cref="IBlobMultipartStore"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record BlobMultipartUpload
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="container">容器</param>
    /// <param name="key">完成后对象的键</param>
    /// <param name="uploadId">Provider 给出的上传标识（不透明，1 到 1024 个可见字符，不含孤立的代理项）</param>
    /// <remarks>
    /// 覆盖标志经必填的初始化器 <see cref="Overwrite"/> 给出：重建句柄（从签名地址、存下的状态）时漏写就编译不过，不会静默地从「不覆盖」变成「覆盖」（ADR-0163）
    /// </remarks>
    public BlobMultipartUpload(ContainerName container, BlobKey key, string uploadId)
    {
        ArgumentNullException.ThrowIfNull(uploadId);
        // 上传标识进宿主代签地址的查询串与签名的规范串：孤立的代理项经宽松编码会签成另一个标识（ADR-0316）
        if (uploadId.Length is 0 or > 1024 || uploadId.Any(static ch => char.IsWhiteSpace(ch) || char.IsControl(ch)) || UnicodeText.HasLoneSurrogate(uploadId))
        {
            throw new ArgumentException("The upload ID must be 1 to 1024 visible characters without lone surrogates.", nameof(uploadId));
        }

        Container = container;
        Key = key;
        UploadId = uploadId;
    }

    /// <summary>
    /// 容器
    /// </summary>
    public ContainerName Container { get; }

    /// <summary>
    /// 完成后对象的键
    /// </summary>
    public BlobKey Key { get; }

    /// <summary>
    /// Provider 给出的上传标识
    /// </summary>
    public string UploadId { get; }

    /// <summary>
    /// 完成时对象已存在是否覆盖
    /// </summary>
    /// <remarks>
    /// 开始上传时取 <c>BlobPutOptions.Overwrite</c>；完成时 Provider 可能按句柄上的值决定（如 S3 的条件写入）
    /// </remarks>
    public required bool Overwrite { get; init; }
}
