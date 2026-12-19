来源：https://framework.docs.xihanfun.com/packages/configuration-nacos

# XiHan.Framework.Configuration.Nacos

`configuration.remote@1` 的 Nacos Provider：直接调用 Nacos 的 HTTP 接口取整份文档，以内容 MD5 作版本，不依赖 Nacos SDK，服务端 1.x、2.x、3.x 都能连。读完你能把 Nacos 里的配置挂到 `IConfiguration` 上并随变化重载，知道它怎样选接口、登录与换地址，以及出问题时从哪里查。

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

## 概念

本包有两个入口，用在两个时机：

- **配置构建期**：`builder.Configuration.AddXiHanNacos(nacosOptions, remoteOptions)` 按选项自建客户端（`NacosConfigurationClient.Create`），经工厂重载交给 `AddXiHanRemoteConfiguration`，于是 Nacos 里的文档成为一个配置源，首次同步加载、之后轮询重载。自建的客户端连同它的 HTTP 客户端归这个配置源，配置根释放时一并释放。这一步发生在容器建立之前，绝大多数应用只需要它。
- **运行期**：`UseFeature<NacosConfigurationFeature>()` 从 `XiHan:Configuration:Nacos` 与绑定 `nacos` 读选项，经 `IHttpClientFactory` 建客户端登记进容器；本包被选为 `configuration.remote@1` 的提供者时，同一个客户端也登记成 `IRemoteConfigurationClient`，供其他组件按需取文档。

客户端按服务端的版本选接口：1.x、2.x 只有 v1 的配置接口，3.x 有 v3 的客户端接口（部分 3.x 发行包已没有 v1）。缺省 `ApiVersion = Auto`，第一次连某个地址时探测一次，不用配置；也可以写死 `V1` 或 `V3`。命名空间参数是 Nacos 的 Data ID，`Group` 与 `Tenant` 来自选项。版本是内容的 MD5（v1 取响应头 `Content-MD5`，v3 取应答的 `md5`），与 Nacos 监听接口的约定一致。

> 图：ApiVersion 为 Auto 时每个地址第一次用到先探测一次，结果按地址记住；之后 v1 长轮询监听，v3 取一次比较 MD5

`knownVersion` 非空时：v1 先以该 MD5 调监听接口长轮询，服务端报告变化才取整份文档，窗口到期或调用方取消都返回无值；v3 没有 HTTP 的监听接口，取一次配置比较 MD5，相同返回无值、不阻塞。所以 2.x 上改了配置几秒内就能看到，3.x 上最晚等一个 `PollInterval`。

### 怎么选

| 场景 | 建议 |
| --- | --- |
| 配置放在 Nacos 里，改了以后希望不重启就生效 | 用本包的 `AddXiHanNacos` |
| 配置在 Kubernetes ConfigMap 里 | 不需要本包，用宿主自带的[配置目录](/configuration/config-directory)（`XIHAN_CONFIG_PATH`） |
| 运行中要按名字临时取某份文档（如管理端预览） | 另装 `NacosConfigurationFeature`，注入 `IRemoteConfigurationClient` |
| Apollo、Consul 等其他配置中心 | 没有提供 Provider，按 [Configuration.Abstractions](/packages/configuration-abstractions) 实现 `IRemoteConfigurationClient` |
| 连接串、口令等凭据 | 不放进 Nacos，交给密钥库或[资源绑定](/configuration/bindings) |

## 快速开始

### 启动本地 Nacos

本地联调用单机模式即可。3.x 的镜像不论开不开鉴权都要求 `NACOS_AUTH_TOKEN`（Base64，解码后至少 32 字节）与 `NACOS_AUTH_IDENTITY_KEY` / `NACOS_AUTH_IDENTITY_VALUE`，下面把鉴权全关：

::: code-group

```bash [3.x]
docker run -d --name nacos -p 8848:8848 \
  -e MODE=standalone \
  -e NACOS_AUTH_ENABLE=false -e NACOS_AUTH_ADMIN_ENABLE=false -e NACOS_AUTH_CONSOLE_ENABLE=false \
  -e NACOS_AUTH_TOKEN=<Base64 令牌> \
  -e NACOS_AUTH_IDENTITY_KEY=<键> -e NACOS_AUTH_IDENTITY_VALUE=<值> \
  nacos/nacos-server:<版本>
```

```bash [2.x]
docker run -d --name nacos -p 8848:8848 -e MODE=standalone nacos/nacos-server:<版本>
```

