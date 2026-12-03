来源：https://framework.docs.xihanfun.com/protocols/cloudevents

# CloudEvents

这一页讲 CloudEvents 适配器：入站端点 `/events` 怎样把 HTTP 上的事件（structured、batch、binary 三种内容模式）变成消息信封交给消息子系统，事件类型怎样映射到主题，Dispatch 与 Publish 两种模式的区别，为什么入站端点必须由宿主自己加权限要求；再讲出站 Webhook 发布者怎样把信封推给别的服务。读完你能接收外部系统推来的事件，也能把自己的消息按 CloudEvents 格式推出去。前置知识是[发布与订阅](/messaging/pubsub)；CloudEvents 规范、三种内容模式与 Webhook 的一般概念见概念页 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)。

## 概念

### 为什么用 CloudEvents

系统之间传事件，最常见的载体还是 HTTP：对方给你一个地址，或者让你开一个端点接收回调。事件格式各家不同，每接一个来源就要写一遍解析、去重和转成内部消息的代码。

CloudEvents 1.0 是 CNCF 定义的事件信封标准，框架的消息子系统本来就用它作为信封格式（`MessageEnvelope`）。于是 HTTP 上的 CloudEvents 不需要「转换」：入站端点按规范识别内容模式、校验信封、把事件类型映射到主题，然后像任何一条消息那样经完整管道交给 `IMessageHandler`；出站发布者反过来把信封按规范写成 HTTP 请求。你写的处理器不知道消息是从消息代理来的还是从 HTTP 来的。

### 与操作契约、入站 Webhook 的关系

CloudEvents 适配器不发布操作：它不看 `[Operation]` 的 `Expose`，处理的单位是消息而不是请求 / 响应。三个入口的分工：

| 入口 | 接收什么 | 交给谁 | 典型来源 |
| --- | --- | --- | --- |
| `POST /events`（本页） | 符合 CloudEvents 1.0 的事件 | 主题上的 `IMessageHandler`，或发布到消息代理 | 自家其他服务、事件网关、支持 CloudEvents 的云服务 |
| `POST /webhooks/{kind}`（[入站 Webhook](/protocols/webhooks)） | 第三方自定格式的回调，要验签、要按对方格式答复 | 接收方验签后以服务身份调用的操作 | 支付、短信、代码托管平台 |
| HTTP 操作端点（[路由与载荷](/web/routing)） | 调用方等结果的请求 | 操作 | 前端、开放 API |

对方能发 CloudEvents（或能在请求头补上四个 `ce-*` 头）就用 `/events`；对方的格式与签名规则固定、要求特定答复时用入站 Webhook。

### 入站的两种模式

配置 `Inbound` 决定事件的去向：

| 模式 | 行为 | 响应 | 适合 |
| --- | --- | --- | --- |
| `Dispatch`（缺省） | 在请求内经消息派发器交给主题的处理器，以新的作用域与上下文经完整管道执行 | 处理器全部成功 202、无正文；失败按错误 KIND 写 Problem Details，发送方据此重试 | 对方要求同步确认、处理很快 |
| `Publish` | 经 `IMessagePublisher` 发布到消息代理，至少一次投递、重试与死信由代理负责（含发件箱） | 发布成功即 202 | 高吞吐，或处理很慢、不该占着请求 |

## 快速开始

我们建一个接收 `orders.placed` 事件的服务。三步：引用包并装配特性；订阅主题并登记投递权限；映射端点并加上权限要求。`CloudEventsProtocolFeature` 依赖消息队列能力 `messaging.queue@1`，`UseStandardProfile()` 带的内存消息实现即可满足。

```bash
dotnet new web -n Events
cd Events
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Protocols.CloudEvents
```

处理器就是普通的 `IMessageHandler`，在特性的 `Configure` 里订阅主题、登记权限码。`EventsFeature.cs`：

