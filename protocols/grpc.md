来源：https://framework.docs.xihanfun.com/protocols/grpc

# gRPC

这一章讲 HTTP 之外的协议载体。这一页先说清「一份契约，多个载体」：同一个操作怎样同时出现在 HTTP、gRPC、MCP、命令行与入站 Webhook 上，各载体怎么选；再专讲 gRPC 适配器：怎样启用，服务名与方法名怎样推出，protobuf 线格式怎样由 JSON Schema 推出，`/operations.proto` 怎样交给客户端生成代码，调用上下文、授权与错误怎样映射到 gRPC。读完你能把已有的操作发布成 gRPC 一元方法，并让任何语言的客户端按 `.proto` 生成桩代码调用。前置知识是[操作契约](/web/operations)；gRPC 本身（protobuf、HTTP/2、四种调用类型、截止时间与状态码）见概念页 [gRPC](/concepts/grpc)。

## 概念

### 一份契约，多个载体

传统做法里，同一个业务要对 HTTP 写控制器、对 gRPC 另写 `.proto` 与服务实现、对大模型再手写一个 tool、对运维再写一个脚本：几份契约、几份校验、几套授权，改一处漏一处。

框架只保留一份契约：`[Operation]` 标注的 `IOperation<TRequest, TResponse>`。生成器（`Kernel.Generators`）从它产出请求 / 响应的 JSON Schema 和登记代码，特性在 `Configure` 里调用 `context.AddGeneratedOperations()` 把操作放进操作登记表。各协议适配器读同一个登记表、同一份 Schema：HTTP 由它推出路由与 OpenAPI，gRPC 由它推出 protobuf 消息与 `.proto`，MCP 把它原样作为 tool 的 `inputSchema` / `outputSchema`，命令行由它把 `--name value` 转成类型正确的载荷。每个载体上的一次调用都以自己的调用上下文经过同一条内核管道，认证、按契约授权、校验、事务与审计处处相同。这种「契约驱动、协议无关」的思路与动态 API 的对比见概念页[动态 API](/concepts/dynamic-api)。

> 图：一份操作契约经登记表发布到多个协议载体，每个载体上的调用都以自己的上下文走同一条内核管道

操作发布在哪些协议上由 `[Operation]` 的 `Expose` 决定，取值是可组合的标志：`Http`、`Grpc`、`Mcp`、`CommandLine`、`Ai`（作为 AI 对话里的工具，见[工具与知识库](/ai/tools)），`None` 表示只在进程内调用。没写 `Expose` 时取程序集上 `[assembly: OperationDefaults(Expose = …)]` 的值，程序集也没声明时是 `Expose.All`，即全部协议；想强制每个操作都写明，把分析器诊断 `XHG004` 的级别设为 `error`。`Stability = Stability.Internal` 的操作不在任何协议上发布，无论 `Expose` 写了什么。

| 载体 | 包 | 发布条件 | `orders.create` 在这里是 | 入口 |
| --- | --- | --- | --- | --- |
| HTTP | `Protocols.Http` | `Expose.Http` | `POST /orders` | `MapXiHanOperations()`、`MapXiHanOpenApi()` |
| gRPC | `Protocols.Grpc` | `Expose.Grpc`，且有 Schema | 方法 `Orders/Create` | `MapXiHanGrpc()`、`MapXiHanProto()` |
| MCP | `Protocols.Mcp` | `Expose.Mcp` | tool `orders_create` | `MapXiHanMcp()`；命令行宿主的 `mcp` 命令 |
| 命令行 | `Hosting.CommandLine` | `Expose.CommandLine` | 命令 `orders create` | `invoke orders.create` |
| 入站 Webhook | `Protocols.Webhooks` | 不看 `Expose`，接收方按操作 ID 调用 | 接收方派发的目标 | `MapXiHanWebhooks()` |
| CloudEvents | `Protocols.CloudEvents` | 不发布操作 | —（事件类型映射到主题） | `MapXiHanCloudEvents()`；`CloudEventsWebhookPublisher` |

CloudEvents 与入站 Webhook 是两个特例。CloudEvents 不暴露操作，它是消息信封的 HTTP 绑定：入站事件按类型映射到主题交给消息处理器，出站把信封 POST 到别的服务。入站 Webhook 接的是第三方格式各异的回调，接收方验签后以服务身份调用一个内部操作，这个操作通常是 `Expose.None`，外面调不到它。

