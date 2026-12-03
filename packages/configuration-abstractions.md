来源：https://framework.docs.xihanfun.com/packages/configuration-abstractions

# XiHan.Framework.Configuration.Abstractions

配置子系统的抽象包：定义远程配置客户端 `IRemoteConfigurationClient` 与密钥库 `ISecretStore` 两个 Provider 契约，以及把它们接进 `IConfigurationBuilder` 的配置源。读完你能判断要不要引用它、怎样把一个配置中心或密钥库接进 `IConfiguration`，以及怎样用一致性套件验证自己的实现。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Configuration.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `configuration.remote@1` 与 `configuration.secrets@1`，本包不提供实现 |
| 特性入口 | 无（配置源加在 `builder.Configuration` 上） |
| 配置节 | 无（Provider 的配置节在各自包里，如 `XiHan:Configuration:Nacos`） |
| 依赖 | `XiHan.Framework.Primitives`、`XiHan.Framework.Localization.Abstractions`；`Microsoft.Extensions.Configuration.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable |

## 概念

框架不另造配置模型，默认的配置来源就是 .NET 原生的文件、环境变量与命令行，所以配置子系统没有默认实现包。本包只补两类 .NET 没有统一契约的来源：

- 远程配置（`configuration.remote@1`）：按命名空间取整份带版本的文档，键已展平成 `A:B:C`。`AddXiHanRemoteConfiguration` 构建配置时同步加载一次，之后按周期带已知版本轮询，版本变化时整体替换并触发重载令牌，失败保留最后一份成功的数据。
- 密钥（`configuration.secrets@1`）：按名字批量读取，只读，逐项返回结果；`SecretValue.ToString()` 固定返回遮蔽文本。`AddXiHanSecrets` 把密钥映射到配置键，构建时一次批量读取，可周期重读。

> 图：两个 Provider 契约各配一个配置源，实现经它们并入 IConfiguration，并用一致性套件验证

两个契约都刻意做得很小：一个方法、返回 `Result`。这样接一家新的配置中心或密钥库只要写一个类，换一家也不用改读配置的代码。代价是只能表达「整份文档」与「按名字读值」：配置中心的灰度发布、密钥的写入与轮换这类管理能力不在契约里，交给各自的运维工具。

### 怎么选

| 场景 | 用什么 |
| --- | --- |
| 只用文件、环境变量与命令行 | 不需要本包，见[配置模型与选项](/configuration/options) |
| 用 Nacos 做配置中心 | 装 [Configuration.Nacos](/packages/configuration-nacos)，它实现 `IRemoteConfigurationClient`，本包随之引入 |
| 接其他配置中心（Apollo、Consul 等） | 引用本包，实现 `IRemoteConfigurationClient` |
| 从密钥库（Vault、Key Vault 等）或挂载的 Secret 文件取凭据 | 引用本包，实现 `ISecretStore`；框架没有提供密钥库 Provider |
| 部署平台用 Service Binding 注入连接 | 不需要本包，见[资源绑定](/configuration/bindings) |

## 快速开始

### 安装

```bash
dotnet add package XiHan.Framework.Configuration.Abstractions
```

用 Nacos 时装 `XiHan.Framework.Configuration.Nacos` 即可，本包随之引入；`Profiles.Full` 也引用了本包。

### 接入配置

把远程配置挂到 `Orders` 节下，并把一个密钥映射成数据库绑定的主值。Nacos 客户端可以换成任何 `IRemoteConfigurationClient` 实现；`DirectorySecretStore` 是应用自己的 `ISecretStore`，完整实现见[接自己的密钥库](/configuration/remote#接自己的密钥库)：

```csharp
using XiHan.Framework.Configuration.Abstractions;
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Configuration.Abstractions.Secrets;
using XiHan.Framework.Configuration.Nacos;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Profiles.Standard;

var builder = WebApplication.CreateBuilder(args);
var nacosOptions = NacosOptions.FromConfiguration(builder.Configuration);
var vault = new DirectorySecretStore("/run/secrets");

