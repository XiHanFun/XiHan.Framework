来源：https://framework.docs.xihanfun.com/packages/objectstorage-s3

# XiHan.Framework.ObjectStorage.S3

对象存储的 S3 Provider：容器即桶，键即对象键，经 AWS SDK 访问 Amazon S3 与兼容服务（MinIO、RustFS、阿里云 OSS、腾讯云 COS、Cloudflare R2 等），同时提供原生分片上传与预签名地址。多实例部署、对象量大或需要客户端直连存储时使用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.ObjectStorage.S3` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `objectstorage.blob@1`、`objectstorage.multipart@1`、`objectstorage.presign@1`（`role: provider`）；依赖 `kernel.hosting@1`；可选绑定 `objectstorage`（`blob`） |
| 特性入口 | `S3ObjectStorageFeature`（Id `xihan.objectstorage.s3`） |
| 配置节 | `XiHan:ObjectStorage:S3` |
| 依赖 | `XiHan.Framework.ObjectStorage.Abstractions`；`AWSSDK.S3` |
| AOT | 不兼容（AWS SDK 的请求编组基于运行时反射） |
| 稳定性 | Stable；`S3BlobStoreProvider` 的构造依赖 Preview 的出站地址策略，为 Preview |

## 概念

本包是显式 Provider，装配后顶替默认的文件系统存储，三个能力都由同一个 `S3BlobStore` 实例提供。各家兼容服务共用这一个包，不为每家云单独做包。

- **客户端**由特性按选项创建，停止时释放；临时凭据的会话令牌、请求超时、尝试次数与 HTTP 代理也是选项。选项表达不了的（自定义凭据链等），应用在装配前向容器注册自己的 `IAmazonS3`，缺省实例沿用它，这时配置里的这几个键对它不起作用，应用也直接用到了 AWS SDK 的类型。
- **公开类型不带 AWS SDK 的类型**，`S3BlobStore` 没有公开构造：缺省实例由特性建出，更多的实例经 `BlobStores` 按定义登记，各建各的客户端。
- **端点**：`ServiceUrl` 为空时按 `Region` 访问 Amazon S3；有值时指向兼容服务，`Region` 作签名区域，并只在服务端要求时计算与校验校验和（多数兼容服务不支持分块尾部校验和）。
- **凭据**只走 `AccessKey`、`SecretKey`、`SessionToken`；端点不能带用户信息。缺省实例两项密钥都为空时走 SDK 的默认凭据链（环境变量、配置文件、实例角色），只给其中一项是配置错误。
- **不覆盖写入**靠服务端的条件写入 `If-None-Match: *`，服务认不认要先探明，见[条件写入探测](#条件写入探测)。

### 何时使用

| 场景 | 选择 |
| --- | --- |
| 生产环境、多实例部署、需要预签名直传与直下 | 本包 |
| 开发与单实例部署 | 默认的 [ObjectStorage.FileSystem](./objectstorage-filesystem) 即可 |
| 应用要以 Native AOT 发布 | 本包不满足 AOT 分析器，改用文件系统存储，或应用实现自己的 `IBlobStore` |
| 每个租户一个桶与密钥 | 本包的[命名实例](/object-storage/advanced#命名存储实例) |

## 快速开始

本地用 S3 兼容的 RustFS 开发：

```bash
docker run -p 9000:9000 -e RUSTFS_ACCESS_KEY=rustfsadmin -e RUSTFS_SECRET_KEY=rustfsadmin rustfs/rustfs:<版本>
```

`<版本>` 用 CI 钉的那个（`.github/workflows/ci.yml` 里 `test-integration` 作业的 `rustfs` 服务），门控用例在它上面全过。先建好桶 `uploads`，再装包、装配：

```bash
dotnet add package XiHan.Framework.ObjectStorage.S3
```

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
        "AccessKey": "rustfsadmin",
        "SecretKey": "rustfsadmin",
        "ForcePathStyle": true,
        "HealthBucket": "uploads"
      }
    }
  }
}
```

启动后健康项 `objectstorage.s3.connection` 为 Ready，数据 `conditionalWrites` 为 `confirmed`；业务代码注入的 `IBlobStore`、`IBlobMultipartStore`、`IBlobUrlSigner` 都由本包提供，用法见[读写与列举](/object-storage/basics)与[分片、预签名与命名实例](/object-storage/advanced)。从源码或本地包源引用见[环境与安装](/getting-started/installation)。

