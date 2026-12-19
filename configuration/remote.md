来源：https://framework.docs.xihanfun.com/configuration/remote

# 远程配置与密钥

这一页讲怎样把配置中心与密钥库接进 `IConfiguration`：两个契约 `IRemoteConfigurationClient` 与 `ISecretStore`，对应的配置源 `AddXiHanRemoteConfiguration` / `AddXiHanSecrets`，框架自带的 Nacos Provider，加载失败时的行为与错误码，以及凭据怎样避免进入日志。读完你能把一份 Nacos 文档挂到配置树上并随变化重载，也能为自己的配置中心或密钥来源写一个实现。前置知识是 [配置模型与选项](/configuration/options) 与 [资源绑定](/configuration/bindings)。

## 概念

集中管理的配置（配置中心）与敏感值（密钥库）都不该写进镜像或 ConfigMap：前者要在不发版的情况下调整，后者要受访问控制并定期轮换。每家配置中心与密钥库的 SDK 都不一样，应用直接调用它们，换一家就要改所有读配置的地方。

框架把它们都收敛到 `IConfiguration`：`Configuration.Abstractions` 定义两个很小的契约，并提供把契约实现接进 `IConfigurationBuilder` 的配置源。应用代码照旧读 `IConfiguration` 或 `IOptionsMonitor<T>`，远端文档变化后自动重载；密钥按名字映射到配置键，`XiHan:Bindings:db:value` 这类绑定主值也能来自密钥库。失败语义写在契约里：首次加载失败缺省让启动失败，之后的轮询失败保留最后一份成功的数据。

### 两个契约

| 能力 ID | 契约 | 作用 |
| --- | --- | --- |
| `configuration.remote@1` | `IRemoteConfigurationClient.FetchAsync(namespaceName, knownVersion, ct)` | 按命名空间取整份带版本的文档 `ConfigurationDocument`，键已展平成 `A:B:C`；`knownVersion` 非空且远端没有变化时返回无值，实现可以长轮询 |
| `configuration.secrets@1` | `ISecretStore.GetAsync(names, ct)` | 按名字批量读取密钥，只读；返回逐项结果 `Result<SecretValue>` 的列表，与入参同序、等长 |

两个契约的返回值都是 `Result`：命名空间不存在、密钥没有权限这些可恢复的失败以错误码返回，不抛异常。把契约实现接进配置的是两个扩展方法：

| 扩展方法 | 选项 | 作用 |
| --- | --- | --- |
| `AddXiHanRemoteConfiguration(client 或 clientFactory, RemoteConfigurationOptions)` | 命名空间、前缀、轮询周期、首次加载超时、是否可选 | 把远程文档挂到配置树，变化时触发重载 |
| `AddXiHanSecrets(store, SecretsConfigurationOptions)` | 配置键到密钥名的映射、重读周期、首次读取超时、是否可选 | 把密钥值写到指定配置键 |

下面是远程配置源的时序：构建配置时同步取一次，之后带着已知版本轮询，版本变了才整体替换并触发重载令牌。

> 图：远程配置源的时序：构建配置时同步取一次，之后带已知版本轮询，版本变了才整体替换并触发重载

### 什么时候用

| 值 | 放在哪里 | 理由 |
| --- | --- | --- |
| 随代码发布、各环境相同的缺省值 | `appsettings.json` | 跟代码一起评审，不依赖外部服务 |
| 按部署环境不同、由运维维护的值 | [配置目录](/configuration/config-directory) 或环境变量 | 部署时注入，镜像不变 |
| 要在运行中调整、多个服务共用的业务开关与限额 | 配置中心（本页的远程配置） | 不发版、不重启，改了即重载 |
| 连接串、口令、API 密钥 | 密钥库（本页的密钥）或[资源绑定](/configuration/bindings) | 受访问控制、可轮换，不进配置中心与日志 |

