来源：https://framework.docs.xihanfun.com/packages/objectstorage-abstractions

# XiHan.Framework.ObjectStorage.Abstractions

对象存储的契约包：容器、键与元数据，`IBlobStore` 的六个操作，可选的分片上传与预签名，以及命名存储实例的注册表。业务代码只依赖本包，存储后端由 Provider 决定；要写自己的存储 Provider 也从这里开始。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.ObjectStorage.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `objectstorage.blob@1`、`objectstorage.multipart@1`、`objectstorage.presign@1`，由 [ObjectStorage.FileSystem](./objectstorage-filesystem)（默认实现）、[ObjectStorage.S3](./objectstorage-s3) 与 [Hosting.AspNetCore](./hosting-aspnetcore) 提供 |
| 特性入口 | —（契约包，没有特性；装配任一存储包后即可注入） |
| 配置节 | `XiHan:ObjectStorage:Stores`、`XiHan:ObjectStorage:StoreMaxCount`、`XiHan:ObjectStorage:StoreHealthProbeIntervalSeconds` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`；`Microsoft.Extensions.Configuration.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable |

## 概念

本包把对象存储拆成三层：业务代码依赖的**契约**、装配时决定缺省实例落在哪个存储的**选择规则**、按名取用多个存储的**命名实例**。

> 图：抽象包按职责分六个命名空间，根命名空间放能力 ID、错误码与消息键

- **`IBlobStore`** 是字节流级的契约，Provider 实现六个操作：批量写入、按键读取、范围读取、只读元数据、批量删除与按前缀列举。批量操作按顺序逐项执行、逐项返回结果，两项之间检查取消，已完成的项不回滚；单条写法的扩展方法在 `BlobStoreExtensions` 里，都转调批量方法。写入是原子的，读取方要么看到旧对象，要么看到完整的新对象。
- **标识在构造时校验**：容器名 `ContainerName` 兼容 S3 桶名，键 `BlobKey` 是 `/` 分段的路径，不合法抛出 `ArgumentException`，不会进入 Provider。基础设施失败（IO、网络）以 `OBJECTSTORAGE_UNAVAILABLE_001` 的失败结果返回，不抛出。
- **分片上传与预签名是两个可选能力**，接口独立：存储没有原生预签名时，宿主可以代为收发（`Hosting.AspNetCore` 的 `HostedBlobUrlFeature`）。
- **命名存储实例**让一个应用同时用多个存储：每个装配了的存储包登记一个 `IBlobStoreProvider`（被别的存储顶替时也登记），注册表 `BlobStores` 按定义建实例、按名缓存、定义变了就替换。
- **缺省实例的一致性**：缺省的 `IBlobStore`、`IBlobMultipartStore`、`IBlobUrlSigner` 必须落在同一存储上，存储包装配时以 `BlobStoreSelection.ProvidesDefaultInstance` 核对，只约束被要求的契约。

### 本包与各实现

| 包 | 角色 | 提供 | 怎么选 |
| --- | --- | --- | --- |
| 本包 | 契约 | — | 业务代码与自定义 Provider 引用 |
| [ObjectStorage.FileSystem](./objectstorage-filesystem) | `role: default` | blob、multipart | 开发、单机、AOT |
| [ObjectStorage.S3](./objectstorage-s3) | `role: provider` | blob、multipart、presign | 生产、多实例、直传直下 |
| [Hosting.AspNetCore](./hosting-aspnetcore) 的 `HostedBlobUrlFeature` | `role: provider` | presign | 给文件系统存储签地址 |

用法讲解见[读写与列举](/object-storage/basics)与[分片、预签名与命名实例](/object-storage/advanced)。

## 快速开始

业务项目只引用本包与一个存储实现；`Profiles.Full` 已引用本包与文件系统实现。

```bash
dotnet add package XiHan.Framework.ObjectStorage.Abstractions
dotnet add package XiHan.Framework.ObjectStorage.FileSystem
```

写入、列举、删除与读取：

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Listing;

var container = new ContainerName("invoices");
var put = await store.PutAsync(container, new BlobKey("2026/10/inv-1.pdf"), stream, new BlobPutOptions { ContentType = "application/pdf" }, ct);
var page = await store.ListAsync(container, new BlobQuery { Prefix = "2026/10/", PageSize = 100 }, ct);
var deleted = await store.DeleteAsync(container, [new BlobKey("2026/10/inv-1.pdf"), new BlobKey("2026/10/inv-2.pdf")], ct);   // 逐项：存在过 / 不存在 / 失败

