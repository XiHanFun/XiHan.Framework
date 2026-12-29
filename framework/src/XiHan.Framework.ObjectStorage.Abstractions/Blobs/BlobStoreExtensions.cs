// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Blobs;

/// <summary>
/// 单条便捷方法：都转调批量方法
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class BlobStoreExtensions
{
    /// <summary>
    /// 写入一个流
    /// </summary>
    /// <param name="store">对象存储</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="content">内容流，从当前位置读到末尾；由调用方释放</param>
    /// <param name="options">写入选项</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入后的元数据；失败时为该项的错误</returns>
    public static async ValueTask<Result<BlobMetadata>> PutAsync(this IBlobStore store, ContainerName container, BlobKey key, Stream content, BlobPutOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        // 包成一项的批次交给批量方法，取回唯一的那项结果
        var results = await store.PutAsync(container, [new BlobUpload(key, content, options)], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 写入一段字节
    /// </summary>
    /// <param name="store">对象存储</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="content">要写入的字节</param>
    /// <param name="options">写入选项</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入后的元数据；失败时为该项的错误</returns>
    public static async ValueTask<Result<BlobMetadata>> PutAsync(this IBlobStore store, ContainerName container, BlobKey key, ReadOnlyMemory<byte> content, BlobPutOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        // 复制成只读的内存流，再走流的重载
        using var stream = new MemoryStream(content.ToArray(), writable: false);
        return await store.PutAsync(container, key, stream, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 删除一个对象
    /// </summary>
    /// <remarks>
    /// 返回是否存在过
    /// </remarks>
    /// <param name="store">对象存储</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>对象存在过为真，本来就不存在为假；删除失败时为错误</returns>
    public static async ValueTask<Result<bool>> DeleteAsync(this IBlobStore store, ContainerName container, BlobKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        // 包成一项的批次交给批量方法，取回唯一的那项结果
        var results = await store.DeleteAsync(container, [key], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 对象是否存在
    /// </summary>
    /// <remarks>
    /// 不存在是成功的 <see langword="false"/>，其他失败原样返回
    /// </remarks>
    /// <param name="store">对象存储</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>存在为真，不存在为假；查询失败时为错误</returns>
    public static async ValueTask<Result<bool>> ExistsAsync(this IBlobStore store, ContainerName container, BlobKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        // 只读元数据来判断，不拉取内容
        var head = await store.HeadAsync(container, key, cancellationToken).ConfigureAwait(false);
        // 读到了元数据：对象存在
        if (head.IsSuccess)
        {
            return Result.Success(true);
        }

        // 只有「对象不存在」这个错误码才算不存在；存储不可达之类的失败不能当成不存在
        return string.Equals(head.Error!.Code, ObjectStorageErrors.BlobNotFound, StringComparison.Ordinal) ? Result.Success(false) : head.Error;
    }

    /// <summary>
    /// 读出全部字节
    /// </summary>
    /// <param name="store">对象存储</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>对象的全部字节；不存在或读取失败时为错误</returns>
    public static async ValueTask<Result<byte[]>> ReadAllBytesAsync(this IBlobStore store, ContainerName container, BlobKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var got = await store.GetAsync(container, key, cancellationToken).ConfigureAwait(false);
        // 不存在或存储失败：没有内容可读，错误原样返回
        if (!got.TryGetValue(out var blob))
        {
            return got.Error!;
        }

        // 整个对象读进内存，读完即释放内容流
        await using (blob)
        {
            using var buffer = new MemoryStream();
            await blob.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            return Result.Success(buffer.ToArray());
        }
    }
}
