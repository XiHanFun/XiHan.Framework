// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Signing;

/// <summary>
/// 预签名地址（能力 <c>objectstorage.presign@1</c>，RFC-0012）
/// </summary>
/// <remarks>
/// 签出一个限时的地址，客户端不带凭据直接下载、上传或上传分片。原生支持的存储（S3）由存储签名、客户端直连存储；不支持的存储（文件系统）由宿主的签名端点代为收发。签名是本地计算，不检查对象是否存在
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IBlobUrlSigner
{
    /// <summary>
    /// 签出地址
    /// </summary>
    /// <remarks>
    /// 分片上传的地址（<see cref="BlobUrlRequest.Upload"/>）要求其容器与键就是 <paramref name="container"/> 与 <paramref name="key"/>
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="request">要签的地址：方法、有效期与各限定项</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>签好的地址；签不出来时为错误</returns>
    ValueTask<Result<BlobSignedUrl>> SignAsync(ContainerName container, BlobKey key, BlobUrlRequest request, CancellationToken cancellationToken);
}