:::

### 发布一份配置

Data ID 为 `orders`、格式为 JSON。可以在 Nacos 控制台里建，也可以直接调接口：

::: code-group

```bash [3.x]
curl -X POST "http://localhost:8848/nacos/v3/admin/cs/config" \
  --data-urlencode "dataId=orders" --data-urlencode "groupName=DEFAULT_GROUP" \
  --data-urlencode "type=json" --data-urlencode 'content={"MaxItems":500}'
```

```bash [2.x]
curl -X POST "http://localhost:8848/nacos/v1/cs/configs" \
  --data-urlencode "dataId=orders" --data-urlencode "group=DEFAULT_GROUP" \
  --data-urlencode "type=json" --data-urlencode 'content={"MaxItems":500}'
```

:::

### 接入应用

```bash
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Configuration.Nacos
```

`Program.cs`：

```csharp
using Microsoft.Extensions.Options;
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Configuration.Nacos;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Minimal;

var builder = WebApplication.CreateBuilder(args);

// 必须在 AddXiHan 之前：Data ID "orders" 挂到 Orders 节下
builder.Configuration.AddXiHanNacos(
    NacosOptions.FromConfiguration(builder.Configuration),
    new RemoteConfigurationOptions("orders")
    {
        Prefix = "Orders",
        PollInterval = TimeSpan.FromSeconds(15),
        // 配置在日志之前构建，OnError 是唯一的报告渠道
        OnError = static error => Console.Error.WriteLine($"Nacos: {error.Code}"),
    });
builder.Services.Configure<OrderLimits>(builder.Configuration.GetSection("Orders"));
builder.AddXiHan(xihan => xihan.UseMinimalProfile());

var app = builder.Build();
app.UseXiHan();
app.MapGet("/limits", (IOptionsMonitor<OrderLimits> limits) => limits.CurrentValue.MaxItems);
app.Run();

public sealed class OrderLimits
{
    public int MaxItems { get; set; } = 100;
}
```

`appsettings.json`：

```json
{
  "XiHan": {
    "Configuration": {
      "Nacos": {
        "ServerAddresses": "http://localhost:8848"
      }
    }
  }
}
```

### 运行

```bash
dotnet run --urls http://localhost:5000
curl http://localhost:5000/limits
# 500
```

把配置的内容改成 `{"MaxItems":800}` 再发布一次，端点随后返回 `800`。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServerAddresses` | `string` | 无，必填 | 逗号或分号分隔的绝对 http / https 地址，按序尝试；地址的路径是 Nacos 的上下文路径，没有路径时用 `/nacos`。有绑定 `nacos` 时被绑定的主值覆盖，两者都没有时抛出 `ArgumentException` |
| `Group` | `string` | `DEFAULT_GROUP` | 配置分组；空白当作没写；有孤立的代理项时启动失败 |
| `Tenant` | `string` | 空（公共命名空间） | Nacos 命名空间 ID；有孤立的代理项时启动失败 |
| `UserName` | `string` | 无 | 与 `Password` 都给出时先登录取 `accessToken`；有绑定属性 `username` 时被覆盖 |
| `Password` | `string` | 无 | 登录密码；有绑定属性 `password` 时被覆盖 |
| `Format` | `Json` / `Properties` | `Json` | 文档格式，不区分大小写 |
| `ApiVersion` | `Auto` / `V1` / `V3` | `Auto` | 调用的接口版本，不区分大小写、不收数字；`Auto` 逐个地址探测 |
| `LongPollTimeoutSeconds` | 正数 | 30 | 长轮询窗口，只用于 v1 |
| `RequestTimeoutSeconds` | 正数 | 10 | 单次请求（探测、取文档、登录）的超时 |
| `AllowInsecureHttp` | 布尔 | `false` | 配置了用户名或密码时是否允许非本机的 `http` 地址；只在链路另有保护时打开 |

`Format`、`ApiVersion`、`LongPollTimeoutSeconds`、`RequestTimeoutSeconds` 与 `AllowInsecureHttp` 写了值（含空串）就必须合法，不合法抛出 `ArgumentException`；文本键空白当作没写。

```json
{
  "XiHan": {
    "Configuration": {
      "Nacos": {
        "ServerAddresses": "https://nacos-a:8848,https://nacos-b:8848",
        "Group": "DEFAULT_GROUP",
        "Tenant": "",
        "UserName": "orders-app",
        "Password": "<来自密钥源>",
        "Format": "Json",
        "LongPollTimeoutSeconds": 30,
        "RequestTimeoutSeconds": 10
      }
    }
  }
}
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

