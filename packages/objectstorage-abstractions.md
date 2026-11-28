来源：https://framework.docs.xihanfun.com/packages/objectstorage-abstractions

# XiHan.Framework.ObjectStorage.Abstractions

对象存储的抽象包：容器、键与元数据，`IBlobStore`（批量写入与删除、按键读取、范围读取、按前缀分页列举），可选的分片上传 `IBlobMultipartStore` 与预签名 `IBlobUrlSigner`，以及命名存储实例的注册表 `BlobStores`。业务代码只依赖本包，存储后端由 Provider 决定。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.ObjectStorage.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `objectstorage.blob@1`、`objectstorage.multipart@1`、`objectstorage.presign@1`，由 [ObjectStorage.FileSystem](./objectstorage-filesystem)（默认实现）、[ObjectStorage.S3](./objectstorage-s3) 与 [Hosting.AspNetCore](./hosting-aspnetcore) 提供 |
| 特性入口 | — |
| 配置节 | `XiHan:ObjectStorage:Stores`、`XiHan:ObjectStorage:StoreMaxCount`、`XiHan:ObjectStorage:StoreHealthProbeIntervalSeconds` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`；`Microsoft.Extensions.Configuration.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable |

## 概述

`IBlobStore` 是字节流级的契约，Provider 实现六个操作：批量写入、按键读取、范围读取、只读元数据、批量删除与按前缀列举。批量操作按顺序逐项执行、逐项返回结果，两项之间检查取消，已完成的项不回滚；单条写法的扩展方法在 `BlobStoreExtensions` 里，都转调批量方法。写入是原子的，读取方要么看到旧对象，要么看到完整的新对象。

标识在构造时校验：容器名 `ContainerName` 兼容 S3 桶名，键 `BlobKey` 是 `/` 分段的路径，不合法抛出 `ArgumentException`，不会进入 Provider。基础设施失败（IO、网络）以 `OBJECTSTORAGE_UNAVAILABLE_001` 的失败结果返回，不抛出。

分片上传与预签名是两个可选能力，接口独立：存储没有原生预签名时，宿主可以代为收发（`Hosting.AspNetCore` 的 `HostedBlobUrlFeature`）。命名存储实例（ADR-0050）让一个应用同时用多个存储：每个装配了的存储包登记一个 `IBlobStoreProvider`（被别的存储顶替时也登记），注册表 `BlobStores` 按定义建实例、按名缓存、定义变了就替换。缺省的 `IBlobStore`、`IBlobMultipartStore`、`IBlobUrlSigner` 必须落在同一存储上，存储包装配时以 `BlobStoreSelection.ProvidesDefaultInstance` 核对，只约束被要求的契约（ADR-0075、ADR-0082）。

## 何时使用

业务代码注入 `IBlobStore`、`IBlobMultipartStore`、`IBlobUrlSigner` 或 `BlobStores` 时引用本包；具体后端装 [ObjectStorage.FileSystem](./objectstorage-filesystem) 或 [ObjectStorage.S3](./objectstorage-s3)。实现新的存储后端时实现本包的接口，并通过 `ObjectStorage.Conformance`。用法讲解见[对象存储](/object-storage/basics)。

## 安装与启用

```bash
dotnet add package XiHan.Framework.ObjectStorage.Abstractions --prerelease
```

当前是预览版，安装要带 `--prerelease`；从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Full` 已引用本包与文件系统实现。本包没有特性，装配任一存储包后即可注入上述接口。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:ObjectStorage:Stores:<name>:Provider` | `string` | — | 命名实例的 Provider 名：`filesystem` 或 `s3`，不区分大小写 |
| `XiHan:ObjectStorage:Stores:<name>:<设置>` | `string` | — | 该 Provider 的设置，键同其配置节；未知键报 `OBJECTSTORAGE_VALIDATION_003` |
| `XiHan:ObjectStorage:StoreMaxCount` | 整数 1–1024 | 64 | 已建的命名实例数上限，配置定义的实例建出之后与运行时登记的都算；满了再登记新名字返回 `OBJECTSTORAGE_UNAVAILABLE_005` |
| `XiHan:ObjectStorage:StoreHealthProbeIntervalSeconds` | 正数 | 15 | 命名实例健康探测的间隔，也是单次探测的超时 |

