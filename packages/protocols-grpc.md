来源：https://framework.docs.xihanfun.com/packages/protocols-grpc

# XiHan.Framework.Protocols.Grpc

gRPC 协议适配器，提供 `protocols.grpc@1`：把 `Expose.Grpc` 的操作契约发布成 gRPC 一元方法（服务 `{Resource}`、方法 `{Verb}`），以操作的 JSON Schema 作为 protobuf 描述在两种线格式之间转换，并发布由同一份描述生成的 `.proto`。适用于服务之间要用 gRPC 调用操作的场景。用法教程见 [gRPC](/protocols/grpc)，gRPC 本身见概念页 [gRPC](/concepts/grpc)。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Protocols.Grpc` |
| 环层 | Ring 5（协议与插件） |
| 能力 | 提供 `protocols.grpc@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `GrpcProtocolFeature`（清单 ID `xihan.protocols.grpc`，种类 `Protocol`） |
| 配置节 | `XiHan:Protocols:Grpc` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Hosting.AspNetCore`、`XiHan.Framework.Localization.Abstractions`；`Grpc.AspNetCore.Server`；共享框架 `Microsoft.AspNetCore.App` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | Preview |

## 概念

`GrpcProtocolFeature` 调用 `AddGrpc()`，登记选项与一个 `IServiceMethodProvider`：方法在运行时按操作表动态绑定，消息以字节数组传递，服务端不编译 `.proto`，也不依赖 `Google.Protobuf`。操作表（`GrpcOperationTable`）在第一次解析时由操作登记表建成一次，这时全部特性已装配、登记表已定型；之后运行期登记的操作（如插件加载的）不会成为 gRPC 方法。

> 图：操作表在第一次解析时由登记表建成一次，方法绑定与 .proto 出自同一份描述；每次调用只在两种线格式之间按描述转换

每个方法调用都是一次独立调用：处理器以请求的 HTTP/2 头建调用上下文，叠加 `MapXiHanGrpc()` 上的授权约定，把请求按 Schema 从 protobuf 解码为 JSON 载荷，经完整内核管道执行，再把响应编码回 protobuf。gRPC 方法的端点带 `PipelineBypassMetadata`，不经 `UseXiHan()` 的外层调用。失败映射为 gRPC 状态，错误码与 trace-id 放在尾部元数据。

## 何时使用

| 场景 | 选择 |
| --- | --- |
| 其他语言的服务调用你的操作，需要二进制线格式、HTTP/2 多路复用与截止时间 | 本包 |
| 浏览器、移动端、开放 API、通用 HTTP 客户端 | [Protocols.Http](/packages/protocols-http) |
| 服务端流、双向流、gRPC 反射服务 | 未提供；推送用[实时通信](/web/realtime)，异步用[发布与订阅](/messaging/pubsub) |
| 大模型客户端调用 | [Protocols.Mcp](/packages/protocols-mcp) |

同一份契约可以同时开 HTTP 与 gRPC，按调用方选，不必二选一。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Protocols.Grpc
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Full` 已包含本包并装配了特性，端点仍要自己映射。

```csharp
using XiHan.Framework.Protocols.Grpc;
using XiHan.Framework.Protocols.Grpc.Services;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<GrpcProtocolFeature>());

// app.UseXiHan() 之后
app.MapXiHanGrpc();    // /{package}.{Service}/{Method}
app.MapXiHanProto();   // GET /operations.proto
```

不用 TLS 时给 gRPC 单开一个 HTTP/2 端点（h2c）：

```json
{
  "Kestrel": {
    "Endpoints": {
      "Http": { "Url": "http://localhost:5000" },
      "Grpc": { "Url": "http://localhost:5001", "Protocols": "Http2" }
    }
  }
}
```