## 详细用法

### Properties 格式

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

`orders.properties` 的内容 `orders.limits.max-items=50` 展平后是配置键 `orders:limits:max-items`。`Format` 对一个客户端的所有文档生效，JSON 与 properties 的文档混用时各建一个 `NacosOptions`。

### 多份文档

公共文档与应用文档分开维护，各自一个配置源：

```csharp
var options = NacosOptions.FromConfiguration(builder.Configuration);
// 公共文档在前、应用文档在后：同名键后加入的覆盖先加入的
builder.Configuration
    .AddXiHanNacos(options with { Group = "SHARED" }, new RemoteConfigurationOptions("common"))
    .AddXiHanNacos(options, new RemoteConfigurationOptions("orders") { Prefix = "Orders" });
```

`NacosOptions` 是记录，用 `with` 换分组或命名空间。每个配置源各建一个客户端、各自轮询。

### 运行期按需取文档

装了 `NacosConfigurationFeature` 并被选为 `configuration.remote@1` 的提供者后，可以注入 `IRemoteConfigurationClient`：

```csharp
builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<NacosConfigurationFeature>());

// app.UseXiHan() 之后
app.MapGet("/config/orders", async (IRemoteConfigurationClient client, CancellationToken ct) =>
{
    var fetched = await client.FetchAsync("orders", knownVersion: null, ct);
    return fetched.TryGetValue(out var document) && document.TryGetValue(out var value)
        ? Results.Ok(value.Version)
        : Results.NotFound();
});
```

### 经绑定提供地址与凭据

部署平台按 [资源绑定](/configuration/bindings) 注入 Nacos 时，绑定的主值覆盖 `ServerAddresses`，属性 `username` / `password` 各自覆盖 `UserName` / `Password`（空白不算给出），分组、格式等其余键照读配置节：

```json
{ "XiHan": { "Bindings": { "nacos": { "type": "configuration:remote", "value": "http://localhost:8848", "username": "nacos", "password": "<来自密钥源>" } } } }
```

::: warning 只有特性那条路径看绑定
`NacosConfigurationFeature` 把绑定 `nacos` 传给 `FromConfiguration`，绑定在运行期的客户端上生效。配置构建期的 `NacosOptions.FromConfiguration(builder.Configuration)` 不传绑定，只读 `XiHan:Configuration:Nacos`：这时用配置节或环境变量给地址与凭据。
:::

## 行为与限制

