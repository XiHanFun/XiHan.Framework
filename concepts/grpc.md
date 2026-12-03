来源：https://framework.docs.xihanfun.com/concepts/grpc

# gRPC

这一页讲 gRPC：它用 Protocol Buffers 定义接口与编码数据、跑在 HTTP/2 上，有四种调用类型，带截止时间、状态码与元数据。再讲它与 HTTP 加 JSON 相比的长处与代价、什么时候该选它，最后讲框架怎样把操作契约发布成 gRPC 方法、`.proto` 从哪里来，以及框架只支持哪些调用类型。

前置知识：[HTTP](/concepts/http)。

## 概念

gRPC 是一个远程过程调用（RPC）框架：客户端像调用本地方法一样调用另一台机器上的服务，参数与返回值在网络上的编码、传输、超时与错误都由框架处理。它最初由 Google 开发并开源，现在由云原生计算基金会（CNCF）托管，几乎所有主流语言都有官方实现。

### Protocol Buffers

gRPC 默认用 Protocol Buffers（简称 protobuf）做两件事：**接口定义语言**与**二进制编码**。接口写在 `.proto` 文件里：

```protobuf
syntax = "proto3";

message CreateOrderRequest {
  string name = 1;
  int32 amount = 2;
}

message OrderResponse {
  string id = 1;
  string name = 2;
  int32 amount = 3;
}

service Orders {
  rpc Create (CreateOrderRequest) returns (OrderResponse);
}
```

各语言的代码生成器读这份文件，生成强类型的消息类、客户端桩（stub）与服务端基类，调用方写 `client.Create(request)`，编译器就能检查参数类型。

每个字段后面的数字是**字段号**，编码时只写字段号与值、不写字段名，所以 protobuf 消息比同样内容的 JSON 小得多、解析也快。字段号也是兼容性的关键：加字段用新号，删掉的字段号也不能复用，旧客户端遇到不认识的字段号直接跳过，客户端与服务端因此不必同时发布。proto3 里没有赋值的字段读出来是默认值（数值 0、空字符串、`false`），线上不区分「没传」与「传了零值」，要区分时声明为 `optional`。

### 建在 HTTP/2 上

gRPC 用 HTTP/2 承载调用，一次调用就是一个 HTTP/2 流（stream），方法名在路径里（`/Orders/Create`）：

- **多路复用**：一个 TCP 连接上可以同时跑成百上千个调用，互不阻塞，服务之间维持少量长连接即可。
- **二进制分帧与头部压缩**：比 HTTP/1.1 的文本格式省带宽。
- **流**：HTTP/2 的流本身是双向的，gRPC 据此支持流式调用。
- **尾部（trailers）**：响应正文之后还能再发一组头，gRPC 把调用的最终状态放在这里。

依赖 HTTP/2 也带来限制：浏览器的 `fetch` 控制不了 HTTP/2 帧，也读不到尾部，所以浏览器不能直接调用 gRPC，要经 gRPC-Web 这类转换层；有些老旧的代理与负载均衡器对 HTTP/2 支持不完整。

### 四种调用类型

> 图：gRPC 的四种调用类型；最后一列是框架实际用到的部分，操作契约是一个请求对一个响应的模型，只发布为一元方法

一元调用与普通的函数调用一样。流式调用让一方或双方可以连续发送多条消息，适合推送、大数据量传输与实时交互，代价是连接生命周期、背压与错误恢复都更复杂。

### 截止时间、状态码与元数据

- **截止时间（deadline）**：客户端声明「最晚什么时候必须得到结果」，经 `grpc-timeout` 头传给服务端；服务端再调下游时把剩余时间继续往下传，整条调用链在同一个时刻放弃，不会出现客户端早已超时、后端还在白干的情况。
- **状态码**：gRPC 有自己的一组状态码，如 `OK`、`InvalidArgument`、`NotFound`、`PermissionDenied`、`Unauthenticated`、`Unavailable`、`DeadlineExceeded`，放在尾部的 `grpc-status` 里，附带的说明文字在 `grpc-message`。HTTP 状态码在 gRPC 里几乎总是 200。
- **元数据（metadata）**：调用附带的键值对，相当于 HTTP 头，用于凭据、追踪标识、语言等；服务端在响应头与尾部里也能回传元数据。

## 优缺点与适用场景

| 优势 | 局限 |
| --- | --- |
| 二进制编码，体积小、解析快 | 二进制消息不能直接用眼睛看，调试要借助专门的工具 |
| `.proto` 生成强类型客户端，接口不匹配在编译期暴露 | 浏览器不能直接调用，需要 gRPC-Web 转换层 |
| HTTP/2 多路复用，长连接上高并发 | 依赖 HTTP/2，部分代理、负载均衡器与防火墙配置更麻烦 |
| 原生的截止时间传递、流式调用 | 不能像 HTTP 那样利用 URL 与通用缓存 |
| 各语言官方实现，跨语言调用一致 | 对外开放给第三方时，接入门槛高于 HTTP 加 JSON |