没有装配特性时 `MapXiHanGrpc()` / `MapXiHanProto()` 抛 `FrameworkException`；节点没有 `http` 角色时两者返回空的路由组，不映射端点。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Protocols:Grpc:Package` | string | 空 | protobuf 包名，小写标识符以点分隔，写进 `.proto` 的 `package`，也是方法路径前缀；只有空白视为没配 |
| `XiHan:Protocols:Grpc:Methods:<操作 ID>` | string | — | `Service/Method`，覆盖推导的名字 |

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

消息大小等 gRPC 服务端选项照常用 `builder.Services.AddGrpc(options => …)` 配置，与本包的 `AddGrpc()` 合并：

```csharp
builder.Services.AddGrpc(options => options.MaxReceiveMessageSize = 8 * 1024 * 1024);
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `GrpcProtocolFeature` | 特性入口 |
| `GrpcProtocolOptions` | `Package`、`Methods`；`MethodFor(contract)` 给出某个操作实际的服务 / 方法名；`FromConfiguration` |
| `Services.OperationGrpcEndpointRouteBuilderExtensions` | `MapXiHanGrpc()`、`MapXiHanProto(pattern)`（缺省 `/operations.proto`，`text/plain; charset=utf-8`） |
| `Methods.GrpcMethodConvention` | `Derive(contract)`：资源段与动词的 PascalCase |
| `Methods.GrpcMethodName` | `Service`、`Method`；`PathFor(package)`、`FullServiceName(package)`、`Parse("Orders/List")` |
| `Methods.GrpcOperationTable` | `Operations`（每项 `GrpcOperation`：操作描述、方法名、请求与响应消息）、`Package`、`Proto`（生成的 `.proto` 文本） |
| `Proto.ProtoSchema` | `FromJsonSchema(schema)`：由 JSON Schema 建 protobuf 消息描述 |
| `Proto.ProtoDecoder`、`Proto.ProtoEncoder` | `Decode(message, bytes, writer)`、`Encode(message, json, output)`：protobuf 与 JSON 之间的转换；`ProtoDecoder.MaxDepth` 是 64 |
| `Proto.ProtoFileBuilder` | `Build(operations, package)` 生成 `.proto`；`Render(message)`、`ProtoFieldName(jsonName)` |
| `Proto.ProtoMessage`、`ProtoField`、`ProtoValueType`、`ProtoKind`、`ProtoCardinality` | 消息描述模型 |
| `Proto.ProtoException` | 线格式不合法或编码不成时抛出，处理器转成错误码 |
| `GrpcErrors` | 本包的错误码 |

## 使用示例

客户端用发布出的 `.proto` 生成代码调用，C# 客户端的完整项目见 [gRPC 快速开始](/protocols/grpc#快速开始)。用 grpcurl 试调：

```bash
curl -s http://localhost:5000/operations.proto -o operations.proto
grpcurl -plaintext -proto operations.proto -H "authorization: ApiKey dev-alice-key" \
  -d '{"name":"widget","amount":3}' localhost:5001 Orders/Create
```

