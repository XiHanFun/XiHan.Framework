来源：https://framework.docs.xihanfun.com/configuration/options

# 配置模型与选项

这一页讲应用与框架怎样读配置：框架沿用 .NET 的哪套配置模型、一个值该放进哪种来源、框架的 `XiHan:<领域>` 配置节何时被读取、应用自己的选项怎样绑定与校验，以及框架全部配置键的类型、缺省值与取值规则。读完你能给应用加一组带校验的选项，也能查到任何一个框架配置键该怎么写。前置知识是[装配入口](/startup/bootstrap)：你需要知道 `AddXiHan` 在什么时候执行。

## 概念

### 配置模型

一个应用总有些值不能写死在代码里：端口、连接地址、超时、容量上限、功能开关。它们在开发机、测试环境和生产集群里各不相同，还要能不改代码就调整。.NET 自带的 `Microsoft.Extensions.Configuration` 已经把文件、环境变量、命令行这些来源合成一棵键值树；框架再造一套，应用就得学两套写法、维护两份来源。

所以 XiHan.Framework 不另造配置模型，应用与框架读的是同一个 `IConfiguration`。框架只约定两件事：自己的配置节一律挂在 `XiHan:<领域>` 下；各包的选项按键显式读取、不经反射绑定，因而在 Native AOT 下照常工作。应用自己的选项照旧用 `IOptions<T>` 一族（它们经依赖注入取得，见[依赖注入与控制反转](/concepts/dependency-injection)）。

| 概念 | 说明 |
| --- | --- |
| `IConfiguration` | .NET 的配置树：多个配置源叠在一起，同名键后加入的覆盖先加入的 |
| 配置节 | 树上的一个子树，层级以 `:` 分隔，例如 `XiHan:Kernel` |
| 框架选项 | 各包里带 `ConfigurationSection` 常量的类型（`KernelOptions`、`NacosOptions` 等），由静态方法 `FromConfiguration` 逐键读取 |
| 应用选项 | 应用自己的类或 record，用 `IOptions<T>`、`IOptionsMonitor<T>`、`IOptionsSnapshot<T>` 绑定 |
| 配置源扩展 | `Configuration.Abstractions` 定义远程配置客户端与密钥库两个契约，以及把它们接进 `IConfigurationBuilder` 的配置源，见[远程配置与密钥](/configuration/remote) |

框架没有「默认配置包」：不装任何配置相关的包，`appsettings.json`、环境变量与命令行就是全部来源。需要挂载目录、配置中心或密钥库时再逐个加上，这是[渐进式](/concepts/progressive)的一个例子。

### 值该放在哪里

同一个值可以写进好几种来源，选哪一种看两件事：改了以后要不要重新发版或重启，以及它是不是凭据。

> 图：同一个值放在哪里：看它改了以后要不要发版或重启，以及它是不是凭据

几条建议：

- 缺省值与「随代码一起变」的设置写 `appsettings.json`；按环境区分的写 `appsettings.{环境}.json`。
- 部署时才知道、要随时调整的整份配置做成 ConfigMap 挂到 `XIHAN_CONFIG_PATH`，见[配置目录与热更新](/configuration/config-directory)。
- 多个服务共享、要集中管理与审计的配置放配置中心，见[远程配置与密钥](/configuration/remote)。
- 数据库、缓存、消息代理的地址与凭据走[资源绑定](/configuration/bindings)，口令与令牌放密钥库或平台的 Secret，任何时候都不进镜像与 ConfigMap。

### 框架选项的读取时机

框架选项与应用选项从同一棵树上读，但读的时机不同。

> 图：同一棵配置树两条读取路径：框架选项在装配时读成单例，应用选项经 IOptionsMonitor 跟随重载

`AddXiHan` 在调用时就求解能力图谱、解析资源绑定、装配全部特性。这一刻内核读 `XiHan:Kernel`、`XiHan:Hosting`、`XiHan:Providers`、`XiHan:Bindings`、`XiHan:Security:Outbound` 与 `XiHan:Kernel:Banner`（`UseBuiltInMiddleware` 为真时还有 `XiHan:Kernel:Resilience`），每个特性在自己的 `Configure` 里读自己的配置节，读到的值登记为单例。所以：

- `AddXiHan` 返回之后再改 `XiHan:*` 下的键，要重启才对框架生效，不论这个键来自文件、挂载目录还是配置中心。
- 远程配置、密钥这类配置源必须在 `AddXiHan` 之前加入 `builder.Configuration`，否则框架的选项与绑定读不到它们。

