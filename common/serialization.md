来源：https://framework.docs.xihanfun.com/common/serialization

# JSON 序列化与 Native AOT

这一章讲框架为什么要求源生成的序列化、哪些地方需要登记 `JsonSerializerContext`、怎样把上下文插进 HTTP 的解析链、缓存与领域事件对序列化器的要求、哪些包能以 Native AOT 发布，以及发布 AOT 应用的步骤与常见的坑。读完你能把一个用 Standard 组合的应用发布成单个原生可执行文件。前置知识是[操作契约](/web/operations)与[配置模型与选项](/configuration/options)；源生成器与 Native AOT 本身是什么，见 [.NET 基础](/concepts/dotnet#源生成器)。

## 概念

Native AOT 把应用编译成原生代码：启动快、内存小、不带 JIT。代价是运行期不能再靠反射发现类型，`JsonSerializer.Serialize(obj)` 这种依赖反射元数据的调用会在裁剪后失败，或在编译期报裁剪与 AOT 警告。只要应用里有一处反射序列化，AOT 发布就会失败或留下隐患。概念与取舍见 [.NET 基础的 Native AOT 一节](/concepts/dotnet#native-aot)。

框架的原语层、内核与全部抽象包都不使用运行期反射：服务显式注册，操作与仓储的登记代码由源生成器产出，配置按键显式读取，JSON 编解码只经源生成的类型元数据（`JsonTypeInfo`）。这些包的项目都设置了 `IsAotCompatible`，裁剪与 AOT 分析器的警告在构建时视为错误。应用要做的只有一件事：把与框架交换的类型登记到 `JsonSerializerContext`，再把上下文交到需要它的地方。框架不提供对象映射与序列化封装，序列化直接使用 System.Text.Json。

即使不发布 AOT，这件事也要做：操作的请求与响应类型是 OpenAPI、gRPC 与 MCP 共用的契约元数据，`Kernel.Generators` 从登记的上下文生成它们的 JSON Schema。

> 图：一个源生成上下文登记一次类型，分别交给 HTTP 解析链、领域事件与缓存；生成器在编译期核对漏登记的类型

应用与框架交换的类型要在编译期登记到 `JsonSerializerContext`，按用途交给不同的地方：

| 用途 | 登记方式 | 漏登记时 |
| --- | --- | --- |
| 操作的请求与响应 | 项目里任一 `JsonSerializerContext` 上的 `[JsonSerializable]` | 编译失败：`Kernel.Generators` 报 `XHG002` |
| 最小 API 端点的返回值 | `ConfigureHttpJsonOptions` 把上下文插到解析链最前面 | AOT 下运行期抛 `NotSupportedException`，发布时出现 IL2026 / IL3050 |
| 领域事件映射成消息 | `AddDomainEvent<T>(topic, type, jsonTypeInfo, subject)` 的 `JsonTypeInfo<T>` 参数 | 编译不过：参数必填 |
| 共享缓存的值 | 容器里注册带 `TypeInfoResolver` 的 `JsonSerializerOptions`，或直接注册 `ICacheSerializer` | 首次写入共享缓存时抛 `NotSupportedException` |
| 应用自己的选项绑定 | 项目属性 `EnableConfigurationBindingGenerator`，或像框架一样按键读取 | AOT 下 `Bind` / `Get<T>` 报裁剪警告 |

## 最小示例

我们把一个带下单操作的应用发布成 Native AOT。先写序列化上下文，登记全部与外界交换的类型：

```csharp
// ShopJsonContext.cs
using System.Text.Json.Serialization;
using XiHan.Framework.Domain.Events;

namespace Shop;

public sealed record PlaceOrderRequest(string Name, int Amount);

public sealed record OrderResponse(Guid Id, string Name, int Amount);

// 领域事件实现 IDomainEvent，带发生时间 OccurredAt
public sealed record OrderPlaced(Guid OrderId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record Greeting(string Message);

public sealed record CartSnapshot(Guid CartId, IReadOnlyList<string> Items);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(PlaceOrderRequest))]
[JsonSerializable(typeof(OrderResponse))]
[JsonSerializable(typeof(OrderPlaced))]
[JsonSerializable(typeof(Greeting))]
[JsonSerializable(typeof(CartSnapshot))]
internal sealed partial class ShopJsonContext : JsonSerializerContext;
```

`Program.cs` 与[第一个应用](/getting-started/first-app)一样（Standard 组合、`HttpProtocolFeature` 与 `OrdersFeature`），多出来的只有两处：把上下文插到 HTTP JSON 解析链最前面，以及一个返回自定义类型的端点：

```csharp
// builder.Build() 之前：源生成的序列化上下文放在解析链最前面，端点返回的类型不走反射序列化
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, ShopJsonContext.Default));

// app.UseXiHan() 之后
app.MapGet("/greet", (string? name) => new Greeting($"Hello, {name ?? "XiHan"}!"));
```

项目文件声明 AOT 发布，并打开最小 API 的请求委托生成器：

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <!-- 最小 API 的端点委托在编译期生成，去掉反射绑定 -->
    <EnableRequestDelegateGenerator>true</EnableRequestDelegateGenerator>
    <PublishAot>true</PublishAot>
  </PropertyGroup>
</Project>
```

发布（Linux 上先装好 `clang` 与 `zlib1g-dev`，见[发布 AOT 应用](#发布-aot-应用)）：

```bash
dotnet publish -c Release -o ./publish
```

`./publish` 里是一个原生可执行文件，没有 `.dll`。运行它，`curl localhost:5000/greet?name=Ada` 返回 `{"message":"Hello, Ada!"}`，`POST /orders` 照常返回 201。构建期如果某个请求或响应类型漏登记，`Kernel.Generators` 报 `XHG002` 让编译失败；端点返回了未登记的类型，发布期会出现 IL2026 / IL3050 这类裁剪与 AOT 警告。

## 登记 JsonSerializerContext

示例选项的含义：属性名用 camelCase；读取不区分大小写；允许从字符串读数字，因为 HTTP 适配器把路由值与查询串（都是字符串）合并进请求对象。

- `Kernel.Generators` 从当前项目的 `JsonSerializerContext` 取序列化元数据，并为每个操作生成请求与响应的 JSON Schema。引用的其他程序集里的上下文不参与解析：操作声明在哪个项目，上下文就放在那个项目里，`[JsonSerializable]` 可以引用其他程序集的类型。
- 嵌套在请求或响应里的类型（集合元素、子对象）不必单独 `[JsonSerializable]`，生成器会随根类型一起生成元数据。
- 多个上下文可以共存，用 `TypeInfoResolverChain` 按顺序组合；同一类型登记在两个上下文里时按链上的顺序取第一个。
- 应用代码里自己序列化时同样传 `JsonTypeInfo`，不用 `Serialize(object)`：

```csharp
var json = JsonSerializer.Serialize(response, ShopJsonContext.Default.OrderResponse);
```

`XHG002` 的消息形如 `Type 'Shop.PlaceOrderRequest' used by operation 'orders.create' is not registered with [JsonSerializable] in any JsonSerializerContext of this project`，按提示把类型加到项目里的上下文即可。

## 端点返回值与解析链

操作契约的请求与响应由框架用登记的元数据编解码，不经 HTTP 的 `JsonOptions`。但 `MapGet` 这类最小 API 端点返回的对象由 ASP.NET Core 序列化，走 `Microsoft.AspNetCore.Http.Json.JsonOptions` 的解析链，缺省末尾是反射解析器。`TypeInfoResolverChain.Insert(0, ShopJsonContext.Default)` 把源生成的上下文放到最前面，端点返回的类型先在这里命中；AOT 发布时反射解析器不可用，没有命中的类型会抛出 `NotSupportedException`。`EnableRequestDelegateGenerator` 则让端点参数的绑定在编译期生成，去掉参数绑定里的反射。

## 领域事件与消息

聚合记录的领域事件要映射成消息发布，事件类型实现 `IDomainEvent`（它只要求一个 `DateTimeOffset OccurredAt`），登记时直接传源生成的 `JsonTypeInfo<T>`：

```csharp
// 在特性的 Configure 里：OrderPlaced 发到 orders 主题，类型 orders.placed，subject 是订单
context.Services.AddDomainEvent<OrderPlaced>("orders", "orders.placed", ShopJsonContext.Default.OrderPlaced, static placed => $"order/{placed.OrderId:N}");
```

`ShopJsonContext.Default.OrderPlaced` 是生成器按 `[JsonSerializable(typeof(OrderPlaced))]` 生成的属性；不需要 subject 时用不带最后一个参数的重载。消息信封的其他字段见[领域事件与发件箱](/messaging/domain-events)。

## 缓存序列化器

跨进程缓存（Redis、Remote）把值序列化后存进字节存储，序列化器在 Provider 装配时按以下顺序决定：

1. 容器里已登记的 `ICacheSerializer`：原样使用。
2. 已登记的 `JsonSerializerOptions`：用它构造 `JsonCacheSerializer`，并把框架组件经 `CacheSerializerRegistration.AddTypeInfo` 登记的类型元数据并在应用的解析器之后（同一类型两边都有时按应用的）。
3. 两者都没有：`Caching.Redis` 与 `Caching.Remote` 退回 `JsonCacheSerializer.CreateReflectionBased()`，它标注了 `RequiresUnreferencedCode` / `RequiresDynamicCode`，AOT 下不可用。

`JsonCacheSerializer` 要求选项带 `TypeInfoResolver`（源生成上下文），没有时构造即抛 `ArgumentException`；上下文里没有登记的类型抛 `NotSupportedException`，不悄悄退回反射。要避免反射，走前两种方式，并且在 `AddXiHan` 之前登记。首选第二种：

```csharp
using System.Text.Json;

// 共享缓存的值：登记带源生成解析器的选项，框架组件自己的缓存类型会并到它之后
builder.Services.AddSingleton(new JsonSerializerOptions { TypeInfoResolver = ShopJsonContext.Default });
```

`Localization.Database`、`MultiTenancy.Database` 与 `Security.Database` 会把翻译版本戳、租户、授权等缓存类型经 `AddTypeInfo` 登记，应用的上下文不必认识它们。直接登记 `ICacheSerializer` 时这一步不会发生，这些类型要应用自己处理：

```csharp
using XiHan.Framework.Caching.Abstractions.Serialization;

// 另一种写法：直接登记序列化器；这时框架组件放进缓存的类型要自己处理
builder.Services.AddSingleton<ICacheSerializer>(new JsonCacheSerializer(new JsonSerializerOptions { TypeInfoResolver = ShopJsonContext.Default }));
```

内存缓存不序列化，所以只在内存缓存下跑过的代码换成 Redis 后，值类型第一次需要能被序列化；不在上下文里的类型会在那时抛出。缓存的用法见[缓存读写](/caching/basics)。

## 包的 AOT 兼容性

下表以各项目的 `IsAotCompatible` 设置为准，各包参考页的信息表也标出了这一项。

| 子系统 | 兼容 Native AOT | 不兼容 |
| --- | --- | --- |
| 基础 | `Primitives`、`Kernel`、`Domain`、全部 `.Abstractions` | — |
| 宿主与协议 | `Hosting.AspNetCore`、`Hosting.CommandLine`、`Protocols.Http`、`Protocols.Grpc`、`Protocols.Mcp`、`Protocols.CloudEvents`、`Protocols.Webhooks` | — |
| 组合包 | `Profiles.Minimal`、`Profiles.Standard`、`Profiles.Full` | — |
| 持久化 | `Persistence.InMemory` | `Persistence.EntityFrameworkCore`（EF Core 运行期构建模型）、`Persistence.SqlSugar`（实体映射与表达式翻译基于反射） |
| 缓存 | `Caching.InMemory`、`Caching.Hybrid` | `Caching.Redis`（StackExchange.Redis 未声明 AOT 兼容）、`Caching.Remote`（无源生成序列化器时退回反射） |
| 消息 | `Messaging.InMemory` | `Messaging.RabbitMQ`（RabbitMQ.Client 未声明 AOT 兼容）、`Messaging.Kafka`（librdkafka 本机库）、`Messaging.Redis`（StackExchange.Redis 未声明 AOT 兼容） |
| 安全 | `Security.InMemory`、`Security.Database`、`Security.Ip2Region`、`Security.WebAuthn` | `Security.Jwt`、`Security.OpenIdConnect`（Microsoft.IdentityModel 未声明 AOT 兼容） |
| 多租户、本地化、审计、调度、工作流 | 全部 `InMemory` 与 `Database` 实现、`Scheduling.Kubernetes` | — |
| 对象存储 | `ObjectStorage.FileSystem` | `ObjectStorage.S3`（AWS SDK 请求编组基于反射） |
| 配置与观测 | `Configuration.Nacos`、`Observability.Host`、`Observability.OpenTelemetry` | — |
| AI | `AI.Abstractions`、`AI.Mcp` | `AI.OpenAI`、`AI.VectorData`（SDK 未声明 AOT 兼容或基于反射映射） |
| 插件 | — | `Plugins.Protocol`、`Plugins.InProcess`、`Plugins.OutOfProcess`、`Plugins.Wasm`（protobuf 描述符反射、程序集加载或原生绑定） |
| 工具链 | `Kernel.Generators` 与 `Persistence.Generators` 生成的代码 | 生成器、分析器与 `Cli` 本身是编译期或工具组件，不随应用发布 |

各子系统的 `.Conformance` 一致性测试包只在测试项目里使用，不声明 AOT 兼容。

Database 包本身兼容，但它们经仓储访问数据库，实际能否 AOT 取决于应用选中的持久化 Provider：EF Core 与 SqlSugar Provider 都不兼容，`Persistence.InMemory` 兼容。`Plugins.InProcess` 是框架里唯一允许反射的地方（加载插件程序集），相关 API 标注了 `RequiresDynamicCode`。

## 发布 AOT 应用

仓库的 `framework/samples/SimpleApp` 是 AOT 冒烟项目：项目文件里声明了 `PublishAot` 与 `EnableRequestDelegateGenerator`，序列化上下文 `SampleJsonContext` 登记了全部操作类型与端点返回值，CI 每次在 Ubuntu 上装好 `clang` 与 `zlib1g-dev` 后以 Native AOT 发布它。按它的写法：

1. 只引用兼容 AOT 的包，持久化用 `Persistence.InMemory` 或自己实现兼容 AOT 的 Provider。
2. 项目文件声明 `PublishAot` 与 `EnableRequestDelegateGenerator`（见上面的项目文件）。应用自己用 `Bind` / `Get<T>` 绑定选项时再加 `EnableConfigurationBindingGenerator`，或像框架一样按键读取。
3. 把源生成的上下文放到 HTTP JSON 解析链最前面。
4. 共享缓存与领域事件按上文登记序列化器与 `JsonTypeInfo`。
5. 准备本机工具链：Linux 装 `clang` 与 `zlib1g-dev`（Ubuntu 上 `sudo apt-get install -y clang zlib1g-dev`），Windows 装 Visual Studio 的「使用 C++ 的桌面开发」工作负载。只能为当前操作系统发布，Linux 的可执行文件要在 Linux（或容器）里发布。
6. `dotnet publish -c Release -o ./publish`。

发布时出现的裁剪或 AOT 警告（IL2026、IL3050 等）都要处理，不要用 `NoWarn` 压掉；它们通常指向某个走了反射序列化的类型（端点返回值没进解析链、缓存值没登记）或引用了不兼容 AOT 的包。

::: warning 几个常见的坑
- **NETSDK1207**：`PublishAot` 要写在项目文件里，不要在命令行传 `-p:PublishAot=true`。命令行属性是全局属性，会一路传给引用的项目，引用了 `netstandard2.0` 的分析器或生成器项目（如 `Kernel.Generators`）时报这个错误。
- **InvariantGlobalization**：`framework/samples` 下的示例都开着它以减小体积。开着时没有区域数据，`LocaleName.CultureOf` 退回不变文化，按调用方语言格式化日期会得到不变文化的格式；消息模板里数字的小数点与分组符不受影响，见[全球化和本地化](/common/localization#语言文件与嵌入方式)。
- **只在内存缓存下验证过**：内存缓存不序列化，换成 Redis 后第一次写入才暴露漏登记的类型。发布前用真实的共享缓存跑一遍。
:::

## 大型项目建议

- **每个项目一个上下文**：操作声明在哪个项目，上下文就放在哪个项目；宿主项目再有一个上下文管端点返回值与缓存值。多个上下文用 `TypeInfoResolverChain` 组合，不要把全部类型堆进一个跨项目的上下文。
- **统一选项**：几个上下文的 `[JsonSourceGenerationOptions]` 保持一致（命名策略、大小写、数字处理），否则同一个类型在 HTTP 与缓存里的 JSON 形状会不同。
- **CI 里跑 AOT 发布**：像 SimpleApp 一样把 AOT 发布做成冒烟步骤，裁剪警告在合并前就能暴露；应用项目设 `IsAotCompatible` 可以让分析器在每次构建时检查。
- **不打算 AOT 也先零反射**：先把登记做全，以后换 AOT 或换共享缓存时不会成片出错。

## 常见问题

### 不发布 AOT，还需要登记 JsonSerializerContext 吗

需要。操作的请求与响应必须登记，否则 `Kernel.Generators` 报 `XHG002`，生成不出 Schema；这是 OpenAPI、gRPC 与 MCP 共用的契约元数据，与是否 AOT 无关。只有最小 API 端点返回值与缓存值在非 AOT 下可以退回反射。

### 为什么框架不提供对象映射

映射库多数在运行期用反射或表达式树，与零反射冲突。实体与响应之间的转换写成显式的构造或静态方法，例如 `new OrderResponse(order.Id, order.Name, order.Amount)`；需要大量映射时选用编译期生成代码的映射库，保持零反射。

### 怎样确认应用真的没有反射

以 `PublishAot` 发布并运行一遍全部端点。框架自己的包在构建时就把 AOT 分析器的警告视为错误，应用项目也可以在项目文件里设 `IsAotCompatible` 让分析器在每次构建时检查。

### 引用了 EF Core 还能 AOT 吗

`Persistence.EntityFrameworkCore` 没有声明 AOT 兼容，发布时会有裁剪警告，框架不保证它在 AOT 下可用。需要 AOT 又需要关系数据库时，自己实现一个兼容 AOT 的持久化 Provider，或把 AOT 留给不访问数据库的边缘服务。

## 延伸阅读

- [.NET 基础](/concepts/dotnet#native-aot)：Native AOT、源生成器与框架的落地方式
- [Kernel.Generators](/packages/kernel-generators)：`XHG002` 与 Schema 生成
- [Caching.Abstractions](/packages/caching-abstractions)：`ICacheSerializer` 与 `JsonCacheSerializer`
- [Messaging.Abstractions](/packages/messaging-abstractions)：`AddDomainEvent`
- [Hosting.AspNetCore](/packages/hosting-aspnetcore)：Web 宿主的 AOT 兼容性
- [System.Text.Json 源生成](https://learn.microsoft.com/zh-cn/dotnet/standard/serialization/system-text-json/source-generation)、[Native AOT 部署](https://learn.microsoft.com/zh-cn/dotnet/core/deploying/native-aot/)
- 下一章：[AI：模型与对话](/ai/chat)
