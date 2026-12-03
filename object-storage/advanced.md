来源：https://framework.docs.xihanfun.com/object-storage/advanced

# 分片、预签名与命名实例

这一页讲对象存储的进阶能力：只读一段的范围读取、大文件的分片上传与断点续传、让客户端不带凭据直接上传下载的预签名地址，以及一个应用同时用多个存储时的命名存储实例。读完后，我们能做出视频拖动、大文件直传、断点续传和按租户分桶的存储方案。前置知识是[读写与列举](/object-storage/basics)与[ASP.NET Core 宿主](/web/hosting)。

## 解决什么问题

| 问题 | 能力 | 做法 |
| --- | --- | --- |
| 几 GB 的视频一次 `PUT`，网络一抖就从头再来 | 分片上传 `IBlobMultipartStore` | 切成多片，可乱序、可重传，完成前对象不可见 |
| 下载都经业务服务器转发，带宽与线程被文件占满 | 预签名 `IBlobUrlSigner` | 应用只签一个限时地址，客户端拿地址直接读写 |
| 视频拖动、断点续传下载只要一段 | 范围读取 | `GetAsync` 带 `BlobRange` |
| 每个租户要用自己的桶和密钥，或冷热数据分开放 | 命名实例 `BlobStores` | 同一进程里按名管理多个存储，定义来自配置或应用的库 |

| 能力 | 契约 | 文件系统 | S3 |
| --- | --- | --- | --- |
| `objectstorage.multipart@1` | `IBlobMultipartStore` | 分片暂存在容器下的 `uploads/<上传标识>/` | 原生 multipart |
| `objectstorage.presign@1` | `IBlobUrlSigner` | 没有原生签名，由 `Hosting.AspNetCore` 的 `HostedBlobUrlFeature` 代收发 | 签名 V4，客户端直连存储 |
| 命名实例 | `BlobStores` 注册表、`BlobStoreDefinition` | Provider 名 `filesystem` | Provider 名 `s3` |

### 直连存储还是宿主代收发

> 图：同一个 IBlobUrlSigner 两条路：S3 在本地签出直连存储的地址，文件系统由宿主签 HMAC 地址、经 MapXiHanBlobs 的端点代收发

- **S3 原生签名**：地址指向存储本身，内容不经应用，带宽与连接都由存储承担。要求客户端能访问到存储的端点（公网桶、或经 CDN 与反向代理暴露）。
- **宿主代收发**：地址指向应用自己的 `MapXiHanBlobs` 端点，验签后由应用读写文件系统。不需要对外暴露存储，但内容经过应用，适合文件系统存储、内网部署与中小文件。

S3 能自己签名，用 S3 时不装 `HostedBlobUrlFeature`；两者都提供 `objectstorage.presign@1`，同时装配又不指定提供者时启动失败（`KERNEL_CAPABILITY_004`）。

## 快速开始

文件系统存储加宿主代收发，签出一个 30 分钟内有效的下载地址，前端拿地址直接下载，不带凭据。接在[上一页](/object-storage/basics#快速开始)装配了文件系统存储的 `Program.cs` 上，多装一个 `HostedBlobUrlFeature`，在 `app.UseXiHan()` 之后映射端点：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<FileSystemObjectStorageFeature>()
    .UseFeature<HostedBlobUrlFeature>());

app.MapXiHanBlobs();   // GET / PUT <BaseUrl>/{container}/{**key}

app.MapGet("/invoices/{id}/link", async (string id, IBlobUrlSigner signer, CancellationToken ct) =>
{
    var link = (await signer.SignAsync(new ContainerName("invoices"), new BlobKey($"2026/10/{id}.pdf"), BlobUrlRequest.ForDownload(expiresIn: null, downloadFileName: "发票.pdf"), ct)).ValueOrThrow();
    // link.Url 交给前端；link.ExpiresAt 之后失效
    return new LinkResponse(link.Url.ToString(), link.ExpiresAt);
});