```json
{
  "XiHan": {
    "ObjectStorage": {
      "StoreHealthProbeIntervalSeconds": 30,
      "Stores": {
        "archive": { "Provider": "filesystem", "RootPath": "/var/lib/app/archive" }
      }
    }
  }
}
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `Keys.ContainerName` | 容器名，`^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$`；`IsValid`、`Validate`，从 `string` 显式转换 |
| `Keys.BlobKey` | 键：`/` 分段，按 UTF-8 编码后 1 到 `MaxBytes`（1024）字节，每段非空且不是 `.` / `..`，不含空白、控制字符、`\` 与孤立的代理项（成对的代理项即平面以外的字符照常合法），首段不是保留段 `ReservedSegment`（`.xihan`，框架自己的对象），区分大小写；`IsValid`、`IsReserved`、`IsValidPrefix`（列举前缀：字符与字节上限同键，同样不含孤立的代理项，可以为空、可以以 `/` 结尾，对各段不作要求）、`Validate`，从 `string` 显式转换。自己预检长度时比较 `Encoding.UTF8.GetByteCount(text)`，不是 `text.Length` |
| `Blobs.IBlobStore` | `PutAsync(container, uploads)`、`GetAsync(container, key)`、`GetAsync(container, key, range)`、`HeadAsync`、`DeleteAsync(container, keys)`、`ListAsync(container, query)` |
| `Blobs.BlobStoreExtensions` | `PutAsync(container, key, stream 或 bytes, options)`、`DeleteAsync(container, key)`、`ExistsAsync`、`ReadAllBytesAsync` |
| `Blobs.BlobUpload` | 一项写入：键、内容流、选项 |
| `Blobs.BlobPutOptions` | `ContentType`（缺省 `application/octet-stream`，媒体类型、最长 `MaxContentTypeLength` 255，之后可跟若干个参数：每个 `;` 两侧可以有空格（不收制表符），参数可以为空，`text/plain;` 合法；整串不以空格结尾，`text/plain; ` 不合法、`text/plain ;` 合法；`IsValidContentType` 判定；Provider 原样存取，存储客户端写不出原值的以 `OBJECTSTORAGE_VALIDATION_007` 拒绝写入）、`Metadata`（名 `^[a-z0-9][a-z0-9-]{0,63}$`，值不含控制字符与孤立的代理项（成对的照常合法），名与值合计不超过 `MaxMetadataBytes` 2048 个 UTF-8 字节）、`Overwrite`（缺省 `true`）；`Default` |
| `Blobs.BlobMetadata` | 键、长度、内容类型、`ETag`、最后修改时间、自定义元数据 |
| `Blobs.BlobContent` | 元数据、内容流与可选的实际范围 `Range`；`IAsyncDisposable`，释放时关闭流 |
| `Blobs.BlobRange` / `BlobContentRange` | 范围请求（起点与可选长度）与实际范围（起点、长度、总长、`Last`） |
| `Listing.BlobQuery` / `BlobPage` | 列举条件（`Prefix` 按 `BlobKey.IsValidPrefix` 核对、不合时抛 `ArgumentException`，`PageSize` 1–1000 缺省 1000、`ContinuationToken`）与一页结果；`Validate()` 核对页大小，Provider 在列举开头调用，越界返回 `OBJECTSTORAGE_VALIDATION_005` |
| `Multipart.IBlobMultipartStore` | `StartAsync`、`UploadPartAsync`、`ListPartsAsync`、`CompleteAsync`、`AbortAsync(uploads)`（批量放弃，逐项 `Result` 与入参同序） |
| `Multipart.BlobMultipartStoreExtensions` | `AbortAsync(upload)`：放弃单个上传的写法，转调批量方法、取第一项 |
| `Multipart.BlobMultipartUpload` | 一次分片上传：容器、键、上传标识、是否覆盖；可持久化后续传。上传标识是 1 到 1024 个不含空白、控制字符与孤立代理项的字符，不合时构造抛 `ArgumentException` |
| `Multipart.BlobPart` / `BlobMultipart` | 分片（编号、ETag、长度）；常量 `MaxPartNumber` = 10000、`MinPartBytes` = 5 MiB；`ValidatePartNumber`、`ValidateParts`（完成清单非空、编号严格升序）与 `ValidateUploads`（批量放弃的集合里没有 `null`）供 Provider 在访问存储前校验 |
| `Signing.IBlobUrlSigner` | `SignAsync(container, key, request)` → `BlobSignedUrl` |
| `Signing.BlobUrlRequest` | `ForDownload`、`ForUpload`、`ForPart`；`DefaultExpiresIn` = 30 分钟，`MaxExpiresIn` = 7 天；限定的内容类型须合文法（不以空格结尾），保存的文件名不为空、不全是空白、不含控制字符与孤立的代理项，按 UTF-8 编码后不超过 `MaxDownloadFileNameBytes`（255）字节 |
| `Signing.BlobSignedUrl` | 地址 `Url`、方法 `Method`、失效时刻 `ExpiresAt` 与客户端必须发送的请求头 `Headers`；四项都是 `required` 的初始化成员，用对象初始化器构造，没有位置构造与解构 |
| `Signing.BlobContentDisposition` | `Attachment(fileName)`：下载文件名的统一写法，非 ASCII 文件名带 `filename*` |
| `Stores.BlobStores` | 命名实例注册表：`GetAsync(name)`、`GetOrAddAsync(definition)`、`RemoveAsync(names)`（批量，逐项返回是否存在过）、`Names`、`Providers`、`MaxCount`（登记数上限，常量 `MaxCountLimit` = 1024）；同时是健康项贡献者 |
| `Stores.BlobStoreDefinition` | 实例名（`^[a-z0-9][a-z0-9-]{0,63}$`）、Provider 名与设置；`Describes(other)` 判断定义是否相同 |
| `Stores.IBlobStoreProvider`、`Stores.BlobStoreFailures` | 存储包的命名实例工厂：`Name`、`CreateAsync(definition)` → `Result<IBlobStore>`（失败以结果返回，不抛出）、`ProbeAsync(store)`；`BlobStoreFailures` 给出定义不合法与后端不可用的标准错误 |
| `Stores.BlobStoreSelection` | `ProvidesDefaultInstance(node)`：被选为对象存储返回 `true`（缺省存储）；没被选为对象存储、却被要求提供分片上传或预签名（有依赖或经配置指定）时抛 `OBJECTSTORAGE_VALIDATION_004`；两者都只是兜底选出时返回 `false`，存储包按被顶替处理 |
| `Stores.BlobStoreServiceCollectionExtensions` | `AddBlobStoreProvider<TProvider>(configuration)`：存储包装配时登记 Provider，并确保注册表只登记一次 |
| `ObjectStorageCapabilities` / `ObjectStorageErrors` / `ObjectStorageMessages` | 能力 ID、错误码与消息键常量，`ObjectStorageMessages.Catalog` 是本包的消息目录 |

## 使用示例

写入、读取、列举与删除：

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Listing;

var put = await store.PutAsync(new ContainerName("invoices"), new BlobKey("2026/10/inv-1.pdf"), stream, new BlobPutOptions { ContentType = "application/pdf" }, ct);
var page = await store.ListAsync(new ContainerName("invoices"), new BlobQuery { Prefix = "2026/10/", PageSize = 100 }, ct);
var deleted = await store.DeleteAsync(new ContainerName("invoices"), [new BlobKey("2026/10/inv-1.pdf"), new BlobKey("2026/10/inv-2.pdf")], ct);   // 逐项：存在过 / 不存在 / 失败

await using var content = (await store.GetAsync(new ContainerName("invoices"), new BlobKey("2026/10/inv-1.pdf"), ct)).ValueOrThrow();
await content.Content.CopyToAsync(destination, ct);
```