### 怎么选载体

同一份契约可以同时开多个载体，选择看调用方是谁：

> 图：按调用方选载体：同一份契约在各载体上只是线格式、凭据来源与失败的表达方式不同

- 浏览器、移动端、第三方开发者：HTTP，见[路由与载荷](/web/routing)。
- 服务之间、需要二进制线格式与截止时间、调用方是其他语言：gRPC，本页。
- 让大模型客户端调用业务：[MCP](/protocols/mcp)。
- 运维脚本、CI、批处理，或 MCP 客户端要以子进程启动应用：[命令行宿主](/protocols/command-line)。
- 外部系统以 CloudEvents 推事件进来、或要把消息推给外部 HTTP 端点：[CloudEvents](/protocols/cloudevents)。
- 支付、短信这类第三方平台按自己的格式回调：[入站 Webhook](/protocols/webhooks)。

### gRPC 适配器做什么

gRPC 适配器从操作的 JSON Schema 推出 protobuf 消息与一元方法，服务端不编译 `.proto`，也不依赖 `Google.Protobuf`：方法在运行时按操作表动态绑定，消息以字节传递，适配器按 Schema 在 protobuf 与 JSON 之间转换。同一份描述生成的 `.proto` 经 `GET /operations.proto` 发给客户端，客户端用各语言的 gRPC 工具生成桩代码。

适用：服务之间的同步调用，调用方是 Go、Java、Python 等其他语言的服务，或需要 HTTP/2 多路复用、二进制线格式、截止时间沿调用链传递。不适用：浏览器直接调用（用 HTTP），需要服务端流或双向流（只提供一元方法，推送用[实时通信](/web/realtime)，异步用[发布与订阅](/messaging/pubsub)），需要 gRPC 反射服务（未提供，用 `.proto` 文件代替）。

## 快速开始

我们从零建一个同时提供 HTTP 与 gRPC 的订单服务。四步：引用包；写操作契约；给 Kestrel 一个 HTTP/2 端点；装配特性并映射端点。

```bash
dotnet new web -n Orders
cd Orders
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Protocols.Grpc
dotnet add package XiHan.Framework.Kernel.Generators
```

`Kernel.Generators` 是源生成器，在项目文件里给它的 `PackageReference` 加上 `PrivateAssets="all"`。

契约只要在 `Expose` 里带上 `Grpc`，别的不改。`Orders.cs`：

```csharp
using System.Text.Json.Serialization;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace Orders;

public sealed record PlaceOrderRequest(string Name, int Amount);

public sealed record OrderResponse(Guid Id, string Name, int Amount, DateTimeOffset CreatedAt);

public sealed record ListOrdersRequest;

public sealed record OrderList(IReadOnlyList<OrderResponse> Items);

[Operation(Id, Expose = Expose.Http | Expose.Grpc, Permission = "orders.write")]
public sealed class CreateOrder(TimeProvider clock) : IOperation<PlaceOrderRequest, OrderResponse>
{
    public const string Id = "orders.create";

    public ValueTask<Result<OrderResponse>> HandleAsync(PlaceOrderRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new OrderResponse(Guid.NewGuid(), request.Name, request.Amount, clock.GetUtcNow())));
}

[Operation(Id, Expose = Expose.Http | Expose.Grpc, Permission = "orders.read")]
public sealed class ListOrders : IOperation<ListOrdersRequest, OrderList>
{
    public const string Id = "orders.list";

    public ValueTask<Result<OrderList>> HandleAsync(ListOrdersRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new OrderList([])));
}

// 请求与响应类型都要登记到某个 JsonSerializerContext，否则生成器报 XHG002
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PlaceOrderRequest))]
[JsonSerializable(typeof(OrderResponse))]
[JsonSerializable(typeof(ListOrdersRequest))]
[JsonSerializable(typeof(OrderList))]
internal sealed partial class OrdersJsonContext : JsonSerializerContext;

public sealed class OrdersFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.acme.orders",
        Package = "Orders",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions { Permissions = ["orders.read", "orders.write"] },
        Entry = typeof(OrdersFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.AddPermission(new PermissionDefinition("orders.read", "Read orders"));
        context.AddPermission(new PermissionDefinition("orders.write", "Place orders"));
        context.AddGeneratedOperations();
    }
}
```