public sealed record LinkResponse(string Url, DateTimeOffset ExpiresAt);
```

```json
{
  "XiHan": {
    "ObjectStorage": {
      "SignedUrls": {
        "BaseUrl": "/blobs",
        "Secret": "dev-signing-secret-at-least-32-bytes"
      }
    }
  }
}
```

运行后：

- `GET /invoices/inv-1/link` 返回形如 `/blobs/invoices/2026/10/inv-1.pdf?…` 的地址与失效时刻。
- 浏览器打开它得到 PDF，响应带 `Content-Disposition: attachment; filename*=…发票.pdf`。
- 改动地址里任何一个字符或过期后再访问，得到 403（`OBJECTSTORAGE_DENIED_001`）。

换成 `S3ObjectStorageFeature` 时去掉 `HostedBlobUrlFeature` 与 `MapXiHanBlobs()`，同一段签名代码签出的是直连存储的 S3 地址。

::: warning 签名密钥不要写进代码仓库
`Secret` 是签发全部地址的凭据，示例里的值只用于开发。生产环境放进环境变量或密钥管理服务，多实例部署必须一致。
:::

## 范围读取

音视频拖动、断点续传下载只读一段：

```csharp
var opened = await store.GetAsync(new ContainerName("videos"), new BlobKey("raw/intro.mp4"), new BlobRange(offset: 1_048_576, length: 65_536), cancellationToken);
if (opened.TryGetValue(out var part))
{
    await using (part)
    {
        // Range 是实际读到的范围；Metadata.Length 仍是对象总长
        var range = part.Range!;
        Console.WriteLine($"bytes {range.Offset}-{range.Last}/{range.TotalLength}");
    }
}
```

| 类型 | 说明 |
| --- | --- |
| `BlobRange(offset)` / `BlobRange(offset, length)` | 读取范围；长度为空时读到末尾，超出末尾时截断。起点为负或长度不为正时构造抛出 `ArgumentOutOfRangeException` |
| `BlobContent.Range` | 实际读到的 `BlobContentRange`：`Offset`、`Length`、`Last`（最后一个字节的位置）、`TotalLength` |

起点不在对象内（含空对象）返回 `OBJECTSTORAGE_VALIDATION_001`。宿主代收发的下载端点把请求头里的单个 `Range` 区间转成范围读取，回 206 与 `Content-Range`，不可满足回 416。

::: details S3 上读取的完整性校验
S3 上读取与 `Head` 的应答缺 `Content-Length`（或为负）、应答里的值 SDK 解析不了时返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不按 0 交出。整读（不带范围）的内容对不上 `ETag` 时，SDK 读到内容末尾才发现：读内容的流在读到末尾（读返回 0）的那次读里抛出携带 `OBJECTSTORAGE_UNAVAILABLE_001` 的 `FrameworkException`，已经读到的字节要丢弃；没读到末尾就释放流（例如只 `ReadExactly` 声明的长度）时释放不抛出，只记一条 Warning。要这个报告就读到返回 0（`ReadToEnd`、`CopyTo`）。细则见 [ObjectStorage.S3](/packages/objectstorage-s3#行为与限制)。
:::

## 分片上传

大文件分片上传、断点续传用 `IBlobMultipartStore`（能力 `objectstorage.multipart@1`），限制与 S3 一致：

| 步骤 | 方法 | 说明 |
| --- | --- | --- |
| 发起 | `StartAsync(container, key, options, ct)` | 得到 `BlobMultipartUpload`：容器、键、上传标识 `UploadId`、是否覆盖 `Overwrite` |
| 上传分片 | `UploadPartAsync(upload, partNumber, stream, ct)` | 编号 1 到 10000（`BlobMultipart.MaxPartNumber`），可乱序、可重传（后一次覆盖），返回 `BlobPart`（编号与 ETag） |
| 列出已传分片 | `ListPartsAsync(upload, ct)` | 按编号升序，续传时据此跳过已完成的片 |
| 完成 | `CompleteAsync(upload, parts, ct)` | 编号严格升序、ETag 与已上传一致的清单拼成对象；除最后一片外每片至少 5 MiB（`BlobMultipart.MinPartBytes`）；完成前对象不可见，完成是原子的 |
| 放弃 | `AbortAsync(uploads, ct)` | 批量放弃，逐项结果与入参同序；上传不存在或已结束也成功，空集合不访问存储。只放弃一个时用扩展方法 `AbortAsync(upload, ct)` |

`BlobMultipartUpload` 可以持久化，跨请求、跨进程续传时用同样的容器、键、上传标识与覆盖标志重建（`Overwrite` 是必填的 `init` 属性，要与发起时一致）。上传标识对调用方不透明，是 1 到 1024 个不含空白、控制字符与孤立代理项的字符，重建时不合即抛 `ArgumentException`。

| 情况 | 结果 |
| --- | --- |
| 清单为空、乱序、含未上传的片、ETag 不符或非末片过小 | `OBJECTSTORAGE_VALIDATION_002`，上传保留，可修正清单后再完成 |
| 上传不存在或已结束 | `OBJECTSTORAGE_NOTFOUND_002` |
| `Overwrite = false` 且对象已存在 | 发起与完成都返回 `OBJECTSTORAGE_CONFLICT_001` |
| 文件系统上未完成的上传数达到 `MaxMultipartUploads`，或暂存的分片超出总配额 | `OBJECTSTORAGE_UNAVAILABLE_002` |
| 存储不可达，或 S3 的应答不合规 | `OBJECTSTORAGE_UNAVAILABLE_001`，不抛异常、不重发 |

::: details S3 上分片上传的边界情况

| 情况 | 结果 |
| --- | --- |
| 发起时的内容类型存储写不出原值（`text/plain;` 这类空参数、`text/plain;charset=utf-8` 这类 `;` 两侧的空格与 `; ` 不同的写法、多了连续空格的写法） | 发起返回 `OBJECTSTORAGE_VALIDATION_007`，不发请求；换成 `text/plain; charset=utf-8` 这种写法 |
| 发起时的自定义元数据有值整个是 encoded-word 形状、只有 ASCII（如 `=?UTF-8?B?5Lit?=`） | 发起返回 `OBJECTSTORAGE_VALIDATION_009`（参数 `name`），排在内容类型的核对之后，不发请求 |
| 服务以 `MetadataTooLarge` 拒收发起时的自定义元数据（Amazon S3 按编码之后的请求头计 2 KB） | 发起返回 `OBJECTSTORAGE_VALIDATION_008` |
| 发起的应答成功却没有可用的上传标识（兼容服务的缺陷或中间的代理改写了响应体） | 发起返回 `OBJECTSTORAGE_UNAVAILABLE_001`；服务端可能已经建出这个上传，由桶的生命周期规则清理 |
| 上传分片的应答成功却没有可用的 `ETag` | 这一片返回 `OBJECTSTORAGE_UNAVAILABLE_001`；可以重传同一编号 |
| 列出的分片里有一片没有可用的编号、没有可用的 `ETag` 或长度为负 | 整个列出返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不跳过那一片；长度缺失当作 0 |
| 列出分片的续页标记缺失或不前进、同一编号出现两次 | 整个列出返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不交出已列出的部分；一次列出至多请求 10000 页 |
| 任一步的应答 SDK 解析不了（日期、长度不是数，响应体不是良构的 XML 等，含放弃分片上传与建桶） | 这一步返回 `OBJECTSTORAGE_UNAVAILABLE_001` |
| 完成之后取元数据的应答缺 `ETag` 或修改时间 | 完成返回 `OBJECTSTORAGE_UNAVAILABLE_001`，这时对象已经拼成，可以 `HeadAsync` 再看 |

:::

### 未完成上传的清理

- **文件系统**：分片暂存在容器下的 `uploads/<上传标识>/`，计入总配额；超过 `MultipartExpiryHours`（缺省 168 小时）仍未完成的上传即过期：再传分片与完成都被拒绝，碰到即清掉；启动扫描时、以及运行期间发起新上传时（至多每小时一次）也会清理，细则见 [ObjectStorage.FileSystem](/packages/objectstorage-filesystem#分片上传的暂存与清理)。
- **S3**：未完成的上传按桶的生命周期规则清理。给桶配放弃未完成分片上传的规则（Amazon S3 的 `AbortIncompleteMultipartUpload`，如 1 天；兼容服务用等价的规则），条件写入探测用的 `HealthBucket` 同样要配，规则示例见 [ObjectStorage.S3](/packages/objectstorage-s3#条件写入探测)。
- **应用自己记录的上传**：用户放弃或会话过期时批量放弃，放弃是幂等的，失败的下一轮再试：

```csharp
var aborted = await multipart.AbortAsync(stale, cancellationToken);
for (var i = 0; i < aborted.Count; i++)
{
    if (aborted[i].IsFailure)
    {
        // 只有存储不可达会失败；放弃是幂等的，下一轮再试
        logger.LogWarning("Aborting upload {UploadId} failed: {Code}", stale[i].UploadId, aborted[i].Error!.Code);
    }
}
```

## 预签名地址

`IBlobUrlSigner`（能力 `objectstorage.presign@1`）签出限时地址，客户端不带凭据直接下载或上传：

| 请求 | 方法 | 用途 |
| --- | --- | --- |
| `BlobUrlRequest.ForDownload(expiresIn, downloadFileName)` | `GET` | 下载，支持 `Range`；可带保存的文件名（写进 `Content-Disposition`） |
| `BlobUrlRequest.ForUpload(expiresIn, contentType)` | `PUT` | 上传整个对象，可限定内容类型（须合 `BlobPutOptions.IsValidContentType`） |
| `BlobUrlRequest.ForPart(upload, partNumber, expiresIn)` | `PUT` | 上传分片上传的某一片，响应头 `ETag` 就是这一片的 ETag |

三个工厂都有省略参数的重载（`ForDownload()`、`ForUpload()`、`ForPart(upload, partNumber)`），`expiresIn` 为 `null` 取缺省有效期。

| 限制 | 值 | 违反时 |
| --- | --- | --- |
| 有效期 | 缺省 30 分钟（`BlobUrlRequest.DefaultExpiresIn`），1 秒到 7 天（`BlobUrlRequest.MaxExpiresIn`） | 构造请求抛出 `ArgumentOutOfRangeException` |
| 下载文件名 | 不为空、不全是空白，不含控制字符与孤立的代理项，UTF-8 编码后不超过 255 字节（`BlobUrlRequest.MaxDownloadFileNameBytes`，全是汉字时最多 85 个字） | 抛出 `ArgumentException` |
| 限定的内容类型 | 合内容类型文法（不带制表符、不以空格结尾） | 抛出 `ArgumentException` |

签出的 `BlobSignedUrl` 带 `Url`、`Method`、`ExpiresAt` 与 `Headers`：客户端必须原样发送这些请求头（例如限定的 `Content-Type`），否则验签不过。签名在本地计算，不检查对象是否存在。

S3 由 SDK 在本地签名（签名 V4），客户端直连存储；端点是 http 时按 http 签。文件系统没有原生签名，由宿主代收发：签名是对方法、容器、键、过期时刻与各限定项的 HMAC-SHA256，无状态，持有同一密钥的多个实例互认。签进去的键、文件名与上传标识都过了文法核对，签名的规范串严格编码成 UTF-8，不会给一个键签出能打开另一个对象的地址。

### 宿主代收发的配置与端点

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `XiHan:ObjectStorage:SignedUrls:BaseUrl` | `/blobs` | 签出地址的前缀：以 `/` 开头的路径（相对应用的源）或不带查询串的 http(s) 绝对地址；端点的路由前缀取它的路径部分 |
| `XiHan:ObjectStorage:SignedUrls:Secret` | 无，必填 | 签名密钥，按严格的 UTF-8 编码后至少 32 字节，不能有孤立的代理项；多实例部署必须一致；缺失、过短或有孤立的代理项时装配抛出 `ArgumentException` |

`MapXiHanBlobs()` 映射两个端点，只在带 http 角色的节点上映射：

| 端点 | 行为 |
| --- | --- |
| `GET <BaseUrl>/{container}/{**key}` | 下载；支持单个 `Range` 区间（206 与 `Content-Range`，不可满足回 416） |
| `PUT <BaseUrl>/{container}/{**key}` | 写整个对象或一片，响应头带 `ETag`；解除了请求体大小上限，单对象上限由存储把关 |

- 端点经内核管道，Observe 照常记录；不要求凭据，签名即授权。签名不符或过期回 403（`OBJECTSTORAGE_DENIED_001`）。
- 上传端点照 RFC 9110 先去掉 `Content-Type` 首尾的空格与制表符再用：签名限定了内容类型时以去掉之后的值与它比较（不区分大小写，不符回 403）；没限定时去掉之后为空即存成 `application/octet-stream`，否则以去掉之后的值作对象的内容类型。不合文法回 400（`OBJECTSTORAGE_VALIDATION_006`），不写入。
- 响应都带 `X-Content-Type-Options: nosniff`；写出内容时还带沙箱的 `Content-Security-Policy`，用户上传的 HTML、SVG 在这里跑不了脚本，图片、视频和 PDF 照常预览。要把这个地址上的 HTML 当网页用，在 `UseXiHan` 之前的中间件里设自己的 `Content-Security-Policy`，端点不覆盖。
- 没有装配 `HostedBlobUrlFeature` 就调用 `MapXiHanBlobs()`，调用处抛出 `FrameworkException`（`KERNEL_HOSTING_004`）。

::: tip 有效期取最短可用值
下载给几分钟，上传按文件大小估。地址泄露时，宿主代收发轮换 `Secret` 即让全部已签地址失效；S3 的地址随签发它的凭据轮换而失效。
:::

## 大文件直传

把分片上传和预签名合起来：服务端发起分片上传并签出各片地址，客户端按片直接传给存储（或宿主端点），中断后查询已传的分片续传，最后由服务端完成。业务服务器不经手文件内容：

> 图：分片直传：应用发起上传并给每一片签地址，内容由客户端直接写进存储；中断后按已上传分片续传，最后由应用完成合并

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;

// 发起：返回上传标识与每一片的签名地址
app.MapPost("/videos/{name}/uploads", async (string name, int parts, IBlobMultipartStore multipart, IBlobUrlSigner signer, CancellationToken ct) =>
{
    var upload = (await multipart.StartAsync(new ContainerName("videos"), new BlobKey($"raw/{name}"), new BlobPutOptions { ContentType = "video/mp4" }, ct)).ValueOrThrow();
    var urls = new List<string>(parts);
    for (var number = 1; number <= parts; number++)
    {
        var signed = (await signer.SignAsync(upload.Container, upload.Key, BlobUrlRequest.ForPart(upload, number), ct)).ValueOrThrow();
        urls.Add(signed.Url.ToString());
    }

    return new UploadTicket(upload.UploadId, urls);
});

// 续传：列出已上传的分片，客户端跳过这些编号
app.MapGet("/videos/{name}/uploads/{uploadId}/parts", async (string name, string uploadId, IBlobMultipartStore multipart, CancellationToken ct) =>
{
    var upload = new BlobMultipartUpload(new ContainerName("videos"), new BlobKey($"raw/{name}"), uploadId) { Overwrite = true };
    var uploaded = (await multipart.ListPartsAsync(upload, ct)).ValueOrThrow();
    return uploaded.Select(static p => new CompletedPart(p.PartNumber, p.ETag)).ToArray();
});

// 完成：按同样的容器、键与覆盖标志重建上传（覆盖标志要与发起时一致）
app.MapPost("/videos/{name}/uploads/{uploadId}/complete", async (string name, string uploadId, CompletedPart[] completed, IBlobMultipartStore multipart, CancellationToken ct) =>
{
    var upload = new BlobMultipartUpload(new ContainerName("videos"), new BlobKey($"raw/{name}"), uploadId) { Overwrite = true };
    var parts = completed.OrderBy(static p => p.Number).Select(static p => new BlobPart(p.Number, p.ETag)).ToList();
    var done = (await multipart.CompleteAsync(upload, parts, ct)).ValueOrThrow();
    return new UploadDone(done.Key.Value, done.Length, done.ETag);
});

public sealed record UploadTicket(string UploadId, IReadOnlyList<string> PartUrls);

public sealed record CompletedPart(int Number, string ETag);

public sealed record UploadDone(string Key, long Length, string ETag);
```

