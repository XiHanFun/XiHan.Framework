来源：https://framework.docs.xihanfun.com/concepts/cloudevents-webhooks

# CloudEvents 与 Webhook

这一页讲系统之间怎样用 HTTP 传递事件：Webhook 这种「事件发生时由对方回调你」的模式要解决哪些可靠性与安全问题（验签、防重放、重试与幂等、留底重放），CloudEvents 怎样用统一的信封描述事件、在 HTTP 上有哪三种内容模式。最后讲框架的三条事件通道：入站 CloudEvents 端点 `/events`、出站 Webhook 发布者，以及接收第三方回调的 `Protocols.Webhooks`。

前置知识：[HTTP](/concepts/http)、[事件驱动](/concepts/event-driven)。

## 概念

### Webhook

一个系统想知道另一个系统里发生了什么（订单已支付、短信已送达、代码已推送），有两种办法：自己定时去问（轮询），或者请对方在事件发生时主动通知自己。Webhook 就是后一种：接收方事先把一个 HTTP 地址登记给发送方，事件发生时发送方向这个地址发一个 HTTP 请求（通常是 POST），请求体描述这个事件。

相比轮询，Webhook 实时、省资源，是跨组织传递事件最常用的方式：支付平台的支付结果通知、代码托管平台的推送事件、短信网关的送达回执都是 Webhook。

它的难点在于发送方与接收方之间隔着公网，彼此不受对方控制：

| 问题 | 风险 | 常见做法 |
| --- | --- | --- |
| 真实性 | 任何人都能向接收方的地址发请求，伪造一笔「支付成功」 | 发送方用双方共享的密钥对报文签名（常见 HMAC-SHA256），接收方用原始字节重算并比对 |
| 重放攻击 | 攻击者截获一条合法报文，过后再发一次 | 签名里带时间戳，超出时效的拒绝；再按事件标识去重 |
| 重复投递 | 接收方超时或返回非 2xx 时，发送方会重试，同一事件可能到达多次 | 处理方幂等，按事件标识判断是否已处理 |
| 应答时限 | 发送方只等几秒，处理慢就被当作失败而重试 | 先存下、立即应答，再异步处理 |
| 顺序 | 重试与并发让事件不按发生顺序到达 | 处理时按事件里的时间或版本判断，不依赖到达顺序 |
| 排障 | 处理出错后报文已经没了，无法复现 | 原始报文留底，修好缺陷后重放 |

这里有两个「重放」：**重放攻击**是恶意地重发截获的报文，要靠时效与去重挡住；**重放处理**是运维手段，把存下的报文再处理一遍。设计验签时要让二者兼容：时效应该和报文当初的接收时刻比较，而不是和重放时的当前时刻比较，否则留底的报文永远过不了验签。

发送方同样有风险：Webhook 地址是对方给的，可能指向发送方自己的内网（服务端请求伪造，SSRF）；对方的服务慢或宕机时，发送方要有超时、重试与退避，不能被拖垮。

### CloudEvents

每个平台的 Webhook 格式都不一样：有的把事件类型放在头里，有的放在 JSON 的某个字段里，字段名也各不相同，接收方每接一家就要写一套解析。CloudEvents 是云原生计算基金会（CNCF）制定的事件描述规范，定义了一个与协议无关的**信封**：

| 属性 | 必填 | 含义 |
| --- | --- | --- |
| `specversion` | 是 | 规范版本，`1.0` |
| `id` | 是 | 事件标识；`source` 加 `id` 唯一确定一个事件，接收方据此去重 |
| `source` | 是 | 事件来源，一个 URI 引用，如 `/shop` |
| `type` | 是 | 事件类型，如 `orders.placed` |
| `time` | 否 | 事件发生的时刻（RFC 3339） |
| `subject` | 否 | 来源里的具体对象，如订单号 |
| `datacontenttype`、`dataschema` | 否 | 数据的媒体类型与 Schema |
| `data` | 否 | 事件数据本身 |

规范之外的属性叫**扩展属性**，用于追踪标识等横切信息。CloudEvents 还为 HTTP、Kafka、AMQP、MQTT 等协议分别定义了**绑定**，规定信封在各个协议上怎样表示，同一个事件可以从 HTTP 进、从消息队列出而不丢信息。

### 三种内容模式

在 HTTP 上，一个 CloudEvent 有三种写法：

> 图：同一个事件在 HTTP 上的三种内容模式：binary 把属性放进头，structured 把属性与数据写进一个 JSON 文档，batch 一次带多个 structured 事件