配置中心不适合放框架读取的 `XiHan:*` 选项：框架在 `AddXiHan` 里一次读完它们，远端改了也要重启才生效（见[框架选项的读取时机](/configuration/options#框架选项的读取时机)）。放进配置中心的应该是应用自己经 `IOptionsMonitor<T>` 读取的值。更完整的取舍见[值该放在哪里](/configuration/options#值该放在哪里)。

## 快速开始

我们把 Nacos 里 Data ID 为 `orders` 的 JSON 文档挂到 `Orders` 节下，应用用 `IOptionsMonitor<OrderLimits>` 读它，改了 Nacos 里的值不重启就能看到。

### 安装

需要一个能访问的 Nacos 服务，单机模式即可，启动方式见 [Nacos 快速开始](https://nacos.io/docs/latest/quickstart/quick-start/)。在项目里安装组合包与 Nacos Provider：

```bash
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Configuration.Nacos
```

### 写 Program.cs

```csharp{8-17}
using Microsoft.Extensions.Options;
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Configuration.Nacos;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Minimal;

var builder = WebApplication.CreateBuilder(args);

// 必须在 AddXiHan 之前：框架在 AddXiHan 里读取选项与绑定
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

`appsettings.json` 里给出 Nacos 的连接设置：

```json
{
  "XiHan": {
    "Configuration": {
      "Nacos": {
        "ServerAddresses": "http://localhost:8848",
        "Group": "DEFAULT_GROUP",
        "Format": "Json"
      }
    }
  }
}
```

### 运行并修改

在 Nacos 控制台新建配置：Data ID 填 `orders`，Group 填 `DEFAULT_GROUP`，格式选 JSON，内容为 `{ "MaxItems": 500 }`。然后启动应用：

```bash
dotnet run --urls http://localhost:5000
curl http://localhost:5000/limits
# 500
```

在控制台把值改成 `800` 并发布，客户端感知到变化后整份文档替换并触发重载，端点随后返回 `800`。Nacos 2.x 由长轮询在几秒内感知；3.x 没有 HTTP 的监听接口，最晚等一个 `PollInterval`。

停掉 Nacos 再启动应用：首次加载失败，`OnError` 收到 `CONFIGURATION_UNAVAILABLE_001`，随后 `FrameworkException` 让启动失败。`Optional` 缺省为 `false`，缺了配置中心不会带着默认值悄悄运行。

## 详细用法

### 远程配置的加载与轮询

`AddXiHanRemoteConfiguration` 的行为：

1. 构建配置时同步加载一次。`IConfigurationProvider.Load` 是同步契约，取值在线程池上执行并等待，受 `LoadTimeout` 约束。
2. 首次加载失败（客户端返回失败结果、超过 `LoadTimeout`，或客户端抛出异常，后两者都归 `CONFIGURATION_UNAVAILABLE_001`；超时时客户端按契约返回无值，同样算超过 `LoadTimeout`）时先回调 `OnError`；`Optional` 为 `false` 时随后抛出带错误码的 `FrameworkException`（客户端抛出的异常是它的内部异常），启动失败；为 `true` 时该源为空。
3. 不论首次加载成败，之后都按 `PollInterval` 带已知版本轮询；首次失败时已知版本为空，第一次成功的轮询装入整份文档。拿到不同的版本就整体替换这个源的数据，键值确有变化时触发重载令牌，`IOptionsMonitor<T>` 随之更新。
4. 轮询失败只回调 `OnError`，保留最后一份成功的数据。
5. 配置根释放时先停轮询，再按归属释放客户端。

`OnError` 自己抛出的异常被丢弃：不改变首次加载按 `Optional` 得出的结果，也不终止轮询。

### 远程配置的选项

`RemoteConfigurationOptions` 是不可变记录，用对象初始化器设置：

| 属性 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Namespace` | `string` | 构造参数 | 命名空间，在 Nacos 里是 Data ID。只有空白或含孤立的代理项时构造即抛 `ArgumentException` |
| `Prefix` | `string?` | `null` | 文档挂到的配置节，如 `Orders`；为空时挂在根 |
| `PollInterval` | `TimeSpan?` | 30 秒 | 轮询周期，`null` 关闭轮询；必须为正 |
| `LoadTimeout` | `TimeSpan` | 10 秒 | 构建配置时首次加载的超时；必须为正 |
| `Optional` | `bool` | `false` | 首次加载失败时是否继续（该源为空） |
| `OnError` | `Action<Error>?` | `null` | 加载或轮询失败时的回调 |
| `Clock` | `TimeProvider` | 系统时钟 | 轮询计时用的时钟，测试换成可推进的时钟 |

文档的键不区分大小写，`Prefix` 与文档里的键用 `:` 拼接。完整的契约与类型说明见 [Configuration.Abstractions](/packages/configuration-abstractions#配置)。

### 客户端归谁释放

客户端的归属看用哪个重载：

- `AddXiHanRemoteConfiguration(client, options)`：传入的客户端由调用方持有，配置根释放时不释放它。适合客户端另有别处持有（比如同一个实例还注册进了容器）的情况。
- `AddXiHanRemoteConfiguration(clientFactory, options)`：每次构建 Provider（构建配置根，或 `ConfigurationManager` 重建全部源）调用工厂新建一个客户端，归这个 Provider 所有，配置根释放或 Provider 被重建替换时一并释放（客户端实现 `IDisposable` 时）。配置构建期自建、没有别人持有的客户端用这个重载，`AddXiHanNacos` 就走它。

## Nacos Provider

`Configuration.Nacos` 直接调用 Nacos 的 HTTP 接口，不依赖 SDK。服务端 2.x 用 v1 的配置接口，3.x 用 v3 的客户端接口；缺省（`ApiVersion` 为 `Auto`）第一次连某个地址时自动探测。命名空间参数就是 Data ID，版本是服务端给出的内容 MD5：`knownVersion` 非空时，v1 先长轮询监听、服务端报告变化才取整份文档，v3 取一次再比较 MD5。

支持 `Json` 与 `Properties` 两种格式、用户名密码登录、多个服务地址按序尝试。两种格式展平成的配置键都不区分大小写：同一个键在文档里出现两次（含只差大小写的）或展平出空的键时，整份文档不合法（`CONFIGURATION_VALIDATION_001`），不取其中任何一个。

| 成员 | 说明 |
| --- | --- |
| `AddXiHanNacos(options, remote)` | 经工厂重载自建客户端（自带 HTTP 客户端），随配置根释放 |
| `NacosOptions.FromConfiguration(configuration, binding)` | 从 `XiHan:Configuration:Nacos` 读取；传入绑定 `nacos` 时主值覆盖 `ServerAddresses`，属性 `username`、`password` 覆盖 `UserName`、`Password` |
| `NacosOptions` | `ServerAddresses`、`Group`、`Tenant`（Nacos 命名空间 ID）、`Format`、`ApiVersion`、`UserName`、`Password`、`AllowInsecureHttp`、`RequestTimeout`、`LongPollTimeout` |
| `NacosConfigurationFeature` | 装配后在运行期容器里登记 Nacos 客户端，节点选用它提供 `configuration.remote` 时也登记成 `IRemoteConfigurationClient`；配置源本身不需要它 |

::: warning 配置源这条路径不看绑定
`NacosOptions.FromConfiguration(builder.Configuration)` 不传绑定时只读 `XiHan:Configuration:Nacos`。绑定 `nacos` 只在 `NacosConfigurationFeature` 装配时生效（它把绑定传给 `FromConfiguration`），快速开始里那种在 `AddXiHan` 之前加配置源的写法用不到它。
:::

配置了用户名或密码时，非本机的 `http` 地址会让创建客户端时抛出 `ArgumentException`：口令与随后每个请求的令牌都是明文。用 `https`，或在链路另有保护（同机、服务网格的双向 TLS）时把 `AllowInsecureHttp` 设为 `true`。

配置键、探测规则、两种格式逐条的读法与登录细节见 [Configuration.Nacos](/packages/configuration-nacos)。

## 密钥

### 契约约定

`ISecretStore.GetAsync(names, ct)` 的约定：

- 批量读取，返回逐项结果 `Result<SecretValue>` 的列表，与入参同序、等长（第 i 项是 `names[i]` 的结果），重复项各自作答，空集合返回空。
- 只读。写入与轮换属于运维工具，不在应用契约里。
- 密钥名 `SecretName` 的文法是 `^[A-Za-z0-9][A-Za-z0-9._/-]{0,255}$`，不含 `..` 与 `//`，不以 `/` 结尾，大小写敏感；不合法时构造抛出 `ArgumentException`。从 `string` 创建用构造函数 `new SecretName("orders/db-connection")` 或显式转换 `(SecretName)"orders/db-connection"`，没有隐式转换。
- `SecretValue.ToString()` 固定返回 `***`（常量 `SecretValue.Redacted`），值不会经字符串插值进入日志或异常消息；读值用 `Value`，可选的 `Version` 记录密钥版本。
- 单条读取用扩展方法 `store.GetAsync(name, cancellationToken)`，它转调批量方法。

### 映射到配置键

`AddXiHanSecrets(store, options)` 把密钥映射到配置键：`Mappings` 是配置键到密钥名的字典，构建配置时一次批量读取。下面把数据库绑定的主值与 Nacos 的口令都交给密钥库：

```csharp
// 密钥源同样要在 AddXiHan 之前加入，绑定 db 的主值才能取到它
builder.Configuration.AddXiHanSecrets(
    new DirectorySecretStore("/run/secrets"),
    new SecretsConfigurationOptions(new Dictionary<string, SecretName>
    {
        ["XiHan:Bindings:db:value"] = new SecretName("orders/db-connection"),
        ["XiHan:Configuration:Nacos:Password"] = new SecretName("nacos/password"),
    })
    {
        RefreshInterval = TimeSpan.FromMinutes(5),
    });
```

`DirectorySecretStore` 是应用自己写的实现，代码见[接自己的密钥库](#接自己的密钥库)。要让 Nacos 的口令取到密钥，密钥源要排在 `NacosOptions.FromConfiguration(builder.Configuration)` 之前。

失败分两类：

- 逐项失败（不存在、无权限等）每项回调一次 `OnError`。
- 整体失败（超过 `LoadTimeout`、密钥库抛出异常、返回的条数与请求不一致）回调一次 `CONFIGURATION_UNAVAILABLE_002`。

首次读取有失败时，`Optional` 为 `false` 随后抛出 `FrameworkException`（逐项失败列出失败的配置键，密钥库抛出的异常是它的内部异常）；为 `true` 时跳过失败的项，整体失败时该源为空。应用调用 `IConfigurationRoot.Reload()` 重新加载时按同样的规则处理，已经读到过的项失败时保留旧值。`RefreshInterval` 非空时周期性重读：逐项失败的项保留旧值，整体失败保留全部旧值并回调；值确有变化时才触发重载令牌。

### 密钥配置源的选项

| 属性 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Mappings` | `IReadOnlyDictionary<string, SecretName>` | 构造参数 | 配置键 → 密钥名。至少一项；配置键不能为空，不区分大小写地不重复；密钥名不能是 `default`。构造时复制成只读副本 |
| `LoadTimeout` | `TimeSpan` | 10 秒 | 构建配置时读取的超时；必须为正 |
| `RefreshInterval` | `TimeSpan?` | `null` | 周期性重读的间隔，`null` 不重读；必须为正 |
| `Optional` | `bool` | `false` | 首次读取缺失或失败的项是否跳过 |
| `OnError` | `Action<Error>?` | `null` | 读取失败时的回调，每个失败的项一次 |
| `Clock` | `TimeProvider` | 系统时钟 | 重读计时用的时钟 |

框架没有提供密钥库 Provider（Vault、Key Vault 等）：密钥库的接入方式与认证机制因平台而异，框架只定义契约与一致性套件，应用按自己的密钥来源实现 `ISecretStore`。

## 失败语义与错误码

两个契约的失败都是带错误码的 `Result`，常量在 `ConfigurationErrors`，消息键在 `ConfigurationMessages`：

| 错误码 | 常量 | 含义 |
| --- | --- | --- |
| `CONFIGURATION_NOTFOUND_001` | `NamespaceNotFound` | 远程命名空间不存在 |
| `CONFIGURATION_UNAVAILABLE_001` | `RemoteUnavailable` | 配置中心不可达或超时 |
| `CONFIGURATION_VALIDATION_001` | `DocumentInvalid` | 文档格式不对（解析失败、重复的键、空的键） |
| `CONFIGURATION_NOTFOUND_002` | `SecretNotFound` | 密钥不存在 |
| `CONFIGURATION_DENIED_001` | `SecretDenied` | 无权读取该密钥 |
| `CONFIGURATION_UNAVAILABLE_002` | `SecretsUnavailable` | 密钥库不可达、超时或返回的条数不对 |

首次加载失败且不可选时，`FrameworkException` 的错误码就是上表里对应的码；轮询与重读的失败只经 `OnError` 报告。选项值不合法、密钥名或命名空间为空属于编程错误，构造时抛出 `ArgumentException`。错误码的完整说明见 [Configuration.Abstractions](/packages/configuration-abstractions#行为与限制)。

## 选项打印时遮蔽凭据

框架的选项与携带凭据的记录在 `ToString()` 里把凭据打印成 `***`（`Redaction.Mask`），值为 `null` 时打印为空：看得出有没有配置，看不到值。访问密钥 ID（S3 的 `AccessKey`）是访问密钥的一半，同样遮蔽；与口令同在一个记录里的登录用户名（Redis、RabbitMQ、Nacos 的 `UserName` 与 S3 的 `ProxyUserName`）是登录凭据的另一半，也遮蔽；端点与令牌文件路径照常打印，排查连接问题要用到它们。连接串整串遮蔽。字典与列表照记录的缺省只打印类型名，不展开内容。

| 记录 | 遮蔽的成员 |
| --- | --- |
| `RedisCachingOptions` | `Configuration`（连接字符串）、`UserName`、`Password` |
| `RedisMessagingOptions` | `Configuration`（连接字符串）、`UserName`、`Password` |
| `RabbitMQMessagingOptions` | `Configuration`（AMQP URI）、`UserName`、`Password` |
| `NacosOptions` | `UserName`、`Password` |
| `S3ObjectStorageOptions` | `AccessKey`、`SecretKey`、`SessionToken`、`ProxyUserName`、`ProxyPassword` |
| `AIProviderOptions` | `ApiKey` |
| `KubernetesSchedulingOptions` | `Token` |
| `JwtOptions` | `Secret` |
| `HostedBlobUrlOptions` | `Secret`（总是打印 `***`） |
| `PrincipalRecord`（`Security.InMemory`） | `ApiKey` |
| `TenantShard` | `ConnectionString` |
| `BindingValue` | `Value`（绑定的主值） |

不走 `PrintMembers` 的另有三处：`SecretValue.ToString()` 固定打印 `***`；数据源定义 `DataSourceDefinition.ToString()` 只打印名字与数据库类型，不含连接串；驱动异常的消息进错误与健康详情之前，经 Persistence.Abstractions 的 `ConnectionStrings.Redact` / `Describe` 把整串连接串与口令类键（键名含 `password`、`pwd`、`secret`、`token`、`key`）的值换成 `***`，主机名、端口、库名与用户名保留，见 [Persistence.Abstractions](/packages/persistence-abstractions#连接、运行时数据源与库结构)。

应用自己的选项若是记录且带凭据，同样手写 `PrintMembers` 并用 `Redaction.Redact`：

```csharp
public sealed record PaymentOptions
{
    public required Uri Endpoint { get; init; }

    public string? ApiKey { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        // 凭据只打印遮蔽文本，null 仍打印为空
        builder.Append("Endpoint = ").Append(Endpoint)
            .Append(", ApiKey = ").Append(Redaction.Redact(ApiKey));
        return true;
    }
}
```

::: warning 进入 IConfiguration 的密钥是明文
遮蔽只作用于 `SecretValue` 对象与上表记录的 `ToString()`。映射进配置之后，`configuration["XiHan:Bindings:db:value"]` 返回的是原始字符串；不要把整个配置节序列化进日志或诊断端点。
:::

## 进阶与大型项目

### 多环境

同一个应用在开发、测试、生产读不同的文档，最省事的是每个环境一个 Nacos 命名空间：把 `XiHan:Configuration:Nacos:Tenant` 写进各环境的 `appsettings.{环境}.json` 或部署时的环境变量，Data ID 与代码保持不变。分组（`Group`）适合在同一命名空间里区分应用或业务线。不要用 Data ID 后缀区分环境：那样代码里要按环境拼命名空间，容易读错。

### 拆分多份文档

一个服务可以挂多份文档，每份一个配置源、一个前缀：

```csharp
var nacos = NacosOptions.FromConfiguration(builder.Configuration);
// 公共开关在前，服务自己的文档在后：同一个键后加入的源优先
builder.Configuration
    .AddXiHanNacos(nacos, new RemoteConfigurationOptions("shared-switches") { Prefix = "Switches" })
    .AddXiHanNacos(nacos, new RemoteConfigurationOptions("orders") { Prefix = "Orders" });
```

每个配置源各自轮询、各自建客户端。文档多了以后，宁可按变更频率与负责人拆分，也不要把所有服务的配置堆进一份大文档：一份文档的任何改动都会让读它的服务整体重载。

### 配置源的先后

`builder.Configuration.AddXiHanNacos(...)` 把源加在末尾，优先级高于 `appsettings`、环境变量与命令行：远端写了的键，环境变量盖不住。要让运维临时用环境变量覆盖远端的值，在加完远程源之后再加一次环境变量源：

```csharp
builder.Configuration.AddXiHanNacos(nacos, new RemoteConfigurationOptions("orders") { Prefix = "Orders" });
builder.Configuration.AddEnvironmentVariables();
```

完整的优先级见[配置源的优先级](/configuration/config-directory#配置源的优先级)。

### 配置中心的可用性

- `ServerAddresses` 写集群里的多个地址（逗号或分号分隔），客户端按序尝试。
- 首次加载缺省是必需的。能接受「配置中心挂了就用 `appsettings` 里的缺省值」的服务，把 `Optional` 设为 `true`，并保证缺省值可用；轮询会在配置中心恢复后装入文档。
- `OnError` 是配置构建阶段唯一的报告渠道，至少写到标准错误输出，让容器日志看得到。
- `LoadTimeout` 决定配置中心不可达时启动最多卡多久，Kubernetes 的启动探针要留出这段时间。

### 密钥与 Kubernetes

Kubernetes 的 Secret 有几种用法，按需要的能力选：

| 用法 | 适合 | 轮换 |
| --- | --- | --- |
| 环境变量（`secretKeyRef`） | 少量、很少变的值 | 要重启 Pod |
| 挂成[资源绑定](/configuration/bindings)目录 | 数据库、消息队列这类框架读取的连接 | 框架在启动时读取，要重启 |
| 挂成文件 + 自己的 `ISecretStore`（如下文的 `DirectorySecretStore`） | 应用自己读取、要不重启就换的值 | kubelet 更新挂载的文件，`RefreshInterval` 读到新值 |

注意 `RefreshInterval` 只让应用自己经 `IOptionsMonitor<T>` 读取的值跟着变；`XiHan:Bindings:*` 与其他 `XiHan:*` 选项在 `AddXiHan` 时读取一次，轮换这类凭据要滚动重启。凭据也不要写进配置中心的文档：配置中心的读权限通常比密钥库宽得多。

## 扩展与二次开发

两个契约都很小，接一个新的配置中心或密钥库只要实现一个方法。写 Provider 的通用要点见[写一个 Provider](/extending/provider)。

### 接自己的配置中心

下面的客户端从一个 HTTP 服务取 JSON，用 ETag 作版本，未变化时服务端答 304。JSON 自己展平：`null` 要原样保留为 `null`（一致性套件会核对），键重复或为空时整份文档不合法：

```csharp
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Configuration.Abstractions;
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Primitives;

public sealed class HttpJsonConfigurationClient(HttpClient http, Uri baseAddress) : IRemoteConfigurationClient
{
    public async ValueTask<Result<Maybe<ConfigurationDocument>>> FetchAsync(string namespaceName, string? knownVersion, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseAddress, Uri.EscapeDataString(namespaceName) + ".json"));
            if (knownVersion is not null)
            {
                request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(knownVersion));
            }

            using var response = await http.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return Result.Success(Maybe.None<ConfigurationDocument>());
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return Error.NotFound(ConfigurationErrors.NamespaceNotFound, ConfigurationMessages.NamespaceNotFound, MessageArguments.Of(("namespace", namespaceName)));
            }

            if (!response.IsSuccessStatusCode || response.Headers.ETag is not { } etag)
            {
                return Error.Unavailable(ConfigurationErrors.RemoteUnavailable, ConfigurationMessages.RemoteUnavailable, MessageArguments.Of(("namespace", namespaceName), ("reason", $"status {(int)response.StatusCode}")));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Invalid(namespaceName, "the root is not an object");
            }

            if (!TryFlatten(json.RootElement, null, values, out var problem))
            {
                return Invalid(namespaceName, problem);
            }

            return Result.Success(Maybe.Some(new ConfigurationDocument(etag.Tag, values)));
        }
        catch (JsonException exception)
        {
            return Invalid(namespaceName, exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 契约：收到取消返回无值而不是抛出
            return Result.Success(Maybe.None<ConfigurationDocument>());
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            return Error.Unavailable(ConfigurationErrors.RemoteUnavailable, ConfigurationMessages.RemoteUnavailable, MessageArguments.Of(("namespace", namespaceName), ("reason", exception.Message)));
        }
    }

    // 展平成 A:B:C：null 原样保留为 null，键不分大小写，重复或为空即整份不合法
    private static bool TryFlatten(JsonElement element, string? path, Dictionary<string, string?> values, out string problem)
    {
        problem = string.Empty;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var key = path is null ? property.Name : ConfigurationPath.Combine(path, property.Name);
                    if (!TryFlatten(property.Value, key, values, out problem))
                    {
                        return false;
                    }
                }

                return true;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (!TryFlatten(item, ConfigurationPath.Combine(path!, (index++).ToString(CultureInfo.InvariantCulture)), values, out problem))
                    {
                        return false;
                    }
                }

                return true;
            default:
                var value = element.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => element.GetString(),
                    _ => element.GetRawText(),
                };
                if (string.IsNullOrEmpty(path) || !values.TryAdd(path, value))
                {
                    problem = $"empty or duplicate key '{path}'";
                    return false;
                }

                return true;
        }
    }

    private static Error Invalid(string namespaceName, string reason)
        => Error.Validation(ConfigurationErrors.DocumentInvalid, ConfigurationMessages.DocumentInvalid, MessageArguments.Of(("namespace", namespaceName), ("format", "Json"), ("reason", reason)));
}
```

接进配置时，这个客户端由调用方持有：

```csharp
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
builder.Configuration.AddXiHanRemoteConfiguration(
    new HttpJsonConfigurationClient(http, new Uri("https://config.example.com/apps/orders/")),
    new RemoteConfigurationOptions("production") { Prefix = "Orders", Optional = true });