var opened = await store.GetAsync(container, new BlobKey("2026/10/inv-2.pdf"), ct);
if (opened.TryGetValue(out var content))
{
    await using (content)
    {
        await content.Content.CopyToAsync(destination, ct);
    }
}
```

`store` 是注入的 `IBlobStore`。从源码或本地包源引用见[环境与安装](/getting-started/installation)。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `Keys.ContainerName` | 容器名，`^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$`；`IsValid`、`Validate`，从 `string` 显式转换 |
| `Keys.BlobKey` | 键：`/` 分段，UTF-8 编码后 1 到 `MaxBytes`（1024）字节；首段不是保留段 `ReservedSegment`（`.xihan`）；区分大小写；`IsValid`、`IsReserved`、`IsValidPrefix`、`Validate`，从 `string` 显式转换。自己预检长度时比较 `Encoding.UTF8.GetByteCount(text)`，不是 `text.Length` |
| `Blobs.IBlobStore` | `PutAsync(container, uploads)`、`GetAsync(container, key)`、`GetAsync(container, key, range)`、`HeadAsync`、`DeleteAsync(container, keys)`、`ListAsync(container, query)` |
| `Blobs.BlobStoreExtensions` | `PutAsync(container, key, Stream 或 ReadOnlyMemory<byte>, options)`、`DeleteAsync(container, key)`、`ExistsAsync`、`ReadAllBytesAsync`（不限大小，整个对象进内存） |
| `Blobs.BlobUpload` | 一项写入：键、内容流、选项；流由调用方释放，Provider 从当前位置读到末尾 |
| `Blobs.BlobPutOptions` | `ContentType`（缺省 `DefaultContentType` = `application/octet-stream`，最长 `MaxContentTypeLength` = 255）、`Metadata`（名与值合计不超过 `MaxMetadataBytes` = 2048 个 UTF-8 字节）、`Overwrite`（缺省 `true`）；`IsValidContentType`、`Default` |
| `Blobs.BlobMetadata` | 键、长度、内容类型、`ETag`、最后修改时间、自定义元数据 |
| `Blobs.BlobContent` | 元数据、内容流与可选的实际范围 `Range`；`IAsyncDisposable`，释放时关闭流 |
| `Blobs.BlobRange` / `BlobContentRange` | 范围请求（起点与可选长度，起点为负或长度不为正时构造抛出）与实际范围（`Offset`、`Length`、`TotalLength`、`Last`）；`BlobRange.Resolve(totalLength)` 按总长算出实际范围 |
| `Listing.BlobQuery` / `BlobPage` | 列举条件与一页结果，见下文「列举查询」 |
| `Multipart.IBlobMultipartStore` | `StartAsync`、`UploadPartAsync`、`ListPartsAsync`、`CompleteAsync`、`AbortAsync(uploads)`（批量放弃，逐项 `Result` 与入参同序） |
| `Multipart.BlobMultipartStoreExtensions` | `AbortAsync(upload)`：放弃单个上传，转调批量方法 |
| `Multipart.BlobMultipartUpload` | 一次分片上传：容器、键、上传标识、`Overwrite`（必填）；可持久化后重建。上传标识是 1 到 1024 个不含空白、控制字符与孤立代理项的字符，不合时构造抛 `ArgumentException` |
| `Multipart.BlobPart` / `BlobMultipart` | 分片（编号、ETag、可选长度）；常量 `MaxPartNumber` = 10000、`MinPartBytes` = 5 MiB；`ValidatePartNumber`、`ValidateParts`（完成清单非空、编号严格升序）与 `ValidateUploads`（批量放弃的集合里没有 `null`）供 Provider 在访问存储前校验 |
| `Signing.IBlobUrlSigner` | `SignAsync(container, key, request)` → `Result<BlobSignedUrl>` |
| `Signing.BlobUrlRequest` | `ForDownload`、`ForUpload`、`ForPart` 及其省略参数的重载；`DefaultExpiresIn` = 30 分钟，`MaxExpiresIn` = 7 天，`MaxDownloadFileNameBytes` = 255 |
| `Signing.BlobSignedUrl` | `Url`、`Method`（`BlobUrlMethod.Get` / `Put`）、`ExpiresAt` 与客户端必须发送的请求头 `Headers`；四项都是 `required` 的初始化成员 |
| `Signing.BlobContentDisposition` | `Attachment(fileName)`：下载文件名的统一写法，非 ASCII 文件名带 `filename*` |
| `Stores.BlobStores` | 命名实例注册表：`GetAsync(name)`、`GetOrAddAsync(definition)`、`RemoveAsync(names)`（批量，逐项 `bool` 表示是否存在过）、`Names`、`Providers`、`MaxCount`；常量 `ConfigurationSection`、`HealthPrefix`（`objectstorage.store.`）、`MaxCountLimit`（1024）；同时是健康项贡献者 |
| `Stores.BlobStoreDefinition` | 实例名（`^[a-z0-9][a-z0-9-]{0,63}$`，`IsValidName`）、Provider 名与设置；`Describes(other)` 判断定义是否相同：Provider 名不区分大小写，设置的键不区分大小写、值逐字符比较 |
| `Stores.IBlobStoreProvider`、`Stores.BlobStoreFailures` | 存储包的命名实例工厂：`Name`、`CreateAsync(definition)` → `Result<IBlobStore>`、`ProbeAsync(store)`；`BlobStoreFailures.DefinitionInvalid(definition, reason)` 与 `Unavailable(exception)` 给出标准错误 |
| `Stores.BlobStoreSelection` | `ProvidesDefaultInstance(node)`：被选为对象存储返回 `true`；没被选为对象存储、却被要求提供分片上传或预签名时抛 `OBJECTSTORAGE_VALIDATION_004`；两者都只是兜底选出时返回 `false`，存储包按被顶替处理 |
| `Stores.BlobStoreServiceCollectionExtensions` | `AddBlobStoreProvider<TProvider>(configuration)`：存储包装配时登记 Provider，并确保注册表只登记一次 |
| `ObjectStorageCapabilities` / `ObjectStorageErrors` / `ObjectStorageMessages` | 能力 ID、错误码与消息键常量，`ObjectStorageMessages.Catalog` 是本包的消息目录（名为 `objectstorage`） |

::: details 键、内容类型与自定义元数据的完整文法

- **键的每一段**非空，不是 `.` / `..`，不含空白、控制字符、`\` 与孤立的代理项；成对的代理项即平面以外的字符照常合法。
- **列举前缀**（`IsValidPrefix`）：字符与字节上限同键，同样不含孤立的代理项；可以为空、可以以 `/` 结尾，对各段不作要求。
- **内容类型**：媒体类型之后可跟若干个参数；每个 `;` 两侧可以有空格（不收制表符），参数可以为空，`text/plain;` 合法；整串不以空格结尾，`text/plain; ` 不合法、`text/plain ;` 合法。
- **自定义元数据**：名 `^[a-z0-9][a-z0-9-]{0,63}$`；值不含控制字符与孤立的代理项（成对的照常合法）。

:::

### 列举查询

| 成员 | 说明 |
| --- | --- |
| `Prefix` | 键前缀，序数比较；空表示全部；按 `BlobKey.IsValidPrefix` 核对，不合时抛 `ArgumentException` |
| `PageSize` | 1 到 `MaxPageSize`（1000），缺省 1000；越界不在构造时抛出 |
| `ContinuationToken` | 上一页 `BlobPage.ContinuationToken`；`null` 从头开始 |
| `All` | 静态实例：全部对象，一页最多 1000 条 |
| `Revision` | 本版查询条件的修订号常量 |
| `Validate(int supportedRevision)` | Provider 在 `ListAsync` 开头以 `Validate(BlobQuery.Revision)` 调用，失败时原样返回、不访问存储 |

`Validate` 先核对修订号：查询用到了 Provider 编译时还不认识的条件，返回 `KERNEL_VALIDATION_007`；再核对页大小，越界返回 `OBJECTSTORAGE_VALIDATION_005`（HTTP 400）。页大小常由请求绑定而来，越界是调用方可以改正的输入，所以以结果返回而不是抛出。

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:ObjectStorage:Stores:<名称>:Provider` | `string` | — | 命名实例的 Provider 名：`filesystem` 或 `s3`，不区分大小写 |
| `XiHan:ObjectStorage:Stores:<名称>:<设置>` | `string` | — | 该 Provider 的设置，键同其配置节；未知键报 `OBJECTSTORAGE_VALIDATION_003` |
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

