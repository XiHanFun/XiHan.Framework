来源：https://framework.docs.xihanfun.com/packages/objectstorage-filesystem

# XiHan.Framework.ObjectStorage.FileSystem

对象存储的默认实现：本地目录按容器与键存放内容与元数据，原子替换写入，`ETag` 是内容的 SHA-256，带总量与单对象配额。适用于开发、测试、单实例部署，以及挂了共享卷的小规模部署。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.ObjectStorage.FileSystem` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `objectstorage.blob@1`、`objectstorage.multipart@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `FileSystemObjectStorageFeature`（Id `xihan.objectstorage.filesystem`） |
| 配置节 | `XiHan:ObjectStorage:FileSystem` |
| 依赖 | `XiHan.Framework.ObjectStorage.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable |

## 概念

文件系统存储把对象落在一个本地目录里，不需要任何外部服务。它实现了与 S3 相同的契约，所以开发时用它、上线换 S3，业务代码不变。

> 图：每个容器一个目录，内容、元数据与分片暂存分开放；写入先落临时文件、边写边计配额，再依次原子换上内容与元数据

- **布局**：每个容器一个子目录，内容、元数据与分片暂存分开放。键的各段经编码后作为路径，大小写不敏感的文件系统上键仍区分大小写；容器目录按需创建。
- **原子写入**：写入先落同目录的临时文件（名字含 `~xihan-tmp-`，键的编码不会产出 `~`，键里写什么都不会被当作临时文件），复制完成后把元数据也写成临时文件，再依次原子替换内容与元数据。读取方要么看到旧对象，要么看到完整的新对象。
- **配额在进程内计量**：启动时扫描目录得到已用量，并清理上次崩溃残留的临时文件，之后每次写入与删除更新。清不掉的残留（被占用、没有权限）记一条警告后跳过，不影响启动，它占着磁盘但不计入已用量。
- **预签名不是文件系统的能力**：需要限时地址时装 `Hosting.AspNetCore` 的 `HostedBlobUrlFeature` 并 `MapXiHanBlobs()`，由宿主代收发，见[分片、预签名与命名实例](/object-storage/advanced#预签名地址)。

### 与 S3 怎么选

| | 本包 | [ObjectStorage.S3](./objectstorage-s3) |
| --- | --- | --- |
| 外部依赖 | 无 | S3 或兼容服务 |
| 部署 | 单实例；多进程共享目录时配额只是近似 | 多实例 |
| 容量控制 | `MaxTotalBytes`、`MaxBlobBytes` | 桶策略 |
| 预签名 | 宿主代收发，内容经过应用 | 原生，客户端直连 |
| AOT | 兼容 | 不兼容 |

- 开发与测试，或单实例部署：默认就用它，`Profiles.Full` 已装配。
- 多实例部署、对象量大、需要客户端直连存储：用 S3。
- 两者可以并存：缺省实例用一种，另一种建成命名实例。

## 快速开始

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
{
  "XiHan": {
    "ObjectStorage": {
      "FileSystem": { "RootPath": "./data/blobs", "MaxTotalBytes": 1073741824, "MaxBlobBytes": 268435456 }
    }
  }
}
```

