来源：https://framework.docs.xihanfun.com/packages/protocols-cloudevents

# XiHan.Framework.Protocols.CloudEvents

CloudEvents 协议适配器，提供 `protocols.cloudevents@1`：消息子系统信封的 CloudEvents 1.0 HTTP 协议绑定。入站端点接收 binary、structured、batch 三种内容模式的事件，按类型映射到主题后派发给处理器或发布到消息代理；出站 Webhook 发布者把信封推送到配置的 HTTP 端点。适用于与外部系统用 CloudEvents 交换事件的应用。用法教程见 [CloudEvents](/protocols/cloudevents)，概念见 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Protocols.CloudEvents` |
| 环层 | Ring 5（协议与插件） |
| 能力 | 提供 `protocols.cloudevents@1`；依赖 `kernel.hosting@1`、`messaging.queue@1` |
| 特性入口 | `CloudEventsProtocolFeature`（清单 ID `xihan.protocols.cloudevents`，种类 `Protocol`） |
| 配置节 | `XiHan:Protocols:CloudEvents` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Hosting.AspNetCore`、`XiHan.Framework.Messaging.Abstractions`、`XiHan.Framework.Localization.Abstractions`；共享框架 `Microsoft.AspNetCore.App` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | Preview |

## 概念

`CloudEventsProtocolFeature` 登记选项、本包的消息目录、命名 HttpClient `xihan.protocols.cloudevents`（过[出站地址策略](/security/outbound)）与 `CloudEventsWebhookPublisher`。入站与出站共用一份 HTTP 绑定 `CloudEventsHttpBinding`：

> 图：入站与出站共用一份 HTTP 绑定：入站把请求读成信封交给消息子系统，出站把信封写成请求推给第三方

- **入站**：`MapXiHanCloudEvents()` 映射 `POST /events`，按 `Content-Type` 与 `ce-specversion` 头识别内容模式，把事件读成 `MessageEnvelope`，事件类型经 `Topics` 映射到主题。`Inbound = Dispatch`（缺省）时在请求内经 `MessageDispatcher` 派发给本实例里主题的处理器（先竞争订阅、再广播订阅，有处理器的各投递一次），处理器的结果就是响应；`Inbound = Publish` 时发布到消息代理后立即 202。扩展属性 `xihantenant`、`xihanprincipal`、`xihancorrelation`、`xihanlocale` 与 `traceparent` 在派发时进入调用上下文。
- **出站**：`CloudEventsWebhookPublisher` 实现 `IMessagePublisher`，把信封 POST 到 `Webhooks:<主题>`，模式为 `Binary`（缺省）或 `Structured`，多条时用 batch 内容模式一次 POST。它只按具体类型登记，不替换消息代理的发布者。

## 何时使用

| 场景 | 选择 |
| --- | --- |
| 外部系统（事件网关、其他语言的服务、支持 CloudEvents 的云服务）推事件进来 | 本包的入站端点 |
| 把消息以 CloudEvents 推给外部 HTTP 端点 | 本包的 `CloudEventsWebhookPublisher` |
| 第三方平台按自己的格式与签名回调（支付、短信） | [Protocols.Webhooks](/packages/protocols-webhooks) |
| 服务内部的消息传递 | 直接用消息子系统，见[发布与订阅](/messaging/pubsub) |

入站选 `Dispatch` 还是 `Publish`：对方要求同步确认、处理快时用 `Dispatch`；高吞吐、处理慢、需要代理的重试与死信时用 `Publish`。`Dispatch` 只派发给接收请求的那个实例，要让广播订阅到达每个实例用 `Publish`。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Protocols.CloudEvents
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Full` 已包含本包并装配了特性，端点仍要自己映射并加权限。

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Protocols.CloudEvents;
using XiHan.Framework.Protocols.CloudEvents.Inbound;

// Standard 组合里的内存消息实现提供 messaging.queue@1
builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<CloudEventsProtocolFeature>());

// app.UseXiHan() 之后；框架不给端点加任何要求，谁能投递由宿主决定
app.MapXiHanCloudEvents().RequireXiHanPermission("events.deliver");   // POST /events
```