断点续传与限时下载链接：

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;

// 服务端发起，客户端按片直传，服务端完成
var upload = (await multipart.StartAsync(new ContainerName("videos"), key, new BlobPutOptions { ContentType = "video/mp4" }, ct)).ValueOrThrow();
var partUrl = (await signer.SignAsync(new ContainerName("videos"), key, BlobUrlRequest.ForPart(upload, 1), ct)).ValueOrThrow();
var done = await multipart.CompleteAsync(upload, parts, ct);

// 放弃一批没完成的上传：逐项结果与入参同序，上传不存在也成功；只放弃一个时写 AbortAsync(upload, ct)
var aborted = await multipart.AbortAsync(staleUploads, ct);

// 限时下载链接（缺省 30 分钟）
var link = (await signer.SignAsync(new ContainerName("invoices"), key, BlobUrlRequest.ForDownload(expiresIn: null, downloadFileName: "发票.pdf"), ct)).ValueOrThrow().Url;
```

实现自己的存储后端时，用一致性套件验证；测试项目引用 `XiHan.Framework.ObjectStorage.Conformance`：

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Conformance;

namespace Storage.Tests;

public sealed class AzureBlobStoreConformanceTests : BlobStoreConformance
{
    // 返回被测的存储；实现了 IBlobMultipartStore 时分片用例一并执行，否则跳过
    protected override ValueTask<IBlobStore> CreateStoreAsync() => ValueTask.FromResult<IBlobStore>(new AzureBlobStore(TestSettings.ConnectionString));

    // 绕过契约直接写一个对象（键可以在保留前缀下），用来核对列举跳过框架自己的对象
    protected override Task PlantOutsideContractAsync(ContainerName container, string key, byte[] content)
        => TestSettings.UploadRawAsync(container.Value, key, content);
}
```