适合 gRPC 的场景：

- 微服务之间高频的内部调用，对延迟与吞吐敏感。
- 多语言团队之间要一份强类型的契约。
- 需要服务端推送或双向实时交互（要用流式调用）。

不适合的场景：浏览器直接调用的前端接口、面向第三方的开放接口、需要 HTTP 缓存的读多写少接口，这些用 [HTTP](/concepts/http) 加 [REST 与 OpenAPI](/concepts/rest-openapi) 更合适。

## 怎么取舍

- **对内对外分开**：对外用 HTTP 加 JSON，对内高频调用用 gRPC。同一个业务要两种都暴露时，最怕维护两份契约，这正是下文框架的做法要解决的。
- **先确认网络链路**：上 gRPC 之前，确认网关、负载均衡器与服务网格都支持 HTTP/2 与尾部，并且按请求而不是按连接做负载均衡（长连接会让按连接的均衡失效）。
- **别为流式而流式**：只是想「数据多一点」时，分页的一元调用往往比流式调用更好维护；真正需要持续推送时再用流。
- **一定要设截止时间**：没有截止时间的调用在下游卡住时会无限等待，每个客户端调用都应该设一个合理的上限。

## 本框架怎么落地

框架用 `Protocols.Grpc` 把操作契约发布成 gRPC 方法，和 HTTP 共用同一份契约、同一份 JSON Schema、同一条内核管道，不需要手写 `.proto`。

> 图：框架的 gRPC 不需要手写 .proto：服务端在运行时按 JSON Schema 在 protobuf 与 JSON 之间转换，同一份描述生成的 .proto 只交给客户端生成桩代码

### 发布一个操作

契约的 `Expose` 带上 `Grpc`，装配 `GrpcProtocolFeature`，在 `UseXiHan()` 之后映射两组端点：

```csharp
using XiHan.Framework.Protocols.Grpc;
using XiHan.Framework.Protocols.Grpc.Services;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<GrpcProtocolFeature>()
    .UseFeature<OrdersFeature>());

// app.UseXiHan() 之后
app.MapXiHanGrpc();    // 发布 Expose 含 Grpc 的操作
app.MapXiHanProto();   // GET /operations.proto
```

服务名是操作 ID 资源段的 PascalCase，方法名是动词的 PascalCase：`orders.create` 就是 `Orders/Create`。配置节 `XiHan:Protocols:Grpc` 的 `Package` 给 `.proto` 加包名（方法路径随之变成 `/{包名}.Orders/Create`），`Methods:<操作 ID>` 写 `Service/Method` 显式改名。名字不合法、两个操作撞名、Schema 映射不成 protobuf 时，应用在启动时就失败，而不是等到第一次调用。

### `.proto` 从 Schema 推出