// 配置源要在 AddXiHan 之前加入：框架在 AddXiHan 里读取各包选项与绑定
builder.Configuration
    // 工厂重载：客户端归配置源，随配置根释放
    .AddXiHanRemoteConfiguration(
        () => NacosConfigurationClient.Create(nacosOptions),
        new RemoteConfigurationOptions("orders") { Prefix = "Orders", PollInterval = TimeSpan.FromSeconds(15) })
    .AddXiHanSecrets(vault, new SecretsConfigurationOptions(new Dictionary<string, SecretName>
    {
        ["XiHan:Bindings:db:value"] = new SecretName("orders/db-connection"),
    }));

// 自己实现的 Provider 返回的错误要按调用方语言翻译时，注册本包的消息目录
builder.Services.AddMessageCatalog(ConfigurationMessages.Catalog);
builder.AddXiHan(xihan => xihan.UseStandardProfile());

var app = builder.Build();
app.UseXiHan();
app.Run();
```

`SecretName` 只有显式转换，没有隐式转换：字典里要写 `new SecretName("…")` 或 `(SecretName)"…"`。

单条读取密钥用扩展方法，失败时 `Error.Code` 是[行为与限制](#行为与限制)里的错误码：

```csharp
var secret = await vault.GetAsync(new SecretName("orders/api-key"), cancellationToken);
if (secret.TryGetValue(out var value))
{
    // 插值或日志里 value 显示为 "***"，真正的值只从 Value 取
    var apiKey = value.Value;
}
```

## 配置

本包没有配置节，两个配置源的选项在代码里构造。两者都是不可变记录，用对象初始化器设置。

`RemoteConfigurationOptions`：

| 属性 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Namespace` | `string` | 构造参数 | 远程命名空间；不能为空白或含孤立的代理项 |
| `Prefix` | `string?` | `null` | 把文档挂到的配置节，为空时挂在根 |
| `PollInterval` | `TimeSpan?` | 30 秒 | 轮询周期，`null` 关闭，必须为正 |
| `Clock` | `TimeProvider` | 系统时钟 | 轮询计时用的时钟，不能为空；测试换成可推进的时钟 |
| `LoadTimeout` | `TimeSpan` | 10 秒 | 首次加载的超时，必须为正 |
| `Optional` | `bool` | `false` | 首次加载失败时继续（该源为空，照常轮询）还是抛出 |
| `OnError` | `Action<Error>?` | `null` | 加载或轮询失败的回调，配置在日志之前构建，这是唯一的报告渠道；回调抛出的异常被丢弃 |

`SecretsConfigurationOptions`：

