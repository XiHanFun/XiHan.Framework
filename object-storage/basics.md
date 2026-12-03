来源：https://framework.docs.xihanfun.com/object-storage/basics

# 读写与列举

这一页讲对象存储的基本用法：选文件系统还是 S3、容器与键怎么取、怎样写入、读取、删除和按前缀分页列举对象。读完后，我们能把用户上传的文件存成对象、按键取回，并知道上线换成 S3 时业务代码不用改。前置知识是[特性与清单](/startup/features)、[端点里使用框架](/web/endpoints)与[结果与错误处理](/web/errors)。

## 对象存储是什么

对象存储按「容器 + 键」存放一段字节和它的元数据，没有目录树、没有就地修改：写入就是整体替换，读取方要么看到旧对象，要么看到完整的新对象。用户上传的附件、生成的报表、导出的文件、视频与图片都适合放这里。

直接写本地磁盘，多实例部署时各节点看不到彼此的文件；直接用某家云 SDK，又把业务绑死在一家服务上，开发环境还得先开账号。对象存储子系统只定义字节流级的契约，开发与单机用文件系统实现，上线换 S3 或兼容服务，业务代码注入的始终是同一个接口。写入与删除以批量为主，读取支持范围，列举按前缀分页，失败以 `Result` 返回而不是抛异常。

子系统分成三个能力，再加一个按名取用多个存储的注册表：

> 图：业务代码只认三个契约与命名实例注册表；装配哪个存储包，决定缺省实例落在本地目录还是 S3

| 能力 | 契约 | 文件系统（默认实现） | S3 |
| --- | --- | --- | --- |
| `objectstorage.blob@1` | `IBlobStore`：读写、删除、列举、范围读取 | 提供 | 提供 |
| `objectstorage.multipart@1` | `IBlobMultipartStore`：分片上传 | 提供（暂存目录） | 提供（原生 multipart） |
| `objectstorage.presign@1` | `IBlobUrlSigner`：预签名地址 | 由 `Hosting.AspNetCore` 的宿主代收发提供 | 提供（客户端直连存储） |

这一页讲第一个能力；分片上传、预签名与命名实例见[分片、预签名与命名实例](/object-storage/advanced)。

### 适用与不适用

- **适合**：按键整存整取的二进制内容；体积从几 KB 到几十 GB；读多写少、很少就地修改。
- **不适合**：要按字段查询、排序、关联的结构化数据（放[持久化](/persistence/overview)）；要频繁追加或局部修改的文件（日志、数据库文件）；应用自带的只读文件。
- **应用自带的只读文件**（模板、静态数据）不经对象存储：框架不提供虚拟文件系统，用 .NET 的 `IFileProvider`（`PhysicalFileProvider`、`ManifestEmbeddedFileProvider`）或程序集的嵌入资源。

### 选文件系统还是 S3

> 图：文件系统与 S3 实现同一组契约，业务代码不变；差别在部署形态、配额、预签名方式与 AOT

选择建议：

