来源：https://framework.docs.xihanfun.com/packages/protocols-webhooks

# XiHan.Framework.Protocols.Webhooks

入站 Webhook 协议适配器，提供 `protocols.webhooks@1`：第三方回调（支付通知、短信回执、物流、代码托管平台的事件等）按接收方类型进来，原始报文先存下、由接收方验签，再以服务身份经完整内核管道调用一个内部操作，最后按对方要求的格式应答；存下的报文可以按标识批量重放。

适用于要接收第三方回调、又不想为每家写一个绕过管道的端点的应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Protocols.Webhooks` |
| 环层 | Ring 5（协议与插件） |
| 能力 | 提供 `protocols.webhooks@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `WebhooksProtocolFeature` |
| 配置节 | `XiHan:Protocols:Webhooks` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Hosting.AspNetCore`、`XiHan.Framework.Localization.Abstractions`；共享框架 `Microsoft.AspNetCore.App` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | Preview |

## 概述

`WebhooksProtocolFeature` 登记选项、本包的消息目录、缺省的内存存储 `InMemoryInboundWebhookStore` 与 `WebhookReplayer`，启动时开始 `Defer` 方式的后台循环、停止时停下。接收方由应用按类型登记（`services.AddWebhookReceiver<T>(kind)`，作用域服务），端点由应用在路由阶段 `MapXiHanWebhooks()` 映射。

一次请求：应用在服务状态 → 类型有接收方 → 来源地址钩子都放行 → 按接收方的上限有界地读请求体 → 原始报文写进存储 → 接收方验签 → 按处理方式派发并以服务身份调用内部操作 → 接收方按对方格式应答。端点不经宿主的内核管道，不认 `Authorization` 与 `Cookie`；交给接收方之前的拒绝写成 Problem Details。完整的流程与取舍见[入站 Webhook](/protocols/webhooks)。

## 何时使用

第三方系统以表单、原始文本或各自的 JSON 回调你的系统，签名在报文里、还要按它的格式应答时用它。操作的 HTTP 请求体只收 JSON（防跨站），这类回调不能直接调操作。内部服务之间推 CloudEvents 用 [Protocols.CloudEvents](./protocols-cloudevents)。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Protocols.Webhooks --prerelease
```

当前是预览版，安装要带 `--prerelease`；从源码或本地包源引用见[环境与安装](/getting-started/installation)。

```csharp
using XiHan.Framework.Protocols.Webhooks;
using XiHan.Framework.Protocols.Webhooks.Inbound;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<WebhooksProtocolFeature>());
builder.Services.AddWebhookReceiver<PaymentNotifyReceiver>("payment");

// app.UseXiHan() 之后
app.MapXiHanWebhooks();   // GET / POST /webhooks/{kind}/{**subpath}
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Protocols:Webhooks:StoreCapacity` | 正整数 | 1000 | 缺省内存存储保留的报文条数，满了淘汰最早的一条；替换了存储时不起作用 |
| `XiHan:Protocols:Webhooks:DeferredCapacity` | 正整数 | 1000 | `Defer` 方式的后台队列容量，满了按失败应答，处理结果为 `PROTOCOLS_UNAVAILABLE_004` |
| `XiHan:Protocols:Webhooks:MaxReplayBatchSize` | 正整数 | 100 | 一次重放的标识数上限（去重后），超过为 `PROTOCOLS_VALIDATION_018` |

值不合法时读取配置就抛出 `ArgumentException`。请求体上限与处理方式由各接收方声明，不在配置里。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `WebhooksProtocolFeature` | 特性入口 |
| `WebhooksServiceCollectionExtensions` | `AddWebhookReceiver<T>(kind)`（类型文法 `^[a-z][a-z0-9]*(-[a-z0-9]+)*$`，最多 64 个字符，重复登记抛 `ArgumentException`）、`AddWebhookSourceFilter<T>()` |
| `Receivers.IWebhookReceiver` | `MaxBodyBytes`、`Processing`、`VerifyAsync`、`DispatchAsync`、`WriteAckAsync` |
| `Receivers.InboundWebhook` | 原始报文：`Id`、`Kind`、`Method`、`Path`、`Subpath`、`QueryString`、`Headers`、`Body`、`RemoteAddress`、`ReceivedAt`；`Header(name)`、`ReadQuery()`、`ReadForm()`、`ReadText()`、`ContentType` |
| `Receivers.WebhookDispatch` | `Invoke(operationId, payload)` / `Invoke<T>(operationId, request, typeInfo)` / `Ignore`；`Tenant`、`BusinessKey` |
| `Receivers.WebhookAck` | 交给接收方写应答：`Webhook`、`Verified`、`Deferred`、`Outcome`、`Response`、`IsSuccess` |
| `Receivers.WebhookProcessing` | `Dispatch`、`Defer` |
| `Receivers.IWebhookSourceFilter` | 来源地址钩子：`AllowsAsync(kind, address, cancellationToken)` |
| `Receivers.WebhookIdentity` | 服务主体的认证方案 `Scheme` = `Webhook` |
| `Storage.IInboundWebhookStore` | `SaveAsync`、`RecordVerificationAsync`、`RecordProcessingAsync`、`FindManyAsync` |
| `Storage.InMemoryInboundWebhookStore` | 缺省实现：有上限的环形缓冲 |
| `Inbound.WebhooksEndpointRouteBuilderExtensions` | `MapXiHanWebhooks(prefix)`，缺省 `/webhooks` |
| `Inbound.WebhookReplayer` | `ReplayAsync(ids)`：按标识批量重放，逐项 `WebhookReplayResult` |
| `WebhooksErrors` | 本包的错误码 |

