// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions;

/// <summary>
/// 对象存储的错误码
/// </summary>
/// <remarks>
/// 登记在 <c>spec/conventions/error-codes.md</c>。标识不合法是编程错误，在构造时抛出，不占错误码
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class ObjectStorageErrors
{
    /// <summary>
    /// 对象不存在
    /// </summary>
    public const string BlobNotFound = "OBJECTSTORAGE_NOTFOUND_001";

    /// <summary>
    /// 对象已存在且不允许覆盖
    /// </summary>
    public const string BlobExists = "OBJECTSTORAGE_CONFLICT_001";

    /// <summary>
    /// 存储不可达或 IO 失败
    /// </summary>
    public const string StoreUnavailable = "OBJECTSTORAGE_UNAVAILABLE_001";

    /// <summary>
    /// 配额或单对象大小超限
    /// </summary>
    public const string QuotaExceeded = "OBJECTSTORAGE_UNAVAILABLE_002";

    /// <summary>
    /// 读取范围的起点不在对象内
    /// </summary>
    public const string RangeNotSatisfiable = "OBJECTSTORAGE_VALIDATION_001";

    /// <summary>
    /// 完成分片上传时的分片清单不合法（为空、乱序、未上传或 ETag 不符、非末片过小）
    /// </summary>
    public const string PartsInvalid = "OBJECTSTORAGE_VALIDATION_002";

    /// <summary>
    /// 分片上传不存在或已结束
    /// </summary>
    public const string UploadNotFound = "OBJECTSTORAGE_NOTFOUND_002";

    /// <summary>
    /// 预签名地址无效或已过期
    /// </summary>
    public const string SignatureInvalid = "OBJECTSTORAGE_DENIED_001";

    /// <summary>
    /// 命名存储实例不存在（没有运行时登记，配置里也没有定义）
    /// </summary>
    public const string StoreNotFound = "OBJECTSTORAGE_NOTFOUND_003";

    /// <summary>
    /// 命名存储实例的定义不合法（Provider 未登记或设置不合法）
    /// </summary>
    public const string StoreDefinitionInvalid = "OBJECTSTORAGE_VALIDATION_003";

    /// <summary>
    /// 缺省存储的能力选择不一致
    /// </summary>
    /// <remarks>
    /// 存储包被选为分片上传或预签名，却没有被选为对象存储。装配错误，以异常抛出，应用启动失败
    /// </remarks>
    public const string StoreSelectionInvalid = "OBJECTSTORAGE_VALIDATION_004";

    /// <summary>
    /// 列举的页大小越界
    /// </summary>
    /// <remarks>
    /// <see cref="Listing.BlobQuery.PageSize"/> 不在 1 到 <see cref="Listing.BlobQuery.MaxPageSize"/> 之间；各 Provider 列举时以结果返回（HTTP 400），不访问存储
    /// </remarks>
    public const string PageSizeInvalid = "OBJECTSTORAGE_VALIDATION_005";

    /// <summary>
    /// 直传请求的内容类型不合法
    /// </summary>
    /// <remarks>
    /// 宿主的直传端点：签名没有限定内容类型，请求的 <c>Content-Type</c> 不满足 <see cref="Blobs.BlobPutOptions.IsValidContentType"/>；HTTP 400，不写入（ADR-0214）
    /// </remarks>
    public const string ContentTypeInvalid = "OBJECTSTORAGE_VALIDATION_006";

    /// <summary>
    /// 存储不能原样写入的内容类型
    /// </summary>
    /// <remarks>
    /// 内容类型合 <see cref="Blobs.BlobPutOptions.IsValidContentType"/> 的文法，但 Provider 所用的存储客户端写出的请求头与它不同（S3：AWS SDK for .NET 经 .NET 的媒体类型解析器改写 <c>Content-Type</c>）。写入与分片上传的发起在发出任何请求之前以它失败，不改写后照写；HTTP 400，参数 <c>contentType</c>（RFC-0012「契约」，ADR-0295）
    /// </remarks>
    public const string ContentTypeUnsupported = "OBJECTSTORAGE_VALIDATION_007";

    /// <summary>
    /// 存储收不下的自定义元数据
    /// </summary>
    /// <remarks>
    /// 名与值合 <see cref="Blobs.BlobPutOptions.MaxMetadataBytes"/> 的上限（按原值计），存储却按它自己的计法判定超过上限而拒收（S3：服务回 400 <c>MetadataTooLarge</c>，Amazon S3 按请求头里编码之后的字节数计）。写入与分片上传的发起以它失败，不当作存储故障；Provider 不预先按编码之后的长度拒收。HTTP 400，没有参数（RFC-0012「契约」，ADR-0343）
    /// </remarks>
    public const string MetadataTooLarge = "OBJECTSTORAGE_VALIDATION_008";

    /// <summary>
    /// 存储不能原样存取的自定义元数据值
    /// </summary>
    /// <remarks>
    /// 值合 <see cref="Blobs.BlobPutOptions.Metadata"/> 的文法，但所用的存储会把它存成另一个值、读回的不是写入的值（S3：整个是 RFC 2047 encoded-word 形状的只有 ASCII 的值，Amazon S3 先解码再存，读回时又被当作 encoded-word 解码）。写入与分片上传的发起在发出任何请求之前以它失败，不改写后照写；HTTP 400，参数 <c>name</c> 是那一项的元数据名，不带值（RFC-0012「契约」，ADR-0343）
    /// </remarks>
    public const string MetadataValueUnsupported = "OBJECTSTORAGE_VALIDATION_009";

    /// <summary>
    /// 不覆盖写入在本存储上无法保证
    /// </summary>
    /// <remarks>
    /// S3 兼容服务不认条件写入（<c>If-None-Match: *</c>）：启动或建实例时探明的，缺省实例启动失败、命名实例不建；之后在后台或写入时才探明的，<c>Overwrite = false</c> 的写入与分片上传一律以它失败。或存储以 <c>ConditionalWrites = false</c> 关闭了条件写入，<c>Overwrite = false</c> 的写入与分片上传一律以它失败，不访问存储（ADR-0089、ADR-0090）
    /// </remarks>
    public const string ConditionalWriteUnavailable = "OBJECTSTORAGE_UNAVAILABLE_003";

    /// <summary>
    /// 存储拒绝了探测请求
    /// </summary>
    /// <remarks>
    /// 条件写入探测写探测键、建桶或中止探测用的分片上传时，凭据无效或权限不足（HTTP 403）。启动或建实例时遇到即启动失败、不建实例（配置错误要早暴露）；启动时连不上、之后的探测才被拒绝时仍是尚未确认，后台照常重试，缺省实例的健康项以它报告为 Failed（ADR-0089、ADR-0093）
    /// </remarks>
    public const string ProbeDenied = "OBJECTSTORAGE_DENIED_002";

    /// <summary>
    /// 不覆盖写入暂不可用：存储是否认条件写入尚未确认
    /// </summary>
    /// <remarks>
    /// S3 的条件写入探测在启动或建实例时连不上（之后的探测也可能被拒绝或缺桶），后台在重试；这期间 <c>Overwrite = false</c> 的写入与分片上传的发起、完成以它失败（HTTP 503），不访问写入目标，探测通过后自动恢复（ADR-0090）
    /// </remarks>
    public const string ConditionalWriteUnconfirmed = "OBJECTSTORAGE_UNAVAILABLE_004";

    /// <summary>
    /// 命名存储实例登记已满
    /// </summary>
    /// <remarks>
    /// <see cref="Stores.BlobStores.MaxCount"/>（<c>XiHan:ObjectStorage:StoreMaxCount</c>）；不淘汰已有的，替换同名的不占名额（ADR-0266）
    /// </remarks>
    public const string StoreCapacityExceeded = "OBJECTSTORAGE_UNAVAILABLE_005";
}