- **binary**：数据原样作为请求体，属性在 `ce-*` 头里。不认识 CloudEvents 的接收方照样能读请求体；数据可以是任何格式。
- **structured**：整个事件是一个 `application/cloudevents+json` 文档。自包含，便于原样存储与跨协议转发。
- **batch**：一次请求带多个事件，提高吞吐，但一个响应对整批生效。

CloudEvents 还有一份 HTTP Webhook 规范，约定了投递、应答状态码，以及发送方确认接收方愿意接收的「滥用防护」握手。

## 优缺点与适用场景

| | 优势 | 局限 |
| --- | --- | --- |
| Webhook | 实时；对接简单，只要一个 HTTP 端点；跨组织、跨技术栈通用 | 接收方要有公网可达的地址；可靠性取决于发送方的重试策略；两端都要处理安全问题 |
| CloudEvents | 统一的信封，接收方一套解析对接多个来源；协议绑定让事件在 HTTP 与消息队列之间无损流转 | 多了一层信封；很多第三方平台并不按它推送 |

适合 Webhook 的场景：跨组织的事件通知（支付、物流、短信、代码托管），以及给自己的客户提供事件订阅。组织内部服务之间传递事件，用[消息队列](/concepts/message-queue)更可靠：有持久化、重试、死信与背压，不必每个服务都暴露 HTTP 端点。接收方无法暴露公网地址、或事件很少时，轮询也是合理的选择。

## 怎么取舍

- **同步还是异步处理**：处理快、发送方需要立刻知道结果的，请求内处理并按结果应答；处理慢的，先存下并立即应答，再异步处理，此时失败要靠自己的重试，不能再指望发送方。
- **binary 还是 structured**：接收方可能不认识 CloudEvents，或数据不是 JSON 时用 binary；要整体存储、转发、签名时用 structured。
- **签名方案**：共享密钥的 HMAC 简单通用；发送方面对大量接收方、不想为每家分发密钥时，可以用非对称签名，接收方只需要发送方的公钥。无论哪种，都要对原始字节验签（不要先解析再序列化，字节会变），用定长比较防止计时攻击，并带上时间戳。
- **幂等放在哪里**：放在最终产生副作用的业务操作里（如「订单已确认就跳过」），而不是只在入口去重，这样重试、并发与运维重放都被覆盖。

## 本框架怎么落地

框架在 HTTP 上有三条事件通道，分属两个包：

> 图：应用与外部系统之间的三条事件通道：入站 CloudEvents 进消息子系统，入站 Webhook 经接收方验签后调用操作，出站 Webhook 把主题上的消息推给对方

| 通道 | 包 | 入口 | 交给谁 |
| --- | --- | --- | --- |
| 入站 CloudEvents | `Protocols.CloudEvents` | `MapXiHanCloudEvents()`，`POST /events` | 消息子系统：主题上的 `IMessageHandler`，或消息代理 |
| 出站 Webhook | `Protocols.CloudEvents` | `CloudEventsWebhookPublisher` | 配置里登记的接收方地址 |
| 入站 Webhook | `Protocols.Webhooks` | `MapXiHanWebhooks()`，`/webhooks/{kind}` | 接收方验签后调用的操作 |

框架的消息子系统本来就以 CloudEvents 信封（`MessageEnvelope`）传递消息，所以 CloudEvents 通道不做格式转换：入站把 HTTP 请求读成信封，出站把信封写成 HTTP 请求，消息处理器不知道消息是从消息代理来的还是从 HTTP 来的。见[发布与订阅](/messaging/pubsub)。

### 入站 CloudEvents：`/events`

`CloudEventsProtocolFeature` 依赖消息能力，映射端点时由宿主挂上权限要求：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Protocols.CloudEvents.Inbound;