## 使用示例

支付平台以表单回调、签名在 `X-Signature` 头、要求应答纯文本 `success`：

```csharp
using Microsoft.AspNetCore.Http;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks;
using XiHan.Framework.Protocols.Webhooks.Receivers;

public sealed class PaymentNotifyReceiver(IPaymentKeys keys) : IWebhookReceiver
{
    public long MaxBodyBytes => 64 * 1024;
    public WebhookProcessing Processing => WebhookProcessing.Dispatch;

    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        // 签名按原始字节算；时效以 webhook.ReceivedAt 为准，重放才能再次通过
        var valid = webhook.Header("X-Signature").TryGetValue(out var signature) && keys.Verify(webhook.Body.Span, signature, webhook.ReceivedAt);
        return ValueTask.FromResult(valid
            ? Result.Success()
            : Result.Failure(Error.Denied(WebhooksErrors.SignatureInvalid, WebhooksMessages.SignatureInvalid, MessageArguments.Of(("kind", webhook.Kind)))));
    }

    public ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        var order = webhook.ReadForm().First(static p => p.Key == "out_trade_no").Value;
        var dispatch = WebhookDispatch.Invoke("payments.confirm", new ConfirmPayment(order), PaymentsJsonContext.Default.ConfirmPayment) with { BusinessKey = order };
        return ValueTask.FromResult(Result.Success(dispatch));
    }

    public async ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken)
    {
        response.StatusCode = ack.IsSuccess ? 200 : 500;
        await response.WriteAsync(ack.IsSuccess ? "success" : "fail", cancellationToken);
    }
}
```

`payments.confirm` 是只在进程内调用的操作（`Expose = Expose.None`），按订单号幂等。重放存下的报文：

```csharp
var replayed = await replayer.ReplayAsync([id1, id2], cancellationToken);
```

## 行为与限制

- 端点不经宿主的内核管道：`Authorization` 与 `Cookie` 都不解释（`Authorization` 留在报文里给接收方），挂 `RequireXiHan*` 即启动失败（`SECURITY_VALIDATION_008`）；要加限制用 ASP.NET Core 的约定或来源地址钩子。
- 内部调用的主体是方案 `Webhook`、ID 为接收方类型的服务主体；关联 ID 是报文标识；`WebhookDispatch.Tenant` 给出时以那个租户调用，没给即平台调用；调用来源协议 `webhooks`。
- `Dispatch` 的处理结果决定应答；`Defer` 交给进程内有上限的后台队列后立即应答，后台处理不再验签，进程停止时没处理完的以重放补上。
- 存储写不下即 503、不验签不处理；验签与处理结果的回写失败只记 Error 日志、不改变应答。应用的存储先于本特性登记（或 `Replace`）即替换缺省的内存实现。
- 来源限流复用[分区限流](./caching-abstractions)：配一条 `Protocols` 含 `webhooks`、`PartitionBy` 含 `address` 的规则（`webhooks` 不在缺省协议里，要显式写）。
- 重放重新验签，处理方必须幂等；逐项结果按首次出现的顺序，重复的标识只处理一次。

| 错误码 | 情形 |
| --- | --- |
| `PROTOCOLS_NOTFOUND_005` | 类型没有登记接收方（404；重放时是这一项的结果） |
| `PROTOCOLS_DENIED_002` | 来源地址钩子不放行（403） |
| `PROTOCOLS_VALIDATION_017` | 请求体超过接收方的上限（400） |
| `PROTOCOLS_UNAVAILABLE_003` | 存储写不下报文（503）；重放时存储读不出（整次失败） |
| `PROTOCOLS_DENIED_003` | 接收方判定验签不通过（供接收方使用） |
| `PROTOCOLS_UNAVAILABLE_004` | `Defer` 方式的后台队列满 |
| `PROTOCOLS_VALIDATION_018` | 一次重放的标识数超过上限 |
| `PROTOCOLS_NOTFOUND_006` | 重放的标识在存储里找不到 |

## 相关

- [入站 Webhook](/protocols/webhooks)、[CloudEvents](/protocols/cloudevents)
- [Hosting.AspNetCore](./hosting-aspnetcore)、[Protocols.CloudEvents](./protocols-cloudevents)
- 规范：`spec/protocol/webhooks.md`《入站 Webhook 载体》、RFC-0025《入站 Webhook 协议适配》