| 属性 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Mappings` | `IReadOnlyDictionary<string, SecretName>` | 构造参数 | 配置键 → 密钥名；至少一项，配置键不能为空且不区分大小写地不重复，密钥名不能是 `default`；构造时复制成只读副本 |
| `LoadTimeout` | `TimeSpan` | 10 秒 | 首次读取的超时，必须为正 |
| `RefreshInterval` | `TimeSpan?` | `null` | 周期重读的间隔，`null` 不重读，必须为正 |
| `Clock` | `TimeProvider` | 系统时钟 | 重读计时用的时钟，不能为空；测试换成可推进的时钟 |
| `Optional` | `bool` | `false` | 首次读取缺失或失败的项跳过还是抛出；整体失败时该源为空，照常重读 |
| `OnError` | `Action<Error>?` | `null` | 每个失败的项回调一次，整体失败回调一次；回调抛出的异常被丢弃 |

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `Remote.IRemoteConfigurationClient` | `FetchAsync(namespaceName, knownVersion, cancellationToken)` → `Result<Maybe<ConfigurationDocument>>`；`knownVersion` 为空总是返回文档，非空且未变化返回无值，可长轮询，收到取消返回无值 |
| `Remote.ConfigurationDocument` | 版本（ETag、修订号或内容哈希，非空）与展平的键值；键不能为空，不区分大小写地不重复，构造时复制成只读副本；`Empty(version)` 建空文档 |
| `Remote.RemoteConfigurationOptions` | 远程配置源的选项 |
| `Remote.RemoteConfigurationBuilderExtensions` | `AddXiHanRemoteConfiguration(client, options)`：客户端由调用方持有，配置根释放时不释放它；`AddXiHanRemoteConfiguration(clientFactory, options)`：每次构建 Provider 按工厂新建一个客户端，随 Provider 释放 |
| `Remote.RemoteConfigurationSource` | 传入现成客户端时对应的 `IConfigurationSource` |
| `Secrets.ISecretStore` | `GetAsync(names, cancellationToken)` 批量返回逐项结果 `Result<SecretValue>` 的列表，与入参同序、等长 |
| `Secrets.SecretName` | 密钥名，`^[A-Za-z0-9][A-Za-z0-9._/-]{0,255}$`，不含 `..`、`//`，不以 `/` 结尾，大小写敏感；构造函数或从 `string` 显式转换创建，`IsValid` 先行判断 |
| `Secrets.SecretValue` | 值与可选版本；`ToString()` 返回 `Redacted`（`***`） |
| `Secrets.SecretStoreExtensions` | 单条读取 `GetAsync(store, name, cancellationToken)`，转调批量方法 |
| `Secrets.SecretsConfigurationOptions` / `SecretsConfigurationBuilderExtensions` / `SecretsConfigurationSource` | 密钥配置源的选项、`AddXiHanSecrets(store, options)` 与配置源 |
| `ConfigurationCapabilities` | 能力 ID 常量 `Remote`、`Secrets` 与接口版本 `Version` |
| `ConfigurationErrors` | 错误码常量 |
| `ConfigurationMessages` | 消息键常量与本包的消息目录 `Catalog` |

## 行为与限制

- 首次加载走同步的 `IConfigurationProvider.Load`：取值在线程池上执行并等待 `LoadTimeout`。超时（客户端抛出取消，或按契约在取消时返回无值）与客户端 / 密钥库抛出的异常都归为 `CONFIGURATION_UNAVAILABLE_001`（远程配置）或 `CONFIGURATION_UNAVAILABLE_002`（密钥），原因分别是 `load timeout` 与异常消息。
- 远程配置首次加载失败时先回调 `OnError`；`Optional = false` 时随后抛出 `FrameworkException`，错误码是失败结果的码，客户端抛出的异常是它的内部异常；`Optional = true` 时该源为空，照常按 `PollInterval` 轮询，第一次成功即装入。轮询中客户端返回失败或抛出异常，都只回调 `OnError`，保留最后一份成功的数据。
- 拿到的文档版本与当前相同时不替换；版本不同但键值完全相同时替换数据、不触发重载令牌。
- 密钥首次读取中任一项失败且 `Optional = false` 时抛出 `FrameworkException`，消息里列出失败的配置键。整体失败（超时、密钥库抛出、返回的条数与请求不一致）回调一次 `CONFIGURATION_UNAVAILABLE_002`，`Optional = false` 时随后抛出，为 `true` 时该源为空。不论首次成败，`RefreshInterval` 非空时都重读：失败的项保留旧值，整体失败保留全部旧值并回调。
- `OnError` 自己抛出的异常被丢弃：不改变首次加载按 `Optional` 得出的结果，也不终止轮询或重读。
- 两个配置源的数据整体替换，替换时先换上新令牌再取消旧令牌；子键的枚举顺序与 `Microsoft.Extensions.Configuration` 一致（数字段按数值、其余按忽略大小写的序数）。键不区分大小写。
- 遮蔽只作用于 `SecretValue`：映射进 `IConfiguration` 的值是原始字符串。
- 配置源随配置根释放：释放时停止轮询与重读。工厂重载创建的客户端在轮询停止之后一并释放（实现 `IDisposable` 时）；每次构建 Provider 各建一个，同一构建器构建多次、`ConfigurationManager` 改动属性或源而重建全部 Provider 时，不会有 Provider 拿到别人已释放的客户端。传入现成客户端的重载不释放它。