没有装配特性时 `MapXiHanCloudEvents()` 抛 `FrameworkException`；节点没有 `http` 角色时返回空的路由组。

## 配置

写了值（含空串）就必须合法，缺失才用缺省值；值不合法时读取配置就抛出 `ArgumentException`（数值越界为 `ArgumentOutOfRangeException`）。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Protocols:CloudEvents:Inbound` | `Dispatch` / `Publish` | `Dispatch` | 入站事件派发给处理器，或发布到消息代理；不区分大小写 |
| `XiHan:Protocols:CloudEvents:MaxRequestBodyBytes` | 正整数（64 位） | 1048576（1 MiB） | 入站请求体的字节上限，超过为 `PROTOCOLS_VALIDATION_013` |
| `XiHan:Protocols:CloudEvents:MaxBatchSize` | 正整数 | 100 | 入站 batch 的事件数上限，超过为 `PROTOCOLS_VALIDATION_014` |
| `XiHan:Protocols:CloudEvents:Outbound` | `Binary` / `Structured` | `Binary` | 出站单条事件的内容模式；不接受 `Batch` |
| `XiHan:Protocols:CloudEvents:PropagateTraceContext` | bool | `false` | 出站 Webhook 是否在 HTTP 头里写追踪上下文（`traceparent`、`tracestate`、`baggage`）；只作用于 Webhook 的命名客户端 |
| `XiHan:Protocols:CloudEvents:Topics:<事件类型>` | string | — | 事件类型到主题的映射，值须满足主题文法；入站只收映射过的类型 |
| `XiHan:Protocols:CloudEvents:AcceptUnmappedTypes` | bool | `false` | 入站是否接受没有映射的类型（以类型本身为主题）；打开后发送方能投进任何有订阅的主题，只在发送方可信时打开 |
| `XiHan:Protocols:CloudEvents:Webhooks:<主题>` | string | — | 出站 Webhook 地址，绝对的 `http` / `https` 地址 |

```json
{
  "XiHan": {
    "Protocols": {
      "CloudEvents": {
        "Inbound": "Dispatch",
        "Outbound": "Binary",
        "Topics": { "orders.placed": "orders" },
        "Webhooks": { "orders.outbound": "https://hooks.example.com/orders" }
      }
    }
  }
}
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `CloudEventsProtocolFeature` | 特性入口 |
| `CloudEventsProtocolOptions` | 上表的全部选项；`TopicFor(type)` 给出某个事件类型实际的主题；`FromConfiguration` |
| `Inbound.CloudEventsEndpointRouteBuilderExtensions` | `MapXiHanCloudEvents(pattern)`，缺省 `/events`，端点名 `xihan.protocols.cloudevents` |
| `Inbound.CloudEventsHttpBinding` | HTTP 绑定：`ModeOf(request)`、`ReadAsync(request, options, ct)`、`Write(envelope, request, mode)`、`WriteBatch(envelopes, request)`、`EncodeHeaderValue` / `DecodeHeaderValue`；常量 `StructuredContentType`、`BatchContentType`、`HeaderPrefix` = `ce-` |
| `Inbound.CloudEventsContentMode` | `Binary`、`Structured`、`Batch` |
| `Inbound.CloudEventsInboundMode` | `Dispatch`、`Publish` |
| `Outbound.CloudEventsWebhookPublisher` | 出站发布者：`PublishAsync(topic, envelope, ct)`、`PublishManyAsync(topic, envelopes, ct)`；常量 `HttpClientName` = `xihan.protocols.cloudevents` |
| `CloudEventsErrors`、`CloudEventsMessages` | 本包的错误码与消息键 |

