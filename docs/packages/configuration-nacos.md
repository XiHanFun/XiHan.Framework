# XiHan.Framework.Configuration.Nacos

`configuration.remote@1` 的 Nacos Provider：直接调用 Nacos 的 HTTP 接口取整份文档，以内容 MD5 作版本，不依赖 Nacos SDK；Nacos 2.x 与 3.x 都能连。用 Nacos 做配置中心的应用引用本包。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Configuration.Nacos` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `configuration.remote@1`（`role: provider`）；依赖 `kernel.hosting@1`；可选绑定 `nacos`（`configuration:remote`） |
| 特性入口 | `NacosConfigurationFeature` |
| 配置节 | `XiHan:Configuration:Nacos` |
| 依赖 | `XiHan.Framework.Configuration.Abstractions`、`XiHan.Framework.Kernel`；`Microsoft.Extensions.Http` |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概述

本包有两个入口，用在两个时机：

- 配置构建期：`builder.Configuration.AddXiHanNacos(nacosOptions, remoteOptions)` 按选项自建客户端（`NacosConfigurationClient.Create`），经工厂重载交给 `AddXiHanRemoteConfiguration`，于是 Nacos 里的文档成为一个配置源，首次同步加载、之后轮询重载；自建的客户端连同它的 HTTP 客户端归这个配置源，配置根释放时一并释放。这一步发生在容器建立之前，绝大多数应用只需要它。
- 运行期：`UseFeature<NacosConfigurationFeature>()` 从 `XiHan:Configuration:Nacos` 读选项，经 `IHttpClientFactory` 建客户端，并在本包被选为 `configuration.remote@1` 的提供者时登记为 `IRemoteConfigurationClient`，供其他组件按需取文档。

客户端按服务端的版本选接口：Nacos 1.x、2.x 用 v1 的配置接口，3.x 用 v3 的客户端接口（3.2 起的 3.x 不再有 v1）。缺省 `ApiVersion = Auto`，第一次连某个地址时探测一次，不用配置；也可以写死 `V1` 或 `V3`。命名空间参数是 Nacos 的 `dataId`，`Group` 与 `Tenant` 来自选项。版本是内容的 MD5（v1 取响应头 `Content-MD5`，v3 取应答的 `md5`），与 Nacos 监听接口的约定一致。`knownVersion` 非空时：v1 先以该 MD5 调监听接口长轮询，服务端报告变化才取整份文档，窗口到期或调用方取消都返回无值；v3 没有 HTTP 的监听接口，取一次配置比较 MD5，相同返回无值、不阻塞。

## 何时使用

配置放在 Nacos 里、希望改了以后应用不重启就生效时使用。配置在 Kubernetes ConfigMap 里时用宿主自带的挂载目录（`XIHAN_CONFIG_PATH`）即可，见[配置与选项](/configuration/options)。Apollo、Consul 等其他配置中心没有提供 Provider，需要应用实现 `IRemoteConfigurationClient`。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Configuration.Nacos
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

```csharp
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Configuration.Nacos;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;

var builder = WebApplication.CreateBuilder(args);

// 配置构建期：dataId "orders" 挂到 Orders 节下，每 15 秒以已知版本长轮询
builder.Configuration.AddXiHanNacos(
    NacosOptions.FromConfiguration(builder.Configuration),
    new RemoteConfigurationOptions("orders") { Prefix = "Orders", PollInterval = TimeSpan.FromSeconds(15) });

