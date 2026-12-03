来源：https://framework.docs.xihanfun.com/packages/protocols-webhooks

# XiHan.Framework.Protocols.Webhooks

入站 Webhook 协议适配器，提供 `protocols.webhooks@1`：第三方回调（支付通知、短信回执、物流、代码托管平台的事件等）按接收方类型进来，原始报文先存下、由接收方验签，再以服务身份经完整内核管道调用一个内部操作，最后按对方要求的格式应答；存下的报文可以按标识批量重放。适用于要接收第三方回调、又不想为每家写一个绕过管道的端点的应用。用法教程见[入站 Webhook](/protocols/webhooks)，概念见 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Protocols.Webhooks` |
| 环层 | Ring 5（协议与插件） |
| 能力 | 提供 `protocols.webhooks@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `WebhooksProtocolFeature`（清单 ID `xihan.protocols.webhooks`，种类 `Protocol`） |
| 配置节 | `XiHan:Protocols:Webhooks` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Hosting.AspNetCore`、`XiHan.Framework.Localization.Abstractions`；共享框架 `Microsoft.AspNetCore.App` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | Preview |

## 概念

`WebhooksProtocolFeature` 登记选项、本包的消息目录、缺省的内存存储 `InMemoryInboundWebhookStore`、处理器与 `WebhookReplayer`，启动时开始 `Defer` 方式的后台循环、停止时停下。接收方由应用按类型登记（`services.AddWebhookReceiver<T>(kind)`，作用域服务），端点由应用在路由阶段 `MapXiHanWebhooks()` 映射。

> 图：特性提供端点、处理器、后台队列与重放器，应用接上三个扩展点：每种回调一个接收方、任意个来源钩子、可替换的报文存储

一次请求：应用在服务状态 → 类型有接收方 → 来源地址钩子都放行 → 按接收方的上限有界地读请求体 → 原始报文写进存储 → 接收方验签 → 按处理方式派发并以服务身份调用内部操作 → 接收方按对方格式应答。端点不经宿主的内核管道，不认 `Authorization` 与 `Cookie`；交给接收方之前的拒绝写成 Problem Details，之后由接收方应答。完整的流程与时序图见[一次回调经过什么](/protocols/webhooks#一次回调经过什么)。

## 何时使用

| 场景 | 选择 |
| --- | --- |
| 第三方以表单、原始文本或各自的 JSON 回调，签名在报文里，要按它的格式应答 | 本包 |
| 对方能发 CloudEvents，事件交给消息处理器 | [Protocols.CloudEvents](/packages/protocols-cloudevents) |
| 调用方持有本系统的凭据，发 JSON | [Protocols.Http](/packages/protocols-http) 的操作端点 |

操作的 HTTP 请求体只收 JSON（防跨站），第三方回调不能直接调操作，所以经本包验签后再以服务身份调用。处理方式：对方要求同步确认、处理快用 `Dispatch`；处理慢、对方要求几秒内应答用 `Defer`。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Protocols.Webhooks
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。组合包都不包含本包，要单独引用并装配。

```csharp
using XiHan.Framework.Protocols.Webhooks;
using XiHan.Framework.Protocols.Webhooks.Inbound;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<WebhooksProtocolFeature>());
builder.Services.AddWebhookReceiver<PaymentNotifyReceiver>("payment");

// app.UseXiHan() 之后
app.MapXiHanWebhooks();   // GET / POST /webhooks/{kind}/{**subpath}
```

没有装配特性时 `MapXiHanWebhooks()` 抛 `FrameworkException`；前缀必须以 `/` 开头、不以 `/` 结尾；节点没有 `http` 角色时返回空的路由组。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Protocols:Webhooks:StoreCapacity` | 正整数 | 1000 | 缺省内存存储保留的报文条数，满了淘汰最早的一条；替换了存储时不起作用 |
| `XiHan:Protocols:Webhooks:DeferredCapacity` | 正整数 | 1000 | `Defer` 方式的后台队列容量，满了按失败应答，处理结果为 `PROTOCOLS_UNAVAILABLE_004` |
| `XiHan:Protocols:Webhooks:MaxReplayBatchSize` | 正整数 | 100 | 一次重放的标识数上限（去重后），超过为 `PROTOCOLS_VALIDATION_018` |