`AzureBlobStore` 与 `TestSettings` 代表应用自己的实现与测试设置，框架没有提供 Azure Blob Provider。命名实例的 Provider 另继承 `BlobStoreProviderConformance`，实现 `CreateProvider()`、`ValidSettings()` 与 `OtherValidSettings()`。

## 行为与限制

- 写入：已存在且 `Overwrite = false` 的项返回 `OBJECTSTORAGE_CONFLICT_001`，不写入；不覆盖写入是原子的，多个写入方同时写同一个新键只有一个成功（一致性套件核对，ADR-0089）；配额或单对象大小超限返回 `OBJECTSTORAGE_UNAVAILABLE_002`，不写入。空列表返回空，重复的键按顺序各执行一次。
- 内容类型原样存取：写入（含分片上传的发起）把 `ContentType` 原样交给存储，读取把存储里的值原样放进 `BlobMetadata.ContentType`，Provider 不去掉空参数、不改 `;` 两侧的空格与大小写，读出的元数据原样写回得到同一个内容类型。存储客户端写不出原值的，写入与分片上传的发起在发出任何请求之前返回 `OBJECTSTORAGE_VALIDATION_007`，不改写之后照写（一致性套件核对）。
- 自定义元数据原样存取：读回的名与值就是写入的（非 ASCII 的值同样，一致性套件核对）。所用的存储会把某个值存成另一个值时，写入与分片上传的发起在发出任何请求之前返回 `OBJECTSTORAGE_VALIDATION_009`；存储按它自己的计法拒收合上限的元数据时返回 `OBJECTSTORAGE_VALIDATION_008`，Provider 不预先按编码之后的长度拒收。文件系统存储两类都不会遇到（ADR-0343）。
- 删除：不存在的项成功并报告为不存在；同一批里重复的键第二次报告不存在。
- 列举：键的序数顺序；续页标记不透明，原样带回。不符合键文法的对象（保留前缀 `.xihan` 下的框架对象，如 S3 的条件写入探测键；S3 的目录占位）跳过，所以一页可能少于 `PageSize` 条、甚至为空而仍带续页标记，取到续页标记为空为止（ADR-0090）。
- 范围读取：长度为空读到末尾，超出末尾截断；起点不在对象内（含空对象）返回 `OBJECTSTORAGE_VALIDATION_001`；`BlobMetadata.Length` 仍是总长。
- 分片上传：编号 1–10000，可乱序、可重传；完成时清单编号严格升序、ETag 相符、非末片至少 5 MiB；完成前对象不可见。放弃是批量的、幂等的：按入参顺序逐项执行，返回等长同序的逐项结果；上传不存在或已结束也成功，所以同一批里重复的上传每一项都成功；空集合不访问存储、返回空；存储不可达只记在该项上（`OBJECTSTORAGE_UNAVAILABLE_001`），其余项照常；每一项之前检查取消，已放弃的不恢复，整批重试即可；集合里有 `null` 在放弃任何上传之前抛出 `ArgumentException`。
- 预签名：有效期 1 秒到 7 天，签名在本地计算，不检查对象是否存在。
- 命名实例：同名同定义复用；定义变了替换并释放旧实例，替换时仍在旧实例上的调用可能失败；Provider 未登记或设置不合法、后端建不出来、建实例时的探测发现实例不能用（如 S3 探明服务不认条件写入；Provider 抛出携带错误码的 `FrameworkException`，注册表原样返回该错误码）时，已有的同名实例不受影响。每个实例一条健康项 `objectstorage.store.<name>`，还没探过为 Started，探测失败为 Degraded。
- 登记数上限：已建的实例数不超过 `BlobStores.MaxCount`（`XiHan:ObjectStorage:StoreMaxCount`）。满了再登记新名字（`GetOrAddAsync`，以及 `GetAsync` 首次取用配置定义的实例）返回 `OBJECTSTORAGE_UNAVAILABLE_005`，不建实例、不淘汰已有的；同名同定义照常返回，同名换定义照常替换、不占名额；移除腾出名额。配置里定义的实例超过上限时调高这个键。
- 批量移除：`RemoveAsync(names)` 逐项返回该名字的实例是否存在过，与入参等长同序；同一批里重复的名字第二次为 `false`，空集合返回空；名字为 `null` 在移除任何实例之前抛出 `ArgumentNullException`。整批在一次加锁里移除，之后逐个释放；某个实例释放失败只记一条 Warning，不改变返回值，也不挡住其余实例的释放。