各存储自己的配置节见 [ObjectStorage.FileSystem](./objectstorage-filesystem#配置)、[ObjectStorage.S3](./objectstorage-s3#配置) 与[宿主代收发的配置](/object-storage/advanced#宿主代收发的配置与端点)。

### 行为与限制

所有 Provider 都要满足这些语义，一致性套件逐条核对。

- **写入**：已存在且 `Overwrite = false` 的项返回 `OBJECTSTORAGE_CONFLICT_001`，不写入；不覆盖写入是原子的，多个写入方同时写同一个新键只有一个成功；配额或单对象大小超限返回 `OBJECTSTORAGE_UNAVAILABLE_002`，不写入。空列表返回空，重复的键按顺序各执行一次。
- **内容类型原样存取**：写入（含分片上传的发起）把 `ContentType` 原样交给存储，读取把存储里的值原样放进 `BlobMetadata.ContentType`，Provider 不去掉空参数、不改 `;` 两侧的空格与大小写。存储客户端写不出原值的，写入与分片上传的发起在发出任何请求之前返回 `OBJECTSTORAGE_VALIDATION_007`。
- **自定义元数据原样存取**：读回的名与值就是写入的（非 ASCII 的值同样）。所用的存储会把某个值存成另一个值时，写入与分片上传的发起在发出任何请求之前返回 `OBJECTSTORAGE_VALIDATION_009`；存储按它自己的计法拒收合上限的元数据时返回 `OBJECTSTORAGE_VALIDATION_008`，Provider 不预先按编码之后的长度拒收。文件系统存储两类都不会遇到。
- **删除**：不存在的项成功并报告为不存在；同一批里重复的键第二次报告不存在。
- **列举**：键的序数顺序；续页标记不透明，原样带回。不符合键文法的对象（保留前缀 `.xihan` 下的框架对象，如 S3 的条件写入探测键；S3 的目录占位）跳过，所以一页可能少于 `PageSize` 条、甚至为空而仍带续页标记，取到续页标记为空为止。
- **范围读取**：长度为空读到末尾，超出末尾截断；起点不在对象内（含空对象）返回 `OBJECTSTORAGE_VALIDATION_001`；`BlobMetadata.Length` 仍是总长。
- **分片上传**：编号 1–10000，可乱序、可重传；完成时清单编号严格升序、ETag 相符、非末片至少 5 MiB；完成前对象不可见。
- **放弃上传**：批量的、幂等的。按入参顺序逐项执行，返回等长同序的逐项结果；上传不存在或已结束也成功，所以同一批里重复的上传每一项都成功；空集合不访问存储、返回空；存储不可达只记在该项上（`OBJECTSTORAGE_UNAVAILABLE_001`），其余项照常；每一项之前检查取消，已放弃的不恢复，整批重试即可；集合里有 `null` 在放弃任何上传之前抛出 `ArgumentException`。
- **预签名**：有效期 1 秒到 7 天，签名在本地计算，不检查对象是否存在。
- **命名实例**：同名同定义复用；定义变了替换并释放旧实例，替换时仍在旧实例上的调用可能失败。Provider 未登记或设置不合法、后端建不出来、建实例时的探测发现实例不能用时，Provider 以失败结果返回，注册表原样返回该错误码，已有的同名实例不受影响。每个实例一条健康项 `objectstorage.store.<名称>`，新实例建出后立即探一次，还没探过为 Started，探测失败为 Degraded。
- **登记数上限**：已建的实例数不超过 `BlobStores.MaxCount`。满了再登记新名字（`GetOrAddAsync`，以及 `GetAsync` 首次取用配置定义的实例）返回 `OBJECTSTORAGE_UNAVAILABLE_005`，不建实例、不淘汰已有的；同名同定义照常返回，同名换定义照常替换、不占名额；移除腾出名额。
- **批量移除**：`RemoveAsync(names)` 逐项返回该名字的实例是否存在过，与入参等长同序；同一批里重复的名字第二次为 `false`，空集合返回空；名字为 `null` 在移除任何实例之前抛出 `ArgumentNullException`。整批在一次加锁里移除，之后逐个释放；某个实例释放失败只记一条 Warning，不改变返回值，也不挡住其余实例的释放。

### 错误码

常量在 `ObjectStorageErrors`，各存储共用；[ObjectStorage.FileSystem](./objectstorage-filesystem) 与 [ObjectStorage.S3](./objectstorage-s3) 的包页只写各自特有的触发条件。HTTP 宿主按类别段映射状态码：`NOTFOUND` 404、`VALIDATION` 400、`DENIED` 403、`CONFLICT` 409、`UNAVAILABLE` 503，见[结果与错误处理](/web/errors)。

| 错误码 | 常量 | 含义 |
| --- | --- | --- |
| `OBJECTSTORAGE_NOTFOUND_001` | `BlobNotFound` | 对象不存在；S3 的探测桶不存在同此 |
| `OBJECTSTORAGE_NOTFOUND_002` | `UploadNotFound` | 分片上传不存在或已结束 |
| `OBJECTSTORAGE_NOTFOUND_003` | `StoreNotFound` | 命名存储实例不存在（没有运行时登记，配置里也没有定义） |
| `OBJECTSTORAGE_VALIDATION_001` | `RangeNotSatisfiable` | 读取范围的起点不在对象内 |
| `OBJECTSTORAGE_VALIDATION_002` | `PartsInvalid` | 完成分片上传时的分片清单不合法（为空、乱序、含未上传的片、ETag 不符或非末片过小） |
| `OBJECTSTORAGE_VALIDATION_003` | `StoreDefinitionInvalid` | 命名存储实例的定义不合法（Provider 未登记或设置不合法） |
| `OBJECTSTORAGE_VALIDATION_004` | `StoreSelectionInvalid` | 缺省存储的能力选择不一致：被要求的分片上传或预签名与对象存储不在同一存储（装配时抛出，启动失败） |
| `OBJECTSTORAGE_VALIDATION_005` | `PageSizeInvalid` | 列举的页大小不在 1 到 1000 之间（列举时以结果返回，不访问存储） |
| `OBJECTSTORAGE_VALIDATION_006` | `ContentTypeInvalid` | 宿主直传端点：签名没有限定内容类型，请求的 `Content-Type` 去掉首尾的空格与制表符之后不合内容类型文法（不写入） |
| `OBJECTSTORAGE_VALIDATION_007` | `ContentTypeUnsupported` | 内容类型合文法，但 Provider 所用的存储客户端写不出原值（S3：AWS SDK 改写 `Content-Type`）；参数 `contentType` |
| `OBJECTSTORAGE_VALIDATION_008` | `MetadataTooLarge` | 自定义元数据合 2048 字节的上限（按原值计），存储却按它自己的计法拒收（S3：服务回 `MetadataTooLarge`）；不当作存储故障 |
| `OBJECTSTORAGE_VALIDATION_009` | `MetadataValueUnsupported` | 自定义元数据的值合文法，但所用的存储会把它存成另一个值（S3：整个是 encoded-word 形状、只有 ASCII 的值）；参数 `name` 是元数据名、不带值 |
| `OBJECTSTORAGE_DENIED_001` | `SignatureInvalid` | 预签名地址无效或已过期 |
| `OBJECTSTORAGE_DENIED_002` | `ProbeDenied` | 条件写入探测被存储拒绝（S3：凭据无效、只读或无权写探测键）：启动或建实例时即失败；启动时连不上、之后才被拒的，健康项 Failed、后台照常重试 |
| `OBJECTSTORAGE_CONFLICT_001` | `BlobExists` | 对象已存在且不允许覆盖 |
| `OBJECTSTORAGE_UNAVAILABLE_001` | `StoreUnavailable` | 对象存储不可达或 IO 失败，`reason` 只写异常类型的全名，完整异常进日志；服务的应答不合规同此，见 [ObjectStorage.S3](/packages/objectstorage-s3#行为与限制) |
| `OBJECTSTORAGE_UNAVAILABLE_002` | `QuotaExceeded` | 配额或单对象大小超限 |
| `OBJECTSTORAGE_UNAVAILABLE_003` | `ConditionalWriteUnavailable` | 不覆盖写入在本存储上无法保证：S3 兼容服务不认条件写入，或存储关闭了条件写入（`ConditionalWrites = false`） |
| `OBJECTSTORAGE_UNAVAILABLE_004` | `ConditionalWriteUnconfirmed` | 不覆盖写入暂不可用：存储是否认条件写入尚未确认，探测通过后自动恢复 |
| `OBJECTSTORAGE_UNAVAILABLE_005` | `StoreCapacityExceeded` | 命名存储实例登记已满，不建实例、不淘汰已有的；参数 `store`、`capacity` |

标识不合法属于编程错误，构造时抛出 `ArgumentException`，不占错误码。

## 进阶与大型项目

- **业务项目只引用本包**：领域层与应用服务依赖 `IBlobStore` 等契约，存储实现只出现在宿主项目的装配代码里。单元测试里可以用 `FileSystemBlobStore.CreateAsync` 建一个指向临时目录的真实存储，不必自己写替身。
- **批量优先**：处理多个对象时调批量的 `PutAsync`、`DeleteAsync`、`AbortAsync`，不在调用方循环单条方法或并发发出多个单条请求；逐项结果与入参同序，按下标对回。
- **把错误码当分支依据**：`OBJECTSTORAGE_CONFLICT_001` 是业务冲突，`OBJECTSTORAGE_UNAVAILABLE_*` 才值得重试；`OBJECTSTORAGE_UNAVAILABLE_003` 是配置性的，重试没有用。
- **命名实例的定义放在应用库里时**，把 `GetOrAddAsync` 放在取用路径上：定义没变时它只是一次字典查找，定义变了自动替换，不需要另写缓存失效。

## 扩展点

要接入框架没有的存储（Azure Blob、自建分布式文件系统等），写一个 Provider 包：

| 扩展点 | 要做的事 |
| --- | --- |
| `IBlobStore` | 实现六个操作；失败以 `Result` 返回，用 `ObjectStorageErrors` 的错误码；`ListAsync` 开头调 `query.Validate(BlobQuery.Revision)` |
| `IBlobMultipartStore`（可选） | 支持分片上传；访问存储前用 `BlobMultipart.ValidatePartNumber` / `ValidateParts` / `ValidateUploads` 校验 |
| `IBlobUrlSigner`（可选） | 有原生签名时实现；没有就让应用装 `HostedBlobUrlFeature` |
| `IBlobStoreProvider` | 让命名实例能用新的 Provider 名；设置不合法返回 `BlobStoreFailures.DefinitionInvalid`，后端建不出来返回 `BlobStoreFailures.Unavailable` |
| 特性 | 清单声明提供的能力；`Configure` 里登记消息目录与 Provider，`BlobStoreSelection.ProvidesDefaultInstance` 为 `true` 时才登记缺省实例；实现 `IShadowAwareFeature`，被顶替时只登记 Provider |

```csharp
public sealed class AzureObjectStorageFeature : IShadowAwareFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "acme.objectstorage.azure",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(ObjectStorageCapabilities.Blob, ObjectStorageCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddMessageCatalog(ObjectStorageMessages.Catalog);
        context.Services.AddBlobStoreProvider<AzureBlobStoreProvider>(context.Configuration);
        if (!BlobStoreSelection.ProvidesDefaultInstance(context.Node))
        {
            return;
        }

        var connectionString = context.Configuration["Acme:ObjectStorage:Azure:ConnectionString"]
            ?? throw new ArgumentException("Acme:ObjectStorage:Azure:ConnectionString is required.");
        context.Services.TryAddSingleton<IBlobStore>(new AzureBlobStore(connectionString));
    }

    // 被别的存储顶替时：不建缺省实例，只让命名实例能用 azure 这个 Provider 名
    public void ConfigureShadowed(FeatureContext context)
    {
        context.Services.AddMessageCatalog(ObjectStorageMessages.Catalog);
        context.Services.AddBlobStoreProvider<AzureBlobStoreProvider>(context.Configuration);
    }
}
```

命名实例的工厂只认自己的设置键，未知的键一律拒收：

```csharp
public sealed class AzureBlobStoreProvider : IBlobStoreProvider
{
    public string Name => "azure";

    public ValueTask<Result<IBlobStore>> CreateAsync(BlobStoreDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Settings.Keys.FirstOrDefault(static k => !string.Equals(k, "ConnectionString", StringComparison.OrdinalIgnoreCase)) is { } unknown)
        {
            return ValueTask.FromResult<Result<IBlobStore>>(BlobStoreFailures.DefinitionInvalid(definition, $"Unknown setting '{unknown}'."));
        }

        if (!definition.Settings.TryGetValue("ConnectionString", out var connectionString))
        {
            return ValueTask.FromResult<Result<IBlobStore>>(BlobStoreFailures.DefinitionInvalid(definition, "'ConnectionString' is required."));
        }

        return ValueTask.FromResult(Result.Success<IBlobStore>(new AzureBlobStore(connectionString)));
    }

    public async ValueTask<Result> ProbeAsync(IBlobStore store, CancellationToken cancellationToken)
    {
        var page = await store.ListAsync(new ContainerName("health"), new BlobQuery { PageSize = 1 }, cancellationToken);
        return page.IsSuccess ? Result.Success() : page.Error!;
    }
}
```

最后用一致性套件验证，测试项目引用 `XiHan.Framework.ObjectStorage.Conformance`：

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Stores;
using XiHan.Framework.ObjectStorage.Conformance;

public sealed class AzureBlobStoreConformanceTests : BlobStoreConformance
{
    // 返回被测的存储；实现了 IBlobMultipartStore 时分片用例一并执行，否则跳过
    protected override ValueTask<IBlobStore> CreateStoreAsync() => ValueTask.FromResult<IBlobStore>(new AzureBlobStore(TestSettings.ConnectionString));

    // 绕过契约直接写一个对象（键可以在保留前缀下），用来核对列举跳过框架自己的对象
    protected override Task PlantOutsideContractAsync(ContainerName container, string key, byte[] content)
        => TestSettings.UploadRawAsync(container.Value, key, content);
}

public sealed class AzureBlobStoreProviderConformanceTests : BlobStoreProviderConformance
{
    protected override IBlobStoreProvider CreateProvider() => new AzureBlobStoreProvider();

    protected override IReadOnlyDictionary<string, string> ValidSettings() => new Dictionary<string, string> { ["ConnectionString"] = TestSettings.ConnectionString };

    protected override IReadOnlyDictionary<string, string> OtherValidSettings() => new Dictionary<string, string> { ["ConnectionString"] = TestSettings.ConnectionString + ";Other=1" };
}
```

`AzureBlobStore`、`AzureBlobStoreProvider` 与 `TestSettings` 代表应用自己的实现与测试设置，框架没有提供 Azure Blob Provider。`BlobStoreConformance` 覆盖读写往返、覆盖与冲突、键区分大小写、批量写入与删除的逐项结果、列举的前缀与分页、大内容、范围读取、不覆盖写入的并发原子性、保留键、内容类型与非 ASCII 元数据原样存取，以及分片上传与批量放弃；`BlobStoreProviderConformance` 覆盖建出的实例可用且探测健康、拒收未知设置键、注册表复用、替换与移除实例，以及定义错误不影响已有实例。套件默认使用名为 `conformance` 的容器，可覆写 `Container` 属性。写 Provider 的通用步骤见[写一个 Provider](/extending/provider)，套件的用法见[一致性测试](/testing/conformance)。

## 常见问题

### 业务代码能直接 new 一个存储吗

能，但只在工具、测试与脚本里这样做：`FileSystemBlobStore.CreateAsync` 建出一个独立的文件系统存储。应用里注入 `IBlobStore`，让装配决定用哪个实现。S3 存储没有公开构造，只能经特性或命名实例建出。

### 自定义 Provider 的列举为什么要先调 Validate

`Validate(BlobQuery.Revision)` 同时核对查询的修订号与页大小：以后 `BlobQuery` 增加新条件时，按旧修订号编译的 Provider 会返回 `KERNEL_VALIDATION_007`，而不是静默忽略新条件、返回错误的结果。

### 为什么写入失败不抛异常

存储不可达、配额满、对象已存在都是调用方可以处理的情况，以 `Result` 返回，宿主把它写成 Problem Details；只有标识不合法这类编程错误在构造时抛出。

### 被顶替的存储包为什么还登记 Provider

命名实例和缺省实例互不相干：缺省实例归 S3 时，应用仍可能用 `filesystem` 建一个本地归档实例。所以被顶替的存储包只是不建缺省实例、不启动，命名实例 Provider 照样登记。

## 延伸阅读

- [读写与列举](/object-storage/basics)、[分片、预签名与命名实例](/object-storage/advanced)
- [ObjectStorage.FileSystem](./objectstorage-filesystem)、[ObjectStorage.S3](./objectstorage-s3)、[Hosting.AspNetCore](./hosting-aspnetcore)
- [Conformance](./conformance)、[写一个 Provider](/extending/provider)
- [能力图谱与 Provider](/startup/capabilities)