不用 TLS 时，Kestrel 不能在同一个端口上同时协商 HTTP/1.1 与 HTTP/2，所以给 gRPC 单开一个只跑 HTTP/2 的端口（h2c）。`appsettings.json` 里同时放两个演示账号，权限来自内存授权：

```json
{
  "Kestrel": {
    "Endpoints": {
      "Http": { "Url": "http://localhost:5000" },
      "Grpc": { "Url": "http://localhost:5001", "Protocols": "Http2" }
    }
  },
  "XiHan": {
    "MultiTenancy": { "Tenants": { "acme": { "DisplayName": "Acme Corp" } } },
    "Security": {
      "InMemory": {
        "Principals": {
          "alice": { "ApiKey": "dev-alice-key", "DisplayName": "Alice", "Roles": "editor", "Tenant": "acme" }
        },
        "AnyTenantGrants": { "role": { "editor": "orders.read,orders.write" } }
      }
    }
  }
}
```

`Program.cs`：

```csharp
using Orders;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Grpc;
using XiHan.Framework.Protocols.Grpc.Services;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<GrpcProtocolFeature>()
    .UseFeature<OrdersFeature>());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanOperations();   // HTTP：POST /orders、GET /orders
app.MapXiHanGrpc();         // gRPC：Orders/Create、Orders/List
app.MapXiHanProto();        // GET /operations.proto

app.Run();
```

`dotnet run` 之后先取 `.proto`：

```bash
curl -s http://localhost:5000/operations.proto -o operations.proto
```

```protobuf
// Generated by XiHan Framework from operation contracts; the server derives it from the same schemas at runtime.
syntax = "proto3";

message ListOrdersRequest {
}

message OrderList {
  repeated OrderResponse items = 1;
}

message OrderResponse {
  string id = 1;
  string name = 2;
  int32 amount = 3;
  string created_at = 4;
}

message PlaceOrderRequest {
  string name = 1;
  int32 amount = 2;
}

service Orders {
  // orders.create
  rpc Create (PlaceOrderRequest) returns (OrderResponse);
  // orders.list
  rpc List (ListOrdersRequest) returns (OrderList);
}
```

`Guid` 与 `DateTimeOffset` 在 Schema 里是带 `format` 的字符串，所以在 protobuf 里也是 `string`；字段名是属性名的 lower_snake_case。

用 C# 客户端调用。另建一个控制台项目，引用 `Grpc.Net.Client`、`Google.Protobuf` 与 `Grpc.Tools`（`PrivateAssets="all"`），把刚取下的文件交给 `Grpc.Tools` 生成客户端：

::: code-group

```xml [OrdersClient.csproj]
<ItemGroup>
  <Protobuf Include="operations.proto" GrpcServices="Client" />
</ItemGroup>
```

```csharp [Program.cs]
using Grpc.Core;
using Grpc.Net.Client;

using var channel = GrpcChannel.ForAddress("http://localhost:5001");
var client = new Orders.OrdersClient(channel);
var headers = new Metadata { { "authorization", "ApiKey dev-alice-key" } };

var created = await client.CreateAsync(new PlaceOrderRequest { Name = "widget", Amount = 3 }, headers, deadline: DateTime.UtcNow.AddSeconds(5));
Console.WriteLine($"{created.Id} {created.Name} {created.Amount} {created.CreatedAt}");

try
{
    await client.ListAsync(new ListOrdersRequest());   // 故意不带凭据
}
catch (RpcException exception)
{
    Console.WriteLine($"{exception.StatusCode} {exception.Status.Detail}");
    Console.WriteLine($"xihan-error-code={exception.Trailers.GetValue("xihan-error-code")} xihan-trace-id={exception.Trailers.GetValue("xihan-trace-id")}");
}
```

:::

```text
078ca89c-c9ef-49de-87ef-070ea1a659ab widget 3 2026-12-03T08:33:54.855062+00:00
Unauthenticated This invocation requires authentication.
xihan-error-code=SECURITY_DENIED_001 xihan-trace-id=0f7caf6a1ea5d19982ea2abf4d40eaf2
```