## 错误码

常量在 `ObjectStorageErrors`，各存储共用；[ObjectStorage.FileSystem](./objectstorage-filesystem) 与 [ObjectStorage.S3](./objectstorage-s3) 的包页只写各自特有的触发条件。

| 错误码 | 常量 | 含义 |
| --- | --- | --- |
| `OBJECTSTORAGE_NOTFOUND_001` | `BlobNotFound` | 对象不存在 |
| `OBJECTSTORAGE_NOTFOUND_002` | `UploadNotFound` | 分片上传不存在或已结束 |
| `OBJECTSTORAGE_NOTFOUND_003` | `StoreNotFound` | 命名存储实例不存在（没有运行时登记，配置里也没有定义） |
| `OBJECTSTORAGE_VALIDATION_001` | `RangeNotSatisfiable` | 读取范围的起点不在对象内 |
| `OBJECTSTORAGE_VALIDATION_002` | `PartsInvalid` | 完成分片上传时的分片清单不合法（为空、乱序、含未上传的片、ETag 不符或非末片过小） |
| `OBJECTSTORAGE_VALIDATION_003` | `StoreDefinitionInvalid` | 命名存储实例的定义不合法（Provider 未登记或设置不合法） |
| `OBJECTSTORAGE_VALIDATION_004` | `StoreSelectionInvalid` | 缺省存储的能力选择不一致：被要求的分片上传或预签名与对象存储不在同一存储（装配时抛出，启动失败） |
| `OBJECTSTORAGE_VALIDATION_005` | `PageSizeInvalid` | 列举的页大小不在 1 到 1000 之间（HTTP 400；不在构造时抛出，列举时以结果返回，不访问存储） |
| `OBJECTSTORAGE_VALIDATION_006` | `ContentTypeInvalid` | 宿主直传端点：签名没有限定内容类型，请求的 `Content-Type` 去掉首尾的空格与制表符之后不合内容类型文法（HTTP 400，不写入） |
| `OBJECTSTORAGE_VALIDATION_007` | `ContentTypeUnsupported` | 内容类型合文法，但 Provider 所用的存储客户端写不出原值（S3：AWS SDK 改写 `Content-Type`）：写入与分片上传的发起在发出任何请求之前返回，HTTP 400，参数 `contentType`，消息键 `objectstorage.blob.content_type_unsupported` |
| `OBJECTSTORAGE_VALIDATION_008` | `MetadataTooLarge` | 自定义元数据合 2048 字节的上限（按原值计），存储却按它自己的计法拒收（S3：服务回 `MetadataTooLarge`，Amazon S3 按编码之后的请求头计）：写入与分片上传的发起以它失败，不当作存储故障，HTTP 400，没有参数，消息键 `objectstorage.blob.metadata_too_large`（ADR-0343） |
| `OBJECTSTORAGE_VALIDATION_009` | `MetadataValueUnsupported` | 自定义元数据的值合文法，但所用的存储会把它存成另一个值（S3：整个是 encoded-word 形状、只有 ASCII 的值）：写入与分片上传的发起在发出任何请求之前返回，HTTP 400，参数 `name` 是元数据名、不带值，消息键 `objectstorage.blob.metadata_value_unsupported`（ADR-0343） |
| `OBJECTSTORAGE_DENIED_001` | `SignatureInvalid` | 预签名地址无效或已过期 |
| `OBJECTSTORAGE_DENIED_002` | `ProbeDenied` | 条件写入探测被存储拒绝（403；S3：凭据无效、只读或无权写探测键）：启动或建实例时即失败；启动时连不上、之后才被拒的，健康项 Failed、后台照常重试 |
| `OBJECTSTORAGE_CONFLICT_001` | `BlobExists` | 对象已存在且不允许覆盖 |
| `OBJECTSTORAGE_UNAVAILABLE_001` | `StoreUnavailable` | 对象存储不可达或 IO 失败，`reason` 只写异常类型的全名，完整异常进日志（ADR-0115）；服务的应答不合规同此（S3：应答成功却缺了必需的内容，或分页说截断了却不前进，整读的 `ETag` 不是十六进制，自定义元数据解不成合法的值，见 [ObjectStorage.S3](/packages/objectstorage-s3#行为与限制)） |
| `OBJECTSTORAGE_UNAVAILABLE_002` | `QuotaExceeded` | 配额或单对象大小超限 |
| `OBJECTSTORAGE_UNAVAILABLE_003` | `ConditionalWriteUnavailable` | 不覆盖写入在本存储上无法保证：S3 兼容服务不认条件写入（启动时探明即启动失败或不建命名实例，之后探明的不覆盖写入一律返回它），或存储关闭了条件写入（`ConditionalWrites = false`） |
| `OBJECTSTORAGE_UNAVAILABLE_004` | `ConditionalWriteUnconfirmed` | 不覆盖写入暂不可用：存储是否认条件写入尚未确认（启动时连不上，或之后的探测被拒绝、缺桶；HTTP 503，探测通过后自动恢复；S3 探测的发起累计 10 次缺上传标识之后不再探测，修好服务之后重启才恢复） |
| `OBJECTSTORAGE_UNAVAILABLE_005` | `StoreCapacityExceeded` | 命名存储实例登记已满（`XiHan:ObjectStorage:StoreMaxCount`，缺省 64）：再登记新名字以它失败，不建实例、不淘汰已有的，替换同名的不占名额（参数 `store`、`capacity`） |

HTTP 宿主按错误码的类别段映射状态码，见[结果与错误处理](/web/errors)。标识不合法属于编程错误，构造时抛出 `ArgumentException`，不占错误码。

## 相关

- [对象存储](/object-storage/basics)
- [ObjectStorage.FileSystem](./objectstorage-filesystem)
- [ObjectStorage.S3](./objectstorage-s3)
- [Hosting.AspNetCore](./hosting-aspnetcore)
- [Conformance 一致性套件](./conformance)
- 规范：RFC-0012《对象存储》、ADR-0049、ADR-0050、ADR-0266