- 格式：
  - `Json` 与 .NET 自带的 JSON 配置提供程序读法相同：根必须是对象，照收 `//`、`/* */` 注释与尾逗号，嵌套最多 64 层；嵌套对象按 `A:B` 展平、数组按下标，成员名里的 `:` 原样；字符串取值，数字取 JSON 原文，布尔写成 `True` / `False`，`null` 保留为空值，空对象与空数组不产生键。
  - `Properties` 按 `\n` 分行，行、键、值两侧的空白都去掉；空行与 `#`、`!` 开头的行是注释；第一个 `=` 或 `:` 分隔键值，没有分隔符的行值为空串；键里的 `.` 换成 `:`（`a.b=c` 展平成 `a:b`）；不认转义与续行。
  - 两种格式的键都不区分大小写。展平之后同一个键出现两次（含只差大小写的，以及嵌套成员与带冒号的成员名展平出同一个键的）、展平出空的键、JSON 里有落单的代理项转义，整份文档不合法，不取其中任何一个；不合法的原因不带配置的值（properties 的空键只报行号）。
  - 文档不合法返回 `CONFIGURATION_VALIDATION_001`，配置源按[远程配置的加载与轮询](/configuration/remote#远程配置的加载与轮询)处理：首次加载按 `Optional` 决定是否启动失败，轮询中保留上一份。
- 接口版本：
  - `Auto` 在第一次向某个地址发请求（含登录）之前，不带凭据 `GET` 它上下文路径下的 `/v3/admin/core/state/liveness`：404 是 1.x、2.x，用 v1；2xx 且应答是 v3 的 `{code, message, data}` 信封是 3.x，用 v3。别的应答（网关挡掉、把未知路径都答成首页、5xx）说明不了版本，这一次按该地址连不上处理、下次再探测，原因里提示写死 `ApiVersion`。探测出的结果按地址记住，正在换版本的集群一台 2.x、一台 3.x 也能连；服务端在应用运行中换了大版本，要重启应用才换接口。
  - v1：取配置 `/v1/cs/configs`（不存在答 404）、监听 `/v1/cs/configs/listener`、登录 `/v1/auth/login`。
  - v3：取配置 `/v3/client/cs/config`（查询参数 `dataId`、`groupName`，`Tenant` 非空时 `namespaceId`）、登录 `/v3/auth/user/login`。应答的 `code` 为 20004 是不存在（部分 3.x 版本答 HTTP 200，也认 404）；别的 `code`、非 2xx 或不是 JSON 的应答是不可达，原因只带状态码或 `code`。
  - v3 没有长轮询，配置改了以后最晚一个 `PollInterval`（缺省 30 秒）被看到；要更快就把 `PollInterval` 调小，每次轮询是一次取配置请求。
  - 地址经网关只放行部分路径（例如只转发 `/nacos/v3/client/**`）时探测会失败，写死 `ApiVersion`。
- 登录：配置了 `UserName` 与 `Password` 时先按地址顺序调用该地址接口版本的登录接口（缺省即 `/nacos/v1/auth/login` 或 `/nacos/v3/auth/user/login`）取 `accessToken`，任何失败都换下一个地址；在到期前一分钟续期，响应没有 `tokenTtl` 时按 18000 秒计，应答不是 JSON 或没有令牌按失败处理。取配置或监听答 401、403 时丢掉这个令牌、重新登录再取一次，服务端重启或换了密钥让令牌提前失效时不用等到期；换了新令牌仍被拒绝就是没有权限，按不可达返回。令牌经请求头 `Authorization: Bearer <令牌>` 发送，不进查询串（查询串会进访问日志）；请求失败时原因只带动作与状态码，不带响应正文。
- 明文凭据：配置了用户名或密码而某个地址是非本机的 `http` 时，创建客户端即抛出 `ArgumentException`，`AllowInsecureHttp = true` 才放行；回环地址不受限。
- 多地址：取配置时按 `ServerAddresses` 的顺序尝试，连接失败、超时或探测不出版本换下一个，全部如此返回不可达；服务端作答了（非 2xx、不认得的应答）不换地址。一次取值在同一个地址上完成（v1 的监听与随后的取配置），连不上时整次换到下一个地址。首次加载时各地址的尝试共用 `RemoteConfigurationOptions.LoadTimeout`：前面的地址挂住不应答时，每个要等满 `RequestTimeout` 才换下一个。缺省两者都是 10 秒，第一个地址挂住就到不了第二个，首次加载以 `CONFIGURATION_UNAVAILABLE_001`（`load timeout`）失败。要靠后面的地址兜底，把 `LoadTimeout` 设得长于前面地址的 `RequestTimeout` 之和（`ApiVersion = Auto` 时正常地址还要多一次探测）。
- 编码：服务端交来的配置内容与接口应答按宽松的 UTF-8 解码，非法的字节换成 U+FFFD，不报错。命名空间（即 Data ID）有孤立的代理项时 `RemoteConfigurationOptions` 构造即抛出。
- 版本：服务端没有给出 `Content-MD5`（例如中间的代理去掉了这个头）时，客户端按 Nacos 的算法自己算，即内容按 UTF-8 编码的 MD5（小写十六进制），监听接口照样认得这个版本，长轮询不受影响。
- 上下文路径：地址的路径就是 Nacos 的上下文路径（`server.servlet.contextPath`），探测、登录、取配置、监听的接口路径接在它后面；地址没有路径（或只有 `/`）时用 Nacos 的缺省值 `/nacos`，所以 `http://nacos:8848` 与 `http://nacos:8848/nacos` 等价。Nacos 改了上下文路径时写 `http://nacos:8848/config`；经网关挂在前缀下时把网关前缀连同上下文路径写全，例如网关把 `/config-center/` 转发到 Nacos 的根上，就写 `http://gateway/config-center/nacos`。上下文路径设成根（`/`）的 Nacos 无法用地址表达，不受支持。

| 错误码 | 含义 |
| --- | --- |
| `CONFIGURATION_NOTFOUND_001` | Data ID 不存在（v1 返回 404，v3 应答的 `code` 为 20004） |
| `CONFIGURATION_UNAVAILABLE_001` | 不可达、超时、登录失败、探测不出接口版本、非 2xx 或不认得的应答 |
| `CONFIGURATION_VALIDATION_001` | 文档不是声明的格式，或展平后有重复的键、空的键 |

## 进阶与大型项目

- **多环境**：每个环境一个 Nacos 命名空间，把 `Tenant` 写进各环境的 `appsettings.{环境}.json` 或部署时的环境变量（`XiHan__Configuration__Nacos__Tenant`），Data ID 与代码不变。
- **集群与高可用**：`ServerAddresses` 写集群里的多个节点或前面的负载均衡地址。首次加载缺省是必需的，能接受降级启动的服务把 `Optional` 设为 `true` 并在 `appsettings.json` 里放可用的缺省值。
- **鉴权与传输**：生产开着鉴权时用 `https`，口令交给密钥源（见[映射到配置键](/configuration/remote#映射到配置键)，密钥源要排在 `NacosOptions.FromConfiguration` 之前）。只读配置的应用用只读账号。
- **网关后的 Nacos**：经网关访问时把网关前缀连同上下文路径写进地址；网关只放行部分路径时写死 `ApiVersion`，探测才不会失败。
- **服务端换大版本**：探测结果在应用的生命周期里按地址记住，服务端从 2.x 换成 3.x 之后滚动重启应用，让它重新探测。
- **框架选项**：`XiHan:*` 下的框架选项在 `AddXiHan` 时读取一次，放进 Nacos 也只在启动时生效；运行中要调整的值放在应用自己的配置节里。

## 扩展与二次开发

需要自己控制 HTTP 管道（出站代理、双向 TLS、额外的请求头）时，用公开构造函数传入自己的 `HttpClient`，再交给接收现成客户端的重载：

```csharp
var nacos = NacosOptions.FromConfiguration(builder.Configuration);
// 超时由客户端按请求控制，HttpClient 自己的超时设为无限
var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy("http://proxy.internal:3128") })
{
    Timeout = Timeout.InfiniteTimeSpan,
};
var client = new NacosConfigurationClient(nacos, http, TimeProvider.System);

// 现成客户端由调用方持有：配置根释放时不释放它
builder.Configuration.AddXiHanRemoteConfiguration(client, new RemoteConfigurationOptions("orders") { Prefix = "Orders" });
```

本包通过 `Configuration.Conformance` 的 `RemoteConfigurationClientConformance`，2.x 与 3.x 的服务端都在验证之列。在框架仓库里运行这些测试需要真实服务：设置 `XIHAN_TEST_NACOS`（如 `http://localhost:8848`），开着鉴权的服务再设 `XIHAN_TEST_NACOS_USERNAME` / `XIHAN_TEST_NACOS_PASSWORD`。实现其他配置中心的 Provider 见 [Configuration.Abstractions](/packages/configuration-abstractions#扩展与二次开发)。

## 常见问题

### 启动时报没有配置服务地址，可我写了 ServerAddresses

`ServerAddresses` 要写成一个字符串，多个地址用逗号或分号分隔。写成 JSON 数组时配置里只有 `ServerAddresses:0`、`ServerAddresses:1` 这些子键，读到的整串是空的。

### 报 Could not tell the Nacos API version

探测接口的应答既不是 404 也不是 v3 的信封，常见于网关只放行了部分路径，或把未知路径都答成了首页。确认地址里的上下文路径写对了，然后把 `ApiVersion` 写死成 `V1`（1.x、2.x）或 `V3`（3.x）。

### 配了用户名密码之后启动失败，提示凭据会以明文发送

地址是非本机的 `http`。换成 `https`；链路另有保护（同机、服务网格的双向 TLS）时把 `AllowInsecureHttp` 设为 `true`。

### Nacos 3.x 上改了配置要等好一会儿才生效

3.x 没有 HTTP 的监听接口，客户端按 `PollInterval` 取一次比较 MD5。把 `PollInterval` 调小即可，代价是每个周期一次请求。

### 发布后应用报 CONFIGURATION_VALIDATION_001

文档里有重复的键（含只差大小写的）、空的键，或不是声明的格式。错误的原因里有重复的键名或 properties 的行号，在 Nacos 里改到只剩一个后重新发布；运行中的应用在此期间保留上一份数据。

## 延伸阅读

- [远程配置与密钥](/configuration/remote)：远程配置源的加载、轮询与失败语义
- [Configuration.Abstractions](/packages/configuration-abstractions)：契约与一致性套件
- [资源绑定](/configuration/bindings)：由部署平台注入 Nacos 地址与凭据
- [Nacos 文档](https://nacos.io/docs/latest/quickstart/quick-start/)