// 权限码由某个特性用 FeatureContext.AddPermission 登记，只授给发送方的服务账号
app.MapXiHanCloudEvents().RequireXiHanPermission("events.deliver");
```

框架不给这个端点加任何默认要求，但它必须由宿主决定谁能投递：事件的扩展属性 `xihantenant`、`xihanprincipal` 在派发时成为调用的租户与主体，能调这个端点的人就能选租户、写审计主体。

端点按请求识别 binary、structured、batch 三种内容模式，把事件类型按配置 `XiHan:Protocols:CloudEvents:Topics:<事件类型>` 映射到主题，没有映射的类型以 400（`PROTOCOLS_VALIDATION_009`）拒绝。之后按 `Inbound` 配置二选一：

| `Inbound` | 行为 | 应答 |
| --- | --- | --- |
| `Dispatch`（缺省） | 在请求内交给主题的处理器，经完整管道执行 | 成功 202；失败写 Problem Details，发送方据此重试 |
| `Publish` | 发布到消息代理，重试与死信由代理负责 | 发布成功即 202 |

发送方重试会让同一事件到达多次，处理器按 `source` 加 `id` 去重。

### 出站 Webhook：`CloudEventsWebhookPublisher`

`CloudEventsWebhookPublisher` 实现消息发布接口 `IMessagePublisher`，把信封 POST 到配置 `XiHan:Protocols:CloudEvents:Webhooks:<主题>` 的地址，缺省用 binary 模式（`Outbound` 可改成 `Structured`），一次发布多条时用 batch 模式。它不替换消息代理的发布者，要推送的地方显式注入它，典型做法是写一个消息处理器转发某个主题：

```csharp
public sealed class OrderWebhookForwarder(CloudEventsWebhookPublisher webhooks) : IMessageHandler
{
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
        => webhooks.PublishAsync(delivery.Topic, delivery.Envelope, context.CancellationToken);
}
```

发布者自己不重试：对方返回非 2xx 或连不上时返回失败，放在消息处理器里，重试与死信就按消息子系统的规则进行。发送方的几项风险由框架挡住：

- **服务端请求伪造**：Webhook 的命名 `HttpClient`（`xihan.protocols.cloudevents`）的连接与重定向都经过[出站地址策略](/security/outbound)，对方的地址或 3xx 不能把请求引进内网。
- **内部信息外泄**：信封按原样发出，框架不补租户、主体、关联 ID 这类内部扩展属性，追踪头缺省也不写。

出站请求不带签名，也不做 CloudEvents Webhook 规范里的滥用防护握手；接收方要求签名时，在信封或命名客户端上自行加。

### 入站 Webhook：`Protocols.Webhooks`

第三方回调往往不是 CloudEvents，也不是 JSON：支付平台常用表单，短信网关可能是纯文本，签名方式家家不同，还要求按它的格式应答。操作的 HTTP 请求体只收 JSON（见 [HTTP](/concepts/http#内容协商)），所以这类回调走 `Protocols.Webhooks`。它把接收回调收成一条固定的流水线，你只写验签、调哪个操作、怎样应答三件事：

> 图：入站 Webhook 的处理顺序：原始报文先存下再验签，验签与处理的结果回写存储；重放从存储取出报文，从验签开始再走一遍

一种回调一个接收方（`IWebhookReceiver`），按类型登记，类型就是路由段：

```csharp
using XiHan.Framework.Protocols.Webhooks;
using XiHan.Framework.Protocols.Webhooks.Inbound;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<WebhooksProtocolFeature>());
builder.Services.AddWebhookReceiver<BillingReceiver>("billing");   // /webhooks/billing

// app.UseXiHan() 之后
app.MapXiHanWebhooks();
```

下面的接收方按「HMAC-SHA256（密钥，时间戳 + `.` + 原始请求体）」验签，这是常见的签名约定之一，实际以对方平台的文档为准：

```csharp
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks;
using XiHan.Framework.Protocols.Webhooks.Receivers;

public sealed class BillingReceiver(BillingSecret secret) : IWebhookReceiver
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public long MaxBodyBytes => 64 * 1024;

    public WebhookProcessing Processing => WebhookProcessing.Dispatch;

    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        var valid = webhook.Header("X-Timestamp").TryGetValue(out var timestamp)
            && webhook.Header("X-Signature").TryGetValue(out var signature)
            && long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            // 时效和收到报文的时刻比，不和当前时刻比：重放存下的报文时才能再次通过
            && (webhook.ReceivedAt - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() <= Tolerance
            && Matches(secret.Key, timestamp, webhook.Body.Span, signature);

        return ValueTask.FromResult(valid
            ? Result.Success()
            : Result.Failure(Error.Denied(WebhooksErrors.SignatureInvalid, WebhooksMessages.SignatureInvalid, MessageArguments.Of(("kind", webhook.Kind)))));
    }

    public ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(WebhookDispatch.Invoke("invoices.settle", webhook.Body)));

    public async ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken)
    {
        // 验签不过回 401；处理失败回 500，对方会按它的策略重试
        response.StatusCode = !ack.Verified ? StatusCodes.Status401Unauthorized
            : ack.IsSuccess ? StatusCodes.Status204NoContent
            : StatusCodes.Status500InternalServerError;
        await response.CompleteAsync();
    }

    private static bool Matches(byte[] key, string timestamp, ReadOnlySpan<byte> body, string signature)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(Encoding.ASCII.GetBytes(timestamp + "."));
        hmac.AppendData(body);
        var expected = hmac.GetHashAndReset();

        var actual = new byte[expected.Length];
        // 定长比较：逐字节比较的耗时会泄露签名的前缀
        return Convert.FromHexString(signature, actual, out _, out var written) == OperationStatus.Done
            && written == expected.Length
            && CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