值不合法时读取配置就抛出异常。请求体上限与处理方式由各接收方声明，不在配置里。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `WebhooksProtocolFeature` | 特性入口 |
| `WebhooksProtocolOptions` | 上表的三个选项；`FromConfiguration` |
| `WebhooksServiceCollectionExtensions` | `AddWebhookReceiver<T>(kind)`（类型文法 `^[a-z][a-z0-9]*(-[a-z0-9]+)*$`，最多 64 个字符；同一类型重复登记抛 `ArgumentException`）、`AddWebhookSourceFilter<T>()`（作用域服务，可以登记多个） |
| `Receivers.IWebhookReceiver` | `MaxBodyBytes`、`Processing`、`VerifyAsync`、`DispatchAsync`、`WriteAckAsync` |
| `Receivers.InboundWebhook` | 原始报文：`Id`、`Kind`、`Method`、`Path`、`Subpath`、`QueryString`、`Headers`（不含 `Cookie`）、`Body`、`ContentType`、`RemoteAddress`、`ReceivedAt`；`Header(name)`、`ReadQuery()`、`ReadForm()`、`ReadText()` |
| `Receivers.WebhookDispatch` | `Invoke(operationId, payload)` / `Invoke<T>(operationId, request, typeInfo)` / `Ignore`；`OperationId`、`Payload`、`Tenant`、`BusinessKey` |
| `Receivers.WebhookAck` | 交给接收方写应答：`Webhook`、`Verified`、`Deferred`、`Outcome`、`Response`、`IsSuccess` |
| `Receivers.WebhookProcessing` | `Dispatch`、`Defer` |
| `Receivers.IWebhookSourceFilter` | 来源地址钩子：`AllowsAsync(kind, address, cancellationToken)` |
| `Receivers.WebhookIdentity` | 服务主体的认证方案 `Scheme` = `Webhook` |
| `Receivers.WebhookKind` | `IsValid`、`Validate`；常量 `MaxLength` = 64 |
| `Storage.IInboundWebhookStore` | `SaveAsync`、`RecordVerificationAsync`、`RecordProcessingAsync`、`FindManyAsync` |
| `Storage.InMemoryInboundWebhookStore` | 缺省实现：有上限的环形缓冲；`Capacity`、`Count` |
| `Storage.InboundWebhookRecord` | 存储里的一条：`Webhook`、`Verification`、`Processing` |
| `Storage.WebhookVerificationResult`、`WebhookProcessingResult` | 验签结果（`Outcome`、`VerifiedAt`）与处理结果（`Attempt`、`OperationId`、`BusinessKey`、`Outcome`、`ProcessedAt`） |
| `Inbound.WebhooksEndpointRouteBuilderExtensions` | `MapXiHanWebhooks()` / `MapXiHanWebhooks(prefix)`；常量 `DefaultPrefix` = `/webhooks`、`EndpointName` = `xihan.protocols.webhooks` |
| `Inbound.WebhookReplayer` | `ReplayAsync(ids, ct)`：按标识批量重放，逐项 `WebhookReplayResult`（`Id`、`Outcome`、`BusinessKey`） |
| `WebhooksErrors`、`WebhooksMessages` | 本包的错误码与消息键 |

## 使用示例

