// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions;

/// <summary>
/// 对象存储的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，Provider 装配时注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class ObjectStorageMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "objectstorage";

    /// <summary>
    /// 对象不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>container</c>、<c>key</c>
    /// </remarks>
    public const string BlobNotFound = "objectstorage.blob.not_found";

    /// <summary>
    /// 对象已存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>container</c>、<c>key</c>
    /// </remarks>
    public const string BlobExists = "objectstorage.blob.exists";

    /// <summary>
    /// 存储不认条件写入
    /// </summary>
    /// <remarks>
    /// 参数：<c>bucket</c>、<c>operation</c>（没有拒绝第二次写入的请求，如 <c>PutObject</c>、<c>CompleteMultipartUpload</c>）
    /// </remarks>
    public const string ConditionalWriteUnsupported = "objectstorage.conditional_write.unsupported";

    /// <summary>
    /// 存储关闭了条件写入，不能不覆盖地写入
    /// </summary>
    /// <remarks>
    /// 参数：<c>container</c>、<c>key</c>
    /// </remarks>
    public const string ConditionalWriteDisabled = "objectstorage.conditional_write.disabled";

    /// <summary>
    /// 条件写入探测被拒绝
    /// </summary>
    /// <remarks>
    /// 参数：<c>bucket</c>、<c>key</c>、<c>operation</c>、<c>reason</c>（服务端错误码）
    /// </remarks>
    public const string ConditionalWriteProbeDenied = "objectstorage.conditional_write.probe_denied";

    /// <summary>
    /// 条件写入探测的桶不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>bucket</c>
    /// </remarks>
    public const string ConditionalWriteProbeBucketMissing = "objectstorage.conditional_write.probe_bucket_missing";

    /// <summary>
    /// 存储是否认条件写入尚未确认，暂不能不覆盖地写入
    /// </summary>
    /// <remarks>
    /// 参数：<c>container</c>、<c>key</c>、<c>reason</c>（最近一次探测失败的错误码）
    /// </remarks>
    public const string ConditionalWriteUnconfirmed = "objectstorage.conditional_write.unconfirmed";

    /// <summary>
    /// 存储不可达
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string StoreUnavailable = "objectstorage.store.unavailable";

    /// <summary>
    /// 配额超限
    /// </summary>
    /// <remarks>
    /// 参数：<c>limit</c>、<c>requested</c>
    /// </remarks>
    public const string QuotaExceeded = "objectstorage.quota.exceeded";

    /// <summary>
    /// 配额已用尽（健康项）
    /// </summary>
    /// <remarks>
    /// 参数：<c>limit</c>、<c>used</c>
    /// </remarks>
    public const string QuotaReached = "objectstorage.quota.reached";

    /// <summary>
    /// 读取范围不可满足
    /// </summary>
    /// <remarks>
    /// 参数：<c>offset</c>、<c>length</c>（对象总长）
    /// </remarks>
    public const string RangeNotSatisfiable = "objectstorage.range.not_satisfiable";

    /// <summary>
    /// 分片上传不存在或已结束
    /// </summary>
    /// <remarks>
    /// 参数：<c>container</c>、<c>key</c>、<c>upload</c>
    /// </remarks>
    public const string UploadNotFound = "objectstorage.multipart.upload_not_found";

    /// <summary>
    /// 未完成的分片上传数已达上限
    /// </summary>
    /// <remarks>
    /// 参数：<c>limit</c>
    /// </remarks>
    public const string UploadsExhausted = "objectstorage.multipart.uploads_exhausted";

    /// <summary>
    /// 分片清单为空
    /// </summary>
    public const string PartsEmpty = "objectstorage.multipart.parts_empty";

    /// <summary>
    /// 分片编号没有严格升序
    /// </summary>
    /// <remarks>
    /// 参数：<c>part</c>
    /// </remarks>
    public const string PartsUnordered = "objectstorage.multipart.parts_unordered";

    /// <summary>
    /// 分片未上传或 ETag 不符
    /// </summary>
    /// <remarks>
    /// 参数：<c>part</c>
    /// </remarks>
    public const string PartUnknown = "objectstorage.multipart.part_unknown";

    /// <summary>
    /// 非末片小于最小分片
    /// </summary>
    /// <remarks>
    /// 参数：<c>part</c>、<c>length</c>、<c>minimum</c>
    /// </remarks>
    public const string PartTooSmall = "objectstorage.multipart.part_too_small";

    /// <summary>
    /// 存储拒绝了分片清单
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string PartsRejected = "objectstorage.multipart.parts_rejected";

    /// <summary>
    /// 预签名地址的签名不符或参数不全
    /// </summary>
    public const string SignedUrlInvalid = "objectstorage.signed_url.invalid";

    /// <summary>
    /// 预签名地址已过期
    /// </summary>
    /// <remarks>
    /// 参数：<c>expiresAt</c>
    /// </remarks>
    public const string SignedUrlExpired = "objectstorage.signed_url.expired";

    /// <summary>
    /// 命名存储实例不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>store</c>
    /// </remarks>
    public const string StoreNotFound = "objectstorage.store.not_found";

    /// <summary>
    /// 命名存储实例的 Provider 未登记
    /// </summary>
    /// <remarks>
    /// 参数：<c>store</c>、<c>provider</c>
    /// </remarks>
    public const string StoreProviderUnknown = "objectstorage.store.provider_unknown";

    /// <summary>
    /// 命名存储实例的设置不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>store</c>、<c>reason</c>
    /// </remarks>
    public const string StoreDefinitionInvalid = "objectstorage.store.definition_invalid";

    /// <summary>
    /// 命名存储实例登记已满
    /// </summary>
    /// <remarks>
    /// 参数：<c>store</c>（要登记的名字）、<c>capacity</c>。与 <see cref="ObjectStorageErrors.StoreCapacityExceeded"/> 搭配
    /// </remarks>
    public const string StoreCapacityExceeded = "objectstorage.store.capacity_exceeded";

    /// <summary>
    /// 列举的页大小越界
    /// </summary>
    /// <remarks>
    /// 参数：<c>pageSize</c>、<c>max</c>
    /// </remarks>
    public const string PageSizeInvalid = "objectstorage.list.page_size_invalid";

    /// <summary>
    /// 直传请求的内容类型不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>max</c>
    /// </remarks>
    public const string ContentTypeInvalid = "objectstorage.blob.content_type_invalid";

    /// <summary>
    /// 存储不能原样写入的内容类型
    /// </summary>
    /// <remarks>
    /// 参数：<c>contentType</c>。与 <see cref="ObjectStorageErrors.ContentTypeUnsupported"/> 搭配
    /// </remarks>
    public const string ContentTypeUnsupported = "objectstorage.blob.content_type_unsupported";

    /// <summary>
    /// 存储收不下的自定义元数据
    /// </summary>
    /// <remarks>
    /// 没有参数。与 <see cref="ObjectStorageErrors.MetadataTooLarge"/> 搭配
    /// </remarks>
    public const string MetadataTooLarge = "objectstorage.blob.metadata_too_large";

    /// <summary>
    /// 存储不能原样存取的自定义元数据值
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>。与 <see cref="ObjectStorageErrors.MetadataValueUnsupported"/> 搭配
    /// </remarks>
    public const string MetadataValueUnsupported = "objectstorage.blob.metadata_value_unsupported";

    /// <summary>
    /// 本包的消息目录
    /// </summary>
    public static MessageCatalog Catalog => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(ObjectStorageMessages));
}