| 错误码 | 常量 | 含义 |
| --- | --- | --- |
| `CONFIGURATION_NOTFOUND_001` | `NamespaceNotFound` | 远程配置的命名空间不存在 |
| `CONFIGURATION_NOTFOUND_002` | `SecretNotFound` | 密钥不存在 |
| `CONFIGURATION_UNAVAILABLE_001` | `RemoteUnavailable` | 远程配置不可达或超时 |
| `CONFIGURATION_UNAVAILABLE_002` | `SecretsUnavailable` | 密钥库不可达、超时或返回的条数不对 |
| `CONFIGURATION_DENIED_001` | `SecretDenied` | 没有读取该密钥的权限 |
| `CONFIGURATION_VALIDATION_001` | `DocumentInvalid` | 远程文档不是声明的格式 |

选项值越界、密钥名不合法、命名空间为空属于编程错误，构造时抛出 `ArgumentException` 或 `ArgumentOutOfRangeException`。

## 进阶与大型项目

- **文档的粒度**：远程文档是整体替换的，一份文档的任何改动都让读它的服务整体重载。按变更频率与负责人拆成多份文档，每份一个配置源、一个 `Prefix`。
- **源的先后**：同一个键，后加入的源优先。公共文档先加、服务自己的文档后加；需要环境变量最后说了算时，在远程源之后再加一次环境变量源，见[配置源的先后](/configuration/remote#配置源的先后)。
- **框架选项不热更新**：`XiHan:*` 选项在 `AddXiHan` 里一次读完，远程源与密钥源对它们只在启动时生效；运行中调整的值放在应用自己经 `IOptionsMonitor<T>` 读取的节里。
- **测试轮询**：`Clock` 换成可推进的 `TimeProvider`（如 .NET 的 `FakeTimeProvider`），用例推进时间触发轮询与重读，不必等真实时间。
- **启动时长**：配置中心或密钥库不可达时，启动最多卡 `LoadTimeout`；Kubernetes 的启动探针要留出这段时间。

## 扩展与二次开发

写 Provider 的通用要点见[写一个 Provider](/extending/provider)。本包的两个契约各有要守的语义：

| 契约 | 必须守住的约定 |
| --- | --- |
| `IRemoteConfigurationClient` | 每次内容变化版本都不同；`knownVersion` 为空总是返回文档，非空且未变化返回无值（可以阻塞到变化或自己的窗口到期）；收到取消返回无值而不是抛出；命名空间不存在返回 `NamespaceNotFound`，不可达返回 `RemoteUnavailable` |
| `ISecretStore` | 批量读取，结果与入参同序、等长，重复项各自作答，空集合返回空；不存在、无权限、不可达逐项返回对应错误码；只读 |

一个从 HTTP 服务取 JSON、用 ETag 作版本的客户端完整示例见[接自己的配置中心](/configuration/remote#接自己的配置中心)。

### 一致性套件

`XiHan.Framework.Configuration.Conformance` 提供两个 xUnit v3 测试基类，测试项目继承它们并给出夹具：

| 基类 | 夹具 | 用例 |
| --- | --- | --- |
| `RemoteConfigurationClientConformance` | `RemoteConfigurationFixture`：`Client`（被测客户端）与 `PublishAsync(namespaceName, values, ct)`（向远端创建或整体替换文档） | 发布后取到整份文档（含嵌套键，值为 `null` 的键原样保留）与非空版本，以该版本再取得到无值；再次发布后带着第一次拿到的版本取值，得到新文档与不同的版本；不存在的命名空间返回 `NOTFOUND` |
| `SecretStoreConformance` | `SecretStoreFixture`：`Store`（被测密钥库）与 `PutAsync(name, value, ct)`（创建或覆盖一个密钥） | 批量读取逐项返回且顺序一致、缺失的项是 `NOTFOUND`；覆盖后读到新值 |

`RemoteConfigurationClientConformance.UnchangedWait` 是未变化的取值允许阻塞的时间，缺省 3 秒，长轮询的实现可以调大。

```bash
dotnet add package XiHan.Framework.Configuration.Conformance
```

::: code-group

```csharp [密钥库]
using XiHan.Framework.Configuration.Abstractions.Secrets;
using XiHan.Framework.Configuration.Conformance.Secrets;

public sealed class DirectorySecretStoreConformanceTests : SecretStoreConformance
{
    protected override Task<SecretStoreFixture> CreateFixtureAsync() => Task.FromResult<SecretStoreFixture>(new Fixture());

    private sealed class Fixture : SecretStoreFixture
    {
        private readonly string _root = Directory.CreateTempSubdirectory().FullName;

        public override ISecretStore Store => new DirectorySecretStore(_root);

        // 套件经它写入密钥，再从 Store 读回比对
        public override async Task PutAsync(SecretName name, string value, CancellationToken cancellationToken)
        {
            var path = Path.Combine(_root, name.Value);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, value, cancellationToken);
        }
    }
}
```

```csharp [配置中心客户端]
using System.Net.Http.Json;
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Configuration.Conformance.Remote;

public sealed class HttpJsonConfigurationConformanceTests : RemoteConfigurationClientConformance
{
    // 长轮询实现可以把允许阻塞的时间调大
    protected override TimeSpan UnchangedWait => TimeSpan.FromSeconds(5);

    protected override Task<RemoteConfigurationFixture> CreateFixtureAsync() => Task.FromResult<RemoteConfigurationFixture>(new Fixture());

    private sealed class Fixture : RemoteConfigurationFixture
    {
        // 测试环境里的配置服务
        private static readonly Uri _server = new("http://localhost:8080/");
        private readonly HttpClient _http = new() { BaseAddress = _server };

        public override IRemoteConfigurationClient Client => new HttpJsonConfigurationClient(_http, new Uri(_server, "apps/orders/"));

        // 经配置服务的管理接口整体替换文档
        public override async Task PublishAsync(string namespaceName, IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken)
        {
            using var response = await _http.PutAsJsonAsync($"admin/apps/orders/{Uri.EscapeDataString(namespaceName)}.json", values, cancellationToken);
            response.EnsureSuccessStatusCode();
        }
    }
}
```

:::

各子系统一致性套件的总览见[一致性套件](/packages/conformance)。

## 常见问题

### 用 Nacos 还要单独装本包吗

不用。`Configuration.Nacos` 引用了本包，`AddXiHanRemoteConfiguration`、`RemoteConfigurationOptions` 这些类型随之可用。

### 为什么没有 Vault、Key Vault 的 Provider

密钥库的接入方式与认证机制因平台而异（令牌、托管身份、Sidecar 注入），框架只定义契约与一致性套件。应用按自己的平台实现 `ISecretStore`，通常只是对平台 SDK 的一层批量包装。

### 远端改了内容，配置却没有重载

先看客户端给出的版本有没有变：版本相同时配置源不替换数据。用内容哈希或服务端修订号作版本，别用固定值或只在部分改动时才变的字段。其次确认 `PollInterval` 不是 `null`，以及改的是不是 `XiHan:*` 下的框架选项（它们只在启动时读取）。

### 字典里直接写字符串为什么编译不过

`SecretName` 只定义了从 `string` 的显式转换，`["XiHan:Bindings:db:value"] = "orders/db-connection"` 不能隐式转换。写成 `new SecretName("orders/db-connection")`；密钥名不合法时构造即抛 `ArgumentException`，问题在启动时暴露。

## 延伸阅读

- [远程配置与密钥](/configuration/remote)：两个配置源的完整用法、Nacos 接入与凭据遮蔽
- [Configuration.Nacos](/packages/configuration-nacos)：框架自带的远程配置 Provider
- [配置模型与选项](/configuration/options)：框架怎样读取配置
- [一致性套件](/packages/conformance)
- [渐进式采用](/concepts/progressive)：按需引用包，不用的能力不装
- [.NET 中的配置](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/configuration)