- 开发、测试、单机部署用文件系统，什么都不用装；`Profiles.Full` 已经装配了它。
- 多实例、容器化、要客户端直传直下或文件量大时用 S3 或兼容服务（MinIO、阿里云 OSS、腾讯云 COS、Cloudflare R2 等）。
- 要 Native AOT 发布的应用只能用文件系统，S3 包依赖的 AWS SDK 基于运行时反射，见[包的 AOT 兼容性](/common/serialization#包的-aot-兼容性)。
- 两者可以并存：缺省实例用一种，再用[命名实例](/object-storage/advanced#命名存储实例)按名取用另一种。

## 快速开始

接在[第一个应用](/getting-started/first-app)上，装上文件系统存储，写两个端点：`PUT /files/{name}` 把请求体存成对象，`GET /files/{**key}` 把对象流回客户端。

```bash
dotnet add package XiHan.Framework.ObjectStorage.FileSystem
```

```csharp
using XiHan.Framework.ObjectStorage.FileSystem;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<FileSystemObjectStorageFeature>());
```

```json
{ "XiHan": { "ObjectStorage": { "FileSystem": { "RootPath": "./data/blobs" } } } }
```

### 最小示例

端点写在 `app.UseXiHan()` 之后，失败结果交给宿主写成 Problem Details：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.Primitives;

app.MapPut("/files/{name}", async (string name, HttpContext http, IBlobStore store, CancellationToken ct) =>
{
    var key = $"inbox/{name}";
    var contentType = http.Request.ContentType ?? BlobPutOptions.DefaultContentType;
    // 键与内容类型都来自客户端：先判断，不合法的直接拒绝，不让构造时抛出
    if (!BlobKey.IsValid(key) || !BlobPutOptions.IsValidContentType(contentType))
    {
        return Results.BadRequest();
    }

    var options = new BlobPutOptions
    {
        ContentType = contentType,
        // 不覆盖：同名对象已存在时返回 OBJECTSTORAGE_CONFLICT_001，宿主映射为 409
        Overwrite = false,
    };
    var put = await store.PutAsync(new ContainerName("uploads"), new BlobKey(key), http.Request.Body, options, ct);
    if (!put.TryGetValue(out var metadata))
    {
        http.FindXiHanContext().ValueOrThrow().SetOutcome(put.Error!);
        return Results.Empty;
    }

    return Results.Ok(new { metadata.ETag, metadata.Length });
});

app.MapGet("/files/{**key}", async (string key, HttpContext http, IBlobStore store, CancellationToken ct) =>
{
    if (!BlobKey.IsValid(key))
    {
        return Results.NotFound();
    }

    var opened = await store.GetAsync(new ContainerName("uploads"), new BlobKey(key), ct);
    if (!opened.TryGetValue(out var blob))
    {
        http.FindXiHanContext().ValueOrThrow().SetOutcome(opened.Error!);
        return Results.Empty;
    }

    // 响应结束时释放 BlobContent，内容流随之关闭
    http.Response.RegisterForDisposeAsync(blob);
    return Results.Stream(blob.Content, blob.Metadata.ContentType);
});
```

运行后：

- `PUT /files/a.txt` 带正文，返回 `{ "eTag": "…", "length": N }`；磁盘上出现 `<RootPath>/uploads/data/inbox/a.txt` 与 `<RootPath>/uploads/meta/inbox/a.txt.json`。
- 再 `PUT` 一次同名文件，得到 409 的 Problem Details，`code` 是 `OBJECTSTORAGE_CONFLICT_001`。
- `GET /files/inbox/a.txt` 以原内容类型流回正文；不存在的键得到 404（`OBJECTSTORAGE_NOTFOUND_001`）。

### 换成 S3

装 `XiHan.Framework.ObjectStorage.S3`，改装 `S3ObjectStorageFeature`。它是显式 Provider，与文件系统同时出现时顶替文件系统，上面的端点一行不改：

```csharp
using XiHan.Framework.ObjectStorage.S3;

builder.AddXiHan(xihan => xihan.UseFullProfile().UseFeature<S3ObjectStorageFeature>());
```

```json
{
  "XiHan": {
    "ObjectStorage": {
      "S3": {
        "ServiceUrl": "http://localhost:9000",
        "Region": "us-east-1",
        "AccessKey": "dev-access-key",
        "SecretKey": "dev-secret-key",
        "ForcePathStyle": true,
        "HealthBucket": "uploads"
      }
    }
  }
}
```

`ServiceUrl` 为空时按 `Region` 访问 Amazon S3。`HealthBucket` 是凭据可写的桶，启动时在里面探测服务认不认条件写入，`Overwrite = false` 的写入靠它保证原子；全部配置键见 [ObjectStorage.S3](/packages/objectstorage-s3#配置)。

## 标识

| 标识 | 规则 | 例子 |
| --- | --- | --- |
| 容器 `ContainerName` | `^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$`，与 S3 桶名兼容 | `invoices` |
| 键 `BlobKey` | `/` 分段，UTF-8 编码后 1 到 1024 字节（`BlobKey.MaxBytes`，与 S3 一致，全是汉字的键最多 341 个字）；区分大小写；首段不是 `.xihan` | `2026/10/inv-1.pdf` |
| 列举的前缀 `BlobQuery.Prefix` | 字符与字节上限同键；可以为空、可以以 `/` 结尾，对各段不作要求；`BlobKey.IsValidPrefix` 判定 | `2026/10/` |
| 自定义元数据 | 名 `^[a-z0-9][a-z0-9-]{0,63}$`；名与值合计不超过 2048 个 UTF-8 字节（`BlobPutOptions.MaxMetadataBytes`，与 S3 一致） | `uploaded-by` |
| 内容类型 | 媒体类型 `type/subtype`，之后可跟参数（RFC 9110）；1 到 255 个字符（`BlobPutOptions.MaxContentTypeLength`）；`BlobPutOptions.IsValidContentType` 判定 | `text/plain; charset=utf-8` |

`ContainerName` 与 `BlobKey` 用构造或显式转换从 `string` 创建，不合法时抛出 `ArgumentException`，不会进入 Provider；内容类型与自定义元数据不合法时 `BlobPutOptions` 同样抛出。`default` 值不是合法标识，读 `Value` 抛 `InvalidOperationException`。来自用户输入的键与内容类型，先用 `BlobKey.IsValid`、`BlobPutOptions.IsValidContentType` 判断，再构造。

::: details 键、元数据与内容类型的完整文法

- **键的每一段**非空，不是 `.` 或 `..`；不含空白、控制字符、`\` 与孤立的代理项（不在一对之中的 U+D800–U+DFFF 码元）。成对的代理项，即基本多文种平面以外的字符，照常合法。孤立的代理项宽松编码成 UTF-8 时会换成 U+FFFD，两个不同的键会落到同一个对象上，所以一律拒收。
- **前缀**同样不含孤立的代理项，但不受保留前缀限制：以 `.xihan` 开头的前缀不报错，列举结果总是空的。
- **自定义元数据的值**不含控制字符（含换行）与孤立的代理项；非 ASCII 字符与首尾的空格照常合法，S3 上照 RFC 2047 编码存取、读回仍是原值。Provider 可能以 `OBJECTSTORAGE_VALIDATION_008`（存储按自己的计法嫌元数据太大）或 `OBJECTSTORAGE_VALIDATION_009`（存储会把值存成另一个值，S3 上是整个为 encoded-word 形状的 ASCII 值）拒收写入。
- **内容类型**：每个 `;` 两侧可以有空格（不收制表符），参数可以为空，所以 `text/plain;`、结尾多出的 `;` 与连续的 `;` 都合法；不为空的参数是不含 `;` 的可打印 ASCII 与空格，引号不解析；整串不以空格结尾（HTTP 的字段值不含首尾空白，经请求头存取内容类型的存储与地址都存不住结尾的空格）。所以 `text/plain ;`、`text/plain; charset=utf-8 ;` 合法，`text/plain `、`text/plain; `、`text/plain; charset=utf-8 ` 不合法。存储原样存取，S3 上写不出原值的写法见 [ObjectStorage.S3](/packages/objectstorage-s3#行为与限制)。

:::

首段是 `.xihan` 的键（`BlobKey.ReservedSegment`，`.xihan` 本身与 `.xihan/…`，区分大小写）保留给框架自己的对象，例如 S3 的条件写入探测键 `.xihan/probe/conditional-write`：业务写不进、读不到、删不掉，各存储列举时跳过这类对象，它们不会混进业务列举。

::: tip 键由应用生成
用户给的文件名可能重名、可能带路径分隔符或不可见字符。更稳的做法是不把文件名当键：键用日期加 ID 自己生成，原文件名放进自定义元数据或业务表。

```csharp
var now = DateTimeOffset.UtcNow;
var key = new BlobKey($"{now:yyyy}/{now:MM}/{Guid.NewGuid():N}");
var options = new BlobPutOptions
{
    ContentType = BlobPutOptions.IsValidContentType(contentType) ? contentType : BlobPutOptions.DefaultContentType,
    Metadata = new Dictionary<string, string> { ["original-name"] = Uri.EscapeDataString(fileName) },
    Overwrite = false,
};
var saved = await store.PutAsync(new ContainerName("attachments"), key, content, options, cancellationToken);
```

:::

## 写入

单条写入用扩展方法 `PutAsync(container, key, content, options, cancellationToken)`，`content` 是 `Stream` 或 `ReadOnlyMemory<byte>`，它转调批量方法。写入选项 `BlobPutOptions`：

| 属性 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `ContentType` | `string` | `application/octet-stream`（`BlobPutOptions.DefaultContentType`） | 读取时原样交回 |
| `Metadata` | `IReadOnlyDictionary<string, string>` | 空 | 自定义元数据，文法见上 |
| `Overwrite` | `bool` | `true` | `false` 时同名对象已存在返回 `OBJECTSTORAGE_CONFLICT_001` |

不需要改任何一项时用 `BlobPutOptions.Default`。流从当前位置读起，写完不由存储释放。

### 批量写入

批量写入 `PutAsync(container, uploads, cancellationToken)` 按顺序逐项执行，返回与入参同序的逐项结果 `Result<BlobMetadata>`：

> 图：批量写入按顺序逐项执行，逐项结果与入参等长同序；一项失败不影响其余项，已完成的项不回滚

```csharp
BlobUpload[] uploads =
[
    new BlobUpload(new BlobKey("2026/10/inv-1.pdf"), first, new BlobPutOptions { ContentType = "application/pdf" }),
    new BlobUpload(new BlobKey("2026/10/inv-2.pdf"), second, new BlobPutOptions { ContentType = "application/pdf" }),
];
var results = await store.PutAsync(new ContainerName("invoices"), uploads, cancellationToken);

for (var i = 0; i < results.Count; i++)
{
    // 逐项结果与入参同序：第 i 项对应第 i 个上传
    if (!results[i].IsSuccess)
    {
        logger.LogWarning("Storing {Key} failed: {Code}", uploads[i].Key, results[i].Error?.Code);
    }
}
```

| 情形 | 行为 |
| --- | --- |
| 一项失败 | 只记在这一项的结果里，其余项照常执行 |
| 取消 | 在两项之间检查，抛出 `OperationCanceledException`；已完成的项不回滚 |
| 空列表 | 返回空列表 |
| 重复的键 | 按顺序各执行一次，后写的覆盖先写的（`Overwrite = false` 时第二次冲突） |

不覆盖写入在两个实现上都是原子的：多个写入方同时以 `Overwrite = false` 写同一个新键，只有一个成功，其余得到 `OBJECTSTORAGE_CONFLICT_001`。文件系统靠文件系统的原子改名判定，S3 靠服务端的条件写入（`If-None-Match: *`），服务认不认要先探明，见[条件写入探测](/packages/objectstorage-s3#条件写入探测)。

写入结果里的最后修改时间是 Provider 记下的写入时刻，不保证与之后读出的相同：文件系统存进元数据的就是它；S3 的写入应答不带修改时间，取本机收到应答时的时钟，`GetAsync`、`HeadAsync` 与列举交出的是服务记下的值。要以存储为准的修改时间，写完再 `HeadAsync`。

## 读取

| 需要 | 用法 | 返回 |
| --- | --- | --- |
| 内容流与元数据 | `GetAsync(container, key, ct)` | `Result<BlobContent>`，用完要释放 |
| 一段内容 | `GetAsync(container, key, range, ct)` | 见[范围读取](/object-storage/advanced#范围读取) |
| 只要元数据 | `HeadAsync(container, key, ct)` | `Result<BlobMetadata>` |
| 只判断存在 | 扩展方法 `ExistsAsync` | `Result<bool>`：不存在是成功的 `false`，其余失败原样返回 |
| 小对象读进内存 | 扩展方法 `ReadAllBytesAsync` | `Result<byte[]>`，不限大小，整个对象进内存 |

```csharp
var opened = await store.GetAsync(container, key, cancellationToken);
if (opened.TryGetValue(out var blob))
{
    // 释放 BlobContent 时关闭内容流，S3 一并释放响应
    await using (blob)
    {
        await using var file = File.Create("inv-1.pdf");
        await blob.Content.CopyToAsync(file, cancellationToken);
    }
}
```

元数据 `BlobMetadata` 有键、长度、内容类型、`ETag`（内容变化即变化）、最后修改时间与自定义元数据。不存在返回 `OBJECTSTORAGE_NOTFOUND_001`。

::: warning 大对象别整个读进内存
`ReadAllBytesAsync` 不设上限，一个几百 MB 的对象会整个进托管堆。不确定大小时先 `HeadAsync` 看 `Length`，或直接用 `GetAsync` 流式复制。
:::

## 删除

`DeleteAsync(container, keys, cancellationToken)` 批量删除，逐项结果 `Result<bool>` 与入参同序：值为 `true` 表示存在过并已删除，`false` 表示本来就不存在，失败时带错误。同一批里重复的键第二次报告不存在。

```csharp
var deleted = await store.DeleteAsync(new ContainerName("invoices"), [new BlobKey("2026/10/inv-1.pdf"), new BlobKey("2026/10/inv-2.pdf")], cancellationToken);
var removed = deleted.Count(static d => d.ValueOr(false));
var failed = deleted.Where(static d => d.IsFailure).Select(static d => d.Error!.Code).ToList();
```

单条删除用扩展方法 `DeleteAsync(container, key, cancellationToken)`，返回 `Result<bool>`。删除多个对象时调批量方法，不在调用方循环单条：S3 上批量删除一次 `DeleteObjects` 请求最多处理 1000 个键。

## 列举

`ListAsync` 按键前缀列举，按键的序数顺序返回。查询 `BlobQuery`：

| 属性 | 默认值 | 说明 |
| --- | --- | --- |
| `Prefix` | 空（列全部） | 键前缀 |
| `PageSize` | 1000（`BlobQuery.MaxPageSize`） | 1 到 1000；越界不在构造时抛出，列举返回 `OBJECTSTORAGE_VALIDATION_005`（HTTP 400），不访问存储 |
| `ContinuationToken` | 空 | 上一页的续页标记，不透明，原样带回 |

页大小常由请求绑定而来，越界是调用方可以改正的输入，所以返回校验错误而不是抛出。`BlobQuery.All` 是列全部、页大小取上限的查询。

```csharp
var query = new BlobQuery { Prefix = "2026/10/", PageSize = 100 };
while (true)
{
    var page = (await store.ListAsync(new ContainerName("invoices"), query, cancellationToken)).ValueOrThrow();
    foreach (var item in page.Items)
    {
        Console.WriteLine($"{item.Key} {item.Length}");
    }

    if (page.ContinuationToken is null)
    {
        break;
    }

    query = query with { ContinuationToken = page.ContinuationToken };
}
```

S3 的列举条目只有键、长度、`ETag` 与修改时间，内容类型为缺省值、自定义元数据为空，需要时再 `HeadAsync`；文件系统的条目带全部元数据。

## 两个实现的行为

| | 文件系统 | S3 |
| --- | --- | --- |
| 清单角色 | `role: default`，`Profiles.Full` 装配 | `role: provider`，装上即顶替文件系统 |
| 布局 | `<RootPath>/<容器>/data/<键>` 存内容，`meta/<键>.json` 存元数据 | 容器即桶，键即对象键 |
| 容器 | 写入时按需建目录 | 桶要预先建好，或开 `EnsureBuckets` 在写入时建 |
| 原子性 | 先写同目录临时文件再原子替换 | 服务端保证；不覆盖写入带 `If-None-Match: *` |
| `ETag` | 内容的 SHA-256 | 服务端给出 |
| 配额 | `MaxTotalBytes`（缺省 1 GiB）、`MaxBlobBytes`（缺省 256 MiB），超限 `OBJECTSTORAGE_UNAVAILABLE_002` | 无，由桶策略管理 |
| 健康项 | `objectstorage.filesystem.capacity`：用量达到总配额为 Degraded | `objectstorage.s3.connection`：定时重探连通性，并入条件写入的状态 |
| 预签名 | 宿主代收发 | 原生，客户端直连 |
| AOT | 兼容 | 不兼容 |

文件系统存储单进程正确：启动时扫描目录得到已用量，之后在进程内计量，多个进程共享同一目录时配额只是近似。两个实现的细节见 [ObjectStorage.FileSystem](/packages/objectstorage-filesystem) 与 [ObjectStorage.S3](/packages/objectstorage-s3)。

## 大型项目建议

- **容器按数据类别划分**，不按用户或租户划分：`invoices`、`avatars`、`exports`。租户与日期放进键的前缀（`tenant-42/2026/10/…`），按前缀列举、按前缀配生命周期规则。真要物理隔离的租户用[命名实例](/object-storage/advanced#命名存储实例)各连各的桶。
- **对象和业务记录分开存**：对象存储只放字节，文件名、上传人、业务归属放业务表，表里存容器与键。删除业务记录时批量删除对应对象；做不到同一事务，就让定时作业按业务表清理孤儿对象。
- **大文件不经应用中转**：超过几十 MB 的上传用分片直传，下载用预签名地址，应用只发地址，见[分片、预签名与命名实例](/object-storage/advanced)。
- **前面加 CDN**：公开读的对象（头像、商品图）让 CDN 回源到 S3 桶或预签名地址；键里带内容的版本（如 ETag 或 ID），对象一写不改，CDN 就能长期缓存。
- **生命周期交给存储**：S3 上为临时前缀配过期规则、为未完成的分片上传配清理规则；文件系统上分片暂存由 `MultipartExpiryHours` 自动清理，业务对象的过期仍由应用按业务表删除。
- **盯住健康项**：文件系统的 `objectstorage.filesystem.capacity` 变 Degraded 说明快满了；S3 的 `objectstorage.s3.connection` 变 Degraded 是连不上，变 Failed 多半是凭据或桶的配置问题。

## 扩展

业务代码只依赖 `IBlobStore` 等契约，换存储就是换特性。要接入框架没有的存储（Azure Blob、自建分布式文件系统），写一个实现 `IBlobStore` 的 Provider 包，并通过 `ObjectStorage.Conformance` 的一致性套件，步骤见 [ObjectStorage.Abstractions 的扩展点](/packages/objectstorage-abstractions#扩展点)与[写一个 Provider](/extending/provider)。

## 常见问题

### 启动时报 S3 探测失败，应用起不来

`HealthBucket` 指的桶不存在、凭据无权写 `.xihan/probe/` 下的键，或服务不认条件写入，都让启动失败，配置问题尽早暴露。按错误码排查：`OBJECTSTORAGE_NOTFOUND_001` 建桶或改 `HealthBucket`；`OBJECTSTORAGE_DENIED_002` 给凭据放行探测键的写入；`OBJECTSTORAGE_UNAVAILABLE_003` 说明服务不认，应用不需要不覆盖写入时关 `ConditionalWrites`。见[条件写入探测](/packages/objectstorage-s3#条件写入探测)。

### 写入返回 OBJECTSTORAGE_UNAVAILABLE_002

文件系统存储超了配额：单个对象超过 `MaxBlobBytes`，或总用量将超过 `MaxTotalBytes`。超限的内容不会留在磁盘上。按需调大配置，或改用 S3。

### 中文文件名能当键吗

能：键按 UTF-8 计 1024 字节，汉字每个 3 字节，最多 341 个字。但用户给的文件名更适合放进自定义元数据，键由应用生成，见上面的「键由应用生成」。

### 列举结果里为什么没有内容类型

S3 的 `ListObjectsV2` 只返回键、长度、ETag 与修改时间，需要内容类型或自定义元数据时对那一项再 `HeadAsync`。文件系统的列举条目是完整的。

### 文件系统存储能给多个实例共享吗

能挂同一个共享卷，读写语义仍然成立，但配额在各进程内各自计量，只是近似；分片上传的暂存与清理也在各进程里各自进行。多实例部署建议用 S3 或兼容服务。

## 延伸阅读

- [分片、预签名与命名实例](/object-storage/advanced)
- [ObjectStorage.Abstractions](/packages/objectstorage-abstractions)：契约、标识与[错误码](/packages/objectstorage-abstractions#错误码)
- [ObjectStorage.FileSystem](/packages/objectstorage-filesystem)：默认实现、布局与配额
- [ObjectStorage.S3](/packages/objectstorage-s3)：S3 与兼容服务、条件写入探测
- [对象存储（维基百科）](https://zh.wikipedia.org/wiki/对象存储)
- [Amazon S3 用户指南](https://docs.aws.amazon.com/zh_cn/AmazonS3/latest/userguide/Welcome.html)