// 运行期：登记 IRemoteConfigurationClient（只在需要按需取文档时装）
builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<NacosConfigurationFeature>());
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServerAddresses` | `string` | 无，必填 | 逗号或分号分隔的绝对 http / https 地址，按序尝试；地址的路径是 Nacos 的上下文路径，没有路径时用 `/nacos`（见下文）。有绑定 `nacos` 时被绑定的主值覆盖，两者都没有时抛出 `ArgumentException` |
| `Group` | `string` | `DEFAULT_GROUP` | 配置分组；有孤立的代理项时启动失败（ADR-0321） |
| `Tenant` | `string` | 空（公共命名空间） | Nacos 命名空间 ID；有孤立的代理项时启动失败（ADR-0321） |
| `UserName` | `string` | — | 与 `Password` 都给出时先登录取 `accessToken` |
| `Password` | `string` | — | 登录密码 |
| `Format` | `Json` / `Properties` | `Json` | 文档格式，不区分大小写 |
| `ApiVersion` | `Auto` / `V1` / `V3` | `Auto` | 调用的接口版本，不区分大小写、不收数字；`Auto` 逐个地址探测，2.x 走 v1、3.x 走 v3（见下文） |
| `LongPollTimeoutSeconds` | 正数 | 30 | 长轮询窗口，只用于 v1；v3 没有监听接口 |
| `RequestTimeoutSeconds` | 正数 | 10 | 单次请求（取文档、登录）的超时 |
| `AllowInsecureHttp` | 布尔 | `false` | 配置了用户名密码时是否允许非本机的 `http` 地址；默认否，口令与令牌在 http 上是明文，建客户端时抛 `ArgumentException`。只在链路另有保护时打开 |

```json
{
  "XiHan": {
    "Configuration": {
      "Nacos": {
        "ServerAddresses": "http://nacos-a:8848,http://nacos-b:8848",
        "Group": "DEFAULT_GROUP",
        "Tenant": "",
        "UserName": "dev",
        "Password": "dev-password",
        "Format": "Json",
        "LongPollTimeoutSeconds": 30,
        "RequestTimeoutSeconds": 10
      }
    }
  }
}
```

服务地址与凭据也可以用绑定提供：绑定的主值覆盖配置里的 `ServerAddresses`，属性 `username` / `password` 各自覆盖 `UserName` / `Password`（空白不算给出），分组、格式等其余键照读配置节：

```json
{ "XiHan": { "Bindings": { "nacos": { "type": "configuration:remote", "value": "http://localhost:8848", "username": "nacos", "password": "<来自密钥源>" } } } }
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `NacosConfigurationFeature` | 特性入口；常量 `ConnectionBinding` = `nacos` |
| `NacosConfigurationBuilderExtensions` | `AddXiHanNacos(options, remote)`：配置构建期的入口，自建的客户端随配置根释放 |
| `NacosConfigurationClient` | `IRemoteConfigurationClient` 实现；`Create(options, clock)` 自建 HTTP 客户端并在释放时关闭，公开构造函数接收外部的 `HttpClient`（超时应为无限，由本类按请求控制）；常量 `HttpClientName` |
| `NacosOptions` | 选项；`FromConfiguration(configuration, binding)` 从配置与绑定读取；常量 `ConfigurationSection` |
| `NacosConfigFormat` | `Json`、`Properties`；文档按格式展平成配置键值 |
| `NacosApiVersion` | `Auto`、`V1`、`V3`；调用的 Nacos HTTP 接口版本 |

## 使用示例

properties 格式的文档挂在根上，并在 Nacos 不可达时继续启动：

```csharp
builder.Configuration.AddXiHanNacos(
    new NacosOptions { ServerAddresses = ["http://localhost:8848"], Format = NacosConfigFormat.Properties },
    new RemoteConfigurationOptions("orders.properties")
    {
        Optional = true,
        OnError = static error => Console.Error.WriteLine($"Nacos unavailable: {error.Code}"),
    });
```

`orders.properties` 的内容 `orders.limits.max-items=50` 展平后是配置键 `orders:limits:max-items`。

运行期按需取一份文档（装了 `NacosConfigurationFeature`）：

```csharp
app.MapGet("/config/orders", async (IRemoteConfigurationClient client, CancellationToken ct) =>
{
    var fetched = await client.FetchAsync("orders", knownVersion: null, ct);
    return fetched.TryGetValue(out var document) && document.TryGetValue(out var value)
        ? Results.Ok(value.Version)
        : Results.NotFound();
});
```

## 行为与限制