public sealed record BillingSecret(byte[] Key);
```

几个要点：

- **验签对着原始字节**：`InboundWebhook.Body` 是请求体的原始字节，签名算法因平台而异，框架不提供通用的验签工具，由接收方实现；不通过时返回 `PROTOCOLS_DENIED_003`（`WebhooksErrors.SignatureInvalid`）。
- **先存后验**：原始报文在验签之前写进存储 `IInboundWebhookStore`，验签与处理的结果随后回写。缺省实现是内存里的环形缓冲（`StoreCapacity`，缺省 1000 条），重启即丢；要长期留底，自己实现一个持久化的存储替换它。
- **重放**：`WebhookReplayer.ReplayAsync(ids, cancellationToken)` 取出存下的报文，重新验签、派发、调用，逐项给出结果。
- **服务身份**：被调用的操作在新作用域里经完整管道执行，主体是认证方案 `Webhook`、ID 为接收方类型的服务主体，事务、审计与追踪照常。
- **两种处理方式**：`WebhookProcessing.Dispatch` 在请求内调用、按结果应答；`WebhookProcessing.Defer` 放进本进程内有上限的队列（`DeferredCapacity`，缺省 1000）后立即应答。
- **端点不认本系统的凭据**：`Authorization` 与 `Cookie` 都不解释，端点上也不能挂 `RequireXiHanPermission`（挂了启动失败）；要限制来源，实现 `IWebhookSourceFilter` 按地址放行，或配[分区限流](/caching/rate-limiting)。

同一笔回调可能因对方重试、`Defer` 与重放被处理多次，被调用的操作必须幂等。配置键与错误码见[入站 Webhook](/protocols/webhooks) 与 [Protocols.Webhooks 包参考](/packages/protocols-webhooks)。

## 常见问题

### 第三方推来的不是 CloudEvents，走哪个入口

走 `Protocols.Webhooks`，在接收方里验签、解析对方的格式，再调用操作。只有发送方愿意按 CloudEvents 推送（哪怕只是补上 `ce-specversion`、`ce-id`、`ce-source`、`ce-type` 四个头变成 binary 模式）时，才用 `/events`。

### `/events` 与 `/webhooks/{kind}` 都是收回调，区别在哪

`/events` 面向信任的发送方（自己的其他服务、签了协议的合作方），用本系统的凭据认证与授权，事件进消息子系统；`/webhooks/{kind}` 面向没有本系统凭据的第三方，靠验签证明身份，事件变成一次操作调用，报文留底可重放。

### 处理失败了，怎样补

`/events` 的 `Dispatch` 模式下失败写成 Problem Details，由发送方重试；`Publish` 模式下交给消息代理的重试与死信。入站 Webhook 用 `WebhookReplayer` 重放存下的报文；缺省的内存存储重启即丢，生产环境要换成持久化存储。

## 延伸阅读

- 站内：[CloudEvents 协议适配](/protocols/cloudevents)、[入站 Webhook](/protocols/webhooks)、[发布与订阅](/messaging/pubsub)、[出站地址策略](/security/outbound)、[分区限流](/caching/rate-limiting)
- 相关概念：[事件驱动](/concepts/event-driven)、[消息队列](/concepts/message-queue)、[HTTP](/concepts/http)
- [CloudEvents 官网](https://cloudevents.io/)、[CloudEvents 规范 1.0.2](https://github.com/cloudevents/spec/blob/v1.0.2/cloudevents/spec.md)、[HTTP 协议绑定](https://github.com/cloudevents/spec/blob/v1.0.2/cloudevents/bindings/http-protocol-binding.md)、[HTTP Webhook 规范](https://github.com/cloudevents/spec/blob/v1.0.2/cloudevents/http-webhook.md)
- [RFC 2104：HMAC](https://www.rfc-editor.org/rfc/rfc2104.html)、[CryptographicOperations.FixedTimeEquals](https://learn.microsoft.com/zh-cn/dotnet/api/system.security.cryptography.cryptographicoperations.fixedtimeequals)、[IncrementalHash](https://learn.microsoft.com/zh-cn/dotnet/api/system.security.cryptography.incrementalhash)
- [维基百科：网络钩子](https://zh.wikipedia.org/wiki/网络钩子)、[维基百科：重放攻击](https://zh.wikipedia.org/wiki/重放攻击)、[维基百科：HMAC](https://zh.wikipedia.org/wiki/HMAC)
