来源：https://framework.docs.xihanfun.com/protocols/webhooks

# 入站 Webhook

这一页讲入站 Webhook 适配器：第三方回调怎样经接收方验签、以服务身份调用内部操作、再按对方的格式应答，报文怎样存下与重放，两种处理方式怎样选。读完你能把支付通知、短信回执这类回调接进来，而不用为每家写一个绕过管道的端点。前置知识是[操作契约](/web/operations)与 [CloudEvents](/protocols/cloudevents) 的入站一节。

## 为什么需要

操作的 HTTP 请求体只收 JSON：表单与 `text/plain` 是浏览器跨站也能发的简单请求，只收 JSON 能挡住跨站调用，这条规则不放宽。

第三方回调却五花八门：支付平台常用表单，短信网关可能是原始文本，签名夹在报文或头里，还要求你按它的格式应答（纯文本 `success`、它规定的 JSON），应答不对它就一直重试。以前每接一家都要写一个普通端点，自己有界地读请求体、验签、进管道、应答，事务、审计与追踪接不上，报文也没地方留底，出了问题不能重放。

入站 Webhook 适配器把这些收成一条流水线：你只写验签、决定调哪个操作、怎样应答三件事。

## 流程

1. 应用不在服务状态 → 503。
2. 类型没有登记接收方 → 404。
3. 来源地址钩子不放行 → 403（不读请求体）。
4. 请求体超过接收方的上限 → 400。
5. 原始报文写进存储，写不下 → 503（不验签、不处理）。
6. 接收方验签，不通过 → 接收方应答。
7. 派发并以服务身份调用操作，接收方应答。

端点不经宿主的内核管道：`Authorization` 与 `Cookie` 都不解释，能证明发送方是谁的只有验签。走到存储之前的拒绝（没有接收方、来源不放行、请求体超限、存储写不下）还不知道报文真伪，写成 Problem Details；之后都由接收方按对方的格式应答。

## 接收方

一种回调一个接收方，按类型登记，类型就是路由段：

```csharp
builder.Services.AddWebhookReceiver<PaymentNotifyReceiver>("payment");   // /webhooks/payment
```

接收方是作用域服务，可以注入仓储去查商户密钥；同一个实现可以按不同类型登记多次。它声明两件事、做三件事：

| 成员 | 作用 |
| --- | --- |
| `MaxBodyBytes` | 请求体上限，超过直接 400，报文不进存储 |
| `Processing` | `Dispatch` 或 `Defer`，见下一节 |
| `VerifyAsync` | 按原始字节验签；不通过返回错误，可用 `PROTOCOLS_DENIED_003` |
| `DispatchAsync` | 决定调哪个操作：`WebhookDispatch.Invoke(...)`，或 `Ignore`（握手、心跳、不关心的事件） |
| `WriteAckAsync` | 按对方格式写响应，状态码与正文都由你定 |

原始报文 `InboundWebhook` 带方法、路径、`{kind}` 之后的子路径（同一类型下区分商户账号之类）、查询串、头、原始请求体、来源地址与接收时刻，`ReadForm()`、`ReadQuery()`、`ReadText()` 与 `Header(name)` 帮你读。签名里有时间戳的，时效要和 `ReceivedAt` 比，不要和当前时刻比，否则重放就过不了验签。

`GET` 也会映射到端点：有的平台用 `GET` 做地址校验握手，验过以后 `DispatchAsync` 返回 `Ignore`，`WriteAckAsync` 回显挑战串即可。

## 两种处理方式

| 方式 | 行为 | 何时用 |
| --- | --- | --- |
| `Dispatch` | 请求内调用操作，处理结果决定应答 | 对方要求同步确认，或处理很快 |
| `Defer` | 放进有上限的后台队列后立即应答，后台逐个处理 | 处理慢、对方要求几秒内应答 |

`Defer` 的队列只在本进程内（`XiHan:Protocols:Webhooks:DeferredCapacity`，缺省 1000）。队列满时按失败应答，对方稍后重试；进程停止时还没处理的报文在存储里没有处理结果，用重放补上。需要跨进程的至少一次语义时，在被调用的操作里把工作交给消息子系统。

## 服务身份

内部操作在新作用域里经完整管道调用，事务、审计与追踪都照常：

- 主体是认证方案 `Webhook`、ID 为接收方类型的服务主体。要求全局登录的应用照常放行，审计记得到是哪种回调做的。
- 关联 ID（Baggage `xihan.correlation`）是报文标识，日志、审计与存储里的记录能对上。
- `WebhookDispatch.Tenant` 给出时以那个租户调用；没给即平台调用。
- 调用来源的协议是 `webhooks`。被调用的操作通常只在进程内调用（`Expose = Expose.None`），外面调不到它。

## 存储与重放

原始报文在验签之前写进存储钩子 `IInboundWebhookStore`，验签与处理的结果随后回写。缺省的内存实现是有上限的环形缓冲（`StoreCapacity`，缺省 1000 条），重启即丢；要做报文管理（列表、详情、按业务键查找、按保留期清理），自己实现一个持久化的存储，先于本特性登记即替换缺省实现。

`WebhookReplayer.ReplayAsync(ids)` 用存下的原始报文再走一遍接收方：重新验签，通过后派发并调用操作，逐项给出结果。同一笔回调可能因对方重试、后台处理与重放被处理多次，**处理方必须幂等**，例如按订单号判断是否已经确认。

## 安全

- 来源 IP 白名单：实现 `IWebhookSourceFilter`，`services.AddWebhookSourceFilter<T>()` 登记；在读请求体之前判定，不放行即 403。
- 按来源地址限流：复用[分区限流](/caching/rate-limiting)，配一条 `Protocols` 含 `webhooks`、`PartitionBy` 含 `address` 的规则。
- 端点上不能挂 `RequireXiHanPermission` 之类的要求（发送方没有本系统的凭据），挂了即启动失败。
- 分开接口节点与后台节点部署时（`XiHan:Hosting:Roles`，见[按节点角色启动](/startup/lifecycle)），没有 `http` 角色的节点不映射入站端点。

## 下一步

- 包的配置、类型与错误码见 [Protocols.Webhooks](/packages/protocols-webhooks)。
- 规范：`spec/protocol/webhooks.md`《入站 Webhook 载体》与 RFC-0025。