- 格式（RFC-0014「Nacos Provider」的「文档格式」）：
  - `Json` 与 .NET 自带的 JSON 配置提供程序读法相同：根必须是对象，照收 `//`、`/* */` 注释与尾逗号，嵌套最多 64 层；嵌套对象按 `A:B` 展平、数组按下标，成员名里的 `:` 原样；字符串取值，数字取 JSON 原文，布尔写成 `True` / `False`，`null` 保留为空值，空对象与空数组不产生键。
  - `Properties` 按 `\n` 分行，行、键、值两侧的空白都去掉；空行与 `#`、`!` 开头的行是注释；第一个 `=` 或 `:` 分隔键值，没有分隔符的行值为空串；键里的 `.` 换成 `:`（`a.b=c` 展平成 `a:b`）；不认转义与续行。
  - 两种格式的键都不区分大小写。展平之后同一个键出现两次（含只差大小写的，以及嵌套成员与带冒号的成员名展平出同一个键的）、展平出空的键、JSON 里有落单的代理项转义，整份文档不合法，不取其中任何一个；不合法的原因不带配置的值（properties 的空键只报行号）。
  - 文档不合法返回 `CONFIGURATION_VALIDATION_001`，适配器按[远程配置的加载与轮询](/configuration/remote#远程配置的加载与轮询)处理：首次加载按 `Optional` 决定是否启动失败，轮询中保留上一份。
- 接口版本（ADR-0374）：
  - `Auto` 在第一次向某个地址发请求（含登录）之前，不带凭据 `GET` 它上下文路径下的 `/v3/admin/core/state/liveness`：404 是 2.x，用 v1；答 v3 的 `{code, message, data}` 是 3.x，用 v3。别的应答（网关挡掉、把未知路径都答成首页、5xx）说明不了版本，这一次按该地址连不上处理、下次再探测，原因里提示写死 `ApiVersion`。探测结果按地址记住，升级中的集群一台 2.x、一台 3.x 也能连；服务端在应用运行中升级后要重启应用才换接口。
  - v1：取配置 `/v1/cs/configs`（不存在答 404）、监听 `/v1/cs/configs/listener`、登录 `/v1/auth/login`。
  - v3：取配置 `/v3/client/cs/config`（查询参数 `dataId`、`groupName`，`Tenant` 非空时 `namespaceId`）、登录 `/v3/auth/user/login`。应答的 `code` 为 20004 是不存在（3.3 答 HTTP 200）；别的 `code`、非 2xx 或不是 JSON 的应答是不可达，原因只带状态码或 `code`。
  - v3 没有长轮询，配置改了以后最晚一个 `PollInterval`（缺省 30 秒）被看到；要更快就把 `PollInterval` 调小，每次轮询是一次取配置请求。
  - 地址经网关只放行部分路径（例如只转发 `/nacos/v3/client/**`）时探测会失败，写死 `ApiVersion`。
- 登录：配置了 `UserName` 与 `Password` 时调用上下文路径下的登录接口（缺省即 `/nacos/v1/auth/login` 或 `/nacos/v3/auth/user/login`）取 `accessToken`，在到期前一分钟续期；响应没有 `tokenTtl` 时按 18000 秒计，应答不是 JSON 或没有令牌按不可达处理。令牌经请求头 `Authorization: Bearer <令牌>` 发送，不进查询串（查询串会进访问日志）；请求失败时原因只带动作与状态码，不带响应正文（ADR-0220）。
- 多地址：按 `ServerAddresses` 的顺序尝试，连接失败、超时或探测不出版本换下一个，全部如此返回不可达；服务端作答了（非 2xx、不认得的应答）不换地址。一次取值在同一个地址上完成（v1 的监听与随后的取配置），连不上时整次换到下一个地址。
- 编码：服务端交来的配置内容与接口应答按宽松的 UTF-8 解码，非法的字节换成 U+FFFD，不报错；这是读自第三方服务的文本，不在 RFC-0001「写出与转交」之内（ADR-0320）。命名空间（即 `dataId`）有孤立的代理项时 `RemoteConfigurationOptions` 构造即抛出（ADR-0321）。
- 版本：服务端没有给出 `Content-MD5`（例如中间的代理去掉了这个头）时，客户端按 Nacos 的算法自己算，即内容按 UTF-8 编码的 MD5（小写十六进制），监听接口照样认得这个版本，长轮询不受影响。
- 上下文路径：地址的路径就是 Nacos 的上下文路径（`server.servlet.contextPath`），探测、登录、取配置、监听的接口路径（上文 v1、v3 的各个接口）接在它后面；地址没有路径（或只有 `/`）时用 Nacos 的缺省值 `/nacos`，所以 `http://nacos:8848` 与 `http://nacos:8848/nacos` 等价。Nacos 改了上下文路径时写 `http://nacos:8848/config`；经网关挂在前缀下时把网关前缀连同上下文路径写全，例如网关把 `/config-center/` 转发到 Nacos 的根上，就写 `http://gateway/config-center/nacos`。上下文路径设成根（`/`）的 Nacos 无法用地址表达，不受支持。
- 一致性：通过 `Configuration.Conformance` 的 `RemoteConfigurationClientConformance`（Nacos 2.5.5 与 3.3.1）。测试需要真实服务，设置 `XIHAN_TEST_NACOS`（如 `http://localhost:8848`）后运行，开启鉴权的服务再设 `XIHAN_TEST_NACOS_USERNAME` / `XIHAN_TEST_NACOS_PASSWORD`；测试按服务端版本走 v1 的发布接口或 v3 的管理接口。2.x 用 `docker run -d -p 8848:8848 -e MODE=standalone nacos/nacos-server:v2.5.5` 即可。3.x 的镜像不论开不开鉴权都要求 `NACOS_AUTH_TOKEN`（Base64，解码后至少 32 字节）与 `NACOS_AUTH_IDENTITY_KEY` / `NACOS_AUTH_IDENTITY_VALUE`，3.3 起缺省开启鉴权且没有缺省用户：本地联调可加 `-e NACOS_AUTH_ENABLE=false -e NACOS_AUTH_ADMIN_ENABLE=false -e NACOS_AUTH_CONSOLE_ENABLE=false` 全关；开着鉴权时先以 `POST /nacos/v3/auth/user/admin`（表单 `password`）初始化管理员 `nacos` 的口令，再把它设进上面两个环境变量。

| 错误码 | 含义 |
| --- | --- |
| `CONFIGURATION_NOTFOUND_001` | `dataId` 不存在（v1 返回 404，v3 应答的 `code` 为 20004） |
| `CONFIGURATION_UNAVAILABLE_001` | 不可达、超时、登录失败、探测不出接口版本、非 2xx 或不认得的应答 |
| `CONFIGURATION_VALIDATION_001` | 文档不是声明的格式，或展平后有重复的键、空的键 |

## 相关

- [配置与选项](/configuration/options)
- [Configuration.Abstractions](./configuration-abstractions)
- 规范：RFC-0014《远程配置与密钥》、ADR-0019、ADR-0374（Nacos 3.x）