```csharp
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace Events;

public sealed class OrderPlacedHandler(ILogger<OrderPlacedHandler> logger) : IMessageHandler
{
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        // 能看到事件带来的租户、关联与追踪；返回失败时 Dispatch 模式把错误写回发送方
        logger.LogInformation("Order event {Id} from {Source}", delivery.Envelope.Id, delivery.Envelope.Source);
        return ValueTask.FromResult(Result.Success());
    }
}

public sealed class EventsFeature : IFeature
{
    public const string DeliverEventsPermission = "events.deliver";

    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.acme.events",
        Package = "Events",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(MessagingCapabilities.Queue, MessagingCapabilities.Version),
        ],
        Contributes = new Contributions { Permissions = [DeliverEventsPermission] },
        Entry = typeof(EventsFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddMessageHandler<OrderPlacedHandler>("orders");
        context.AddPermission(new PermissionDefinition(DeliverEventsPermission, "Deliver events"));
    }
}
```

`appsettings.json`：事件类型 `orders.placed` 映射到主题 `orders`；服务账号 `relay` 在平台范围（`Grants`）持有 `events.deliver`：

```json
{
  "XiHan": {
    "MultiTenancy": { "Tenants": { "acme": { "DisplayName": "Acme Corp" } } },
    "Security": {
      "InMemory": {
        "Principals": {
          "relay": { "ApiKey": "dev-relay-key", "DisplayName": "Event Relay", "Roles": "event-relay" }
        },
        "Grants": { "role": { "event-relay": "events.deliver" } }
      }
    },
    "Protocols": {
      "CloudEvents": {
        "Inbound": "Dispatch",
        "Topics": { "orders.placed": "orders" }
      }
    }
  }
}
```

`Program.cs`：

```csharp
using Events;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.CloudEvents;
using XiHan.Framework.Protocols.CloudEvents.Inbound;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<CloudEventsProtocolFeature>()
    .UseFeature<EventsFeature>());

var app = builder.Build();
app.UseXiHan();

// POST /events：框架不给它加任何要求，谁能投递由宿主决定
app.MapXiHanCloudEvents().RequireXiHanPermission(EventsFeature.DeliverEventsPermission);

app.Run();
```

`dotnet run` 之后以 binary 模式推一个事件：

```bash
curl -s -o /dev/null -w "%{http_code}\n" -X POST http://localhost:5000/events \
  -H "Authorization: ApiKey dev-relay-key" \
  -H "ce-specversion: 1.0" -H "ce-id: evt-1" -H "ce-source: /external" -H "ce-type: orders.placed" \
  -H "ce-xihantenant: acme" -H "Content-Type: application/json" -d '{"orderId":"42"}'
```

输出 `202`，`OrderPlacedHandler` 在日志里记下这个事件。不带凭据得 401，凭据有效但没有 `events.deliver` 得 403。

## 详细用法

### 入站一次请求经过什么

> 图：入站 CloudEvents：先认证与授权投递者，再识别内容模式、把整批事件的类型解析成主题，最后派发给处理器或发布到消息代理

端点经过 `UseXiHan()`：凭据在外层认证，权限按端点上的要求判定，应用未就绪时 503。之后 `CloudEventsHttpBinding.ReadAsync` 识别内容模式、读出信封；整批事件的类型先全部解析成主题，任一解析不成整批 400、一个都不处理；最后按 `Inbound` 派发或发布。

### 内容模式

| 模式 | 识别 | 事件 |
| --- | --- | --- |
| structured | `Content-Type: application/cloudevents+json` | 请求体是一个结构化 JSON 事件 |
| batch | `Content-Type: application/cloudevents-batch+json` | 请求体是结构化事件的数组，按顺序处理，事件数不超过 `MaxBatchSize` |
| binary | 其他内容类型且有 `ce-specversion` 头 | 属性在 `ce-*` 头里，`Content-Type` 是数据内容类型，请求体是数据 |

都不是（没有这两种内容类型，也没有 `ce-specversion` 头）是 400 `PROTOCOLS_VALIDATION_008`。

::: details binary 模式的头与解码规则