`EncodeHeaderValue` 照 HTTP 绑定编码：U+0021–U+007E 之中除 `%` 与 `"` 以外的照原样，空格、双引号与其余字符按 UTF-8 字节写成大写的 `%XX`，编出的值不含空格与双引号；遇孤立的代理项抛 `ArgumentException`，本来就是 U+FFFD 的字符照常编成 `%EF%BF%BD`。`DecodeHeaderValue` 返回 `Maybe<string>`：先解开双引号括起的部分、再做一轮百分号解码；引号不配对、引号里有控制字符或 `\` 在末尾，`%` 后不是两位十六进制数字、解出的字节不是合法的 UTF-8 或有孤立的代理项时无值，调用方用 `.TryGetValue(out var value)`。

## 使用示例

外部系统以 binary 模式推一个事件（主题 `orders` 上有处理器，端点要求 `events.deliver`，只授给服务账号 `relay`）：

```bash
curl -s -o /dev/null -w "%{http_code}\n" -X POST http://localhost:5000/events \
  -H "Authorization: ApiKey dev-relay-key" \
  -H "ce-specversion: 1.0" -H "ce-id: evt-1" -H "ce-source: /external" -H "ce-type: orders.placed" \
  -H "ce-xihantenant: acme" -H "Content-Type: application/json" -d '{"orderId":"42"}'
```

出站：在消息处理器里把主题上的消息转发给 Webhook，失败时消息按消息子系统的规则重试：

```csharp
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.CloudEvents.Outbound;