凭据放在 `authorization` 元数据里，写法与 HTTP 的 `Authorization` 头相同；客户端设的 deadline 经 `grpc-timeout` 成为这次调用的截止时间。没有 .NET 环境时，用命令行工具 grpcurl 按同一个文件调用：

```bash
grpcurl -plaintext -proto operations.proto -H "authorization: ApiKey dev-alice-key" \
  -d '{"name":"widget","amount":3}' localhost:5001 Orders/Create
```

## 详细用法

### 一次调用经过什么

> 图：一次 gRPC 一元调用：请求头建上下文、protobuf 按 Schema 解成 JSON 进管道，响应再编码回 protobuf，错误码与 trace-id 走尾部元数据

方法由 `Grpc.AspNetCore.Server` 的 `IServiceMethodProvider` 在运行时绑定，全部是一元方法（`MethodType.Unary`），请求与响应以字节数组编组。处理器依次：以 HTTP/2 请求头建调用上下文，把 `MapXiHanGrpc()` 上的授权约定叠加进这次调用，把调用来源改记协议 `grpc` 与方法全名（如 `/Orders/Create`），先写下尾部元数据 `xihan-trace-id`；应用不在服务状态（启动中、停止中）时直接以 `Unavailable` 拒绝；按请求消息的描述把 protobuf 解成 JSON 载荷，经 `IOperationInvoker` 走完整管道；成功时把响应 JSON 编回 protobuf。

### 服务名、方法名与配置

服务名是操作 ID 资源段的 PascalCase（按连字符分段，`order-lines` → `OrderLines`），方法名是动词的 PascalCase：`orders.create` 就是 `Orders/Create`。想换名字或加包名，写在配置节 `XiHan:Protocols:Grpc`：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Protocols:Grpc:Package` | string | 空 | protobuf 包名，小写标识符以点分隔（`^[a-z_][a-z0-9_]*(\.[a-z_][a-z0-9_]*)*$`），写进 `.proto` 的 `package`，也是方法路径的前缀 `/{package}.{Service}/{Method}`；只有空白视为没配 |
| `XiHan:Protocols:Grpc:Methods:<操作 ID>` | string | — | `Service/Method`，显式覆盖推导出的名字 |

```json
{
  "XiHan": {
    "Protocols": {
      "Grpc": {
        "Package": "acme.orders",
        "Methods": { "orders.list": "Orders/ListAll" }
      }
    }
  }
}
```

配了包名之后，C# 客户端生成在命名空间 `Acme.Orders` 下，方法路径变成 `/acme.orders.Orders/Create`。

发布范围是 `Expose` 含 `Grpc`、稳定性不是 `Internal` 的操作。服务名与方法名必须匹配 `^[A-Za-z_][A-Za-z0-9_]*$`。下面几种情形在建操作表时失败，应用启动不起来：契约问题要在部署前暴露，而不是等第一个客户端调用。

| 错误码 | 情形 |
| --- | --- |
| `PROTOCOLS_VALIDATION_006` | 暴露给 gRPC 的操作没有 Schema，或 Schema 映射不成 protobuf |
| `PROTOCOLS_VALIDATION_007` | 推导或配置的服务名 / 方法名不合法 |
| `PROTOCOLS_CONFLICT_004` | 两个操作得到同一个服务 / 方法名 |
| `PROTOCOLS_CONFLICT_003` | 同名消息在不同操作里形状不同 |

### 由 JSON Schema 推出线格式

请求与响应各对应一个消息，消息名取 Schema 的 `title`（封闭泛型带实参名，如 `PageResultOfUserResponse`；没有 `title` 时是 `Message`），`$defs` 里的每个对象定义一个消息。字段号按 `properties` 的声明顺序从 1 起；`.proto` 里的字段名是属性名的 lower_snake_case，与推导的 `json_name` 不同时显式标注 `[json_name = "…"]`。

| JSON Schema | protobuf |
| --- | --- |
| `string`；`contentEncoding: base64` | `string`；`bytes` |
| `boolean` | `bool` |
| `integer` + `format: int32` / `int64` | `int32` / `int64` |
| `integer` 无格式 | `string`，十进制文本 |
| `number` + `format: float` / `double` | `float` / `double` |
| `number` 其他（`decimal`、无格式） | `string`，十进制文本 |
| `array` | `repeated T`，元素只能是标量或消息 |
| `object` + `additionalProperties` | `map<string, T>`；键总是 `string`，`Dictionary<int, T>` 也一样 |
| `$ref` 到对象定义 | 嵌套消息，允许递归 |
| `$ref` 到字符串枚举 | `string`，不建 proto `enum`，线格式不变 |
| 可空（`type` 或 `anyOf` 含 `null`） | `optional` |
| 无约束（`{}`）、没有属性的对象 | `string`，JSON 文本原样；作数组元素或映射值时同样 |

映射不了的形状在启动时报 `PROTOCOLS_VALIDATION_006`：数组里套数组（`List<List<T>>`）、数组或映射里套映射、两个非空类型的联合、`anyOf` 有不止一个非空分支、没有 `items` 的数组、内联的对象定义（生成器总把嵌套类型放进 `$defs`，手写 Schema 时才会遇到）、`$ref` 指向 `$defs` 之外或嵌套超过 16 层。把嵌套的那一层包成一个记录类型即可。

解码时，未知的字段号跳过；同一个非重复字段出现多次取最后一个；`repeated` 的数值与布尔字段打包与不打包两种写法都收；protobuf 的 group 不支持。线上缺席的布尔、数值、`repeated` 与 `map` 字段按 proto3 默认值补进 JSON（零值、`[]`、`{}`），所以契约 Schema 的 `required` 在 gRPC 上成立；字符串、字节与嵌套消息缺席即缺席，交给 Validate 阶段判定。编码时值为 `null` 与 Schema 里没有的属性不写，`repeated` 的数值与布尔字段打包写。嵌套消息超过 64 层的请求是 `InvalidArgument`。

### `/operations.proto`

`MapXiHanProto()` 把同一份描述生成的 `.proto` 发布在 `GET /operations.proto`，内容类型 `text/plain; charset=utf-8`，`pattern` 参数可改路径。服务端在运行时从 Schema 推出同样的线格式，这个文件只是给客户端生成桩代码用。文件里消息按名字排序，服务按名字分组排序，每个 `rpc` 前有一行 `// <操作 ID>` 注释。