JSON Schema 到 protobuf 的映射表见 [由 JSON Schema 推出线格式](/protocols/grpc#由-json-schema-推出线格式)。

## 行为与限制

- **发布范围**：`Expose` 含 `Grpc` 且稳定性不是 `Internal` 的操作，且必须有 Schema。
- **启动即校验**：名字、Schema 与消息形状的问题都在建操作表时失败，应用启动不起来，见下表。
- **名字**：服务 = 资源段的 PascalCase（`order-lines` → `OrderLines`），方法 = 动词的 PascalCase；必须匹配 `^[A-Za-z_][A-Za-z0-9_]*$`。
- **消息**：消息名取 Schema 的 `title`（封闭泛型带实参名，如 `PageResultOfUserResponse`），`$defs` 里的每个对象定义一个消息；字段号按属性声明顺序从 1 起，`$ref` 嵌套超过 16 层不可表示。字符串枚举映射为 `string`，不建 proto `enum`；`integer` 无格式与 `decimal` 映射为十进制文本。
- **缺省值**：线上缺席的布尔、数值、`repeated`、`map` 字段按 proto3 默认值补进 JSON；字符串、字节、嵌套消息缺席即缺席。
- **弃用**：`Stability.Deprecated` 的操作的 `rpc` 带 `option deprecated = true;`，方法照常调用。
- **调用来源**：协议 `grpc`、目标为方法全名，远端地址与 User-Agent 沿用 HTTP/2 请求。
- **上下文**：读 `traceparent`、`baggage`、`authorization`、`accept-language`、`xihan-deadline`，没有或读不出时取 `grpc-timeout`；截止时间头不为空而读不出时记一条不带原值的限频 Warning，调用照常。
- **未就绪**：应用不在服务状态（启动中或正在停止）时以 `Unavailable` 拒绝、不进管道，尾部元数据带 `xihan-error-code: KERNEL_UNAVAILABLE_001`。
- **不提供**：流式方法、gRPC 反射服务。

操作返回的失败按错误 KIND 映射为 gRPC 状态（全表见[状态、错误映射与尾部元数据](/protocols/grpc#状态、错误映射与尾部元数据)）；`DENIED` 中 `SECURITY_DENIED_001`（未认证）、`SECURITY_DENIED_003`（凭据无效）、`SECURITY_DENIED_007`（需要二次验证）为 `Unauthenticated`，其余为 `PermissionDenied`。尾部元数据 `xihan-trace-id` 是 trace-id（成功时也有），`xihan-error-code` 是错误码（只在失败时有）；`grpc-message` 按 `accept-language` 翻译。

| 错误码 | 情形 |
| --- | --- |
| `PROTOCOLS_VALIDATION_005` | 请求不是合法的 protobuf 或与 Schema 不符，或嵌套消息超过 64 层（`InvalidArgument`） |
| `PROTOCOLS_VALIDATION_006` | 暴露给 gRPC 的操作没有 Schema，或 Schema 无法映射为 protobuf（启动失败） |
| `PROTOCOLS_VALIDATION_007` | 推导或配置的服务 / 方法名不合法（启动失败） |
| `PROTOCOLS_CONFLICT_004` | 两个操作得到同一个服务 / 方法名（启动失败） |
| `PROTOCOLS_CONFLICT_003` | 同名 protobuf 消息在不同操作里形状不同（启动失败） |
| `PROTOCOLS_UNEXPECTED_001` | 响应无法按 Schema 编码为 protobuf（`Internal`） |

## 扩展点

- **端点约定**：`MapXiHanGrpc()` 返回的约定构建器可以挂 `RequireXiHanAuthentication()` / `RequireXiHanPermission(...)`，它们被带进每次调用、与契约的要求叠加判定；`MapXiHanProto()` 只能挂 ASP.NET Core 自己的约定（如 `RequireHost`），挂 `RequireXiHan*` 启动失败（`SECURITY_VALIDATION_008`）。
- **名字**：配置 `Methods:<操作 ID>` 覆盖单个操作；`GrpcProtocolOptions.MethodFor(contract)` 查实际名字。
- **线格式工具**：`ProtoSchema`、`ProtoDecoder`、`ProtoEncoder`、`ProtoFileBuilder` 是公开的，可以在网关、测试或代码生成工具里复用同一套映射。
- **服务端选项与拦截器**：`builder.Services.AddGrpc(...)` 照常配置 gRPC 服务端（消息大小、压缩、拦截器）。

## 常见问题

### 插件里的操作没有出现在 gRPC 上

操作表在第一次解析时建一次，之后运行期登记的操作不会成为 gRPC 方法。需要随插件动态出现的接口用 HTTP 或 MCP，它们跟随登记表。

### 启动时报 `PROTOCOLS_VALIDATION_006`

某个暴露给 gRPC 的操作的 Schema 映射不成 protobuf（数组套数组、映射套映射、多分支联合等）。把嵌套的那一层包成一个记录类型，或把这个操作的 `Expose` 去掉 `Grpc`。

### 浏览器里能直接调吗

不能，浏览器无法发原生 gRPC 请求；同一份契约开 `Expose.Http` 给浏览器用。

## 延伸阅读

- [gRPC](/protocols/grpc)、[操作契约](/web/operations)、概念页 [gRPC](/concepts/grpc)
- [Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Protocols.Http](/packages/protocols-http)、[Kernel.Generators](/packages/kernel-generators)
- [gRPC 官方文档](https://grpc.io/docs/what-is-grpc/core-concepts/)、[ASP.NET Core 中的 gRPC 服务](https://learn.microsoft.com/zh-cn/aspnet/core/grpc/aspnetcore)