服务端不编译 `.proto`，也不依赖 protobuf 的代码生成：方法由 `Grpc.AspNetCore.Server` 动态绑定，消息以字节到达，适配器按操作的 JSON Schema 在 protobuf 与 JSON 之间转换，之后与 HTTP 调用走完全相同的管道。请求与响应各对应一个消息，字段号按属性的声明顺序从 1 起，`integer` 带 `int32` / `int64` 格式时是对应整数，`decimal` 这类没有精确对应的数值是十进制文本 `string`，可空属性是 `optional`。完整的映射表见[由 JSON Schema 推出线格式](/protocols/grpc#由-json-schema-推出线格式)。

`MapXiHanProto()` 把同一份描述生成的 `.proto` 发布在 `GET /operations.proto`，客户端下载后用各语言的 gRPC 生成器生成桩代码。服务端与这份文件出自同一份描述，线格式一定一致。契约的稳定性是 `Stability.Deprecated` 时，对应的 `rpc` 带标准的 `option deprecated = true;`，客户端重新生成后编译器会给出弃用提示。

字段号由声明顺序决定，这与 protobuf「字段号一旦发布就不改」的兼容规则有关：已经发布给客户端的请求、响应类型，新属性加在末尾，不删除、不调换已有属性的顺序。

### 上下文、截止时间与错误

gRPC 元数据就是 HTTP/2 头，翻译成调用上下文的规则与 HTTP 相同：`authorization`、`traceparent`、`baggage`、`accept-language`；截止时间优先读 `xihan-deadline`，没有时读 gRPC 标准的 `grpc-timeout`，客户端设置的 deadline 因此直接成为这次调用的截止时间。

失败按错误码的 KIND 映射为 gRPC 状态（`GrpcStatusMapping`）：

| KIND | gRPC 状态 |
| --- | --- |
| `VALIDATION` | `InvalidArgument` |
| `NOTFOUND` | `NotFound` |
| `CONFLICT` | `Aborted` |
| `DENIED` | `PermissionDenied`；未认证、凭据无效与需要二次验证为 `Unauthenticated` |
| `UNAVAILABLE` | `Unavailable` |
| `TIMEOUT` | `DeadlineExceeded` |
| `CANCELLED` | `Cancelled` |
| 其他 | `Internal` |

`grpc-message` 是按调用方语言翻译的文案；尾部元数据 `xihan-error-code` 是框架错误码，`xihan-trace-id` 是追踪 ID，成功时也带，排障时拿它去日志里查。

### 端口与 HTTP/2

不启用 TLS 时，Kestrel 不能在同一个端口上同时协商 HTTP/1.1 与 HTTP/2，所以要给 gRPC 单开一个只跑 HTTP/2 的端点：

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

启用 TLS 后，ALPN 能在同一个端口上协商两种协议，`Protocols` 设为 `Http1AndHttp2` 即可共用一个端口。

### 只支持什么

- **调用类型**：操作只发布为一元方法。操作契约是「一个请求、一个响应」的模型，流式语义不在契约里。需要推送用[实时通信](/web/realtime)，需要异步处理用[发布与订阅](/messaging/pubsub)。
- **服务发现**：不提供 gRPC 反射服务，客户端以 `/operations.proto` 为准。
- **浏览器**：不提供 gRPC-Web，浏览器走同一操作的 HTTP 路由。

框架另一处用到 gRPC 的地方是进程外插件：宿主与插件进程之间的协议 `xihan.plugin.v1` 是本机 gRPC，载荷是 JSON，其中健康订阅 `WatchHealth` 是服务端流，其余是一元方法，见[进程外插件](/plugins/out-of-process)。

## 常见问题

### 已经有 HTTP 接口了，还要不要开 gRPC

不一定。同一个操作在 `Expose` 里同时带 `Http` 与 `Grpc` 就能两种都发布，成本只是多一个端口；但如果调用方都是浏览器与第三方，HTTP 就够了。内部有其他语言的服务高频调用它时，再打开 gRPC。

### 怎样用命令行试调

grpcurl 这类工具一般靠反射服务发现方法，框架没有提供反射，改用 `.proto` 文件：先 `curl` 下载 `/operations.proto`，再用 grpcurl 的 `-proto` 参数指定它，完整命令见 [gRPC 快速开始](/protocols/grpc#快速开始)。

### 启动时报 `PROTOCOLS_VALIDATION_006`

某个暴露给 gRPC 的操作的 Schema 映射不成 protobuf，常见的是数组里套数组或映射里套映射。把嵌套的那层包成一个记录类型，或者去掉这个操作的 `Expose.Grpc`。

## 延伸阅读

- 站内：[gRPC 协议适配](/protocols/grpc)、[Protocols.Grpc 包参考](/packages/protocols-grpc)、[操作契约](/web/operations)、[结果与错误处理](/web/errors)、[进程外插件](/plugins/out-of-process)
- 相关概念：[HTTP](/concepts/http)、[REST 与 OpenAPI](/concepts/rest-openapi)、[动态 API](/concepts/dynamic-api)
- [gRPC 简介](https://grpc.io/docs/what-is-grpc/introduction/)、[核心概念与调用类型](https://grpc.io/docs/what-is-grpc/core-concepts/)、[状态码](https://grpc.io/docs/guides/status-codes/)、[截止时间](https://grpc.io/docs/guides/deadlines/)、[元数据](https://grpc.io/docs/guides/metadata/)
- [Protocol Buffers 概述](https://protobuf.dev/overview/)、[proto3 语言指南](https://protobuf.dev/programming-guides/proto3/)
- [ASP.NET Core 上的 gRPC](https://learn.microsoft.com/zh-cn/aspnet/core/grpc/)、[gRPC 与 HTTP API 的比较](https://learn.microsoft.com/zh-cn/aspnet/core/grpc/comparison)、[浏览器应用中的 gRPC](https://learn.microsoft.com/zh-cn/aspnet/core/grpc/browser)
- [HTTP/2（MDN 术语）](https://developer.mozilla.org/zh-CN/docs/Glossary/HTTP_2)、[RFC 9113：HTTP/2](https://www.rfc-editor.org/rfc/rfc9113.html)
- [维基百科：HTTP/2](https://zh.wikipedia.org/wiki/HTTP/2)