两处例外：命名存储实例的定义在首次取用时才从 `XiHan:ObjectStorage:Stores:<name>` 读取（见[分片、预签名与命名实例](/object-storage/advanced)）；下发给进程外与 Wasm 插件的绑定在每次配置插件时重新解析（见[资源绑定](/configuration/bindings#下发给插件的绑定)）。

### 配置节命名

框架的配置节一律以 `XiHan:<领域>` 开头，领域词取自规范术语表（`Kernel`、`Persistence`、`Caching`、`Localization`、`ObjectStorage`、`Configuration` 等）。实现包的配置在领域节下再加一段实现名，例如 `XiHan:Caching:Redis`、`XiHan:ObjectStorage:FileSystem`；领域节本身放抽象层的选项，例如 `XiHan:Localization:DefaultLocale`。

同一个键有三种等价写法：

| 写法 | 例子 |
| --- | --- |
| JSON | `{ "XiHan": { "Kernel": { "StopTimeoutSeconds": 25 } } }` |
| 配置键 | `XiHan:Kernel:StopTimeoutSeconds` |
| 环境变量 | `XiHan__Kernel__StopTimeoutSeconds=25`（`:` 换成双下划线） |

几条约定：

- 时长类的键带单位后缀（`StopTimeoutSeconds`、`TimeoutMilliseconds`、`MultipartExpiryHours`），在代码里对应 `TimeSpan` 属性。
- 应用自己的配置节用自己的名字，不放进 `XiHan` 下：`XiHan:<领域>` 留给框架与 Provider 包，应用放进去会与以后的包撞名。本页示例用 `Sample` 与 `Orders`。
- 特性清单的 `Contributes.Config` 声明它读取的配置的最近公共节：只读自己子节的写子节（`Caching.Hybrid` 写 `XiHan:Caching:Hybrid`），还读领域节下公共选项的写领域节（`Caching.Redis` 还读 `XiHan:Caching:Idempotency`，写 `XiHan:Caching`），见[特性与清单](/startup/features)。

## 快速开始

我们给应用加两组选项：`Sample:Banner` 用 .NET 的选项绑定并在启动时校验，`Orders` 按框架的写法逐键读取。两者都用端点返回当前值。

### 写选项类

```csharp
// BannerOptions.cs
namespace Shop;

public sealed class BannerOptions
{
    public const string Section = "Sample";

    public string Banner { get; set; } = "Hello from XiHan";
}
```

```csharp
// OrderLimits.cs：按键读取，零反射，Native AOT 下不需要绑定源生成器
using XiHan.Framework.Kernel.Hosting;

namespace Shop;

public sealed record OrderLimits
{
    public const string Section = "Orders";

    public int MaxItems { get; init; } = 100;

    public TimeSpan HoldTime { get; init; } = TimeSpan.FromMinutes(15);

    public bool AllowBackorder { get; init; }

    public static OrderLimits FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        var defaults = new OrderLimits();
        // 键不存在回落缺省；写了却不合法抛 ArgumentException，消息带完整配置键
        return new OrderLimits
        {
            MaxItems = ConfigurationValues.ReadInt32(section, "MaxItems", 1, 10_000) ?? defaults.MaxItems,
            HoldTime = ConfigurationValues.ReadSeconds(section, "HoldTimeSeconds") ?? defaults.HoldTime,
            AllowBackorder = ConfigurationValues.ReadBoolean(section, "AllowBackorder") ?? defaults.AllowBackorder,
        };
    }
}
```

### 绑定、校验并使用

```csharp{8-12}
// Program.cs
using Microsoft.Extensions.Options;
using Shop;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptions<BannerOptions>()
    .Bind(builder.Configuration.GetSection(BannerOptions.Section))
    .Validate(static options => !string.IsNullOrWhiteSpace(options.Banner), "Sample:Banner must not be blank.")
    .ValidateOnStart();
builder.Services.AddSingleton(OrderLimits.FromConfiguration(builder.Configuration));

builder.AddXiHan(xihan => xihan.UseStandardProfile());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanHealth();
// 读 CurrentValue 而不是在启动时缓存：配置源重载后返回新值
app.MapGet("/banner", (IOptionsMonitor<BannerOptions> banner) => banner.CurrentValue.Banner);
app.MapGet("/limits", (OrderLimits limits) => limits.MaxItems);
app.Run();
```

`appsettings.json`：

```json
{
  "Sample": {
    "Banner": "Hello from appsettings.json"
  },
  "Orders": {
    "MaxItems": 500,
    "HoldTimeSeconds": 600
  },
  "XiHan": {
    "Kernel": {
      "StopTimeoutSeconds": 25
    }
  }
}
```

### 运行

`dotnet run` 之后：

- `curl localhost:5000/banner` 返回 `Hello from appsettings.json`。设置环境变量 `Sample__Banner="Hello from env"` 再启动，返回的就是环境变量的值：环境变量覆盖文件。
- `curl localhost:5000/limits` 返回 `500`。把 `MaxItems` 改成 `0` 再启动，进程在启动时退出，异常消息是 `'Orders:MaxItems' must be an integer between 1 and 10000, but was '0'.`。
- 把 `Sample:Banner` 写成空串，`ValidateOnStart` 让启动失败，消息是 `Sample:Banner must not be blank.`。
- `XiHan:Kernel:StopTimeoutSeconds` 由内核的 `KernelOptions.FromConfiguration` 读取，决定每个特性停止的超时，应用代码不用碰它。

## 详细用法

### 三种注入方式

| 注入类型 | 何时取值 | 适用 |
| --- | --- | --- |
| `IOptions<T>` | 首次取用时绑定一次，之后不变 | 启动后不变的值 |
| `IOptionsMonitor<T>` | `CurrentValue` 每次返回当前值，配置源重载后更新；`OnChange` 注册回调 | 要热更新的值，见[配置目录与热更新](/configuration/config-directory) |
| `IOptionsSnapshot<T>` | 每个服务作用域绑定一次 | 一次调用内保持一致、跨调用可变 |

`OnChange` 返回的对象释放即取消订阅，单例里注册的回调随应用停止释放：

```csharp
var monitor = app.Services.GetRequiredService<IOptionsMonitor<BannerOptions>>();
var subscription = monitor.OnChange(static (options, _) => Console.WriteLine($"Banner changed: {options.Banner}"));
app.Lifetime.ApplicationStopping.Register(() => subscription?.Dispose());
```

### 校验

选项不合法最好在启动期暴露。.NET 的选项构建器用 `Validate` 声明校验、用 `ValidateOnStart` 要求启动时就执行（见快速开始）。按键读取的选项在 `FromConfiguration` 里直接抛出 `ArgumentException`，效果相同。这与框架的做法一致：配置错误属于部署与编程错误，应用启动失败，而不是带着坏值运行。这类消息面向开发与运维，用英文、不走本地化，区分方式见[结果与错误处理](/web/errors)。

### 按键读取的取值规则

框架各包的 `FromConfiguration` 都用内核的 `ConfigurationValues` 读标量，应用自己的选项也可以用它（快速开始里的 `OrderLimits`）。规则一处定义、处处相同：

| 方法 | 认的写法 | 不合法的例子 |
| --- | --- | --- |
| `ReadSeconds(section, key)` | 以秒计的有限正数，可带小数（`0.5`、`30`） | `0`、`-1`、`abc`、`30s` |
| `ReadSeconds(section, key, allowZero: true)` | 同上，另收 `0`（常表示「关闭」） | `-1` |
| `ReadInt32` / `ReadInt64(section, key, minimum[, maximum])` | 不变文化的整数，可带正负号与前后空白，落在区间内 | `1.5`、`1e3`、超出区间 |
| `ReadBoolean(section, key)` | `true`、`false`，不分大小写 | `1`、`yes`、`on` |
| `ReadEnum<TEnum>(section, key)` | 成员名，不分大小写 | 数字 `1`、拼错的名字 |

- 键不存在才算缺失，返回 `null`，调用方回落缺省值；写了值（含空串）就必须合法。
- 不合法时抛出 `ArgumentException`，消息是 `'<完整配置键>' must be <应当是什么>, but was '<原值>'.`，例如 `'XiHan:Kernel:StopTimeoutSeconds' must be a positive number of seconds, but was 'abc'.`。
- 文本键各自定规则，常见的是「空白视为未配置」；列表键有两种写法，见下文配置键全集的类型列与[常见问题](#列表该写成数组还是逗号分隔)。

### Native AOT 下的绑定

`Configure<T>(IConfiguration)` 与 `Bind` 默认按反射绑定。要以 Native AOT 发布，在项目文件里打开配置绑定源生成器，绑定代码在编译期生成，`IOptionsMonitor<T>` 的重载也照常工作：

```xml
<PropertyGroup>
  <EnableConfigurationBindingGenerator>true</EnableConfigurationBindingGenerator>
</PropertyGroup>
```

也可以像框架一样按键读取、完全不绑定（快速开始里的 `OrderLimits`）。AOT 的完整要求见 [JSON 序列化与 Native AOT](/common/serialization)。

### 用代码覆盖框架选项

配置之外，有几处可以在代码里给定值，代码优先：

```csharp
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;

// 应用先登记的实例优先：内核用 TryAddSingleton 登记出站地址选项
builder.Services.AddSingleton(OutboundAddressOptions.FromConfiguration(builder.Configuration) with { AllowPrivateNetwork = true });

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    // 整个替换从 XiHan:Kernel 读到的内核选项：先读配置，再改一项
    .UseOptions(KernelOptions.FromConfiguration(builder.Configuration) with { StopTimeout = TimeSpan.FromSeconds(20) })
    // 优先于 XiHan:Providers:caching.distributed
    .UseProvider("caching.distributed", "xihan.caching.inmemory")
    // 优先于 XiHan:Hosting:Roles
    .UseNodeRoles(NodeRoles.Of(NodeRoles.Http))
    // 优先于环境变量 SERVICE_BINDING_ROOT
    .UseServiceBindingRoot("/bindings"));
```

| 代码 | 顶替的配置 |
| --- | --- |
| `UseOptions(KernelOptions)` | 整个 `XiHan:Kernel` 节 |
| `UseProvider(能力 ID, 清单 ID)` | `XiHan:Providers:<能力 ID>` |
| `UseNodeRoles(NodeRoles)` | `XiHan:Hosting:Roles` |
| `UseServiceBindingRoot(目录)` | 环境变量 `SERVICE_BINDING_ROOT` |
| 在 `AddXiHan` 之前登记 `OutboundAddressOptions`、`ResilienceOptions`、`StartupBannerOptions` 的实例 | `XiHan:Security:Outbound`、`XiHan:Kernel:Resilience`、`XiHan:Kernel:Banner`（内核与宿主用 `TryAddSingleton` 登记，不覆盖已有的） |

各特性自己的选项没有这样的口子：它们在 `Configure` 里读配置并登记，要改就改配置。

## 配置键全集

下面按领域列出框架读取的全部配置键。表里的键相对小标题的配置节，以 `XiHan:` 开头的是绝对路径；`<名字>` 这类尖括号是要换成实际值的一段。类型列的写法：

| 类型 | 含义 |
| --- | --- |
| 秒、毫秒、小时、天 | 带这个单位的数，可带小数，`> 0` 表示必须为正、`≥ 0` 表示可以为零；按上一节的 `ReadSeconds` 规则读 |
| 整数、整数秒 | 整数，后面是取值范围 |
| 布尔 | `true` 或 `false`，不分大小写 |
| `A` / `B` | 枚举，写成员名，不分大小写，不收数字 |
| 文本 | 字符串；键名带 `<序号>` 的是列表的一项，JSON 里写数组、环境变量里写 `__0`、`__1` |

缺省列的「必填」表示不给即启动失败，「—」表示没有缺省值（说明里会写不给时的行为）。编码助手可以经 MCP tool `xihan_framework_config` 查同一份键表，见 [MCP Server](/agents/mcp)。

### 内核与宿主

#### XiHan:Kernel

读取方：[Kernel](/packages/kernel) 的 `KernelOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `StartTimeoutSeconds` | 秒 > 0 | `30` | 单个特性的启动超时（秒） |
| `StopTimeoutSeconds` | 秒 > 0 | `30` | 单个特性的停止超时（秒） |
| `FailurePolicy` | `TerminateStartup` / `IsolateFeature` | `TerminateStartup` | 特性启动失败时终止启动还是隔离该特性（不区分大小写） |
| `UseBuiltInMiddleware` | 布尔 | `true` | 是否自动加入内核的四个内置中间件（Observe、截止时间、Resilience、Validate） |

#### XiHan:Kernel:Banner

读取方：[Kernel](/packages/kernel) 的 `StartupBannerOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Enabled` | 布尔 | `true` | 宿主启动时是否打印启动 Banner（Logo、框架与应用版本、环境、运行时）；命令行宿主缺省不打印，打开时写 stderr |

#### XiHan:Kernel:Resilience

读取方：[Kernel](/packages/kernel) 的 `ResilienceOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PermitLimit` | 整数 ≥ 1 | — | 默认策略：固定窗口内允许的调用数；不写不限流 |
| `WindowSeconds` | 秒 > 0 | `1` | 默认策略：限流窗口（秒） |
| `QueueLimit` | 整数 ≥ 0 | `0` | 默认策略：窗口用尽时最多排队等待的调用数，0 为直接拒绝 |
| `ConcurrencyLimit` | 整数 ≥ 1 | — | 默认策略：同时执行的调用数上限；不写不限 |
| `ConcurrencyQueueLimit` | 整数 ≥ 0 | `0` | 默认策略：并发用尽时最多排队等待的调用数，0 为直接拒绝 |
| `FailureThreshold` | 整数 ≥ 1 | — | 默认策略：连续失败多少次后熔断；不写不熔断 |
| `BreakSeconds` | 秒 > 0 | `30` | 默认策略：熔断后拒绝调用的时长（秒），到期放一次试探 |
| `Operations:<操作 ID>:PermitLimit` | 整数 ≥ 1 | — | 按操作覆盖 PermitLimit，键为合法操作 ID；不写沿用默认策略 |
| `Operations:<操作 ID>:WindowSeconds` | 秒 > 0 | — | 按操作覆盖 WindowSeconds（秒）；不写沿用默认策略 |
| `Operations:<操作 ID>:QueueLimit` | 整数 ≥ 0 | — | 按操作覆盖 QueueLimit；不写沿用默认策略 |
| `Operations:<操作 ID>:ConcurrencyLimit` | 整数 ≥ 1 | — | 按操作覆盖 ConcurrencyLimit；不写沿用默认策略 |
| `Operations:<操作 ID>:ConcurrencyQueueLimit` | 整数 ≥ 0 | — | 按操作覆盖 ConcurrencyQueueLimit；不写沿用默认策略 |
| `Operations:<操作 ID>:FailureThreshold` | 整数 ≥ 1 | — | 按操作覆盖 FailureThreshold；不写沿用默认策略 |
| `Operations:<操作 ID>:BreakSeconds` | 秒 > 0 | — | 按操作覆盖 BreakSeconds（秒）；不写沿用默认策略 |

#### XiHan:Hosting

读取方：[Kernel](/packages/kernel) 的 `NodeRoles`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Roles:<序号>` | 文本 | — | 本节点承担的角色，列表的一项；不写这一节就是全部角色。框架认识 http（映射协议端点）与 worker（消费消息、运行调度引擎），其余由应用自定义；声明了 nodeRoles 的特性只在角色相交的节点上启动 |

#### XiHan:Providers

读取方：[Kernel](/packages/kernel) 的 `AppBuilder`，见[能力图谱与 Provider](/startup/capabilities)。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `<能力 ID>` | 文本 | — | 选中这个能力的提供者，值是清单 ID，如 `"caching.distributed": "xihan.caching.redis"`；只读标量子键。代码里的 `UseProvider` 优先于这里 |

#### XiHan:Bindings

读取方：[Kernel](/packages/kernel) 的 `BindingResolver`，规则见[资源绑定](/configuration/bindings)。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `<绑定名>` | 文本 | — | 节本身的标量值是主值（连接串或地址） |
| `<绑定名>:value` | 文本 | — | 主值的另一种写法 |
| `<绑定名>:type` | 文本 | — | 资源类型，与清单声明的不同即启动失败（`KERNEL_HOSTING_001`） |
| `<绑定名>:<属性名>` | 文本 | — | 其余子键都是属性，名字区分大小写，如 `username`、`password` |

#### XiHan:Security:Outbound

读取方：[Kernel](/packages/kernel) 的 `OutboundAddressOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `AllowLoopback` | 布尔 | `false` | 放行回环地址（127.0.0.0/8、::1）；本地开发用，生产环境不要打开 |
| `AllowPrivateNetwork` | 布尔 | `false` | 放行私网地址（10.0.0.0/8、172.16.0.0/12、192.168.0.0/16、fc00::/7）；不含链路本地、运营商级 NAT 与云元数据地址 |
| `AllowedNetworks:<序号>` | 文本 | — | 放行的网段，CIDR 写法，主机位必须为零；优先于全部拒绝规则 |
| `AllowedHosts:<序号>` | 文本 | — | 放行的主机名，不区分大小写，整名相等，不带协议和端口；只看请求里写的名字，不看它解析到哪里 |

### 持久化

#### XiHan:Persistence:Snowflake

读取方：[Persistence.Abstractions](/packages/persistence-abstractions) 的 `SnowflakeOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Epoch` | 文本 | `2026-01-01T00:00:00Z` | 时间戳起点，ISO 8601，没有时区按 UTC；数据写入后不得再改 |
| `WorkerId` | 整数 0～1023 | — | 显式指定的机器位（0–1023）；不写时启动经分布式锁租约分配 |
| `ClockDriftToleranceMilliseconds` | 整数毫秒 ≥ 0 | `100` | 时钟回拨容忍上限（毫秒）：不超过时等待追平，超过则生成失败 |
| `LeaseTimeToLiveSeconds` | 整数秒 ≥ 1 | `30` | 租约分配时机器位租约的存活时间（秒），每三分之一存活时间续约一次 |

#### XiHan:Persistence:DataSources

读取方：[Persistence.Abstractions](/packages/persistence-abstractions) 的 `DataSourceOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxCount` | 整数 1～1024 | `64` | 运行时数据源的登记数上限；满了再登记新名字返回 PERSISTENCE_UNAVAILABLE_007，不淘汰已有的 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 `persistence.datasource.<name>` 的重探间隔与单次探测超时（秒） |

#### XiHan:Persistence:InMemory

读取方：[Persistence.InMemory](/packages/persistence-inmemory) 的 `InMemoryPersistenceOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxEntitiesPerType` | 整数 ≥ 1 | `100000` | 每种实体的容量上限 |

#### XiHan:Persistence:EntityFrameworkCore

读取方：[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore) 的 `EntityFrameworkCorePersistenceOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `EnsureCreated` | 布尔 | `false` | 启动时调用 EnsureCreated 建表；只用于开发与测试，生产用迁移 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 persistence.entityframeworkcore.database 的重探间隔与单次探测超时（秒） |
| `VerifiedShardCapacity` | 整数 ≥ 1 | `1024` | SQLite 上核对通过的租户分片库最多记多少个；记满淘汰最早记下的，被淘汰的分片下次绑定时重新核对时间列 |
| `Connections:<名字>` | 文本 | — | 命名连接：值是连接串，名字合 `^[a-z0-9][a-z0-9-]{0,63}$`、不能是 default 或 shard；绑定它的工作单元所在作用域的 DbContext 建在这个连接上，登记到它的实体只在这样的工作单元里读写 |

#### XiHan:Persistence:SqlSugar

读取方：[Persistence.SqlSugar](/packages/persistence-sqlsugar) 的 `SqlSugarPersistenceOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `InitTables` | 布尔 | `false` | 启动时用 CodeFirst 为已登记实体建表；只用于开发与测试 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 persistence.sqlsugar.database 的重探间隔与单次探测超时（秒） |
| `CommandTimeoutSeconds` | 整数秒 ≥ 1 | `300` | 命令超时（秒），设在特性建的客户端的每个连接上；0 不接受，应用自己注册客户端时不适用 |
| `Connections:<名字>` | 文本 | — | 方式一的命名连接：值是连接串，名字合 `^[a-z0-9][a-z0-9-]{0,63}$`、不能是 default 或 shard；每个作用域的客户端都带上，回调按 ConfigId 区分；登记到命名连接的实体与绑定连接的工作单元使用 |
| `Replicas:DefaultHitRate` | 整数 ≥ 1 | `10` | 权重不大于 0 的从库归一化成的权重 |
| `Replicas:HealthCheck` | 布尔 | `true` | 是否周期探测从库；配了从库才有探测，关掉后宕机的从库照常接读流量 |
| `Replicas:HealthCheckIntervalSeconds` | 秒 > 0 | `30` | 从库的探测间隔（秒） |
| `Replicas:FailureCooldownSeconds` | 秒 ≥ 0 | `120` | 从库最后一次失败之后，过了这段时间（秒）并且探通才恢复读流量 |

### 多租户

#### XiHan:MultiTenancy

读取方：[MultiTenancy.Abstractions](/packages/multitenancy-abstractions) 的 `MultiTenancyOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `DefaultTenant` | 文本 | — | 没有解析到租户时用的默认租户 ID（字母或数字开头，≤64 字符）；空串表示没有 |
| `RequireTenant` | 布尔 | `false` | 调用必须带租户；没解析到且没有默认租户时返回缺少租户错误 |
| `ValidateAgainstStore` | 布尔 | `true` | 解析出的租户必须在存储中存在且启用；关闭后只校验格式 |
| `TenantClaim` | 文本 | `tenant` | 承载租户 ID 的声明类型 |

#### XiHan:MultiTenancy:InMemory

读取方：[MultiTenancy.InMemory](/packages/multitenancy-inmemory) 的 `InMemoryMultiTenancyOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxTenants` | 整数 ≥ 1 | `1000` | 内存租户存储的租户上限；启动装载超出即失败，达到上限时健康降级 |
| `XiHan:MultiTenancy:Tenants:<租户 ID>:DisplayName` | 文本 | — | 内存租户目录里一个租户的显示名；子节名即租户 ID（须合租户 ID 文法） |
| `XiHan:MultiTenancy:Tenants:<租户 ID>:IsEnabled` | 布尔 | `true` | 该租户是否启用；不是 true / false 时启动失败 |
| `XiHan:MultiTenancy:Tenants:<租户 ID>:Properties:<键>` | 文本 | — | 该租户的扩展属性，空值忽略 |

#### XiHan:MultiTenancy:Database

读取方：[MultiTenancy.Database](/packages/multitenancy-database) 的 `DatabaseMultiTenancyOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `CacheTimeToLiveSeconds` | 秒 > 0 | `30` | 租户目录缓存条目的存活时间（秒），只兜住失效丢失；缓存走 ICache，写入后所有实例立即失效，容量由 caching.local 的 Provider 管 |

### 安全

#### XiHan:Security

读取方：[Security.Abstractions](/packages/security-abstractions) 的 `SecurityOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RequireAuthentication` | 布尔 | `false` | 为 true 时匿名调用在 Authenticate 阶段被拒绝；false 时由策略决定 |
| `RoleClaim` | 文本 | `role` | 承载角色的声明类型，不能为空 |

#### XiHan:Security:InMemory

读取方：[Security.InMemory](/packages/security-inmemory) 的 `InMemorySecurityOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxPrincipals` | 整数 ≥ 1 | `1000` | 主体数上限 |
| `MaxGrants` | 整数 ≥ 1 | `10000` | 授予数上限 |
| `Principals:<名字>:ApiKey` | 文本 | — | 主体 {name} 的 API Key，至少 8 个字符、不能有孤立的代理项；该主体出现时必填 |
| `Principals:<名字>:DisplayName` | 文本 | — | 主体的显示名 |
| `Principals:<名字>:Roles` | 文本 | — | 主体的角色，逗号分隔 |
| `Principals:<名字>:Tenant` | 文本 | — | 主体所属租户 |
| `Principals:<名字>:Claims:<声明类型>` | 文本 | — | 主体的附加声明，键为声明类型、值为声明值 |
| `Grants:role:<角色>` | 文本 | — | 授予角色的平台权限码（只对不带租户的调用生效），逗号分隔；`*` 为全部权限 |
| `Grants:user:<用户 ID>` | 文本 | — | 授予用户的平台权限码（只对不带租户的调用生效），逗号分隔；`*` 为全部权限 |
| `AnyTenantGrants:role:<角色>` | 文本 | — | 授予角色的每个租户的权限码（对带任何租户的调用生效），逗号分隔；`*` 为全部权限 |
| `AnyTenantGrants:user:<用户 ID>` | 文本 | — | 授予用户的每个租户的权限码（对带任何租户的调用生效），逗号分隔；`*` 为全部权限 |

#### XiHan:Security:Database

读取方：[Security.Database](/packages/security-database) 的 `DatabaseSecurityOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `CacheTimeToLiveSeconds` | 秒 > 0 | `30` | 授予缓存条目的存活时间（秒），只兜住失效丢失；缓存走 ICache，授予与撤销后所有实例立即失效，容量由 caching.local 的 Provider 管 |

#### XiHan:Security:Jwt

读取方：[Security.Jwt](/packages/security-jwt) 的 `JwtOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Secret` | 文本 | 必填 | HS256 对称密钥，UTF-8 编码至少 32 字节、不能有孤立的代理项 |
| `Issuer` | 文本 | — | 期望的签发者；未配置时不校验 |
| `Audience` | 文本 | — | 期望的受众；未配置时不校验 |
| `ClockSkewSeconds` | 秒 ≥ 0 | `60` | 校验有效期时允许的时钟偏移（秒） |
| `NameClaim` | 文本 | `sub` | 作为主体 ID 的声明类型，不能为空 |

#### XiHan:Security:OpenIdConnect

读取方：[Security.OpenIdConnect](/packages/security-openidconnect) 的 `OpenIdConnectOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Authority` | 文本 | 必填 | 签发者地址，绝对 http/https URI；RequireHttpsMetadata 为 true 时须 https |
| `MetadataAddress` | 文本 | — | 发现文档地址（绝对 http/https URI，同受 HTTPS 要求）；未配置时由 Authority 推出 |
| `Issuer` | 文本 | — | 期望的签发者；未配置时取发现文档里的 issuer |
| `Audience` | 文本 | 必填 | 期望的受众（本 API 的标识或客户端 ID）；ValidateAudience 为 true（缺省）时必填，没有即启动失败 |
| `ValidateAudience` | 布尔 | `true` | 是否校验受众：共用身份提供方时发给别的应用的令牌也由同一签发者签名；只有签发者只为本 API 签发令牌时才设 false，此时不需要 Audience |
| `RequireHttpsMetadata` | 布尔 | `true` | 发现文档与 JWKS 是否必须经 HTTPS 取得；只在本地开发时关闭 |
| `ClockSkewSeconds` | 秒 ≥ 0 | `60` | 校验有效期时允许的时钟偏移（秒） |
| `RefreshIntervalSeconds` | 秒 > 0 | `43200` | 元数据的自动刷新间隔（秒） |
| `MinimumRefreshIntervalSeconds` | 秒 > 0 | `300` | 两次按需刷新的最短间隔（秒），也是刷新失败后沿用旧密钥的时长 |
| `BackchannelTimeoutSeconds` | 秒 > 0 | `30` | 取发现文档或 JWKS 的 HTTP 超时（秒） |
| `NameClaim` | 文本 | `sub` | 作为主体 ID 的声明类型，不能为空 |

#### XiHan:Security:WebAuthn

读取方：[Security.WebAuthn](/packages/security-webauthn) 的 `WebAuthnOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RelyingPartyId` | 文本 | 必填 | 依赖方 ID：可注册的域名（本地开发用 localhost），不带协议、端口与路径 |
| `RelyingPartyName` | 文本 | — | 认证器上显示的名称；未配置时同 RelyingPartyId |
| `Origins:<序号>` | 文本 | 必填 | 允许的来源 scheme://host[:port]，至少一个；主机须等于 RP ID 或是它的子域，https 之外只允许 localhost 的 http |
| `UserVerification` | `Required` / `Preferred` / `Discouraged` | `Required` | 对用户验证（指纹、面容、PIN）的要求；Required 时核对响应带 UV 标志 |
| `ResidentKey` | `Required` / `Preferred` / `Discouraged` | `Required` | 对可发现凭据（免用户名登录）的要求 |
| `TimeoutSeconds` | 整数秒 ≥ 1 | `300` | 仪式的超时（秒），写进选项交给浏览器 |
| `ChallengeSize` | 整数 16～64 | `32` | 挑战的字节数 |

#### XiHan:Security:Ip2Region

读取方：[Security.Ip2Region](/packages/security-ip2region) 的 `Ip2RegionOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `V4Database` | 文本 | — | IPv4 xdb 文件，相对路径按应用目录；缺省 IpDatabases/ip2region_v4.xdb，不存在不解析 |
| `V6Database` | 文本 | — | IPv6 xdb 文件，相对路径按应用目录；缺省 IpDatabases/ip2region_v6.xdb，不存在不解析 |

### 缓存与限流

#### XiHan:Caching:InMemory

读取方：[Caching.InMemory](/packages/caching-inmemory) 的 `InMemoryCachingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxEntries` | 整数 ≥ 1 | `10000` | 每张表（字节存储、对象缓存各一张）的条目上限 |
| `DefaultTimeToLiveSeconds` | 秒 > 0 | `300` | 未指定过期时的存活时间（秒） |
| `RateLimitPartitions` | 整数 ≥ 1 | `100000` | 限流存储的分区数上限，满时淘汰最久没有取过许可的分区；与缓存条目分开计 |

#### XiHan:Caching:Redis

读取方：[Caching.Redis](/packages/caching-redis) 的 `RedisCachingOptions`；资源绑定 `cache` 的主值与属性优先于本节的连接与凭据。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Configuration` | 文本 | 必填 | StackExchange.Redis 连接字符串，不能为空白；绑定 cache 的值优先，没有绑定或其值为空时读本键；绑定的属性 username / password 覆盖其中的 user / password |
| `KeyPrefix` | 文本 | `xihan:` | 键前缀 |
| `PublishChanges` | 布尔 | `true` | 写入与删除后是否发布变更通知，供其他实例的两级缓存失效 L1 |
| `DefaultTimeToLiveSeconds` | 秒 > 0 | `300` | 未指定过期时的存活时间（秒） |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 caching.redis.connection 的重探间隔（秒），也是单次探测的超时 |

#### XiHan:Caching:Hybrid

读取方：[Caching.Hybrid](/packages/caching-hybrid) 的 `HybridCachingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `LocalCapacity` | 整数 ≥ 1 | `10000` | L1 条目上限，满时淘汰最久未访问的条目 |
| `LocalTimeToLiveSeconds` | 秒 > 0 | `30` | L1 存活时间上限（秒），也是别的实例写入的最长可见延迟 |

#### XiHan:Caching:Remote

读取方：[Caching.Remote](/packages/caching-remote) 的 `RemoteCachingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `TimeoutMilliseconds` | 整数毫秒 ≥ 1 | `5000` | 每次操作的截止时间（毫秒），超时按存储不可用处理 |

#### XiHan:Caching:Idempotency

读取方：[Caching.Abstractions](/packages/caching-abstractions) 的 `IdempotencyOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `TimeToLiveSeconds` | 秒 > 0 | `86400` | 已完成结果的保留时间（秒），默认 24 小时 |
| `InProgressTimeToLiveSeconds` | 秒 > 0 | `60` | 处理中标记的保留时间（秒），处理器崩溃时的最长封锁 |

#### XiHan:Caching:RateLimiting

读取方：[Caching.Abstractions](/packages/caching-abstractions) 的 `RateLimitingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Rules:<规则名>:PartitionBy:<序号>` | `operation` / `address` / `tenant` / `principal` | — | 规则的分区维度，不能重复；不写即这条规则下的调用共用一个分区。规则名以小写字母开头，由小写字母、数字与单个连字符组成 |
| `Rules:<规则名>:Operations:<序号>` | 文本 | — | 只作用于这些操作 ID；不写作用于全部操作 |
| `Rules:<规则名>:Protocols:<序号>` | 文本 | — | 只作用于从这些协议进来的调用；不写为 http、grpc、mcp |
| `Rules:<规则名>:PermitLimit` | 整数 ≥ 1 | 必填 | 每个周期补充的许可数 |
| `Rules:<规则名>:PeriodSeconds` | 秒 > 0，≤ 86400 | 必填 | 周期（秒），1 毫秒到 24 小时 |
| `Rules:<规则名>:Burst` | 整数 ≥ 1 | — | 最多攒下的许可数，1 到 PermitLimit；不写等于 PermitLimit |

### 本地化

#### XiHan:Localization

读取方：[Localization.Abstractions](/packages/localization-abstractions) 的 `LocalizationOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Locales` | 文本 | `en-US,zh-CN,zh-TW,ja-JP,ko-KR,de-DE,es-ES,fr-FR,pt-BR,ru-RU` | 启用的区域，逗号分隔、按优先级排列，至少一个，须为 BCP 47 标签 |
| `DefaultLocale` | 文本 | `en-US` | 协商不到时使用的默认区域，必须在 Locales 里 |

#### XiHan:Localization:Database

读取方：[Localization.Database](/packages/localization-database) 的 `DatabaseLocalizationOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RefreshIntervalSeconds` | 秒 ≥ 0 | `300` | 周期刷新翻译的间隔（秒），兜住直接改表与版本戳丢失；0 关闭周期刷新 |
| `ChangeCheckIntervalSeconds` | 秒 ≥ 0 | `1` | 核对 ICache 里翻译版本戳的间隔（秒），变了就重新加载，多实例由此在一个间隔内用上新翻译；0 不核对 |
| `MaxTranslations` | 整数 ≥ 1 | `100000` | 加载的翻译条数上限，超出部分不加载并记警告 |

### 消息

#### XiHan:Messaging

读取方：[Messaging.Abstractions](/packages/messaging-abstractions) 的 `MessagingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxAttempts` | 整数 ≥ 1 | `3` | 一条消息最多投递次数（含首次），超过进入死信 |
| `DeadLetterSuffix` | 文本 | `.dlq` | 死信主题后缀；不能为空白 |
| `InstanceId` | 文本 | — | 本实例在消息代理上的标识（广播订阅的 RabbitMQ 独占队列与 Kafka 消费组用它）；不写时每次启动随机生成。1 到 64 个字母、数字、.、_、-，字母或数字开头，不合文法启动失败；必须每个同时在线的实例唯一（如 Pod 名），重复时 Kafka 广播退化成竞争、RabbitMQ 后启动的实例启动失败 |
| `DataSchemas:<序号>:Type` | 文本 | — | 要带上数据模式的 CloudEvents type（领域事件、调度与工作流发布的信封）；与同一项的 DataSchema 成对出现，缺一个、为空或有孤立的代理项启动失败 |
| `DataSchemas:<序号>:DataSchema` | 文本 | — | 这个 type 的 dataschema（非空，不核对 URI 语法）；同一个 type 与代码里 AddMessageDataSchema 或另一项给了不同的值时启动失败 |

#### XiHan:Messaging:Outbox

读取方：[Messaging.Abstractions](/packages/messaging-abstractions) 的 `OutboxOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PollIntervalSeconds` | 秒 > 0 | `1` | 发件箱轮询间隔（秒） |
| `BatchSize` | 整数 1～1000 | `100` | 每轮最多投递条数，也是每轮最多清理的已投递行数 |
| `MaxAttempts` | 整数 ≥ 1 | `10` | 一条消息最多尝试投递次数（含首次），用尽后进死信 |
| `RetryDelaySeconds` | 秒 > 0 | `5` | 第一次失败后的重试间隔（秒），之后每次翻倍，不超过 MaxRetryDelaySeconds |
| `MaxRetryDelaySeconds` | 秒 > 0 | `300` | 重试间隔的上限（秒） |
| `DispatchedRetentionSeconds` | 秒 ≥ 0 | `86400` | 投递成功的行保留多久（秒）；0 表示投递成功即删除，死信行不自动删 |
| `IncludeShards` | 布尔 | `true` | 装配了租户分片时投递、健康项与死信重投也覆盖各分片库里的发件箱行；SqlSugar 把发件箱行留在默认库，应当关掉（不关时健康项按库数重复计数） |
| `ShardRefreshIntervalSeconds` | 秒 > 0 | `60` | 分片库清单多久从租户目录重读一次（秒），新建的分片库最迟在这之后纳入投递 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 messaging.outbox.backlog 的重探间隔（秒），也是单次探测的超时；每次探测在默认库与每个分片库上各数一遍发件箱行 |
| `HealthMaxPending` | 整数 ≥ 0 | `1000` | 未投递的行数（既没有投递成功、也没有进死信，含退避中的，各库相加）超过它时健康项降级 |
| `HealthMaxPendingAgeSeconds` | 秒 > 0 | `300` | 最老的一条未投递的行从创建起等了超过它（秒）时健康项降级 |
| `HealthMaxDeadLettered` | 整数 ≥ 0 | `0` | 死信行数（各库相加）超过它时健康项降级；0 表示有死信就降级，直到重投或删除 |

#### XiHan:Messaging:InMemory

读取方：[Messaging.InMemory](/packages/messaging-inmemory) 的 `InMemoryMessagingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxQueuedMessages` | 整数 ≥ 1 | `10000` | 每个主题（含其死信列表）的条目上限 |
| `MaxScheduledMessages` | 整数 ≥ 1 | `10000` | 延迟投递排期里的条目上限（全部主题共用）；排满时整批 MESSAGING_UNAVAILABLE_006，不写入半批 |

#### XiHan:Messaging:RabbitMQ

读取方：[Messaging.RabbitMQ](/packages/messaging-rabbitmq) 的 `RabbitMQMessagingOptions`；资源绑定 `queue` 的主值与属性优先于本节的连接与凭据。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Configuration` | 文本 | 必填 | AMQP URI（amqp:// 或 amqps://）；绑定 queue 的值优先，没有绑定或其值为空时读本键；绑定的属性 username / password 覆盖其中的用户名与密码 |
| `QueuePrefix` | 文本 | `xihan.` | 队列名与路由键的前缀 |
| `Exchange` | 文本 | `xihan` | 发布用的 direct 交换机；不能为空、不能以 amq. 开头，发布方与订阅方要一致 |
| `PrefetchCount` | 整数 1～65535 | `16` | 每个消费者的预取数 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 messaging.rabbitmq.connection 的重探间隔（秒），也是单次探测的超时 |
| `DelayTiersSeconds:<序号>` | 整数秒 1～86400 | — | 延迟投递的档位（整秒，1 到 32 个、各不相同，次序不限）；每个档位一个 TTL 队列 `<QueuePrefix>delay:<毫秒数>`，到期经死信交换机回到路由队列 `<QueuePrefix>delay:route`；不写用缺省的 1、5、10、30 秒，1、5、10、30 分钟，1、2、6、12 小时，1 天 |

#### XiHan:Messaging:Kafka

读取方：[Messaging.Kafka](/packages/messaging-kafka) 的 `KafkaMessagingOptions`；资源绑定 `stream` 的主值与属性优先于本节的连接与凭据。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `BootstrapServers` | 文本 | 必填 | 引导地址，逗号分隔的 host:port；绑定 stream 的值优先，没有绑定或其值为空时读本键 |
| `ConsumerGroup` | 文本 | `xihan` | 消费组；同一组的实例分摊分区 |
| `TopicPrefix` | 文本 | `xihan.` | 主题前缀 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 messaging.kafka.connection 的重探间隔（秒），也是单次探测的超时 |
| `RedeliveryDelaySeconds` | 秒 > 0 | `5` | 投递没有完成时重新投递前的等待（秒），期间该分区不往后读 |
| `DelayTiersSeconds:<序号>` | 整数秒 1～86400 | — | 延迟投递的档位（整秒，1 到 32 个、各不相同，次序不限）；每个档位一个延迟主题 `<TopicPrefix>_delay.<毫秒数>`，关闭了自动建主题时要预建，保留期要大于最大的档位；不写用缺省的 1、5、10、30 秒，1、5、10、30 分钟，1、2、6、12 小时，1 天 |
| `Properties:<键>` | 文本 | — | 原样透传给 librdkafka 的配置（生产者与消费者共用），如 security.protocol；绑定 stream 的属性 security.protocol、sasl.mechanism、sasl.username、sasl.password 覆盖同名键 |

#### XiHan:Messaging:Redis

读取方：[Messaging.Redis](/packages/messaging-redis) 的 `RedisMessagingOptions`；资源绑定 `queue` 的主值与属性优先于本节的连接与凭据。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Configuration` | 文本 | 必填 | StackExchange.Redis 连接字符串（Redis 6.2+）；绑定 queue（类型 cache:distributed）的值优先，没有绑定或其值为空时读本键；绑定的属性 username / password 覆盖其中的 user / password |
| `KeyPrefix` | 文本 | `xihan:messaging:` | 流键的前缀：主题的流是前缀加主题，死信流再加 DeadLetterSuffix；发布方与订阅方要一致 |
| `ConsumerGroup` | 文本 | `xihan` | 竞争订阅的消费组名（字母或数字开头、≤64 字符、不含 @）；广播订阅的组是它加 @ 与实例标识 |
| `BatchSize` | 整数 1～1000 | `10` | 每次从流里最多取的条目数；ClaimIdleTimeSeconds 要大于整批的最长处理时间 |
| `PollIntervalSeconds` | 秒 > 0 | `0.2` | 没有取到新条目时再取之前的等待（秒）；消费是轮询，消息最多晚这么久被取到 |
| `ClaimIdleTimeSeconds` | 秒 ≥ 0.001 | `60` | 待确认条目空闲多久后由 XAUTOCLAIM 回收（秒），也是清理空闲消费者与遗留广播组的阈值；必须大于一批条目的最长处理时间 |
| `MaxLength` | 整数 ≥ 1 | `100000` | 每条流（主题与死信）的近似长度上限（MAXLEN ~）；消费者落后超过它时最旧的条目在投递前被裁掉 |
| `MaxScheduledMessages` | 整数 ≥ 1 | `100000` | 每个主题延迟集合的条目上限；集合的条数加上这一批超过它时整批 MESSAGING_UNAVAILABLE_006，不写入半批 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 messaging.redis.connection 的重探间隔（秒），也是单次探测的超时 |

### 调度

#### XiHan:Scheduling

读取方：[Scheduling.Abstractions](/packages/scheduling-abstractions) 的 `SchedulerOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PollIntervalSeconds` | 秒 > 0 | `1` | 引擎轮询周期（秒） |
| `NodeId` | 文本 | — | 本节点 ID；空白视为未配置，缺省为机器名:进程 ID:8 位随机十六进制；有孤立的代理项即启动失败 |
| `MaxConcurrentRuns` | 整数 ≥ 1 | `32` | 本节点同时运行的作业上限 |
| `AcquireBatchSize` | 整数 ≥ 1 | `16` | 一个轮询周期最多抢占的触发器数 |
| `MisfireThresholdSeconds` | 秒 ≥ 0 | `60` | misfire 阈值（秒）：到期时刻落后当前时刻超过它才算 misfire |
| `LeaseResource` | 文本 | `scheduling.jobs` | 领导租约的资源名，须合作业名文法 `^[a-z0-9][a-z0-9._-]{0,127}$`；空白视为未配置 |
| `LeaseTimeToLiveSeconds` | 秒 > 0 | `30` | 领导租约的存活时间（秒） |
| `NodeTimeoutSeconds` | 秒 > 0 | `90` | 节点失联判定（秒）：心跳超过它即视为失联 |
| `HousekeepingIntervalSeconds` | 秒 > 0 | `60` | 领导者维护（失联恢复、历史清理）的周期（秒） |
| `HistoryRetentionDays` | 天 ≥ 0 | `7` | 运行历史保留期（天，可带小数）；0 为不删 |

#### XiHan:Scheduling:InMemory

读取方：[Scheduling.InMemory](/packages/scheduling-inmemory) 的 `InMemorySchedulingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxRuns` | 整数 ≥ 1 | `1000` | 运行历史上限，超出时丢弃最旧的已结束记录 |

#### XiHan:Scheduling:Database

读取方：[Scheduling.Database](/packages/scheduling-database) 的 `DatabaseSchedulingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 scheduling.database.leader 的重探间隔（秒），也是单次探测的超时 |

#### XiHan:Scheduling:Kubernetes

读取方：[Scheduling.Kubernetes](/packages/scheduling-kubernetes) 的 `KubernetesSchedulingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Lease` | 文本 | `xihan-scheduler` | 调度器租约的 Lease 名，须为 DNS 标签；其他资源用 `<Lease>-<资源>`；空白视为未配置 |
| `Namespace` | 文本 | — | 命名空间；未配置时依次取 ServiceAccount 挂载、POD_NAMESPACE，最后 default |
| `Holder` | 文本 | — | 持有者标识；未配置时依次取 XIHAN_POD_NAME、HOSTNAME，最后机器名；有孤立的代理项即启动失败 |
| `ApiServer` | 文本 | — | API Server 的绝对 URI；未配置时由 KUBERNETES_SERVICE_HOST / PORT 推出 |
| `TokenPath` | 文本 | `/var/run/secrets/kubernetes.io/serviceaccount/token` | ServiceAccount 令牌文件，每次请求重读以跟上令牌轮换；空白视为未配置 |
| `CertificateAuthorityPath` | 文本 | `/var/run/secrets/kubernetes.io/serviceaccount/ca.crt` | API Server 的 CA 证书文件，不存在时用系统信任；空白视为未配置 |

### 工作流

#### XiHan:Workflow

读取方：[Workflow.Abstractions](/packages/workflow-abstractions) 的 `WorkflowOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxNodeExecutionsPerBurst` | 整数 ≥ 1 | `1000` | 一个波次最多执行的节点数，超过即实例故障（防死循环） |
| `MaxSubWorkflowDepth` | 整数 ≥ 0 | `16` | 子流程最大深度 |
| `LockTimeoutSeconds` | 秒 > 0 | `10` | 等实例锁的上限（秒） |
| `NotResumableBackoffSeconds` | 秒 > 0 | `300` | 到期书签因实例不在运行中而不能恢复时，到期时间后推的秒数 |
| `ExpressionCacheSize` | 整数 ≥ 1 | `10000` | 表达式缓存上限 |
| `RetentionDays` | 天 ≥ 0 | `0` | 已结束实例的保留期（天，可带小数）；0 为不自动清理 |
| `HousekeepingIntervalSeconds` | 秒 > 0 | `3600` | 轮询器维护（按保留期清理）的周期（秒） |
| `HttpTimeoutSeconds` | 秒 > 0 | `30` | Http 活动的默认超时（秒） |
| `MaxHttpTimeoutSeconds` | 秒 > 0 | `300` | 流程定义里 Http 活动 TimeoutSeconds 的上限（秒） |
| `MaxForEachItems` | 整数 ≥ 1 | `1000` | ForEach 一次最多处理的项数（每项一个子实例），超过即节点故障 |
| `MaxVariablesBytes` | 整数 ≥ 1 | `8388608` | 一个实例的变量序列化后的字节数上限 |

#### XiHan:Workflow:InMemory

读取方：[Workflow.InMemory](/packages/workflow-inmemory) 的 `InMemoryWorkflowOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `MaxDefinitions` | 整数 ≥ 1 | `1000` | 定义存储容量 |
| `MaxInstances` | 整数 ≥ 1 | `10000` | 实例存储容量 |
| `MaxNodeInstances` | 整数 ≥ 1 | `100000` | 节点实例存储容量 |
| `MaxBookmarks` | 整数 ≥ 1 | `100000` | 书签存储容量 |
| `PollIntervalSeconds` | 秒 > 0 | `1` | 到期书签的轮询周期（秒） |
| `BatchSize` | 整数 ≥ 1 | `100` | 每次轮询最多恢复的书签数 |

#### XiHan:Workflow:Database

读取方：[Workflow.Database](/packages/workflow-database) 的 `DatabaseWorkflowOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PollIntervalSeconds` | 秒 > 0 | `1` | 到期书签的轮询周期（秒） |
| `BatchSize` | 整数 ≥ 1 | `100` | 每次轮询最多恢复的书签数 |
| `LockLeaseSeconds` | 秒 > 0 | `60` | 实例锁与轮询领导权的租约时长（秒），持有者每三分之一租约续约一次 |
| `HolderId` | 文本 | — | 本节点写进租约行的持有者标识；空白视为未配置，缺省机器名:进程 ID:8 位随机十六进制；有孤立的代理项即启动失败 |
| `LockConnection` | 文本 | — | 租约表的命名连接（SqlSugar 是同名 ConfigId）；SQLite 上必须配到另一个库文件，否则调用方事务里取实例锁会等自己的事务而超时；空白视为未配置，缺省在平台库 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 workflow.database.poller 的重探间隔（秒），也是单次探测的超时 |

### 审计

#### XiHan:Auditing

读取方：[Auditing.Abstractions](/packages/auditing-abstractions) 的 `AuditingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Selection` | `Protected` / `All` / `None` | `Protected` | 没有显式动作时记哪些操作：声明了权限的、全部或不记（不区分大小写） |
| `IncludeSuccesses` | 布尔 | `true` | 是否记录成功的调用；为 false 时只记失败 |
| `Exclude:<序号>` | 文本 | — | 按操作排除：操作 ID，或以 `*` 结尾的前缀（`profile.*`、`my-*`）；按选择规则挑出的操作命中即不记，显式动作照记；须写成列表，某一项不合法或写成单个值时启动失败 |

#### XiHan:Auditing:InMemory

读取方：[Auditing.InMemory](/packages/auditing-inmemory) 的 `InMemoryAuditingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Capacity` | 整数 ≥ 1 | `10000` | 保留的事件数上限，满了丢最旧的 |
| `LogEvents` | 布尔 | `true` | 是否把每条事件写进日志（Information 级） |

#### XiHan:Auditing:Database

读取方：[Auditing.Database](/packages/auditing-database) 的 `DatabaseAuditingOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `QueueCapacity` | 整数 ≥ 1 | `10000` | 等待落库的事件数上限，满了丢弃新事件并计数 |
| `BatchSize` | 整数 ≥ 1 | `100` | 一批落库的事件数上限，攒够即刷写 |
| `FlushIntervalSeconds` | 秒 > 0 | `1` | 刷写间隔（秒），不足一批也按此周期刷写 |
| `LogEvents` | 布尔 | `true` | 是否把每条事件写进日志（Information 级） |

### 对象存储

#### XiHan:ObjectStorage:Stores

读取方：[ObjectStorage.Abstractions](/packages/objectstorage-abstractions) 的 `BlobStores`，命名实例在首次取用时才读定义，见[分片、预签名与命名实例](/object-storage/advanced)。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:ObjectStorage:Stores:<名字>:Provider` | 文本 | 必填 | 建这个实例的 Provider，如 `filesystem`、`s3` |
| `XiHan:ObjectStorage:Stores:<名字>:<设置>` | 文本 | — | 交给该 Provider 的设置，键与它自己的配置节相同 |
| `XiHan:ObjectStorage:StoreMaxCount` | 整数 1～1024 | `64` | 已建的命名实例数上限 |
| `XiHan:ObjectStorage:StoreHealthProbeIntervalSeconds` | 秒 > 0 | `15` | 命名实例健康探测的间隔 |

#### XiHan:ObjectStorage:FileSystem

读取方：[ObjectStorage.FileSystem](/packages/objectstorage-filesystem) 的 `FileSystemObjectStorageOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RootPath` | 文本 | — | 根目录；缺省 `<应用目录>/blobs`，相对路径按当前目录解析，空白视为未配置 |
| `MaxTotalBytes` | 整数 ≥ 1 | `1073741824` | 全部对象的总字节上限（缺省 1 GiB） |
| `MaxBlobBytes` | 整数 ≥ 1 | `268435456` | 单个对象的字节上限（缺省 256 MiB） |
| `MultipartExpiryHours` | 小时 > 0 | `168` | 未完成的分片上传保留多久（小时）；过期即拒绝再传分片与完成，启动时与运行期间清掉 |
| `MaxMultipartUploads` | 整数 ≥ 1 | `1000` | 未完成的分片上传数上限；暂存的分片另计入总配额 |

#### XiHan:ObjectStorage:S3

读取方：[ObjectStorage.S3](/packages/objectstorage-s3) 的 `S3ObjectStorageOptions`；资源绑定 `objectstorage` 的主值与属性优先于本节的连接与凭据。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServiceUrl` | 文本 | — | 服务端点，绝对 http(s) URL；没有时按 Region 访问 S3；绑定 objectstorage 的值优先 |
| `AccessKey` | 文本 | — | 访问密钥 ID；与 SecretKey 都没有时用 AWS SDK 默认凭据链；绑定属性 accessKey 优先（空白不算） |
| `SecretKey` | 文本 | — | 访问密钥；绑定属性 secretKey 优先（空白不算） |
| `SessionToken` | 文本 | — | 临时凭据的会话令牌；必须与 AccessKey、SecretKey 同时给出，否则读取失败；绑定属性 sessionToken 优先（空白不算） |
| `HealthBucket` | 文本 | — | 框架探测用的桶：健康项对它 HEAD；ConditionalWrites 开启时启动、建实例与后台重试时在其中写探测键 .xihan/probe/conditional-write，此时必填 |
| `ConditionalWrites` | 布尔 | `true` | 不覆盖写入由条件写入（If-None-Match）保证：开启时启动探测，探明不认、凭据被拒或探测桶不存在即启动失败；只有连不上照常启动、后台重试，探明之前 Overwrite = false 的写入返回 OBJECTSTORAGE_UNAVAILABLE_004；关闭时一律 OBJECTSTORAGE_UNAVAILABLE_003 |
| `Region` | 文本 | `us-east-1` | 区域：访问 Amazon S3 时选端点，访问兼容服务时作签名区域；绑定属性 region 优先 |
| `ForcePathStyle` | 布尔 | `true` | 桶名放在路径而不是主机名里；绑定属性 forcePathStyle 优先 |
| `EnsureBuckets` | 布尔 | `false` | 写入时桶不存在就创建 |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 objectstorage.s3.connection 的重探间隔（秒），也是单次探测的超时 |
| `RequestTimeoutSeconds` | 秒 > 0，≤ 86400 | — | 单次 HTTP 请求的超时（秒），每次尝试各算各的；不写时不另设时限（SDK 对 S3 的缺省，约 24.8 天）；超时返回 OBJECTSTORAGE_UNAVAILABLE_001 |
| `MaxAttempts` | 整数 1～10 | — | 一次操作最多发出的请求数，含首次，1 即不重试；不写时取 SDK 的缺省（标准重试模式，共 3 次） |
| `ProxyHost` | 文本 | — | HTTP 代理的主机：主机名或 IP 字面量，不带协议、端口、路径与用户信息；必须与 ProxyPort 同时给出 |
| `ProxyPort` | 整数 1～65535 | — | HTTP 代理的端口；必须与 ProxyHost 同时给出 |
| `ProxyUserName` | 文本 | — | 代理的用户名，可选；必须与 ProxyPassword 同时给出，且只能跟着代理给 |
| `ProxyPassword` | 文本 | — | 代理的口令，可选；必须与 ProxyUserName 同时给出 |
| `NamedInstancesUseAmbientCredentials` | 布尔 | `false` | 运营方开关：命名实例可以不给 AccessKey 与 SecretKey、改用宿主的 AWS 凭据链；没打开时不给密钥即登记失败（OBJECTSTORAGE_VALIDATION_003）。不在实例设置的键里，缺省实例不受约束；不是布尔值时建 Provider 即失败 |
| `NamedInstancesAllowProxy` | 布尔 | `false` | 运营方开关：命名实例可以在设置里配 ProxyHost 等四项；没打开时配了代理即登记失败（OBJECTSTORAGE_VALIDATION_003），不建客户端。不在实例设置的键里，缺省实例不受约束；不是布尔值时建 Provider 即失败 |

#### XiHan:ObjectStorage:SignedUrls

读取方：[Hosting.AspNetCore](/packages/hosting-aspnetcore) 的 `HostedBlobUrlOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Secret` | 文本 | 必填 | 预签名地址的 HMAC-SHA256 密钥，UTF-8 至少 32 字节、不能有孤立的代理项；多实例部署须一致 |
| `BaseUrl` | 文本 | `/blobs` | 地址前缀：不带查询串的绝对 http(s) 地址或以 / 开头的路径，末尾 / 去掉 |

### 可观测性

#### XiHan:Observability:OpenTelemetry

读取方：[Observability.OpenTelemetry](/packages/observability-opentelemetry) 的 `OpenTelemetryOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServiceName` | 文本 | — | 资源属性 service.name；缺省取入口程序集名；空白或有孤立的代理项即启动失败 |
| `ServiceVersion` | 文本 | — | 资源属性 service.version；缺省取入口程序集版本 |
| `Tracing` | 布尔 | `true` | 是否导出追踪 |
| `Metrics` | 布尔 | `true` | 是否导出指标 |
| `Logging` | 布尔 | `true` | 是否把 Microsoft.Extensions.Logging 的日志经 OpenTelemetry 导出 |
| `Console` | 布尔 | `false` | 是否同时写到控制台导出器（开发用） |
| `SamplingRatio` | 数 0～1 | `1` | 根 Span 的采样比例；有上游决定的沿用上游 |
| `Otlp:Enabled` | 布尔 | — | 启用 OTLP 导出；缺省自动：配了端点（键或环境变量）即启用 |
| `Otlp:Endpoint` | 文本 | — | OTLP 端点（绝对 URI）；没有时导出器按标准环境变量与默认端口决定 |
| `Otlp:Protocol` | 枚举 | — | OTLP 协议 Grpc 或 HttpProtobuf，缺省 Grpc；须与 Otlp:Endpoint 同时配置 |
| `Sources` | 文本 | — | 默认之外额外订阅的 Activity 源，逗号分隔 |
| `Meters` | 文本 | — | 默认之外额外订阅的 Meter，逗号分隔 |

#### XiHan:Observability:Host

读取方：[Observability.Host](/packages/observability-host) 的 `HostObservabilityOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `SampleIntervalSeconds` | 秒 > 0，≤ 3600 | `5` | 采样间隔（秒）；CPU 使用率与网卡速率是相邻两次采样之差 |

### AI

#### XiHan:AI

读取方：[AI.Abstractions](/packages/ai-abstractions) 的 `AIOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Providers:<Provider 名>:Properties:<键>` | 文本 | — | 原样透传给该 Provider 工厂的属性 |
| `Providers:<Provider 名>:Kind` | 文本 | — | Provider 种类（按小写匹配工厂），每个 Provider 必填；名字为小写字母数字与 ._- |
| `Providers:<Provider 名>:Endpoint` | 文本 | — | 端点，须为绝对 http(s) 地址；空表示 Provider 官方端点 |
| `Providers:<Provider 名>:ApiKey` | 文本 | — | API 密钥；空时由 Provider 决定 |
| `Providers:<Provider 名>:ChatModel` | 文本 | — | 聊天模型 |
| `Providers:<Provider 名>:EmbeddingModel` | 文本 | — | 嵌入模型 |
| `Providers:<Provider 名>:EmbeddingDimensions` | 整数 ≥ 1 | — | 嵌入维度；不写用模型默认维度 |
| `Providers:<Provider 名>:EmbeddingBatchSize` | 整数 ≥ 1 | `10` | 知识库流水线一次最多交给嵌入模型的文本条数，超过的分批依次调用；厂商的单次上限更高时可以调大 |
| `Providers:<Provider 名>:TimeoutSeconds` | 秒 > 0 | — | Provider 调用的时限（秒），须为有限正数；不写为 100 秒。IAIChat 与知识库流水线按它落成超时令牌：完整应答覆盖整次调用（含函数调用循环），流式按等每个更新计时，与调用方取消同时触发时报超时 |
| `Tools:<操作 ID>` | 文本 | — | 操作工具名覆盖：键为操作 ID，值为工具名 |
| `Prompts:<提示词名>:Template` | 文本 | — | 提示词模板，每个提示词必填；也可直接写成 Prompts:{prompt} 的值 |
| `Prompts:<提示词名>:Description` | 文本 | — | 提示词说明 |
| `DefaultProvider` | 文本 | — | 框架自带目录的默认聊天 Provider；不写且只有一个 Provider 时取它。IAIChat 与知识库在请求没写 Provider 时问目录，应用替换了目录时这一项不起作用 |
| `DefaultEmbeddingProvider` | 文本 | — | 框架自带目录的默认嵌入 Provider；不写时同 DefaultProvider |
| `Guardrails:Enabled` | 布尔 | `false` | 是否登记内置关键词护栏 |
| `Guardrails:BlockedKeywords:<序号>` | 文本 | — | 被禁止的关键词（不区分大小写的子串），空白项忽略 |
| `Guardrails:InjectionPatterns:<序号>` | 文本 | — | 提示注入的正则模式（不区分大小写），空白项忽略 |
| `Guardrails:UseBuiltInInjectionHeuristics` | 布尔 | `true` | 是否启用内置的中英文提示注入模式 |
| `Knowledge:EmbeddingProvider` | 文本 | — | 知识库的嵌入 Provider；不写用目录的默认嵌入 Provider，请求写了 Provider 时以请求为准 |
| `Knowledge:PromptName` | 文本 | — | 提示增强用的提示词模板名；不写用内置模板 |
| `Knowledge:Collection` | 文本 | `knowledge` | 默认集合名，须合 `^[a-z0-9][a-z0-9._-]{0,63}$` |
| `Knowledge:Dimensions` | 整数 ≥ 1 | `1536` | 知识库嵌入维度 |
| `Knowledge:ChunkSize` | 整数 ≥ 1 | `1000` | 切块大小（字符） |
| `Knowledge:ChunkOverlap` | 整数 ≥ 0 | `100` | 相邻块的重叠（字符） |
| `Knowledge:Top` | 整数 ≥ 1 | `5` | 默认检索条数 |

#### XiHan:AI:VectorData

读取方：[AI.VectorData](/packages/ai-vectordata) 的 `VectorDataKnowledgeOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `HealthProbeIntervalSeconds` | 秒 > 0 | `15` | 健康项 ai.vectordata.store 的重探间隔（秒），也是单次探测的超时；须为有限正数 |

### 远程配置

#### XiHan:Configuration:Nacos

读取方：[Configuration.Nacos](/packages/configuration-nacos) 的 `NacosOptions`；资源绑定 `nacos` 的主值与属性优先于本节的连接与凭据。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServerAddresses` | 文本 | 必填 | 服务地址，逗号或分号分隔的绝对 http(s) URL，按序尝试；绑定 nacos 的值优先，没有绑定或其值为空时读本键 |
| `UserName` | 文本 | — | 登录用户名；与 Password 都给出时先登录取令牌；空白视为没有；绑定 nacos 的属性 username 优先 |
| `Password` | 文本 | — | 登录密码；与 UserName 一起给出时生效；绑定 nacos 的属性 password 优先 |
| `Tenant` | 文本 | — | Nacos 命名空间 ID（租户）；没有或空白表示公共命名空间 |
| `Group` | 文本 | `DEFAULT_GROUP` | 配置分组；空白视为未配置 |
| `Format` | `Json` / `Properties` | `Json` | 配置内容的格式，决定怎样展平成配置键；不区分大小写 |
| `ApiVersion` | `Auto` / `V1` / `V3` | `Auto` | 调用的 Nacos HTTP 接口版本；Auto 第一次连某个地址时探测，2.x 用 v1、3.x 用 v3；不区分大小写，不收数字 |
| `LongPollTimeoutSeconds` | 秒 > 0 | `30` | 长轮询窗口（秒），只用于 v1；v3 没有监听接口 |
| `RequestTimeoutSeconds` | 秒 > 0 | `10` | 单次请求（取文档、登录）的超时（秒） |
| `AllowInsecureHttp` | 布尔 | `false` | 配置了用户名密码时是否允许非本机的 http 地址；默认否，口令与令牌在 http 上是明文 |

### 协议

#### XiHan:Protocols:Http

读取方：[Protocols.Http](/packages/protocols-http) 的 `HttpProtocolOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Routes:<操作 ID>` | 文本 | — | 操作 ID 对应的路由 METHOD /template，方法限 GET/POST/PUT/PATCH/DELETE |
| `RoutePrefix` | 文本 | — | 所有操作路由的前缀，须以 / 开头、不以 / 结尾；不写或为空表示无前缀 |
| `MaxRequestBodyBytes` | 整数 ≥ 1 | `4194304` | 操作请求体的上限（字节）：超过为 PROTOCOLS_VALIDATION_011；只管操作端点，宿主自己映射的端点照 Kestrel 的限制 |

#### XiHan:Protocols:Grpc

读取方：[Protocols.Grpc](/packages/protocols-grpc) 的 `GrpcProtocolOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Methods:<操作 ID>` | 文本 | — | 操作 ID 对应的 gRPC 方法名，写作 Service/Method（protobuf 标识符），覆盖约定推导 |
| `Package` | 文本 | — | protobuf 包名（点分小写标识符），也是服务路径前缀；不写或空白表示没有包 |

#### XiHan:Protocols:Mcp

读取方：[Protocols.Mcp](/packages/protocols-mcp) 的 `McpProtocolOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Tools:<操作 ID>` | 文本 | — | 操作 ID 对应的 MCP tool 名（字母、数字、_、-，1–64 个字符），覆盖约定推导 |
| `ServerName` | 文本 | — | initialize 答复里的服务端名；不写时用应用名 |
| `ServerVersion` | 文本 | — | initialize 答复里的服务端版本，不能为空白；不写时为应用的版本（入口程序集的信息版本去掉 + 之后的构建元数据，没有时取程序集版本，都取不到为 0.0.0），不是框架版本 |
| `Instructions` | 文本 | — | initialize 答复里给客户端模型的使用说明；不写表示不给 |
| `AllowedOrigins:<序号>` | 文本 | — | HTTP 入口允许的浏览器源（scheme://host[:port]，http 或 https，没有路径、查询、片段与用户信息）；请求带的 Origin 不在其中即 403 |
| `MaxRequestBodyBytes` | 整数 ≥ 1 | `4194304` | HTTP 入口的请求体上限（字节），超过即 413 |
| `MaxStdioLineBytes` | 整数 ≥ 1 | `4194304` | stdio 传输一行的上限（字节，不含行尾与开头的 BOM）；超过的一行读到行尾丢弃、答复解析错误（-32700），接着读下一行 |

#### XiHan:Protocols:CloudEvents

读取方：[Protocols.CloudEvents](/packages/protocols-cloudevents) 的 `CloudEventsProtocolOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Topics:<事件类型>` | 文本 | — | 事件类型映射到的主题，须是合法主题名；没有映射的类型以 PROTOCOLS_VALIDATION_009 拒绝，除非打开 `AcceptUnmappedTypes` |
| `Webhooks:<主题>` | 文本 | — | 主题（键须是合法主题名）对应的出站 Webhook 地址，须是绝对 http(s) URL |
| `Inbound` | `Dispatch` / `Publish` | `Dispatch` | 入站处理方式：Dispatch 在请求内派发，Publish 发布到代理后立即 202；不区分大小写 |
| `MaxRequestBodyBytes` | 整数 ≥ 1 | `1048576` | 入站请求体的字节上限，超过为 PROTOCOLS_VALIDATION_013 |
| `MaxBatchSize` | 整数 ≥ 1 | `100` | 入站 batch 的事件数上限，超过为 PROTOCOLS_VALIDATION_014 |
| `Outbound` | `Binary` / `Structured` | `Binary` | 出站 Webhook 的内容模式，不区分大小写；Batch 只用于入站，配置它会抛异常 |
| `PropagateTraceContext` | 布尔 | `false` | 出站 Webhook 是否在 HTTP 头里写追踪上下文（traceparent、tracestate、baggage）；缺省不写，只作用于 Webhook 的命名客户端 |
| `AcceptUnmappedTypes` | 布尔 | `false` | 入站是否接受没有在 Topics 映射的事件类型（以类型本身为主题）；缺省只收映射过的类型 |

#### XiHan:Protocols:Webhooks

读取方：[Protocols.Webhooks](/packages/protocols-webhooks) 的 `WebhooksProtocolOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `StoreCapacity` | 整数 ≥ 1 | `1000` | 缺省内存存储保留的入站报文条数，满了淘汰最早的一条；应用替换了存储时不起作用 |
| `DeferredCapacity` | 整数 ≥ 1 | `1000` | 先存后应答（Defer）方式的后台队列容量，满了按失败应答，处理结果为 PROTOCOLS_UNAVAILABLE_004 |
| `MaxReplayBatchSize` | 整数 ≥ 1 | `100` | 一次重放的标识数上限（去重后），超过为 PROTOCOLS_VALIDATION_018 |

### 插件

#### XiHan:Plugins:OutOfProcess

读取方：[Plugins.OutOfProcess](/packages/plugins-outofprocess) 的 `OutOfProcessPluginOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Directories:<序号>` | 文本 | — | 启动时装载的插件目录，每个含 xihan.manifest.json；相对当前目录，空白项忽略 |
| `Grants:<清单 ID>:<序号>` | 文本 | — | 按清单 ID 授予插件的权限；未配置的插件为空授予 |
| `WorkDirectory` | 文本 | — | 插件工作目录的根，每个插件一个子目录；不写时取临时目录下的 `xihan-plugins-<用户名>` |
| `HandshakeTimeoutSeconds` | 秒 > 0 | `10` | 读到握手行并完成 Handshake 的时限（秒） |
| `StartTimeoutSeconds` | 秒 > 0 | `30` | Configure 与 Start 各自的时限（秒） |
| `StopGraceSeconds` | 秒 > 0 | — | 停止宽限（秒）；不写时取内核的 XiHan:Kernel:StopTimeoutSeconds |
| `HealthIntervalSeconds` | 秒 > 0 | `10` | 健康推送不可用时的轮询间隔（秒） |
| `RestartWindowSeconds` | 秒 > 0 | `600` | 统计自动重启次数的时间窗（秒） |
| `HealthFailures` | 整数 ≥ 1 | `3` | 连续多少次健康探测失败视为进程失效 |
| `RestartLimit` | 整数 ≥ 0 | `5` | RestartWindowSeconds 时间窗内最多自动重启次数，之后保持 Failed，直到卸载再加载 |

#### XiHan:Plugins:Wasm

读取方：[Plugins.Wasm](/packages/plugins-wasm) 的 `WasmPluginOptions`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Directories:<序号>` | 文本 | — | 启动时装载的插件目录，含清单与模块文件；相对当前目录，空白项忽略 |
| `Grants:<清单 ID>:<序号>` | 文本 | — | 按清单 ID 授予的 capability: 权限；未配置的插件为空授予 |
| `Mounts:<清单 ID>:<客体路径>` | 文本 | — | 清单 ID 下客体路径映射到的宿主目录；fs.read:/fs.write: 权限只在映射了才算授予 |
| `WorkDirectory` | 文本 | — | 插件工作目录的根，每个插件一个子目录；不写时取临时目录下的 `xihan-plugins-wasm-<用户名>` |
| `MemoryLimitBytes` | 整数 ≥ 1 | `67108864` | 线性内存上限（字节），默认 64 MiB |
| `MaxTableElements` | 整数 ≥ 1 | `100000` | 每个表的元素数上限，table.grow 超过即失败 |
| `StackLimitBytes` | 整数 ≥ 1 | `1048576` | Wasm 栈上限（字节），默认 1 MiB |
| `EpochIntervalMilliseconds` | 毫秒 > 0 | `10` | epoch 递增间隔（毫秒），即 CPU 截止时间的粒度 |
| `CallTimeoutSeconds` | 秒 > 0 | `30` | 生命周期调用与没有截止时间的调用的时限（秒） |
| `MiddlewareTimeoutMilliseconds` | 毫秒 > 0 | `100` | 中间件钩子每次调用的时限（毫秒） |
| `HealthIntervalSeconds` | 秒 > 0 | `10` | 健康轮询间隔（秒） |
| `RestartWindowSeconds` | 秒 > 0 | `600` | 统计自动重建次数的时间窗（秒） |
| `HealthFailures` | 整数 ≥ 1 | `3` | 连续多少次健康探测失败视为实例失效 |
| `RestartLimit` | 整数 ≥ 0 | `5` | RestartWindowSeconds 时间窗内最多自动重建次数，之后保持 Failed，直到卸载再加载 |

## 进阶与大型项目

### 多环境

- 环境名来自 `ASPNETCORE_ENVIRONMENT`（Web 宿主）或 `DOTNET_ENVIRONMENT`，决定装载哪个 `appsettings.{环境}.json`。把差异写在环境文件里，`appsettings.json` 只放各环境都成立的缺省值。
- 开发机上的口令用用户机密（`dotnet user-secrets`），它只在 Development 环境装载，不会进仓库，见 [ASP.NET Core 中的配置](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/configuration/)。
- 测试、预发、生产的差异尽量只是「挂载哪份 ConfigMap、注入哪些绑定」，镜像保持同一份。

### 配置中心与密钥

多个服务共享、需要集中修改与审计的配置放配置中心（框架带 Nacos Provider，别的配置中心实现 `IRemoteConfigurationClient`）；口令、令牌与连接串放密钥库，经 `AddXiHanSecrets` 按名字映射到配置键，例如映射到 `XiHan:Bindings:db:value` 让数据库绑定的主值来自密钥库。两者都必须在 `AddXiHan` 之前加入，见[远程配置与密钥](/configuration/remote)。

### Kubernetes 与 ConfigMap

`xihan pack` 按应用清单把 `config.files` 做成 ConfigMap，挂到 `XIHAN_CONFIG_PATH`，并打开轮询式文件监视；凭据经资源绑定挂 Secret。ConfigMap 更新后应用自己的 `IOptionsMonitor<T>` 跟着变，`XiHan:*` 的改动用滚动重启生效，见[配置目录与热更新](/configuration/config-directory)与 [Kubernetes](/deployment/kubernetes)。

### 排查最终生效的值

一个键同时出现在几个来源里时，`IConfigurationRoot.GetDebugView()` 列出每个键的最终值与它来自哪个配置源：

```csharp
if (app.Environment.IsDevelopment())
{
    // 只在开发环境暴露：输出里有明文的连接串与口令
    app.MapGet("/debug/config", () => ((IConfigurationRoot)app.Configuration).GetDebugView());
}
```

::: danger 不要在生产环境暴露配置
`GetDebugView()` 与把整个配置节序列化出去一样，会带出映射进配置的密钥与绑定的主值。框架选项的 `ToString()` 会遮蔽凭据（见[远程配置与密钥](/configuration/remote#选项打印时遮蔽凭据)），配置树本身不会。
:::

## 扩展与二次开发

- **给自己的包写选项**：照框架的写法，选项类型带 `ConfigurationSection` 常量与静态 `FromConfiguration(IConfiguration)`，标量用 `ConfigurationValues` 读，凭据成员在 `PrintMembers` 里用 `Redaction.Redact` 遮蔽，并在特性清单的 `Contributes.Config` 声明配置节。Provider 包的完整写法见[写一个 Provider](/extending/provider)。
- **接一个新的配置来源**：配置中心实现 `IRemoteConfigurationClient`，密钥库实现 `ISecretStore`，用 `Configuration.Conformance` 的一致性套件验证，见 [Configuration.Abstractions](/packages/configuration-abstractions)。与框架契约无关的来源照 .NET 的方式写 `IConfigurationSource` 即可，框架读的是同一个 `IConfiguration`。
- **改变挂载目录的装载方式**：配置目录的查找规则在内核的 `ConfigurationDirectory`，自己搭宿主时可以照同样的规则装载，见[配置目录与热更新](/configuration/config-directory#扩展与二次开发)。

## 常见问题

### 改了 XiHan 下的配置为什么不生效

框架选项在 `AddXiHan` 时读一次并登记为单例，运行中改文件、改 ConfigMap 或改配置中心都不会改变正在运行的特性，要重启。只有应用自己经 `IOptionsMonitor<T>` 读的值会热更新。另一个常见原因是同一个键被更高优先级的来源覆盖了，例如环境变量覆盖了挂载文件，用上一节的 `GetDebugView()` 看它最终来自哪里。

### 写了空字符串为什么启动失败

数字、布尔、枚举类的键「写了就必须合法」：空串也算写了，`'XiHan:Kernel:StopTimeoutSeconds' must be a positive number of seconds, but was ''.`。不想设就删掉这个键，或在环境变量里不设它。文本键多半「空白视为未配置」，以配置键全集的说明为准。

### 列表该写成数组还是逗号分隔

看配置键全集里的键名：带 `<序号>` 的写成数组（JSON 数组，环境变量写 `XiHan__Hosting__Roles__0=http`、`XiHan__Hosting__Roles__1=worker`）；说明里写「逗号分隔」的写成一个字符串，例如 `XiHan:Localization:Locales`、`XiHan:Observability:OpenTelemetry:Sources`、`Security.InMemory` 里主体的 `Roles` 与授予。写反了的后果因键而异：`XiHan:Hosting:Roles` 与 `XiHan:Auditing:Exclude` 写成单个值会启动失败，出站地址策略的 `AllowedNetworks` 写成单个值读到的是空列表，等于没写。

### 应用的配置节能放在 XiHan 下面吗

不要。`XiHan:<领域>` 留给框架与 Provider 包，应用放进去可能与以后的包撞名，也会出现在 `xihan_framework_config` 查不到的位置。用应用自己的名字，例如 `Orders`、`Shop:Billing`。

## 延伸阅读

- [配置目录与热更新](/configuration/config-directory)：挂载目录、配置源优先级与 ConfigMap 热更新
- [资源绑定](/configuration/bindings)：数据库、缓存与消息代理的连接信息
- [远程配置与密钥](/configuration/remote)：配置中心与密钥库
- [Kernel](/packages/kernel)：`KernelOptions`、`ConfigurationValues` 与 `XiHan:Kernel` 配置节
- [.NET 中的配置](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/configuration)、[.NET 中的选项模式](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/options)、[配置绑定源生成器](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/configuration-generator)