public sealed class OrderWebhookForwarder(CloudEventsWebhookPublisher webhooks) : IMessageHandler
{
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
        => webhooks.PublishAsync(delivery.Topic, delivery.Envelope, context.CancellationToken);
}
```

完整的项目与内容模式、batch、派发模式的说明见 [CloudEvents 快速开始](/protocols/cloudevents#快速开始)。

## 行为与限制

- **入站内容模式**：`application/cloudevents+json` 是 structured，`application/cloudevents-batch+json` 是 batch（事件数组），否则有 `ce-specversion` 头即 binary；都不是返回 400 `PROTOCOLS_VALIDATION_008`。binary 头值的解码规则、`ce-time` / `ce-subject` / `ce-dataschema` 的边界见 [binary 模式的头与解码规则](/protocols/cloudevents#内容模式)。
- **入站派发**：派发模式下成功是 202、无正文，处理器失败按错误 KIND 写 Problem Details，发送方据此重试；每次请求都是第 1 次投递。主题在本实例两种订阅方式都没有处理器时 404。
- **batch**：先解析全部事件的主题，任一没有映射整批 400、一个都不处理；派发模式按顺序处理、第一个失败即停止并作为响应，发布模式按主题分组各一次 `PublishManyAsync`、第一个失败的结果作为响应。已处理的事件不回滚，处理器按 `id` + `source` 去重。
- **入站授权**：端点经过 `UseXiHan()`，请求凭据在外层认证；框架不给端点加任何要求，宿主用 `RequireXiHanPermission(...)` 加，只授给平台的服务账号或服务角色。扩展属性 `xihantenant`、`xihanprincipal` 是发送方给的，派发时不和请求的身份核对，能调端点的人就能选租户、写审计主体。没有装配 `security.authorization@1` 时挂了要求宿主就启动失败（`KERNEL_VALIDATION_006`），不会静默敞开。
- **出站批量**：`PublishManyAsync` 空列表返回空结果；一条沿用 `Outbound` 模式；多条用一个 batch 请求，接收方须支持 `application/cloudevents-batch+json`，一个响应对整批生效，结果按条重复。
- **出站核对**：写不出能读回来的文档的信封（JSON 数据有重复成员、嵌套超过 64 层、字符串属性或扩展属性的值有孤立的代理项、数据里有不合法的 UTF-8）在发出之前抛出携带 `MESSAGING_VALIDATION_002` 的 `FrameworkException`、消息带属性名，binary 在写任何头之前就核对。
- **出站不补扩展**：信封按原样发出，不像 `DirectPublisher`、`OutboxPublisher` 那样从当前调用补齐 `traceparent`、租户、主体、关联与区域扩展，内部标识不会外推给第三方；要让接收方拿到的扩展由调用方显式写进信封。
- **HTTP 追踪头缺省不传播**：命名客户端的主处理器是关掉传播器的 `SocketsHttpHandler`（`ActivityHeadersPropagator = null`）。`PropagateTraceContext = true` 时按 .NET 的全局传播器写，只影响这个客户端，出站请求的客户端跨度照常记录。调连接参数用 `UseSocketsHttpHandler` 配置同一个处理器（设置保留），用 `ConfigurePrimaryHttpMessageHandler` 整个替换主处理器时由替换后的处理器决定是否传播。
- **出站地址策略**：命名客户端的连接与重定向都过出站地址策略，接收方在内网时写进 `XiHan:Security:Outbound:AllowedHosts`；被拒绝按连接失败报告 `PROTOCOLS_UNAVAILABLE_002`，`reason` 是 `OutboundAddressDeniedException` 的类型全名。
- **出站失败**：发布者只读响应头（`ResponseHeadersRead`），响应体不读；连接失败（`HttpRequestException`）与超时（`HttpClient.Timeout` 到期，或处理器在调用方没有取消时放弃了请求）都返回 `PROTOCOLS_UNAVAILABLE_002`，超时的 `reason` 是 `System.TimeoutException`；调用方的 `CancellationToken` 取消时照常抛出 `OperationCanceledException`。发布者自己不重试，超时与重试经命名 HttpClient 配置，或放在消息处理器 / 发件箱里获得至少一次语义。

| 错误码 | 情形 |
| --- | --- |
| `PROTOCOLS_VALIDATION_008` | 请求不是 CloudEvent（400） |
| `MESSAGING_VALIDATION_002` | 信封不合法（400），规则见 [Messaging.Abstractions](/packages/messaging-abstractions#行为与限制)；也用于出站时写不出的信封（抛出的 `FrameworkException`） |
| `PROTOCOLS_VALIDATION_009` | 事件类型没有映射到主题，或类型本身不是合法主题（400） |
| `PROTOCOLS_VALIDATION_013` | 入站请求体超过 `MaxRequestBodyBytes`（400） |
| `PROTOCOLS_VALIDATION_014` | 入站 batch 的事件数超过 `MaxBatchSize`（400） |
| `PROTOCOLS_NOTFOUND_003` | 派发模式下主题在本实例两种订阅方式都没有处理器（404） |
| `PROTOCOLS_NOTFOUND_004` | 主题没有配置出站 Webhook |
| `PROTOCOLS_UNAVAILABLE_001` | Webhook 返回非 2xx，`status` 在错误细节里 |
| `PROTOCOLS_UNAVAILABLE_002` | Webhook 无法连接、地址被出站地址策略拒绝，或超时；完整异常记 Warning 日志 |

## 扩展点

- **HTTP 绑定**：`CloudEventsHttpBinding` 的读写与头值编解码都是公开的静态方法，写自己的入口或出站客户端时复用，与框架同一套规则。
- **命名客户端**：`AddHttpClient(CloudEventsWebhookPublisher.HttpClientName)` 挂 `DelegatingHandler`（签名头、额外头）、超时与弹性策略。
- **端点**：`MapXiHanCloudEvents(pattern)` 可以映射多个路径，各挂不同的权限码，按发送方分开授权。
- **处理与发布**：入站事件交给普通的 `IMessageHandler` 与 `IMessagePublisher`，换消息代理不影响本包。

## 常见问题

### 出站超时时得到什么

命名客户端的 `HttpClient.Timeout` 到期时，`PublishAsync` 返回 `PROTOCOLS_UNAVAILABLE_002`，`reason` 是 `System.TimeoutException`，完整异常记 Warning 日志，与连不上走同一条路，由处理器或发件箱按失败结果重试。抛出 `OperationCanceledException` 只说明调用方自己的 `CancellationToken` 取消了（比如应用正在停止）。弹性策略（如 `AddStandardResilienceHandler`）的超时以策略库自己的异常抛出，不在这条转换之内。

### 入站 404 `PROTOCOLS_NOTFOUND_003`

派发模式下映射到的主题在本实例没有任何处理器。检查订阅的主题名与 `Topics` 的值，或改用 `Publish`。

## 延伸阅读

- [CloudEvents](/protocols/cloudevents)、[发布与订阅](/messaging/pubsub)、概念页 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)
- [Messaging.Abstractions](/packages/messaging-abstractions)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Protocols.Webhooks](/packages/protocols-webhooks)
- [CloudEvents 官网](https://cloudevents.io/)