接收方的完整写法（表单回调、HMAC 签名、纯文本应答）见[入站 Webhook 快速开始](/protocols/webhooks#快速开始)。骨架：

```csharp
public sealed class PaymentNotifyReceiver(IConfiguration configuration) : IWebhookReceiver
{
    public long MaxBodyBytes => 64 * 1024;

    public WebhookProcessing Processing => WebhookProcessing.Dispatch;

    // 按原始字节验签；时效以 webhook.ReceivedAt 为准，重放才能再次通过
    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken) => …;

    // 决定调哪个操作：WebhookDispatch.Invoke(...) with { BusinessKey, Tenant }，或 WebhookDispatch.Ignore
    public ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken) => …;

    // 按对方格式写应答，失败时写对方会重试的状态
    public ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken) => …;
}
```

重放存下的报文（一次传一批，不要循环单条）：

```csharp
var replayed = await replayer.ReplayAsync([id1, id2], cancellationToken);
```

## 行为与限制

- **端点**：不经宿主的内核管道，`Authorization` 与 `Cookie` 都不解释（`Authorization` 留在报文里给接收方，`Cookie` 不存）；挂 `RequireXiHan*` 即启动失败（`SECURITY_VALIDATION_008`），要加限制用 ASP.NET Core 的约定或来源地址钩子。
- **身份**：内部调用的主体是方案 `Webhook`、ID 为接收方类型的服务主体；关联 ID 是报文标识；`WebhookDispatch.Tenant` 给出时以那个租户调用，没给即平台调用；调用来源协议 `webhooks`、目标为类型。来源地址与 User-Agent 只在请求内的调用里带上。
- **处理方式**：`Dispatch` 的处理结果决定应答；`Defer` 交给进程内有上限的后台队列（单读者）后立即应答，后台处理是第 1 次、沿用请求内已通过的验签，进程停止时没处理完的以重放补上。
- **接收方异常**：验签或派发时接收方抛出的异常（不是取消引起的）记 Error 日志，结果为 `KERNEL_UNEXPECTED_001`，按失败应答。
- **存储**：写不下即 503、不验签不处理；验签与处理结果的回写失败只记 Error 日志、不改变应答。应用的存储先于本特性登记即替换缺省的内存实现。
- **限流**：来源限流复用[分区限流](/caching/rate-limiting)：配一条 `Protocols` 含 `webhooks`、`PartitionBy` 含 `address` 的规则（`webhooks` 不在缺省协议里，要显式写）；后台处理与重放的调用没有来源地址，不按地址分区。
- **重放**：先去重，空集合返回空结果；一次 `FindManyAsync` 取出全部报文；每项重新验签、派发，「第几次」在上一次的基础上加一；逐项结果按首次出现的顺序。处理方必须幂等。

| 错误码 | 情形 |
| --- | --- |
| `PROTOCOLS_NOTFOUND_005` | 类型没有登记接收方（404；重放时是这一项的结果） |
| `PROTOCOLS_DENIED_002` | 来源地址钩子不放行（403） |
| `PROTOCOLS_VALIDATION_017` | 请求体超过接收方的上限（400） |
| `PROTOCOLS_UNAVAILABLE_003` | 存储写不下报文（503）；重放时存储读不出（整次失败） |
| `PROTOCOLS_DENIED_003` | 接收方判定验签不通过（供接收方使用） |
| `PROTOCOLS_UNAVAILABLE_004` | `Defer` 方式的后台队列满 |
| `PROTOCOLS_VALIDATION_018` | 一次重放的标识数超过上限（整次失败） |
| `PROTOCOLS_NOTFOUND_006` | 重放的标识在存储里找不到（这一项的结果） |

## 扩展点

| 扩展点 | 数量 | 登记 | 用途 |
| --- | --- | --- | --- |
| `IWebhookReceiver` | 每种回调一个 | `AddWebhookReceiver<T>(kind)` | 上限、处理方式、验签、派发、应答 |
| `IWebhookSourceFilter` | 任意个 | `AddWebhookSourceFilter<T>()` | 读请求体之前按来源地址放行或拒绝 |
| `IInboundWebhookStore` | 一个 | 先于特性登记 | 持久化报文，做报文管理与重放 |

持久化存储的要点：四个方法都按报文 ID 工作，`SaveAsync` 失败时抛异常（端点据此 503）；`FindManyAsync` 一次批量读，不逐项查；按业务键建索引、按保留期清理由你的实现与后台作业负责。

## 常见问题

### 为什么不能给 `/webhooks` 挂 `RequireXiHanPermission`

发送方是第三方，没有本系统的凭据，端点也不经内核管道，挂了的要求永远不会被判定，所以启动时就拒绝。能证明发送方的只有验签；网络层再加来源地址钩子。

### 重启之后找不到要重放的报文

缺省的内存存储重启即丢，只适合开发与测试。生产环境实现持久化的 `IInboundWebhookStore`。

## 延伸阅读

- [入站 Webhook](/protocols/webhooks)、[CloudEvents](/protocols/cloudevents)、概念页 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)
- [Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Protocols.CloudEvents](/packages/protocols-cloudevents)