- `ce-id`、`ce-source`、`ce-type` 必填；`ce-time`、`ce-subject`、`ce-dataschema` 可选，其余 `ce-*` 头是扩展属性。名字是保留名的扩展不合法，`ce-data` 是 400 `MESSAGING_VALIDATION_002`。
- `ce-time` 是带 `T`、秒与偏移的 RFC 3339 时刻，与结构化 JSON 的 `time` 同一条文法，读出 UTC 时刻；空的 `ce-time` 头按文法读，与 `"time": ""` 同一个错误（消息键 `messaging.envelope.invalid_time`）。
- `ce-dataschema` 读成信封的 `DataSchema`，值为空或只有空白都不合法，与 structured 的 `"dataschema": ""` 相同；空的 `ce-subject` 头与 `"subject": ""` 同样不合法，只有空白的照收。
- 头值照 CloudEvents HTTP 绑定解码：先在整个头值里解开双引号括起的部分（`"order 42"` 读成 `order 42`，`a"b c"d` 读成 `ab cd`，引号里 `\` 与紧跟的一个字符是这个字符本身，引号之外的 `\` 是普通字符），再做一轮百分号解码。
- 严格读：引号不配对（`a"b`）、引号里有制表符之外的控制字符、`\` 在引号里的末尾，`%` 后不是两位十六进制数字、解出的字节不是合法的 UTF-8（`%ED%A0%80`、结尾的 `%C3`）或值里有孤立的代理项，都读不出（消息键 `protocols.cloudevents.header_invalid`，参数 `header` 是小写的头名），不留成引号或百分号文本。
- 声明为 JSON 的数据（`application/json`、带参数的、`+json`，以及没有 `Content-Type` 的）照 structured 读同一个事件核对：有重复成员、嵌进结构化文档之后超过 64 层、不是 JSON 或字符串不是合法的 Unicode 都是 400，`reason` 是数据在结构化文档里的位置，如 `$.data.order.id`。

:::

### 事件类型到主题

事件类型查配置 `XiHan:Protocols:CloudEvents:Topics:<事件类型>` 得到主题，没有映射的类型是 400 `PROTOCOLS_VALIDATION_009`。缺省只收映射过的类型：发送方由宿主授权投递某几种事件，如果没有映射就以类型本身为主题，它就能投进任何有订阅的主题，包括插件订阅的主题。发送方可信、想让类型直接当主题时打开 `AcceptUnmappedTypes`，此时没有映射的类型本身须满足主题文法（`orders.placed` 可以直接当主题），不满足的同样是 `PROTOCOLS_VALIDATION_009`。

### 扩展属性进入调用上下文

扩展属性 `xihantenant`、`xihanprincipal`、`xihancorrelation`、`xihanlocale` 与 `traceparent` 在派发时进入调用上下文，成为租户、主体、关联 ID、区域与追踪。处理器里看到的租户就是事件声明的租户。

### 为什么权限要宿主自己加

框架不给入站端点加任何授权要求，原因就在上面的扩展属性：`xihantenant`、`xihanprincipal` 是发送方给的，派发时不和请求的身份核对，能调这个端点的人就能选租户、写审计主体。这是协议的设计，框架不收紧，而是要求宿主明确决定谁能投递：

```csharp
// 权限码由某个特性用 FeatureContext.AddPermission 登记
app.MapXiHanCloudEvents().RequireXiHanPermission("events.deliver");
```

权限只授给平台的服务账号或服务角色（如上例的 `Grants`），不要授给租户里的角色。没有装配授权能力 `security.authorization@1` 时，挂了这个要求宿主就启动失败（`KERNEL_VALIDATION_006`），不会静默敞开。授权的写法见[授权与权限](/security/authorization)。

### 批量、去重与失败

- **批量**：派发模式逐个事件处理，每个事件先交给竞争订阅、再交给广播订阅（有处理器的才交），第一个失败即停止并作为响应；发布模式按主题分组各调用一次 `PublishManyAsync`，第一个失败的结果作为响应。
- **去重**：已处理的事件不回滚，发送方重试整批时会再送来已处理的事件。处理器按 `id` + `source` 去重，这是 CloudEvents 规范定义的事件唯一标识。
- **重试次数**：派发模式下每次请求都是第 1 次投递（`Attempt = 1`），重试由发送方负责；发布模式的重试与死信由消息代理负责。

入站失败都写成 Problem Details：