本包是缺省存储时不要再装 `HostedBlobUrlFeature`：两者都提供 `objectstorage.presign@1`，S3 自己能签名。缺省存储另选了文件系统、本包只为命名实例而装时，指定 `objectstorage.blob` = `xihan.objectstorage.filesystem` 即可：本包按被顶替处理，只登记 `s3` 命名实例 Provider，不读配置节与绑定、不建客户端、不探测，见[混装文件系统与 S3 时怎样指定缺省存储](/object-storage/advanced#混装文件系统与-s3-时怎样指定缺省存储)。

## 配置

配置节 `XiHan:ObjectStorage:S3` 下的键：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServiceUrl` | 绝对 http / https 地址，不带用户信息 | 空（Amazon S3） | 兼容服务的端点，如 `http://localhost:9000` |
| `Region` | `string` | `us-east-1` | 访问 Amazon S3 时选端点，访问兼容服务时作签名区域 |
| `AccessKey` | `string` | 空 | 访问密钥 ID，必须与 `SecretKey` 同时给出或都不给；在选项的 `ToString()` 里打印为 `***` |
| `SecretKey` | `string` | 空 | 访问密钥；打印为 `***` |
| `SessionToken` | `string` | 空（没有令牌） | 临时凭据的会话令牌，必须与 `AccessKey`、`SecretKey` 同时给出；打印为 `***` |
| `RequestTimeoutSeconds` | 正数，可带小数，不超过 86400（`MaxRequestTimeout`） | 不另设时限 | 单次 HTTP 请求的超时，每次尝试各算各的；超时返回 `OBJECTSTORAGE_UNAVAILABLE_001`。下载的内容流交给调用方之后的读取不在其内 |
| `MaxAttempts` | 1 到 10（`MaxAttemptsLimit`） | SDK 的缺省（共 3 次） | 一次操作最多发出的请求数，含首次，1 即不重试；SDK 判定连接池里的连接已被对端关闭后重发的请求不计入 |
| `ProxyHost` | 主机名或 IP 字面量 | 空（不设代理） | HTTP 代理的主机，必须与 `ProxyPort` 同时给出；不带协议、端口、路径与用户信息，IPv6 字面量带不带方括号都收，不收带区域标识的 |
| `ProxyPort` | 1 到 65535 | — | HTTP 代理的端口 |
| `ProxyUserName` | `string` | 空（代理不带凭据） | 代理的用户名，必须与 `ProxyPassword` 同时给出，且只能跟着代理给；打印为 `***` |
| `ProxyPassword` | `string` | 空 | 代理的口令；打印为 `***` |
| `ForcePathStyle` | `bool` | `true` | 桶名放在路径而不是主机名里；各兼容服务对两种寻址的支持不同，按服务商说明设置 |
| `EnsureBuckets` | `bool` | `false` | 写入遇到桶不存在时建桶再重试一次；缺省由基础设施预先建桶 |
| `HealthBucket` | `string` | 空 | 框架探测用的桶：健康探测对它做 HEAD（同时验证凭据对该桶的权限）；`ConditionalWrites` 开启时在其中探测条件写入，这时必填；关闭且为空时健康探测列桶 |
| `ConditionalWrites` | `bool` | `true` | 不覆盖写入由条件写入保证；开启时先探测服务是否支持，关闭表示应用不需要不覆盖写入，见[条件写入探测](#条件写入探测) |
| `HealthProbeIntervalSeconds` | 正数 | 15 | 健康探测的间隔，也是单次探测的超时；只对缺省实例生效 |

### 校验规则

- 会话令牌、请求超时、尝试次数与代理这七个键都不写时，建出的客户端与 SDK 的缺省相同。
- 字符串键空白不算给出；数值键写了就必须合法，空串也不行。
- 成组的键只给了一部分（两项密钥只给一项、有令牌没有两项密钥、代理只有主机或只有端口、代理凭据只给一项或没有代理）、数值不在范围内都是配置错误。读完选项（绑定覆盖之后，两项密钥可以一项来自绑定、一项来自配置节）即核对：缺省实例启动失败，命名实例登记失败（`OBJECTSTORAGE_VALIDATION_003`）；手工构造的选项在建客户端时同样核对。
- 报错带完整的键名，带出的原值只限数值与布尔值：两项密钥、令牌、代理的主机、用户名与口令以及服务端点不合法时只报键名或绑定名，带用户信息的端点写错也不会把口令带进异常与日志。
- 服务端点（配置节与命名实例的 `ServiceUrl`、绑定 `objectstorage` 的主值）带了用户信息（`user:pass@`、`user@`、空的 `@` 都算，路径、查询与片段里的 `@` 不算）是配置错误，消息指明凭据该写在哪几个键里。SDK 本来就不用这段用户信息：去掉 `user:pass@`，凭据写进 `AccessKey` / `SecretKey`，绑定写属性 `accessKey` / `secretKey`。

### 资源绑定

绑定 `objectstorage` 存在时逐项覆盖配置：主值是服务端点，属性 `region`、`accessKey`、`secretKey`、`sessionToken`、`forcePathStyle`；空白的主值与属性不算给出，照读配置节。绑定的主值带了用户信息时，配置节里合法的端点救不了它。Kubernetes 里按 Service Binding 规范挂载的目录每个属性一个文件：

```text
/bindings/objectstorage/type          blob
/bindings/objectstorage/uri           http://s3.internal:9000
/bindings/objectstorage/accessKey     dev-access-key
/bindings/objectstorage/secretKey     dev-secret-key
```

绑定的解析规则见[资源绑定](/configuration/bindings)。

### 命名实例的设置与运营方开关

命名实例（Provider 名 `s3`）的设置用上表同样的键，不含 `HealthProbeIntervalSeconds`（探测间隔由注册表统一），也不读绑定。命名实例必须给出 `AccessKey` 与 `SecretKey`，否则建实例失败（`OBJECTSTORAGE_VALIDATION_003`）；只给一项密钥总是拒绝。

命名实例的定义可能来自应用的库、由租户填写，所以两件事由运营方的开关管。开关只写在配置节 `XiHan:ObjectStorage:S3` 里，不在实例设置的键里（实例设置写了它们是未知的键），实例自己打不开；缺省实例不受它们约束：

| 键 | 缺省 | 打开之后 |
| --- | --- | --- |
| `NamedInstancesUseAmbientCredentials`（`S3BlobStoreProvider.AmbientCredentialsKey`） | `false` | 命名实例可以不给两项密钥，用宿主的 AWS 凭据链；没打开时不给密钥即登记失败，否则填设置的人就能以宿主的身份访问它能访问的任何桶 |
| `NamedInstancesAllowProxy`（`S3BlobStoreProvider.AllowProxyKey`） | `false` | 命名实例可以在设置里配 `ProxyHost` 等四项；没打开时配了代理即登记失败（`OBJECTSTORAGE_VALIDATION_003`，原因写明要打开哪个键、不带代理的取值），不建客户端、不发任何连接 |

两项不是布尔值时，容器建 Provider（首次取用 `BlobStores`）即抛出 `ArgumentException`。两个开关也收在命令行工具的配置索引里：MCP tool `xihan_framework_config` 按 `XiHan:ObjectStorage:S3` 或键路径查得到，输出带读取它的类型，见 [Cli](/packages/cli#mcp)。

命名实例的客户端过[出站地址策略](/security/outbound)：端点不可信，自建的 MinIO 等要放行。配了代理时，本进程建的连接是连代理的，过策略的是代理的地址：代理落在被拒绝的地址上与端点被拒绝同样处理（不建连接，读写返回 `OBJECTSTORAGE_UNAVAILABLE_001`）；端点由代理去解析、去连，要限制经代理能到的目标，在代理上做。没配代理的命名实例不用系统代理。缺省实例的端点与代理都是运维配的，不过策略。

## 条件写入探测

不覆盖写入（`Overwrite = false`）在 S3 上靠条件写入 `If-None-Match: *` 保证原子。有的兼容服务不认这个请求头，照常写入：先 HEAD 再写的两个写入方都会成功，后写的静默覆盖先写的（实测 Garage、Zenko CloudServer 上 8 个并发写入方全部"成功"）。所以本包在放行不覆盖写入之前先探明服务是否认它：

> 图：不覆盖写入放行之前先探明服务认不认 If-None-Match；状态只往前走，配置问题在启动时暴露，连不上时照常启动并在后台重试

- 缺省实例在启动时探一次（与健康项的首次探测并行，S3 连不上时启动只等一个超时）；命名实例在建出时探一次，每个实例各探各的。
- 在 `HealthBucket` 里对探测键 `.xihan/probe/conditional-write` 带 `If-None-Match: *` 写两次，第二次必须被拒（412）；提供分片上传时再以同一个键带条件完成一次分片上传，也必须被拒，被拒的上传随即放弃。
- 探测键是空对象，写入后不删除：任何一次 412 都证明服务认条件写入，键已存在时第一次写入就被拒，所以多个实例同时启动、反复启动、后台重试都得到同一结论。凭据只需要对这个键的 `s3:PutObject` 与 `s3:AbortMultipartUpload`，不需要删除或列举，可以用 IAM 策略单独放行 `arn:aws:s3:::<桶>/.xihan/probe/*`。探测键在保留前缀 `.xihan` 下，业务列举跳过它。
- 单次探测以 `HealthProbeIntervalSeconds` 为超时；`EnsureBuckets` 开启时探测桶不存在就先建桶。

启动或建实例时，探明不认、被拒绝、探测桶不存在都是配置问题，要早暴露，启动失败；只有连不上是"尚未确认"，照常启动、后台重试：

| 结论 | 错误码 | 启动时（命名实例：建出时） | 之后 | 怎么办 |
| --- | --- | --- | --- | --- |
| 服务不认条件写入（第二次没被拒，或回 501） | `OBJECTSTORAGE_UNAVAILABLE_003` | 启动失败（`KERNEL_HOSTING_002`，内层是本码）；命名实例不建、不登记，下次取用重新探测 | 后台或写入时才探明的：不覆盖写入一律返回本码，健康项 Failed，记 Error 日志，不再重试 | 换用认条件写入的服务（Amazon S3、RustFS、MinIO 实测通过）；应用从不写 `Overwrite = false` 时关闭 `ConditionalWrites`，重启 |
| 被拒绝（403：密钥错、凭据只读、无权写探测键或放弃分片上传） | `OBJECTSTORAGE_DENIED_002` | 启动失败（`KERNEL_HOSTING_002`，内层是本码）；命名实例不建、不登记，下次取用重新探测 | 启动时连不上、连上时才被拒：仍是尚未确认、照常重试，健康项 Failed，记 Error 日志，权限改好即恢复 | 给凭据开探测键的写入与放弃分片上传权限；只读的应用关闭 `ConditionalWrites` |
| 探测桶不存在 | `OBJECTSTORAGE_NOTFOUND_001` | 启动失败（`KERNEL_HOSTING_002`，内层是本码）；命名实例不建、不登记 | 启动时连不上、连上时才发现缺桶：同上，桶建好即恢复 | 先建桶、开 `EnsureBuckets`，或把 `HealthBucket` 改成已存在的桶 |
| 连不上、超时或其余服务端错误，含应答不合规 | `OBJECTSTORAGE_UNAVAILABLE_001` | 照常启动、照常建出，尚未确认 | 后台重试，通过即恢复（S3 晚于应用就绪、网络抖动） | 检查端点与网络 |

### 尚未确认时

- **后台重试**：第一次 1 秒后，之后间隔加倍，最长 `HealthProbeIntervalSeconds`（缺省 15 秒），按容器里的 `TimeProvider` 计时。有了结论即停，应用停止或命名实例释放时也停。
- **写入**：`Overwrite = false` 的写入、分片上传的发起与完成，有探测在进行就等它；没有而距上一次探测满 1 秒，就地再探一次（每个实例同一时刻只有一个探测，后台重试与写入共用）；仍未确认返回 `OBJECTSTORAGE_UNAVAILABLE_004`（HTTP 503，参数 `reason` 是最近一次探测失败的错误码），不访问写入目标，不退回先查再写。覆盖写入、读取、删除、列举与预签名照常。
- **健康项** `objectstorage.s3.connection` 的错误是最近一次探测失败的错误码（即便 HEAD 成功），数据 `conditionalWrites` 为 `unconfirmed`：连不上为 Degraded；连上后才被拒绝或缺桶为 Failed，应用聚合为 Degraded、仍就绪，不覆盖写入仍是 `OBJECTSTORAGE_UNAVAILABLE_004`（`reason` 为 `OBJECTSTORAGE_DENIED_002` / `OBJECTSTORAGE_NOTFOUND_001`），不以 403 / 404 回给这次写入的调用方。探测通过后即时恢复，不等下一轮健康探测。命名实例的健康项 `objectstorage.store.<名称>` 一律 Degraded，错误同上。
- 启动之后才被拒绝或缺桶时继续重试、缺省实例健康项 Failed：权限或桶修好之后不必重启即恢复，Failed 又与连不上的 Degraded 区分开，提示需要人处理。
- **已确认之后**凭据被吊销或桶被删除：已确认是终态，不再探测；读写照常访问存储、按错误映射失败（被拒等服务端错误为 `OBJECTSTORAGE_UNAVAILABLE_001`），连通性的 HEAD 失败让健康项 Degraded。

::: details 探测的发起拿不到上传标识时的退避与上限
探测里发起分片上传的应答没有可用的上传标识（缺失、为空或当不了句柄，判定与 `StartAsync` 相同）归「连不上」一行：`reason` 为 `CreateMultipartUpload of '.xihan/probe/conditional-write' returned no usable UploadId`，不再发上传分片与带条件的完成。它说明不了服务认不认条件写入，所以不判为不认，照常启动、在后台重试，应答恢复正常后自动确认。上传分片的应答没有可用的 `ETag`（缺失、空串、只有引号或空白）同样归这一行：`reason` 为 `UploadPart of '.xihan/probe/conditional-write' returned no usable ETag`，不发带条件的完成，尽力放弃这个上传，按连不上的节奏重试、不另退避。

服务若确实建出了这个上传，探测放弃不了它，每次重试都可能留下一个，所以这种应答的重试单独退避、设次数上限：

- **退避**：后台的下一次探测排在上一次探测结束的 `HealthProbeIntervalSeconds` × 2^(n − 1) 之后（n 是连续拿到这种应答的次数），最长 1 小时；缺省 15 秒时依次是 15 秒、30 秒、1、2、4、8、16、32 分钟与 1 小时。其间写入不就地探测，不覆盖写入直接返回 `OBJECTSTORAGE_UNAVAILABLE_004`（`reason` 为 `OBJECTSTORAGE_UNAVAILABLE_001`）。
- **清零**：发起的应答带着可用的上传标识时连续次数清零，回到连不上时的节奏；没走到发起的探测（如写探测键时连不上）不计。
- **上限**：累计 10 次之后不再探测（中间夹着正常的应答也照样累计），后台停止、写入也不探。状态仍是尚未确认，不覆盖写入一律 `OBJECTSTORAGE_UNAVAILABLE_004`；缺省实例的健康项 Failed（错误仍是 `OBJECTSTORAGE_UNAVAILABLE_001`，不会自己恢复），命名实例 Degraded；记一条 Error 日志。修好服务或中间的代理之后重启应用（命名实例：替换定义或移除后重新登记）才再探测。按缺省间隔，这 10 次分布在约 2 小时里。
- 每个实例因此至多留下 10 个放弃不了的上传，都没有分片；重启应用或重建实例重新计数。
:::

::: tip 给探测桶配生命周期规则
探测留下的上传与发起时缺上传标识的业务上传都放弃不了，只能靠桶的生命周期规则清理。给 `HealthBucket`（以及做分片上传的桶）配放弃未完成分片上传的规则：Amazon S3 是 `AbortIncompleteMultipartUpload`（如 1 天），兼容服务用各自的等价规则。

```json
{
  "Rules": [
    {
      "ID": "abort-incomplete-multipart-uploads",
      "Status": "Enabled",
      "Filter": { "Prefix": "" },
      "AbortIncompleteMultipartUpload": { "DaysAfterInitiation": 1 }
    }
  ]
}
```

用 AWS CLI 时写进 `lifecycle.json`，再执行 `aws s3api put-bucket-lifecycle-configuration --bucket <探测桶> --lifecycle-configuration file://lifecycle.json`。
:::

### 关闭条件写入

`ConditionalWrites = false` 只给明确不需要不覆盖写入的应用（只做覆盖写入，或凭据只读，或服务实测不认条件写入）：不探测，`HealthBucket` 可以不配；`Overwrite = false` 的写入、分片上传的发起与完成一律返回 `OBJECTSTORAGE_UNAVAILABLE_003`，不访问存储，框架不做没有保证的先查再写。覆盖写入、读取、删除、列举与预签名不受影响。关掉之后"只在不存在时写入"在这个存储上不可用：需要它的业务用不会冲突的键（如带随机后缀），或用覆盖写入（`BlobPutOptions` 缺省就是覆盖写入）。

## 云厂商的兼容服务

阿里云 OSS、腾讯云 COS、Cloudflare R2 等兼容服务同样只用本包，框架不为各家的私有请求头做适配（OSS 的 `x-oss-forbid-overwrite`、COS 的 `x-cos-forbid-overwrite` 都不用），不覆盖写入只认标准的 `If-None-Match: *`。这几家是否认它框架没有实测，接入前要实测：

1. 直接用缺省的探测：把应用指向该服务，配好 `HealthBucket`。启动时探明不认即启动失败（`KERNEL_HOSTING_002`，内层 `OBJECTSTORAGE_UNAVAILABLE_003`；密钥或桶配错时内层是 `OBJECTSTORAGE_DENIED_002` / `OBJECTSTORAGE_NOTFOUND_001`）；探测通过时健康项 `objectstorage.s3.connection` 的数据 `conditionalWrites` 为 `confirmed`。
2. 或者手工发两次带条件的写入，第二次必须是 412（第一次在键已存在时也是 412，同样说明认）：

```bash
for i in 1 2; do
  curl -s -o /dev/null -w "%{http_code}\n" --aws-sigv4 "aws:amz:<区域>:s3" --user "<AccessKey>:<SecretKey>" \
    -X PUT -H "If-None-Match: *" --data-binary "" "https://<端点>/<桶>/.xihan/probe/conditional-write"
done
```

第二次返回 200 就是不认：把 `ConditionalWrites` 设为 `false`（命名实例的设置同名，可以只关那一个实例），并接受上一节写的后果。各家对路径式与虚拟主机式寻址的支持不同，按服务商的说明设置 `ForcePathStyle`。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `S3ObjectStorageFeature` | 特性入口（`IHostedFeature`、`IShadowAwareFeature`；被顶替或其余能力只是兜底选出时只登记命名实例 Provider）；常量 `ConnectionBinding` = `objectstorage`、`HealthName` = `objectstorage.s3.connection` |
| `S3BlobStore` | 实现 `IBlobStore`、`IBlobMultipartStore`、`IBlobUrlSigner`；没有公开构造：缺省实例由 `S3ObjectStorageFeature` 建出，命名实例由 `S3BlobStoreProvider` 按定义建出，都按「条件写入探测」探测 |
| `S3ObjectStorageOptions` | 选项；`FromConfiguration(configuration, binding)`、`FromSettings`（命名实例的设置，未知键抛出）；上限 `MaxRequestTimeout`（24 小时）与 `MaxAttemptsLimit`（10）；`ToString()` 把两项密钥、`SessionToken`、`ProxyUserName` 与 `ProxyPassword` 打印为 `***` |
| `S3BlobStoreProvider` | 命名实例的 Provider，`ProviderName` = `s3`；每个实例按自己的端点、区域与密钥建客户端；运营方开关的完整配置键 `AmbientCredentialsKey`、`AllowProxyKey`，由带 `IConfiguration` 的构造读取，不带配置的构造按两项都关闭 |

按租户使用不同的桶与密钥，定义来自应用自己的库；S3 的命名实例同时是签名器，签出的地址直连该实例的端点：

```csharp
using XiHan.Framework.ObjectStorage.Abstractions.Signing;
using XiHan.Framework.ObjectStorage.Abstractions.Stores;

var definition = new BlobStoreDefinition("tenant-42", "s3", new Dictionary<string, string>
{
    ["ServiceUrl"] = tenant.StorageEndpoint,
    ["AccessKey"] = tenant.StorageAccessKey,
    ["SecretKey"] = tenant.StorageSecretKey,
    ["HealthBucket"] = "tenant-42",
});
var store = (await stores.GetOrAddAsync(definition, cancellationToken)).ValueOrThrow();

if (store is IBlobUrlSigner signer)
{
    var link = (await signer.SignAsync(new ContainerName("invoices"), new BlobKey("2026/10/inv-1.pdf"), BlobUrlRequest.ForDownload(TimeSpan.FromMinutes(10)), cancellationToken)).ValueOrThrow();
}
```

`stores` 是注入的 `BlobStores`，`tenant` 是应用保存的租户存储配置。

## 行为与限制

### 读写

- **不覆盖写入**：`Overwrite = false` 时先 HEAD，再带 `If-None-Match: *` 写入，由服务端保证原子，已存在返回 `OBJECTSTORAGE_CONFLICT_001`；探明之前与探明不认时的结果见[条件写入探测](#条件写入探测)，不会带着可能静默覆盖的不覆盖写入运行。
- **不可定位的内容流**（如 HTTP 请求体）先落临时文件（关闭即删）取得长度，不整体装进内存；写入与上传分片都如此。
- **写入结果**：`PutObject` 的应答没有可用的 `ETag` 时返回 `OBJECTSTORAGE_UNAVAILABLE_001`（`reason` 为 `PutObject returned no usable ETag`），这时对象可能已经写进去了，不重发、不回滚，调用方可以 `HeadAsync`，或重写同一个键。S3 的写入应答本来不带修改时间，写入结果的修改时间取本机收到应答时的时钟；读取、`HeadAsync` 与列举交出服务记下的值。
- **读取**：`GetAsync` 的内容流释放时连同响应一起释放；`HeadAsync` 返回长度、内容类型、ETag、修改时间与去掉 `x-amz-meta-` 前缀的自定义元数据。
- **范围读取**经 `Range` 头，`Content-Range` 给出实际范围与总长；起点越界（416）返回 `OBJECTSTORAGE_VALIDATION_001`。
- **批量删除**：S3 的删除不报告对象是否存在过，先逐键 HEAD 定存在性（同一批里重复的键只有第一次算存在），再把存在的键按每批 1000 个 `DeleteObjects`（静默模式，应答只列错误项）；删除失败只影响本次负责删除的项。报错的项里可能有已经删掉的：删除是幂等的，重试即可，已删的报告不存在。
- **列举**：`ListObjectsV2` 按前缀分页，续页标记就是 S3 的 continuation token；条目只有键、长度、ETag 与修改时间，内容类型为缺省值、自定义元数据为空，需要时再 `HeadAsync`；不符合键文法的对象（以 `/` 结尾的「目录」占位、保留前缀 `.xihan` 下的框架对象如探测键）跳过，所以一页可能少于 `PageSize` 条、甚至为空而仍带续页标记，取到续页标记为空为止；桶不存在视作空容器。
- **分片上传**直接映射 S3 multipart，`ListPartsAsync` 分页取全；不覆盖的发起与完成同样要求条件写入已确认，完成先 HEAD 再带 `If-None-Match: *`；服务端拒绝分片清单（`InvalidPart`、`EntityTooSmall` 等）返回 `OBJECTSTORAGE_VALIDATION_002`，`NoSuchUpload` 返回 `OBJECTSTORAGE_NOTFOUND_002`。批量放弃没有原生接口，逐项请求 `AbortMultipartUpload`，上传或桶不存在都算成功。
- **建桶**：开了 `EnsureBuckets` 时，写入与发起分片上传遇到桶不存在先建桶，建桶失败（含应答解析不了，`reason` 点名 `PutBucket`）返回 `OBJECTSTORAGE_UNAVAILABLE_001`。
- **预签名**经 SDK 在本地签出（签名 V4，端点是 http 时按 http 签）：下载可带 `Content-Disposition`，上传可限定内容类型，分片地址带上传标识与编号。
- 没有配额，由桶策略管理。调用方的取消原样抛出。

### 内容类型原样存取

AWS SDK 会把 `Content-Type` 交给 .NET 的 `MediaTypeHeaderValue` 解析后重新写出，写出的与原值不逐字符相同的内容类型存不进原值。这类内容类型的写入与分片上传的发起返回 `OBJECTSTORAGE_VALIDATION_007`（HTTP 400，参数 `contentType`），先于不覆盖写入的 HEAD，一个请求都不发。下表「不拒绝时」一列是在 RustFS 上经 http 实测的（Amazon S3 没有实测，按签名 V4 的规范请求头推断相同）：SDK 解析得了而写法不同的，线上发的是改写后的值，签名却按原值去掉首尾空白、合并连续空格之后计算。

| 写法 | 不拒绝时 | 结果 |
| --- | --- | --- |
| `text/plain; charset=utf-8`、`application/pdf`、`Text/HTML`（.NET 的写法：`;` 之后一个空格） | — | 原样写入、原样读出 |
| `text/plain;`、`text/plain; charset=utf-8;`、`text/plain;;charset=utf-8`（空参数） | SDK 解析不了、抛出，仍发出一条不带 `Content-Type` 的请求，服务 403 | `OBJECTSTORAGE_VALIDATION_007` |
| `text/plain;charset=utf-8`、`text/plain ; charset=utf-8`（`;` 两侧的空格与 `; ` 不同，浏览器常发 `text/plain;charset=UTF-8`） | 合并空白之后仍与线上的值不同，验签失败（403 `SignatureDoesNotMatch`） | `OBJECTSTORAGE_VALIDATION_007` |
| `text/plain;  charset=utf-8`（多了连续空格） | 合并空白之后相同，验签通过，服务悄悄存下改写后的值 | `OBJECTSTORAGE_VALIDATION_007` |

要写进去就换成 .NET 的写法（`; ` 一个空格、去掉空参数），或拒绝这个请求；文件系统存储不受影响。以空格结尾的写法（`text/plain; `）在任何存储上都不合文法，构造写入选项时就抛出。预签名上传限定的内容类型由客户端自己发送，不经 SDK，不受此限。读取一侧有已知的缺口：经预签名地址由别的客户端写入的对象，SDK 解析得了而写法不同的内容类型按 .NET 的写法交出（存储里的 `text/plain;charset=utf-8` 读出 `text/plain; charset=utf-8`）。

### 自定义元数据

S3 的用户元数据走 `x-amz-meta-*` 头，头里写不出非 ASCII 字符，首尾的空格也会被去掉。值里有非 ASCII 字符、以空格开头或结尾、或以 `=?` 开头且以 `?=` 结尾时，写入与发起分片上传照 RFC 2047 把它编成 `=?UTF-8?B?…?=`（每个至多 45 个字节、不拆开一个字符，几个之间以空格隔开），其余的值原样写；读回时值整个是一个或多个 encoded-word 才解码，认 B 与 Q 两种编码、UTF-8 字符集，别的写入方编好的照样解开，只有一部分是 encoded-word 的值原样交出。读回的仍是写入的原值，写入结果里也是原值。不用 SDK 的进程级开关 `AWSConfigsS3.EnableUnicodeEncodingForObjectMetadata`（它逐个 UTF-16 码元百分号编码，拆坏成对的代理项）。RustFS 原样存下编码之后的文本；Amazon S3 按文档自己解码、编码，没有实测。

::: details 元数据的边界情况

- **整个是 encoded-word 形状的只有 ASCII 的值**（以空格或制表符隔开的一个或多个合 RFC 2047 文法的 encoded-word，首尾没有空白，如 `=?UTF-8?B?5Lit?=`；认不认得字符集与编码都算）存不成原样：Amazon S3 按文档先解码再存，读回时又被当作 encoded-word 解码。写入与发起分片上传在内容类型的核对之后返回 `OBJECTSTORAGE_VALIDATION_009`（HTTP 400，参数 `name` 是元数据名，不带值；几项都是时报按名的序数次序的第一个），一个请求都不发。把这类值先解开再写，或换一个值。
- **只是以 `=?` 开头、以 `?=` 结尾而不是这个形状的值**（如 `=?x?=`）照常编码写出：RustFS 把原样写出的这种值当作 encoded-word 去解，解不了即以 400 `InvalidArgument` 拒收。
- **服务以 400 `MetadataTooLarge` 拒收**（Amazon S3 的 2 KB 上限按请求头里编码之后的字节数计，非 ASCII 的字节多、接近 2048 字节上限的值会被拒）时，写入与发起分片上传返回校验错误 `OBJECTSTORAGE_VALIDATION_008`（HTTP 400，没有参数），不按存储故障报 `OBJECTSTORAGE_UNAVAILABLE_001`，不记 Warning，SDK 也不重发；缩小元数据再写。本包不预先按编码之后的长度拒收：契约的上限按原值计，RustFS 收得下约 3.3 KB。
- **别的写入方直接把 UTF-8 字节写进头的值**，服务原样返回时 .NET 的 HTTP 客户端把每个字节读成一个 Latin-1 字符；读回时值里有 U+0080 及以上的字符即还原成字节、严格按 UTF-8 解出，再核对控制字符，交出原值而不是 Latin-1 乱码。不是合法 UTF-8 的字节、解出控制字符或有 U+00FF 之外的字符时，读取与 `Head` 返回 `OBJECTSTORAGE_UNAVAILABLE_001`（`reason` 为 `GetObject returned user metadata with raw non-ASCII bytes that do not decode as UTF-8 to a valid value`，`HeadObject` 同样），记一条不带值的 Warning。
- **解不了的 encoded-word**（charset 不是 UTF-8、编码不是 B 或 Q、坏的 base64、字节不是合法的 UTF-8、解出控制字符等）：读取与 `Head` 返回 `OBJECTSTORAGE_UNAVAILABLE_001`（`reason` 为 `GetObject returned user metadata with an RFC 2047 encoded-word that does not decode to a valid value`，`HeadObject` 同样），不交出编码的文本或乱码；只判存在的 HEAD 不读元数据。

:::

### 不合规的应答

服务应答成功却缺了必需的内容、或 SDK 解析不了，一律按 `OBJECTSTORAGE_UNAVAILABLE_001` 返回，不把空值、0 或 SDK 的解组异常交给调用方；每处记一条带请求名、桶名与原因的 Warning，不带应答里的值。只接住解组的这几类异常，编程错误与端点错误照常抛出。

::: details 逐项的触发条件与 reason

| 情形 | `reason` |
| --- | --- |
| `GetObject`（整读与范围读取）与 `HeadObject` 的应答没有可用的 `ETag`（缺失、为空，或去掉引号之后只有空白）或没有 `Last-Modified` | `GetObject returned no usable ETag`、`GetObject returned no Last-Modified`（`HeadObject` 同样两条） |
| 读取与 `Head` 的应答没有 `Content-Length` 或为负 | `GetObject returned no usable Content-Length`（`HeadObject` 同样） |
| 整读的 `ETag` 不是十六进制（只有引号的 `""`、字符数为奇数、含十六进制数字之外的字符）：AWS SDK 把整读的 `ETag` 当作内容的 MD5，解码不了就在交出应答之前抛出；另记一条带桶名的 Warning，不重发。范围读取、`Head`、列举与写入不做这一核对 | `GetObject returned an ETag that is not hexadecimal` |
| 整读的内容对不上 `ETag` 或校验和：SDK 读到末尾才发现，读内容的流在读到末尾（读返回 0）的那次读里抛出携带本码的 `FrameworkException`，已经读到的字节要丢弃；没读到末尾就释放流时释放不抛出，只记一条带桶名的 Warning | `GetObject returned content that does not match its ETag or checksum` |
| `PutObject` 的应答没有可用的 `ETag` | `PutObject returned no usable ETag` |
| 发起分片上传的应答没有可用的上传标识（缺失、为空，或不是 1 到 1024 个不含空白、控制字符与孤立代理项的字符）；服务端可能已经建出这个上传而放弃不了，靠桶的生命周期规则清理 | `InitiateMultipartUpload returned no usable UploadId` |
| 上传分片的应答没有可用的 `ETag`；调用方重传同一编号即覆盖 | `UploadPart returned no usable ETag` |
| 列出的分片没有可用的编号（缺失或不在 1 到 10000）、没有可用的 `ETag` 或长度为负；长度缺失当作 0 | `ListParts returned a part without a usable PartNumber`、`… without a usable ETag`、`ListParts returned a part with a negative Size` |
| 列出分片说截断了，`NextPartNumberMarker` 却缺失、不比这一页请求的起点大或不小于 10000；同一编号出现两次；这一页交出的编号不比起点大。一次列出至多请求 10000 页，恰好 10000 片照常列全 | `ListParts was truncated without a usable NextPartNumberMarker`、`ListParts returned the same PartNumber twice`、`ListParts returned a PartNumber not greater than the PartNumberMarker of the page` |
| 完成之后取元数据的 HEAD 缺 `ETag` 或修改时间；这时对象已经拼成，不重发 | 同 `HeadObject` |
| 列举说截断了却没有可用的续页标记，或要交出的对象缺 `ETag`、修改时间或长度；整页返回本码，不交出看似列完的一页，跳过的对象缺什么不影响 | `ListObjectsV2 was truncated without a usable NextContinuationToken`、`ListObjectsV2 returned an object without a usable ETag`、`… without a LastModified`、`… without a usable Size` |
| 批量删除的错误项没有键或带的键不在这一批里，认不出是哪一项：这一批里要删的项各报本码，每批只记一条 Warning；已确认不存在的项、重复的项与别的批照常。SDK 遇到有错误项的应答抛出 `DeleteObjectsException`，本包从它带的应答里逐项报告，认得出键的只有那几项失败 | `DeleteObjects returned an error without a usable Key` |
| 批量删除认得出键的错误项没有可用的错误码：只有那一项失败 | `DeleteObjects returned an error without a usable Code` |
| 任一步的应答 SDK 解析不了（`Last-Modified` 不是日期、`Content-Length` 或 `x-amz-mp-parts-count` 不是数、布尔值写错等），含放弃分片上传与建桶 | `<请求名> returned a header or element the SDK could not parse` |
| 响应体不是良构的 XML | `<请求名> returned a body the SDK could not parse as XML` |

:::

### 健康与命名实例

- 健康项 `objectstorage.s3.connection`：启动时与条件写入探测并行同步探一次，之后按 `HealthProbeIntervalSeconds` 在后台重探并缓存结果（只做 HEAD 或列桶）；失败或超时为 Degraded（`KERNEL_UNAVAILABLE_005`，`reason` 只写异常类型，完整异常进日志），应用仍在服务。条件写入的状态即时并入：数据 `conditionalWrites` 为 `confirmed` / `unconfirmed` / `unsupported` / `disabled`，连不上 Degraded，启动之后才被拒绝或缺桶 Failed，探测的发起累计 10 次缺上传标识、不再探测之后 Failed，探明不认 Failed。
- 命名实例建出时探测条件写入（`ConditionalWrites` 关闭时不探测、建实例不发请求），被替换、移除或应用停止时停止重试、释放各自的客户端；实例同时是 `IBlobMultipartStore` 与 `IBlobUrlSigner`；健康探测对实例的 `HealthBucket` 做 HEAD（没配时列桶），连通之后再看条件写入，尚未确认或不认时 Degraded。
- 通过 `ObjectStorage.Conformance` 全部用例。CI 对 `.github/workflows/ci.yml` 里钉的 RustFS 版本跑门控用例，也对 MinIO 验证过。测试项目在设置 `XIHAN_TEST_S3`（如 `http://localhost:9000`）时对真实服务运行，`XIHAN_TEST_S3_ACCESS_KEY` / `XIHAN_TEST_S3_SECRET_KEY` 缺省为 `rustfsadmin`；未设置时跳过。`XIHAN_TEST_S3_UNCONDITIONAL` 指向不认条件写入的兼容服务（如 Zenko CloudServer）时，另核对启动与命名实例的建出都以 `OBJECTSTORAGE_UNAVAILABLE_003` 失败。

### 错误码

含义见 [ObjectStorage.Abstractions](/packages/objectstorage-abstractions#错误码)，本包特有的映射：

| 错误码 | 本包的触发条件 |
| --- | --- |
| `OBJECTSTORAGE_NOTFOUND_001` | 键不存在；桶不存在时读取也是它，条件写入探测的桶不存在同样报它 |
| `OBJECTSTORAGE_UNAVAILABLE_001` | 其余服务端错误、上文「不合规的应答」、建桶失败、网络错误与 SDK 超时（含 `RequestTimeoutSeconds` 到点）；探测连不上、超时或应答不合规也是它，是唯一照常启动、后台重试的原因 |
| `OBJECTSTORAGE_UNAVAILABLE_003`、`OBJECTSTORAGE_UNAVAILABLE_004`、`OBJECTSTORAGE_DENIED_002` | 只出自条件写入，见[条件写入探测](#条件写入探测) |
| `OBJECTSTORAGE_VALIDATION_007` | 内容类型合文法、但 SDK 写不出原值，见「内容类型原样存取」 |
| `OBJECTSTORAGE_VALIDATION_008` | 服务以 `MetadataTooLarge` 拒收自定义元数据 |
| `OBJECTSTORAGE_VALIDATION_009` | 自定义元数据的值整个是 encoded-word 形状、只有 ASCII（参数 `name`），排在 `OBJECTSTORAGE_VALIDATION_007` 之后 |

## 进阶与大型项目

- **凭据**：生产环境优先用实例角色或工作负载身份，`AccessKey` / `SecretKey` 留空走 SDK 默认凭据链；必须用静态密钥时放进机密存储或资源绑定，不写进 `appsettings.json`。
- **最小权限**：应用凭据只给业务桶的读写删与列举，加上 `HealthBucket` 里 `.xihan/probe/*` 的 `s3:PutObject` 与 `s3:AbortMultipartUpload`。
- **生命周期规则**：每个做分片上传的桶都配 `AbortIncompleteMultipartUpload`；临时导出等前缀配过期规则。
- **超时与重试**：大对象上传的单次请求可能很长，`RequestTimeoutSeconds` 按最大分片或最大单次写入估；`MaxAttempts` 保持缺省即可，调到 1 适合由上层自己重试的场景。
- **直传直下与 CDN**：客户端直连 S3 时给桶配 CORS（允许应用的源、`PUT`，暴露 `ETag`）；公开读的内容让 CDN 回源到桶。
- **多租户**：共享桶加键前缀是首选；要求独立桶与密钥的租户用命名实例，注意 `StoreMaxCount` 上限与出站地址策略。
- **监控**：`objectstorage.s3.connection` 变 Failed 多半是凭据或桶配置问题，变 Degraded 是网络或服务暂时不可达；条件写入状态看数据里的 `conditionalWrites`。

## 扩展

- 选项表达不了的客户端设置（自定义凭据链、特殊签名配置），在装配前向容器注册自己的 `IAmazonS3`，缺省实例沿用它；命名实例仍各建各的客户端。
- 对接 S3 协议之外的存储，写自己的 Provider，见 [ObjectStorage.Abstractions 的扩展点](/packages/objectstorage-abstractions#扩展点)。

## 常见问题

### 启动失败，内层是 OBJECTSTORAGE_DENIED_002

凭据无效、只读，或无权写探测键 `.xihan/probe/conditional-write`、放弃分片上传。给凭据开这两项权限；应用确实只读时关闭 `ConditionalWrites`。

### 浏览器上传报 OBJECTSTORAGE_VALIDATION_007

浏览器常发 `text/plain;charset=UTF-8` 这类 `;` 后不带空格的写法，AWS SDK 会改写它，存不进原值。服务端写入前把内容类型规整成 `type/subtype; param=value` 的写法，或改用预签名直传（内容类型由客户端自己发送，不经 SDK）。

### MinIO 或 RustFS 上读写正常，换到云厂商就连不上

多半是寻址方式：`ForcePathStyle` 缺省为 `true`（路径式），有的云服务只支持虚拟主机式，按服务商说明设为 `false`。区域也要与桶所在区域一致。

### 用了 S3 还能 Native AOT 发布吗

不能：AWS SDK 的请求编组基于运行时反射，本包标了 AOT 不兼容。要 AOT 发布就用文件系统存储，或自己实现一个不依赖反射的 `IBlobStore`。

### 健康项 Degraded，数据 conditionalWrites 是 unconfirmed

启动时连不上 S3，条件写入还没探明；后台在重试，连上后自动恢复。这期间 `Overwrite = false` 的写入返回 `OBJECTSTORAGE_UNAVAILABLE_004`，覆盖写入与读取不受影响。

## 延伸阅读

- [读写与列举](/object-storage/basics)、[分片、预签名与命名实例](/object-storage/advanced)
- [ObjectStorage.Abstractions](./objectstorage-abstractions)、[ObjectStorage.FileSystem](./objectstorage-filesystem)
- [配置与选项](/configuration/options)、[资源绑定](/configuration/bindings)、[出站地址策略](/security/outbound)
- [Amazon S3 条件写入](https://docs.aws.amazon.com/zh_cn/AmazonS3/latest/userguide/conditional-writes.html)
- [Amazon S3 生命周期配置](https://docs.aws.amazon.com/zh_cn/AmazonS3/latest/userguide/object-lifecycle-mgmt.html)
- [RFC 2047](https://www.rfc-editor.org/rfc/rfc2047)