```

写客户端时守住这几条：每次内容变化版本都不同；`knownVersion` 未变化时返回无值（可以阻塞到变化或自己的窗口到期）；收到取消返回无值而不是抛出；可恢复的失败返回带错误码的 `Result`；键不区分大小写、不能重复，`ConfigurationDocument` 的构造会拒绝重复与空的键。

### 接自己的密钥库

下面的实现从一个目录读文件，每个密钥一个文件，适合容器平台把 Secret 挂成文件的场景：

```csharp
using XiHan.Framework.Configuration.Abstractions;
using XiHan.Framework.Configuration.Abstractions.Secrets;
using XiHan.Framework.Primitives;

public sealed class DirectorySecretStore(string root) : ISecretStore
{
    public async ValueTask<IReadOnlyList<Result<SecretValue>>> GetAsync(IReadOnlyList<SecretName> names, CancellationToken cancellationToken)
    {
        var results = new List<Result<SecretValue>>(names.Count);
        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // SecretName 的文法已排除 ".." 与开头的 "/"，拼出的路径不会跳出根目录
            var path = Path.Combine(root, name.Value);
            Result<SecretValue> result;
            try
            {
                result = File.Exists(path)
                    ? new SecretValue((await File.ReadAllTextAsync(path, cancellationToken)).Trim())
                    : Error.NotFound(ConfigurationErrors.SecretNotFound, ConfigurationMessages.SecretNotFound, MessageArguments.Of(("name", name.Value)));
            }
            catch (IOException exception)
            {
                result = Error.Unavailable(ConfigurationErrors.SecretsUnavailable, ConfigurationMessages.SecretsUnavailable, MessageArguments.Of(("reason", exception.Message)));
            }

            results.Add(result);
        }