契约里 `Stability = Stability.Deprecated` 的操作，它的 `rpc` 写成带 protobuf 标准方法选项的块，其余级别照旧以分号结束：

```protobuf
  // orders.archive
  rpc Archive (ArchiveOrderRequest) returns (OrderResponse) {
    option deprecated = true;
  }
```

各语言的 gRPC 生成器据此给生成的方法加弃用标记（C# 生成 `[Obsolete]`），客户端重新生成后编译器就会提示；方法照常绑定、照常调用。

### 上下文与截止时间

gRPC 元数据就是 HTTP/2 头，上下文的映射与 HTTP 相同（`HttpInvocation.CreateContext`）：

| 元数据 | 进入调用上下文 |
| --- | --- |
| `traceparent` | 追踪父级 |
| `baggage` | 只收已登记的 Baggage 键；`xihan.tenant` 与 `xihan.principal` 不收，租户与主体不能由调用方自报 |
| `authorization` | 凭据，由 Authenticate 阶段解释 |
| `accept-language` | 区域，失败文案按它翻译 |
| `xihan-deadline` | 截止时间，写法见 [ASP.NET Core 宿主](/web/hosting#请求如何变成调用上下文) |
| `grpc-timeout` | 没有 `xihan-deadline` 或它读不出时才看；1 到 8 位数字加单位 `H`、`M`、`S`、`m`、`u`、`n`，溢出按最大时刻 |

两个截止时间头都读不出时当作没有，调用照常执行；值不为空而读不出时，宿主记一条带头名、原值长度与操作 ID 的限频 Warning（不带原值）。调用来源的远端地址与 `User-Agent` 沿用承载它的 HTTP/2 请求。各字段的含义见[调用上下文](/startup/invocation-context)。

### 授权：契约权限与端点约定

gRPC 方法的端点带 `PipelineBypassMetadata.SelfInvoking`：它不经 `UseXiHan()` 的外层调用，而是每次调用在处理器里以自己的上下文走完整管道。契约上的 `Permission` / `Policy` 照常在 Authorize 阶段判定；`MapXiHanGrpc()` 上挂的端点约定也会被带进每次调用，与契约的要求叠加判定。例如要求整个 gRPC 入口都必须登录：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;

app.MapXiHanGrpc().RequireXiHanAuthentication();
```

`MapXiHanProto()` 是普通的绕过端点，不能挂 `RequireXiHan*`（挂了启动失败，`SECURITY_VALIDATION_008`）。`.proto` 只描述接口形状，通常可以公开；要收紧就用 ASP.NET Core 自己的约定，例如只在内网端口提供：

```csharp
app.MapXiHanProto("/internal/operations.proto").RequireHost("*:5000");
```

### 状态、错误映射与尾部元数据

操作返回的失败按错误码的 KIND 映射为 gRPC 状态，全表见[结果与错误处理](/web/errors#错误码)：

| KIND | gRPC 状态 |
| --- | --- |
| `VALIDATION` | `InvalidArgument` |
| `NOTFOUND` | `NotFound` |
| `CONFLICT` | `Aborted` |
| `DENIED` | `PermissionDenied`；未认证 `SECURITY_DENIED_001`、凭据无效 `SECURITY_DENIED_003`、需要二次验证 `SECURITY_DENIED_007` 为 `Unauthenticated` |
| `UNAVAILABLE` | `Unavailable`（限流也是它，HTTP 上限流是 429） |
| `TIMEOUT` | `DeadlineExceeded` |
| `CANCELLED` | `Cancelled` |
| `UNEXPECTED` 与其他 | `Internal` |

`grpc-message` 是按 `accept-language` 翻译的文案。尾部元数据 `xihan-trace-id` 是这次调用的 trace-id，成功时也有；`xihan-error-code` 是框架错误码，只在失败时有。客户端排障时拿 `xihan-trace-id` 去日志里查，拿 `xihan-error-code` 做程序判断，不解析文案。

适配器自己的失败：

| 错误码 | gRPC 状态 | 情形 |
| --- | --- | --- |
| `KERNEL_UNAVAILABLE_001` | `Unavailable` | 应用不在服务状态，不进管道 |
| `PROTOCOLS_VALIDATION_005` | `InvalidArgument` | 请求不是合法的 protobuf、与 Schema 不符或嵌套超过 64 层 |
| `PROTOCOLS_UNEXPECTED_001` | `Internal` | 响应编码不成 protobuf；原因只在错误详情里供日志，不发给调用方 |

未登记的方法由 gRPC 服务端答 `Unimplemented`。

## 进阶与大型项目

### 网关、负载均衡与 HTTP/2

- 生产环境启用 TLS 后，ALPN 能在同一个端口上协商 HTTP/1.1 与 HTTP/2，这时一个端点就够，`Protocols` 设为 `Http1AndHttp2`。h2c 只适合内网或开发环境。
- 网关到应用这一段也必须是 HTTP/2。gRPC 的长连接让四层负载均衡只在建连时分流，实例数变化后流量不均；用支持按请求分流的七层网关，或客户端负载均衡。
- `/operations.proto` 走的是普通 HTTP，可以放在网关的另一条路由上；gRPC 方法的路径是 `/{package}.{Service}/{Method}`，按包名前缀路由最简单，所以多服务的系统建议每个服务配一个 `Package`。
- 拆分接口节点与后台节点部署时（`XiHan:Hosting:Roles`，见[按节点角色启动](/startup/lifecycle#按节点角色启动)），没有 `http` 角色的节点上 `MapXiHanGrpc()` 与 `MapXiHanProto()` 什么都不映射。
- 按来源限流时，限流规则缺省的 `Protocols` 就含 `grpc`，见[分区限流](/caching/rate-limiting#配置规则)。

### 客户端代码生成与契约演进

- 把取 `.proto` 放进客户端仓库的构建流程：从测试环境的 `/operations.proto` 下载、提交进版本库，再由 `Grpc.Tools`、`protoc` 或各语言的工具生成；比较前后两份文件就能在评审里看到接口变化。
- **字段号由属性的声明顺序决定。** 往请求或响应记录里加属性只加在末尾，不调换、不删除已有属性，否则旧客户端会把字段读到错的位置。要删字段先把它标成可空、停止使用，下一个主版本再删。
- 改名用 `Methods:<操作 ID>` 固定线上的方法名，C# 里的类名、操作 ID 都可以继续演进。
- 要下线的操作先标 `Stability.Deprecated`，客户端重新生成后编译期就能看到。
- 操作表在第一次解析时建成一次，之后不随登记表变化：运行期由插件加载的操作要重启后才成为 gRPC 方法（MCP 的 tool 表则随登记表即时变化）。

### 性能与容量

请求与响应各经一次 protobuf 与 JSON 之间的转换，开销与 JSON 序列化同一个量级，换来的是服务端零 `.proto` 编译。消息大小上限、压缩等由 `Grpc.AspNetCore.Server` 的服务选项决定，可以在应用里继续配置，例如 `builder.Services.AddGrpc(options => options.MaxReceiveMessageSize = 8 * 1024 * 1024);`。

## 扩展与二次开发

- 名字：`GrpcMethodConvention.Derive(contract)` 给出推导规则，配置 `Methods` 覆盖；`GrpcProtocolOptions.MethodFor(contract)` 返回最终名字。
- 线格式工具：`ProtoSchema.FromJsonSchema`、`ProtoDecoder.Decode`、`ProtoEncoder.Encode`、`ProtoFileBuilder.Build` 都是公开的静态方法，`GrpcOperationTable` 的 `Proto` 属性就是 `.proto` 文本。做离线工具（比如在 CI 里不启动服务就生成 `.proto`）可以直接用它们。
- 想写一个新协议载体，照这个包的做法：从 `OperationRegistry` 取描述，以 `HttpInvocation.CreateContext` 或自己的映射建上下文，经 `IOperationInvoker` 调用。特性的写法见[编写特性](/extending/feature)。

## 常见问题

### gRPC 能和 HTTP 共用一个端口吗

明文（h2c）不行：Kestrel 不能在没有 TLS 的端口上同时协商 HTTP/1.1 与 HTTP/2，所以示例单开 5001 端口。启用 TLS 后，ALPN 能在同一个端口上协商两种协议，这时只需一个端点，`Protocols` 设为 `Http1AndHttp2`。

### 支持服务端流或双向流吗

不支持，只有一元方法。操作契约是「一个请求、一个响应」的模型，流式语义不在契约里。需要推送用[实时通信](/web/realtime)，需要异步处理用[发布与订阅](/messaging/pubsub)。

### 客户端能用 gRPC 反射发现服务吗

反射服务未提供。客户端用 `GET /operations.proto` 取 `.proto`，这份文件与服务端运行时推出的线格式一致。grpcurl 用 `-proto` 参数即可，不用 `-use-reflection`。

### 启动时报 `PROTOCOLS_VALIDATION_006` 怎么办

某个暴露给 gRPC 的操作的 Schema 映射不成 protobuf：常见的是数组里套数组或映射里套映射。把嵌套的那层包成一个记录类型即可；或者去掉这个操作的 `Expose.Grpc`。错误消息里带着出问题的字段路径。

### 客户端拿到的是 `Unavailable`，日志里却没有错误

先看尾部元数据 `xihan-error-code`：`KERNEL_UNAVAILABLE_001` 是应用还没进入服务状态或正在停止，滚动发布时常见，客户端按 gRPC 的重试策略重试即可；限流也映射为 `Unavailable`，错误码不同。

## 延伸阅读

- 概念：[gRPC](/concepts/grpc)、[动态 API](/concepts/dynamic-api)
- 包参考：[Protocols.Grpc](/packages/protocols-grpc)、[Protocols.Http](/packages/protocols-http)、[Kernel.Generators](/packages/kernel-generators)
- 契约与 Schema 的来源：[操作契约](/web/operations)、[规范化接口文档](/web/openapi)
- 错误码与 KIND：[结果与错误处理](/web/errors)
- 官方文档：[gRPC 核心概念](https://grpc.io/docs/what-is-grpc/core-concepts/)、[ASP.NET Core 中的 gRPC 服务](https://learn.microsoft.com/zh-cn/aspnet/core/grpc/aspnetcore)
- 下一页：[MCP](/protocols/mcp)，把同一份契约发布成大模型可调用的 tool