之后注入 `IBlobStore` 读写，端点示例见[读写与列举](/object-storage/basics#最小示例)。从源码或本地包源引用见[环境与安装](/getting-started/installation)。

### 不经宿主直接使用

测试、命令行工具与脚本里可以直接建一个存储，`CreateAsync` 建目录、扫描已用量、清理残留的临时文件与过期的分片上传之后才交出：

```csharp
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.FileSystem;

var store = await FileSystemBlobStore.CreateAsync(new FileSystemObjectStorageOptions { RootPath = "./data/blobs", MaxTotalBytes = 64L << 20 }, TimeProvider.System, NullLoggerFactory.Instance, CancellationToken.None);

var put = await store.PutAsync(new ContainerName("reports"), new BlobKey("2026/10/summary.txt"), "hello"u8.ToArray(), BlobPutOptions.Default, CancellationToken.None);
Console.WriteLine($"{put.ValueOrThrow().ETag}, used {store.UsedBytes} bytes");
```

## 配置

配置节 `XiHan:ObjectStorage:FileSystem` 下的键：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RootPath` | `string` | `<AppContext.BaseDirectory>/blobs` | 根目录；相对路径按当前目录解析，结尾的目录分隔符去掉 |
| `MaxTotalBytes` | 正整数 | 1073741824（1 GiB） | 全部对象的总字节上限，暂存的分片也计入 |
| `MaxBlobBytes` | 正整数 | 268435456（256 MiB） | 单个对象的字节上限，分片与拼接后的对象同样受它约束 |
| `MultipartExpiryHours` | 正数 | 168（7 天） | 未完成的分片上传保留多久，对应选项 `MultipartExpiry` |
| `MaxMultipartUploads` | 正整数 | 1000 | 未完成的分片上传数上限 |

非 root 运行的容器镜像里应用目录可能不可写，KubernetesApp 示例在生产配置里把 `RootPath` 设到 `/tmp/xihan-blobs`；要持久保存的数据挂卷并把 `RootPath` 指过去。

命名实例（Provider 名 `filesystem`）的设置用同样的键、不区分大小写，`RootPath` 必填，未知的键使定义不合法（`OBJECTSTORAGE_VALIDATION_003`）：

```json
{ "XiHan": { "ObjectStorage": { "Stores": { "archive": { "Provider": "filesystem", "RootPath": "/var/lib/app/archive" } } } } }
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `FileSystemObjectStorageFeature` | 特性入口（`IHostedFeature`、`IShadowAwareFeature`）；启动时建根目录、扫描目录；被 S3 等存储顶替（或没被选为对象存储、分片上传只是兜底选出）时只登记命名实例 Provider；常量 `HealthName` = `objectstorage.filesystem.capacity` |
| `FileSystemBlobStore` | 实现 `IBlobStore`、`IBlobMultipartStore` 与健康项贡献者；`RootPath`、`UsedBytes`；不经宿主使用时用 `CreateAsync` 创建（构造不公开） |
| `FileSystemObjectStorageOptions` | 选项；`ConfigurationSection`、`FromConfiguration`、`FromSettings`（命名实例的设置，未知键抛出） |
| `FileSystemBlobStoreProvider` | 命名实例的 Provider，`ProviderName` = `filesystem` |

## 行为与限制

### 原子性与并发

- 读取方要么看到旧对象，要么看到完整的新对象。
- **不覆盖的写入**（含分片上传的完成）由文件系统原子判定谁先占住内容路径：Linux 与 macOS 上先以独占创建的空文件占位、再把内容原子替换上去，Windows 上不替换地改名；内容文件已存在即 `OBJECTSTORAGE_CONFLICT_001`，并发的不覆盖写入（含共享目录的多个进程）只有一个成功。
- **内容与元数据成对换上或删除**：并发覆盖同一个键时都成功，留下的长度、`ETag`、内容类型与自定义元数据属于盘上的内容；覆盖与删除同一个键时，结果要么是已删除，要么是覆盖写入的内容带着它的元数据。
- **读取与覆盖、删除交错**：正在读的对象照样能覆盖与删除，读取方读完的是打开时的那一版；被换掉或删掉的旧内容在最后一个读取方关闭之前仍占磁盘，不计入用量。一次读取（`Get`、`Head`、列举的每一项）拿到的元数据总属于打开的内容，读取期间被删的对象报不存在。
- **Windows 上的替换**以 POSIX 语义改名；卷不支持时（SMB 共享、FAT 等）退回普通的替换改名并在日志里记一条警告，这时覆盖正被读取的对象会以 `OBJECTSTORAGE_UNAVAILABLE_001` 失败。
- 多个进程共享目录时，读取交错的语义与配额一样只是近似。

### 配额

- 复制过程中逐段检查并预留额度，超过 `MaxBlobBytes` 或 `MaxTotalBytes`（已用量加正在写入的全部预留）的项返回 `OBJECTSTORAGE_UNAVAILABLE_002`，不留下内容；并发写入合计也超不过总配额。
- 被总配额拒绝的写入当场退还已预留的部分，配额将满时并发写入不会一起被拒，单独放得下的至少一个写得成。
- 覆盖写入期间新旧内容同时在盘上，要有新内容全长的余量，旧对象的字节在替换后才释放。
- 单进程计量正确，多进程共享目录时只是近似。

### 列举与读取

- 列举遍历容器目录、按序数排序、按前缀过滤，续页标记是上一页最后一个键。外部直接放进 `data/` 目录、没有元数据的文件按文件信息补一份元数据；文件名还原出的键不符合键文法的（含保留前缀 `.xihan` 下的）跳过。
- 范围读取打开内容文件后定位到起点，只交出该段。

### 分片上传的暂存与清理

- 每次上传一个目录 `uploads/<上传标识>/`，`manifest.json` 记完成后对象的键与写入选项，分片文件名带编号与内容的 SHA-256（`00001.<etag>.part`），同一编号重传先落新文件再删旧的，ETag 与内容永远对得上。
- 完成时按清单拼接成同目录临时文件再原子替换，计入配额后删掉上传目录。
- 暂存的分片边写边预留、计入总配额；未完成的上传最多 `MaxMultipartUploads` 个，达到上限时发起新上传返回 `OBJECTSTORAGE_UNAVAILABLE_002`，完成、放弃或过期后让出名额。
- 发起时刻早于 `MultipartExpiryHours` 的上传即过期：再传分片与完成都返回 `OBJECTSTORAGE_NOTFOUND_002`，碰到即清掉，暂存的分片立即释放。启动扫描时清掉全部过期上传；运行期间发起新上传时，到了清理周期（`MultipartExpiry` 与 1 小时中较短的）也清理一次。清不掉的目录（被占用、没有权限）记一条警告后跳过，留给以后的清理，不影响启动与发起。
- 上传标识只认本实现发出的 32 位小写十六进制。

### 健康与命名实例

- 健康项 `objectstorage.filesystem.capacity` 由存储同步计算：已用量达到 `MaxTotalBytes` 即 Degraded（`OBJECTSTORAGE_UNAVAILABLE_002`），否则 Ready。命名实例的探测用同一口径。
- 命名实例建出时即建目录并扫描用量，预签名用宿主签名器的 `ForStore(name)`。本包被别的存储顶替时仍登记 `filesystem` Provider，命名实例照常可用。
- 与 S3 混装、以本包为缺省实例时，指定 `objectstorage.blob` = `xihan.objectstorage.filesystem` 即可，S3 只登记命名实例；缺省的分片上传与预签名怎样指定见[混装文件系统与 S3 时怎样指定缺省存储](/object-storage/advanced#混装文件系统与-s3-时怎样指定缺省存储)。
- 通过 `ObjectStorage.Conformance` 的 `BlobStoreConformance` 与 `BlobStoreProviderConformance`。

### 错误码

含义见 [ObjectStorage.Abstractions](/packages/objectstorage-abstractions#错误码)，本包特有的触发条件：

| 错误码 | 本包的触发条件 |
| --- | --- |
| `OBJECTSTORAGE_UNAVAILABLE_001` | 磁盘 IO 失败。`reason` 只写异常类型的全名，完整异常进日志，因为 IO 异常的消息常带服务器上的完整路径 |
| `OBJECTSTORAGE_UNAVAILABLE_002` | 超过 `MaxBlobBytes` 或 `MaxTotalBytes`；未完成的分片上传数达到 `MaxMultipartUploads` 时发起新上传 |
| `OBJECTSTORAGE_NOTFOUND_002` | 分片上传不存在、已结束或已过期 |

## 进阶与大型项目

- **根目录放在独立的数据卷上**：与应用目录、日志目录分开，便于备份和扩容；`MaxTotalBytes` 设成卷容量的七八成，给覆盖写入时新旧内容并存留出余量。
- **备份按目录做**：`data/` 与 `meta/` 必须一起备份和还原，只还原内容会让列举按文件信息补出的元数据丢掉内容类型与自定义元数据。备份时跳过 `uploads/` 与名字含 `~xihan-tmp-` 的临时文件。
- **容器化部署**：镜像里应用目录常不可写，把 `RootPath` 指向挂载的卷；Pod 被重建时数据才不会丢。
- **共享卷上的多实例**：读写语义仍成立，但配额各自计量、分片清理各自进行，实际用量可能超过 `MaxTotalBytes`。实例多于一两个时换 S3 或兼容服务。
- **大文件**：`MaxBlobBytes` 缺省 256 MiB，更大的文件调大它，并用分片上传；宿主代收发的上传端点解除了请求体大小上限，单对象上限就由它把关。
- **监控**：把 `objectstorage.filesystem.capacity` 挂到告警，Degraded 时扩容或清理过期对象。

## 扩展

本包没有公开的扩展点：它本身就是 `IBlobStore` 的一个实现。要换存储后端，写一个新的 Provider 包，见 [ObjectStorage.Abstractions 的扩展点](/packages/objectstorage-abstractions#扩展点)。需要预签名时组合 `HostedBlobUrlFeature`，不需要改本包。

## 常见问题

### 磁盘上看到 `~xihan-tmp-` 文件

是正在写入的临时文件，或上次进程崩溃留下的。列举时跳过它们，下次启动扫描时清掉，不需要手工处理。日志里有警告说某个临时文件删不掉的，是它被别的程序占用或没有权限：写入照样返回它本来的结果，解除之后重启会再清，也可以在停机后手工删除。

### 能把文件直接拷进 data 目录吗

能被读到：列举与读取会按文件信息补一份元数据（内容类型取缺省值）。但已用量只在启动扫描时统计，运行期间拷进去的文件要等下次启动才计入配额。正常路径还是经 `IBlobStore` 写入。

### 写入报 OBJECTSTORAGE_UNAVAILABLE_002，可磁盘还有空间

配额是本包自己的上限，与磁盘剩余空间无关：单个对象超过 `MaxBlobBytes`，或已用量加正在写入的预留将超过 `MaxTotalBytes`。按需调大配置。

### Windows 上覆盖正在下载的文件失败

所在的卷不支持 POSIX 语义的改名（SMB 共享、FAT 等），日志里会有一条警告。把 `RootPath` 放到本地 NTFS 卷上，或避免在读取期间覆盖同一个键。

## 延伸阅读

- [读写与列举](/object-storage/basics)、[分片、预签名与命名实例](/object-storage/advanced)
- [ObjectStorage.Abstractions](./objectstorage-abstractions)、[ObjectStorage.S3](./objectstorage-s3)、[Hosting.AspNetCore](./hosting-aspnetcore)
- [File.Move 方法（.NET API 参考）](https://learn.microsoft.com/zh-cn/dotnet/api/system.io.file.move)