        return results;
    }
}
```

### 用一致性套件验证

`XiHan.Framework.Configuration.Conformance` 提供 `RemoteConfigurationClientConformance` 与 `SecretStoreConformance` 两个测试基类，测试项目继承它们并给出夹具，就能用框架的同一组用例验证上面这些约定。夹具的写法见 [Configuration.Abstractions](/packages/configuration-abstractions) 与 [一致性套件](/packages/conformance)。自己实现的 Provider 返回的错误要按调用方语言翻译时，在容器里注册 `ConfigurationMessages.Catalog`。

## 常见问题

### 在配置中心改了 XiHan 下的键，为什么不生效

框架在 `AddXiHan` 里一次读完 `XiHan:*` 选项并登记成单例，远端改了值，配置树虽然重载了，框架已读取的选项不会跟着变，重启后生效。配置中心里放应用自己经 `IOptionsMonitor<T>` 读取的值。

### 环境变量为什么盖不住配置中心的值

远程配置源是在 `CreateBuilder` 之后加的，排在环境变量与命令行之后，优先级更高。需要环境变量最后说了算时，见[配置源的先后](#配置源的先后)。

### 配置中心挂了，应用还能启动吗

缺省不能：首次加载失败让启动失败。把 `Optional` 设为 `true` 后，该源为空、应用用其他源里的值启动，轮询在配置中心恢复后装入文档。已经运行的应用不受影响：轮询失败保留最后一份成功的数据。

### 密钥能不经配置直接在代码里取吗

能。把自己的 `ISecretStore` 注册成单例，用 `store.GetAsync(name, ct)` 取 `Result<SecretValue>`：

```csharp
var secret = await store.GetAsync(new SecretName("orders/api-key"), cancellationToken);
// 插值或日志里 value 显示为 "***"，真正的值只从 Value 取
var apiKey = secret.TryGetValue(out var value) ? value.Value : null;
```

### 轮换了数据库口令，连接还在用旧的

密钥源重读后 `IConfiguration` 里已是新值，但框架读取的绑定与选项在启动时就定了。框架管理的连接要滚动重启才换口令；轮换期间让新旧口令同时有效，等全部实例重启完再停用旧口令。

## 延伸阅读

- [Configuration.Abstractions](/packages/configuration-abstractions)：两个契约、两个配置源与一致性套件
- [Configuration.Nacos](/packages/configuration-nacos)：Nacos Provider 的连接选项、探测、长轮询与登录细节
- [配置模型与选项](/configuration/options)：框架怎样读取配置、选项何时生效
- [资源绑定](/configuration/bindings)：连接串与凭据的另一条注入途径
- [Primitives](/packages/primitives)：`Result`、`Error` 与 `Redaction`
- [ASP.NET Core 中的配置](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/configuration/)
- [Kubernetes Secret](https://kubernetes.io/zh-cn/docs/concepts/configuration/secret/)
- [Nacos 文档](https://nacos.io/docs/latest/quickstart/quick-start/)