客户端逐片 `PUT` 到签名地址，记下每个响应的 `ETag`，全部传完后带着编号与 ETag 清单调完成端点。签名过期的分片重新签一次再传。

::: warning 浏览器直传 S3 要配 CORS
浏览器跨域 `PUT` 到 S3 的地址前会发预检请求，桶要允许应用的源、`PUT` 方法与 `Content-Type` 请求头，并暴露 `ETag` 响应头（否则前端读不到分片的 ETag）。CORS 规则配在桶上，与框架无关。
:::

用 Native AOT 发布时，`UploadTicket`、`CompletedPart`、`UploadDone` 要加进应用的 `JsonSerializerContext`，见[JSON 序列化与 Native AOT](/common/serialization#登记-jsonserializercontext)。

## 命名存储实例

一个应用同时用多个存储（按租户或按用途各配一个桶，各有自己的端点与密钥）时，用注册表 `BlobStores` 管理命名实例。装配任一存储包就有这个单例，装配了的存储包都登记自己的命名实例 Provider，与它是否被选为缺省实例无关；缺省的 `IBlobStore` 注入方式不变，命名实例与缺省实例互不相干。

> 图：命名实例来自配置或运行期定义，BlobStores 按 Provider 名交给对应工厂建出，同名同定义复用，定义变了换新实例

实例的定义 `BlobStoreDefinition` 是实例名（`^[a-z0-9][a-z0-9-]{0,63}$`）、Provider 名（`filesystem` 或 `s3`，不区分大小写）与设置。设置的键与该 Provider 的配置节相同、不区分大小写，未知的键是错误，拼错的键不会被静默忽略。定义有两个来源：

- 配置节 `XiHan:ObjectStorage:Stores:<名称>`：`Provider` 加设置，首次取用时建出。
- 运行时登记：`GetOrAddAsync(definition)`，定义可以来自应用自己的库。

```json
{
  "XiHan": {
    "ObjectStorage": {
      "Stores": {
        "archive": { "Provider": "filesystem", "RootPath": "/var/lib/app/archive" },
        "media": { "Provider": "s3", "ServiceUrl": "http://localhost:9000", "AccessKey": "dev-access-key", "SecretKey": "dev-secret-key", "ForcePathStyle": "true", "HealthBucket": "media" }
      }
    }
  }
}
```

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Stores;

// 配置里定义的实例
var archive = (await stores.GetAsync("archive", cancellationToken)).ValueOrThrow();

// 来自应用库的存储配置：同名同定义复用同一实例，定义变了就建新实例并释放旧的
var definition = new BlobStoreDefinition("tenant-42", "s3", new Dictionary<string, string>
{
    ["ServiceUrl"] = tenant.StorageEndpoint,
    ["AccessKey"] = tenant.StorageAccessKey,
    ["SecretKey"] = tenant.StorageSecretKey,
    ["HealthBucket"] = "tenant-42",
});
var tenantStore = (await stores.GetOrAddAsync(definition, cancellationToken)).ValueOrThrow();

// 租户停用：移除并释放实例，腾出名额
var removed = await stores.RemoveAsync(["tenant-42"], cancellationToken);
```

`stores` 是注入的 `BlobStores`，`tenant` 是应用自己的租户存储配置。注册表的语义：

| 操作 | 结果 |
| --- | --- |
| `GetAsync(name)` | 已建的直接返回；配置里有定义的首次取用时建出；都没有 → `OBJECTSTORAGE_NOTFOUND_003` |
| `GetOrAddAsync(definition)` | Provider 名与设置完全相同时返回已有实例；定义变了建新实例替换并释放旧的，替换时仍在旧实例上的调用可能失败 |
| Provider 未登记或设置不合法 | `OBJECTSTORAGE_VALIDATION_003`，已有的同名实例不受影响 |
| 后端此刻建不出来（目录无权限、磁盘错误） | `OBJECTSTORAGE_UNAVAILABLE_001`，已有的同名实例不受影响 |
| 建实例时的探测发现实例不能用（S3 探明服务不认条件写入、探测被拒绝或探测桶不存在） | Provider 给出的错误码（`OBJECTSTORAGE_UNAVAILABLE_003`、`OBJECTSTORAGE_DENIED_002`、`OBJECTSTORAGE_NOTFOUND_001`），不登记，下次取用重新探测；S3 只是暂时连不上时照常建出，后台重试 |
| 登记已满（已建的实例数达到 `StoreMaxCount`，配置定义的实例建出后也算） | 再登记新名字返回 `OBJECTSTORAGE_UNAVAILABLE_005`，不建实例、不淘汰已有的；同名同定义照常返回，换定义照常替换，移除腾出名额 |
| `RemoveAsync(names)` | 批量移除并释放，逐项返回是否存在过（与入参同序，同一批里重复的名字第二次为 `false`，空集合返回空）；某个实例释放失败只记 Warning；配置里有定义的实例之后再取用会重新建出 |

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `XiHan:ObjectStorage:StoreMaxCount` | 64 | 命名实例数上限，1 到 1024 |
| `XiHan:ObjectStorage:StoreHealthProbeIntervalSeconds` | 15 | 命名实例健康项的后台探测间隔 |
| `XiHan:ObjectStorage:Stores:<名称>:Provider` | 无 | `filesystem` 或 `s3`；其余键是该 Provider 的设置 |

### 命名实例的能力与健康

- **能力随实例本身**：S3 实例同时是 `IBlobMultipartStore` 与 `IBlobUrlSigner`，签出的地址直连该实例的端点；文件系统实例实现分片，预签名经宿主签名器的 `ForStore(name)`，签出的地址带 `x-store=<名称>`，实例名在签名里，改成别的实例或去掉都验签不过：

```csharp
// 文件系统的命名实例：宿主签名器按实例名签
var signer = app.Services.GetRequiredService<HostedBlobUrlSigner>().ForStore("archive");
var url = (await signer.SignAsync(new ContainerName("files"), new BlobKey("docs/a.txt"), BlobUrlRequest.ForDownload(), cancellationToken)).ValueOrThrow().Url;

// S3 的命名实例本身就是签名器
var media = (await stores.GetAsync("media", cancellationToken)).ValueOrThrow();
if (media is IBlobUrlSigner s3Signer)
{
    var link = (await s3Signer.SignAsync(new ContainerName("invoices"), new BlobKey("2026/10/inv-1.pdf"), BlobUrlRequest.ForDownload(TimeSpan.FromMinutes(10)), cancellationToken)).ValueOrThrow();
}
```

- **文件系统的命名实例必须给 `RootPath`**，否则会与缺省实例落在同一目录。
- **S3 的命名实例**各建各的客户端，不读连接绑定；建出时在实例的 `HealthBucket` 里探测服务是否认条件写入；实例被替换、移除或应用停止时停止重试、释放客户端。
- **健康项**：每个实例一条 `objectstorage.store.<名称>`，按 `StoreHealthProbeIntervalSeconds` 在后台逐个探测，新实例建出后立即探一次；还没探过为 Started，探测失败为 Degraded，实例仍可取用。文件系统看总配额是否还有余量，S3 对实例的 `HealthBucket` 做 HEAD（没配时列桶），连通之后再看条件写入。健康项的汇总见[生命周期与健康](/startup/lifecycle)。

### 来自租户的定义要防出站滥用

S3 命名实例的定义可能来自应用的库，端点可能是租户填的，所以它的客户端过[出站地址策略](/security/outbound)，缺省只能连公网地址。自建的 MinIO 等要放行，比如把主机名写进 `XiHan:Security:Outbound:AllowedHosts`。被拒绝与连不上同样处理：建实例时的探测只算尚未确认，读写返回 `OBJECTSTORAGE_UNAVAILABLE_001`，日志里有一条 Warning。

两个开关只能由运营方写在缺省实例的配置节里，实例设置打不开它们：

| 键 | 缺省 | 打开后 |
| --- | --- | --- |
| `XiHan:ObjectStorage:S3:NamedInstancesAllowProxy` | `false` | 命名实例的设置里可以配 HTTP 代理（`ProxyHost`、`ProxyPort` 等）。没打开时带代理的定义登记失败（`OBJECTSTORAGE_VALIDATION_003`）。打开之后过策略的是代理的地址，端点由代理去连，要限制经代理能到的目标就在代理上做 |
| `XiHan:ObjectStorage:S3:NamedInstancesUseAmbientCredentials` | `false` | 设置里 `AccessKey` 与 `SecretKey` 都不给的命名实例使用宿主的 AWS 凭据链（环境变量、实例角色等）。没打开时这样的定义登记失败，避免填设置的人借用宿主的身份；只给其中一项总是失败 |

实例设置里的 `ServiceUrl` 不能带用户信息（`https://user:pass@host`），带了即登记失败（`OBJECTSTORAGE_VALIDATION_003`），凭据写 `AccessKey` / `SecretKey`。缺省实例的端点与代理是运维配的，不过策略，也不受这两个开关约束。S3 命名实例的全部设置键见 [ObjectStorage.S3](/packages/objectstorage-s3#配置)。

### 混装文件系统与 S3 时怎样指定缺省存储

缺省的 `IBlobStore`、`IBlobMultipartStore`、`IBlobUrlSigner` 必须落在同一存储上，这条规则只约束被要求的契约：有特性在清单里依赖了这项能力，或 `XiHan:Providers` / `UseProvider` 指定了它的提供者。不指定时 S3 是显式 Provider，三项都归 S3，文件系统被顶替，但它的命名实例 Provider 照样登记（被顶替的存储包只登记命名实例，不建缺省实例、不启动）。

以文件系统为缺省实例、只用 S3 的命名实例时，指定对象存储一项就够：

```json
{
  "XiHan": {
    "Providers": {
      "objectstorage.blob": "xihan.objectstorage.filesystem"
    }
  }
}
```

这时 S3 的分片上传与预签名只是兜底选出（没人依赖、没人指定），S3 按被顶替处理，只登记命名实例；容器里没有缺省的 `IBlobMultipartStore` 与 `IBlobUrlSigner`，也不必装 `HostedBlobUrlFeature`。要用缺省的分片上传，再指定 `"objectstorage.multipart": "xihan.objectstorage.filesystem"`；要用缺省的预签名，装配 `HostedBlobUrlFeature` 并指定 `"objectstorage.presign": "xihan.hosting.blob-urls"`。

存储包被要求提供分片上传或预签名、却没被选为对象存储时，装配抛出 `OBJECTSTORAGE_VALIDATION_004`，应用启动失败，消息列出被要求的能力与要改的键。选择规则见[能力图谱与 Provider](/startup/capabilities)。

## 大型项目建议

- **上传走直传，下载走签名地址**：应用只做鉴权与签名，内容不经应用进程，扩容时只看请求数，不看流量。
- **签名地址前加 CDN**：公开或半公开的内容让 CDN 回源到存储；签名地址里带过期时刻，CDN 按完整地址缓存时有效期要与缓存时长匹配，长期缓存的内容用不签名的公开读前缀更合适。
- **分片大小取 8～64 MiB**：太小则片数多、签名与完成清单都大；太大则重传代价高。片数不超过 10000，按文件上限倒推片大小。
- **把上传记进业务表**：发起时记下容器、键、上传标识与发起时刻，完成或放弃时清掉；定时作业扫出过期的批量 `AbortAsync`，不只依赖存储的生命周期规则。
- **按租户分桶时控制实例数**：`StoreMaxCount` 是硬上限，租户数可能超过它时不要一租户一实例，用共享桶加键前缀，只有要求物理隔离的大租户才单独建实例，停用时 `RemoveAsync` 腾出名额。
- **监控**：`objectstorage.store.<名称>` 健康项挂到告警；S3 命名实例变 Degraded 多半是租户改了端点或凭据过期。

## 扩展

- **自己的存储 Provider** 同时实现 `IBlobMultipartStore` 时，一致性套件里的分片用例会一并执行；实现 `IBlobStoreProvider` 并登记后，命名实例就能用新的 Provider 名，见 [ObjectStorage.Abstractions 的扩展点](/packages/objectstorage-abstractions#扩展点)。
- **没有原生签名的自定义存储**可以复用宿主代收发：`HostedBlobUrlFeature` 只依赖 `objectstorage.blob`，端点经契约读写，不关心底下是什么存储。

## 常见问题

### 签出的地址访问时报 403

依次排查：地址是否被改动或截断（含 URL 编码被二次处理）；是否已过 `ExpiresAt`；客户端有没有原样发送 `BlobSignedUrl.Headers` 里的请求头（限定了 `Content-Type` 的上传最常见）；多实例部署时各实例的 `Secret` 是否一致。

### 完成分片上传时报 OBJECTSTORAGE_VALIDATION_002

清单要按编号严格升序，ETag 与上传该片时得到的一致；除最后一片外每片至少 5 MiB。拿不准时先 `ListPartsAsync` 看服务端记下了哪些片。上传仍保留，修正清单后再完成即可。

### 装了 S3 又装了 HostedBlobUrlFeature，启动报 KERNEL_CAPABILITY_004

两者都提供预签名能力。用 S3 时去掉 `HostedBlobUrlFeature`；确实要宿主代收发（比如缺省实例是文件系统），用 `XiHan:Providers:objectstorage.presign` 指定一个，见上面的「混装文件系统与 S3」。

### 命名实例报 OBJECTSTORAGE_UNAVAILABLE_005

已建的实例数达到 `StoreMaxCount`。先 `RemoveAsync` 不再用的实例，或调大上限（最多 1024）；租户数会持续增长时改用共享桶加键前缀。

### 宿主代收发的下载为什么不能在浏览器里直接打开 HTML

端点给写出的内容加了沙箱的 `Content-Security-Policy` 与 `nosniff`，防止用户上传的 HTML、SVG 以应用的源执行脚本。确实要托管 HTML 时，在 `UseXiHan` 之前的中间件里设自己的策略，并评估跨站脚本风险。

## 延伸阅读

- [读写与列举](/object-storage/basics)
- [ObjectStorage.Abstractions](/packages/objectstorage-abstractions)：分片、签名与命名实例的契约
- [ObjectStorage.FileSystem](/packages/objectstorage-filesystem)、[ObjectStorage.S3](/packages/objectstorage-s3)：两个实现的配置与行为
- [Hosting.AspNetCore](/packages/hosting-aspnetcore)：`HostedBlobUrlFeature` 与 `MapXiHanBlobs`
- [出站地址策略](/security/outbound)
- [Amazon S3 分段上传概述](https://docs.aws.amazon.com/zh_cn/AmazonS3/latest/userguide/mpuoverview.html)
- [Amazon S3 使用预签名 URL](https://docs.aws.amazon.com/zh_cn/AmazonS3/latest/userguide/using-presigned-url.html)
- [HTTP 范围请求（MDN）](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Range_requests)