| 情形 | 状态 | 错误码 |
| --- | --- | --- |
| 不是 CloudEvent | 400 | `PROTOCOLS_VALIDATION_008` |
| 信封不合法（缺必填属性、`time` 不合文法、任何一层有重复的成员、`data` 与 `data_base64` 同时出现、扩展属性的值是对象或数组、binary 的头值读不出……，规则同[信封](/messaging/pubsub#信封)） | 400 | `MESSAGING_VALIDATION_002` |
| 事件类型没有映射，或类型本身不是合法主题 | 400 | `PROTOCOLS_VALIDATION_009` |
| 请求体超过 `MaxRequestBodyBytes` | 400 | `PROTOCOLS_VALIDATION_013` |
| batch 的事件数超过 `MaxBatchSize` | 400 | `PROTOCOLS_VALIDATION_014` |
| 派发模式下主题没有任何处理器 | 404 | `PROTOCOLS_NOTFOUND_003` |
| 处理器或发布失败 | 按错误 KIND | 处理器返回的错误码 |

主题没有处理器是配置错误，答 404 让发送方停止重试，而不是静默吞掉事件。

### 出站 Webhook

`CloudEventsWebhookPublisher` 实现 `IMessagePublisher`，把信封 POST 到配置 `Webhooks:<主题>` 的地址。它只按具体类型登记，不替换消息代理的发布者，要推送的地方显式注入它。

> 图：出站 Webhook：处理器把信封交给发布者，发布者按主题找地址、按配置的内容模式写成 HTTP 请求，结果回到处理器决定是否重试

下例把 `orders.outbound` 主题上的每条消息转发给外部服务；Webhook 失败时处理器返回失败，消息按消息子系统的规则重试，用尽后进死信：

```csharp
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.CloudEvents.Outbound;

public sealed class OrderWebhookForwarder(CloudEventsWebhookPublisher webhooks) : IMessageHandler
{
    // 失败时返回 UNAVAILABLE，消息按消息子系统的规则重试，用尽后进死信
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
        => webhooks.PublishAsync(delivery.Topic, delivery.Envelope, context.CancellationToken);
}
```

```csharp
// 特性的 Configure 里订阅
context.Services.AddMessageHandler<OrderWebhookForwarder>("orders.outbound");

// Program.cs：出站 Webhook 的命名客户端，超时与重试按 IHttpClientFactory 的方式配置
builder.Services.AddHttpClient(CloudEventsWebhookPublisher.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
```

```json
{
  "XiHan": {
    "Protocols": {
      "CloudEvents": {
        "Outbound": "Binary",
        "Webhooks": { "orders.outbound": "https://hooks.example.com/orders" }
      }
    }
  }
}
```

**内容模式**：`Outbound` 为 `Binary`（缺省）或 `Structured`，不接受 `Batch`（配了就抛 `ArgumentException`）。

- `Binary`：`ce-*` 头加数据体；头值照 HTTP 绑定百分号编码：U+0021–U+007E 之中除 `%` 与 `"` 以外的照原样，空格、双引号、`%` 与其余字符按 UTF-8 字节写成大写的 `%XX`，所以 `order 42` 写成 `order%2042`；信封有 `DataSchema` 时写 `ce-dataschema`。
- `Structured`：`application/cloudevents+json` 请求体。
- `PublishManyAsync`：空列表直接返回空结果；一条时沿用配置的模式；多条时用 batch 内容模式一次 POST，接收方须支持 `application/cloudevents-batch+json`，一个响应对整批生效，结果按条重复。

**发出之前的核对**：信封写不出能读回来的文档时（JSON 数据里有重复的成员或嵌套超过 64 层、字符串值里有孤立的代理项或不合法的 UTF-8 字节），在发布处抛出携带 `MESSAGING_VALIDATION_002` 的 `FrameworkException`，一个头也不写、请求不发出。这是编程错误，不是可重试的失败。不是 JSON 的内容类型与空数据原样作为请求体。

**不补扩展、不传追踪**：信封按原样发出，`xihantenant`、`xihanprincipal`、`xihancorrelation`、`xihanlocale` 与 `traceparent` 都不由框架加上。接收方是第三方，租户、主体、关联是本系统的内部标识，推出去会暴露内部结构与身份。要带给接收方的扩展显式写进信封。HTTP 层同理：命名客户端 `xihan.protocols.cloudevents` 缺省不写 W3C 的 `traceparent`、`tracestate` 与 `baggage` 头；确实要把追踪链接到接收方，设 `PropagateTraceContext` 为 `true`，它只作用于这个客户端，出站请求的客户端跨度照常记录。

**出站地址策略**：接收方的 3xx 能把请求引到内网，所以这个命名客户端的连接与重定向都过[出站地址策略](/security/outbound)。接收方在内网时，把它写进 `XiHan:Security:Outbound:AllowedHosts`。

**失败**：

| 情形 | 错误码 | 说明 |
| --- | --- | --- |
| 主题没有配置 Webhook | `PROTOCOLS_NOTFOUND_004` | — |
| Webhook 返回非 2xx | `PROTOCOLS_UNAVAILABLE_001` | `details.status` 是状态码；只读响应头，响应体不读 |
| 连接失败，或地址被出站地址策略拒绝 | `PROTOCOLS_UNAVAILABLE_002` | `reason` 只写异常类型的全名（被策略拒绝时是 `OutboundAddressDeniedException`，不发起连接），完整异常记 Warning 日志 |
| 超时：命名客户端的 `HttpClient.Timeout` 到期，或处理器在调用方没有取消时放弃了请求 | `PROTOCOLS_UNAVAILABLE_002` | `reason` 是 `System.TimeoutException`（处理器自己取消时是取消异常的类型全名），完整异常记 Warning 日志 |
| 调用方的 `CancellationToken` 取消 | — | 照常抛出 `OperationCanceledException`，不记日志 |

发布者自己不重试，重试由调用方决定：像上例那样放在消息处理器里，或经发件箱投递，得到至少一次语义。

### 配置

配置节 `XiHan:Protocols:CloudEvents`（`CloudEventsProtocolOptions`）。写了值（含空串）就必须合法，缺失才用缺省值；`Inbound`、`Outbound` 不区分大小写，不合法时读取配置就抛出 `ArgumentException`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Inbound` | `Dispatch` / `Publish` | `Dispatch` | 入站事件的去向 |
| `Topics:<事件类型>` | string | — | 事件类型到主题的映射，主题须合文法 |
| `AcceptUnmappedTypes` | bool | false | 没有映射时以类型本身为主题 |
| `MaxRequestBodyBytes` | long | 1048576（1 MiB） | 入站请求体上限，至少 1 |
| `MaxBatchSize` | int | 100 | batch 的事件数上限，至少 1 |
| `Outbound` | `Binary` / `Structured` | `Binary` | 出站内容模式 |
| `Webhooks:<主题>` | 绝对的 `http` / `https` 地址 | — | 出站 Webhook 地址 |
| `PropagateTraceContext` | bool | false | 出站请求是否写 W3C 追踪头 |

## 进阶与大型项目

### 与消息子系统一起用

CloudEvents 适配器不新造概念，它只是消息子系统在 HTTP 上的两个接口：

| 消息子系统 | CloudEvents 适配器 |
| --- | --- |
| `MessageEnvelope`（CloudEvents 1.0 信封） | 入站解析成它，出站把它写成请求 |
| 主题与 `IMessageHandler` | 入站事件类型映射到主题，处理器不区分来源 |
| `IMessagePublisher` | `Publish` 模式用它发到代理；`CloudEventsWebhookPublisher` 是它的另一个实现 |
| 领域事件与发件箱 | 聚合记录的领域事件经发件箱发到主题，再由转发处理器推成 Webhook |

主题、处理器、重试与死信的规则见[发布与订阅](/messaging/pubsub)，领域事件与发件箱见[领域事件与发件箱](/messaging/domain-events)。

### 多实例、吞吐与网关

- 入站端点无状态，多实例放在负载均衡后面即可。处理器必须幂等（按 `id` + `source` 去重），因为发送方会重试、批量会被整批重发。
- 事件量大或处理慢时用 `Publish`：端点只负责收下，处理交给消息代理的消费者，失败的重试与死信不占用发送方的连接。配合发件箱时，发布与业务写入在同一事务里。
- 网关或反向代理要放行 `ce-*` 头、不改写 `Content-Type`，代理自己的请求体上限不小于 `MaxRequestBodyBytes`。
- 多个发送方时，每个发送方一个服务账号，只授 `events.deliver` 这类投递权限；需要按发送方区分能投的事件类型时，分开映射端点（`MapXiHanCloudEvents("/events/partner-a")`）并挂不同的权限码。

### 出站的治理

- 超时与重试在命名客户端上配。`HttpClient.Timeout` 到期与连不上一样返回 `PROTOCOLS_UNAVAILABLE_002`，由处理器按失败结果决定是否重试；只有调用方自己的取消（如应用停止）照常抛出。弹性策略的超时抛出的是策略库自己的异常，不经这条转换。
- 接收方要求签名时，在命名客户端上挂一个 `DelegatingHandler` 计算签名头；签名密钥放在配置或密钥管理里，按接收方的轮换规则更新。
- 不要把 `PropagateTraceContext` 对外部第三方打开；它适合组织内部、共享同一套追踪后端的服务之间。

## 扩展与二次开发

- **自己读写 CloudEvents**：`CloudEventsHttpBinding` 是公开的静态类，`ModeOf(request)` 识别内容模式，`ReadAsync(request, options, ct)` 读出信封列表，`Write(envelope, request, mode)` / `WriteBatch(envelopes, request)` 把信封写进 `HttpRequestMessage`，`EncodeHeaderValue` / `DecodeHeaderValue` 处理头值编码。写自己的入口或自己的出站客户端时复用它们，与框架同一套规则。
- **换端点路径与约定**：`MapXiHanCloudEvents(pattern)` 返回 `IEndpointConventionBuilder`，可再挂 `RequireXiHan*`、`RequireHost`、限流等约定；端点名是 `xihan.protocols.cloudevents`。
- **出站 HTTP 管道**：`AddHttpClient(CloudEventsWebhookPublisher.HttpClientName)` 拿到同一个命名客户端的构建器，挂 `DelegatingHandler`（签名、额外头）或弹性策略。
- **主题解析**：`CloudEventsProtocolOptions.TopicFor(type)` 给出某个事件类型实际的主题，可用于自检。

## 常见问题

### 发送方不按 CloudEvents 格式推，只给一个普通 JSON

端点只认 CloudEvents。让发送方在请求头里补 `ce-specversion`、`ce-id`、`ce-source`、`ce-type` 四个头，就是合法的 binary 模式，请求体不用改。对方是第三方平台、格式与签名规则固定、改不了时，用[入站 Webhook](/protocols/webhooks)：写一个接收方验签、解析，再调用内部操作。

### 返回 404 `PROTOCOLS_NOTFOUND_003`

派发模式下事件映射到的主题没有任何处理器：检查订阅的主题名与 `Topics` 里的值是否一致、订阅所在的特性是否装配了。只想先收下、以后再处理时用 `Publish` 模式。

### 匿名或租户用户调 `/events` 也能投递

端点上没有挂权限要求。框架不给它加任何要求，必须由宿主 `RequireXiHanPermission(...)`，并且只授给平台的服务账号。

### 出站请求到不了内网的接收方

出站地址策略缺省拒绝私有地址，日志里能看到 `OutboundAddressDeniedException`，结果是 `PROTOCOLS_UNAVAILABLE_002`。把接收方的主机写进 `XiHan:Security:Outbound:AllowedHosts`。

## 延伸阅读

- 概念：[CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)、[事件驱动](/concepts/event-driven)
- 包参考：[Protocols.CloudEvents](/packages/protocols-cloudevents)、[Messaging.Abstractions](/packages/messaging-abstractions)
- 相关页：[发布与订阅](/messaging/pubsub)、[领域事件与发件箱](/messaging/domain-events)、[授权与权限](/security/authorization)、[出站地址策略](/security/outbound)、[入站 Webhook](/protocols/webhooks)
- 下一步：[入站 Webhook](/protocols/webhooks)，接第三方平台按自己格式发来的回调
- 规范：[CloudEvents 官网](https://cloudevents.io/)
