# XiHan.Framework.Protocols.Webhooks

## 关于

`XiHan.Framework.Protocols.Webhooks` 入站 Webhook 协议适配器：第三方回调（支付通知、短信回执、物流、代码托管平台的事件等）按接收方类型进来，原始报文先存下、由接收方验签，再以服务身份经完整内核管道调用一个内部操作，最后按对方要求的格式应答。表单、原始文本与各家自定的格式都从这里进，操作的 HTTP 请求体仍只收 JSON。

## 主要特性

* 每种回调一个接收方 `IWebhookReceiver`：声明请求体上限与处理方式，实现验签、派发与应答
* 端点不经宿主管道：不认 `Authorization` 与 `Cookie`，发送方的身份只由验签确定；可登记来源地址钩子（白名单）
* 请求体按接收方的上限有界地读，超过直接拒绝；原始报文在验签之前写进存储钩子 `IInboundWebhookStore`，缺省是有容量上限的内存环形缓冲
* 内部操作以服务身份（认证方案 `Webhook`）经 `IOperationInvoker` 调用，事务、审计与追踪照常，关联 ID 是报文标识
* 两种处理方式：`Dispatch` 在请求内调用、处理结果决定应答；`Defer` 放进有上限的后台队列后立即应答
* 按存储的标识批量重放（`WebhookReplayer`），重新验签、逐项给出结果
* 来源限流复用缓存子系统的分区限流（来源协议 `webhooks`、按 `address` 分区）

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Protocols.Webhooks
```

### 使用

装配特性、登记接收方、映射端点：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<WebhooksProtocolFeature>());
builder.Services.AddWebhookReceiver<PaymentNotifyReceiver>("payment");
var app = builder.Build();
app.UseXiHan();
app.MapXiHanWebhooks();   // GET / POST /webhooks/{kind}/{**subpath}
```

接收方按对方的约定验签、决定调用哪个操作、写应答：

```csharp
public sealed class PaymentNotifyReceiver(IPaymentKeys keys) : IWebhookReceiver
{
    public long MaxBodyBytes => 64 * 1024;
    public WebhookProcessing Processing => WebhookProcessing.Dispatch;

    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken)
        => ValueTask.FromResult(keys.Verify(webhook.Body.Span, webhook.Header("X-Signature"))
            ? Result.Success()
            : Result.Failure(Error.Denied(WebhooksErrors.SignatureInvalid, WebhooksMessages.SignatureInvalid, MessageArguments.Of(("kind", webhook.Kind)))));

    public ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        var form = webhook.ReadForm();
        var order = form.First(p => p.Key == "out_trade_no").Value;
        return ValueTask.FromResult(Result.Success(WebhookDispatch.Invoke("payments.confirm", JsonPayload(order)) with { BusinessKey = order }));
    }

    public async ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken)
    {
        response.StatusCode = ack.IsSuccess ? 200 : 500;
        await response.WriteAsync(ack.IsSuccess ? "success" : "fail", cancellationToken);
    }
}
```

## 主要类型

此库提供的主要类型：

* `WebhooksProtocolFeature`：特性入口
* `WebhooksProtocolOptions`：`StoreCapacity`（内存存储的条数，缺省 1000）、`DeferredCapacity`（后台队列的条数，缺省 1000）、`MaxReplayBatchSize`（一次重放的标识数，缺省 100），配置节 `XiHan:Protocols:Webhooks`
* `WebhooksServiceCollectionExtensions`：`AddWebhookReceiver<T>(kind)`、`AddWebhookSourceFilter<T>()`
* `IWebhookReceiver`、`InboundWebhook`、`WebhookDispatch`、`WebhookAck`、`WebhookProcessing`
* `IWebhookSourceFilter`：来源地址钩子
* `IInboundWebhookStore`、`InMemoryInboundWebhookStore`
* `WebhooksEndpointRouteBuilderExtensions`：`MapXiHanWebhooks`
* `WebhookReplayer`：按标识批量重放

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/protocols-webhooks)

## 相关包

* ASP.NET Core 宿主：[XiHan.Framework.Hosting.AspNetCore](https://www.nuget.org/packages/XiHan.Framework.Hosting.AspNetCore)
* HTTP 协议适配器：[XiHan.Framework.Protocols.Http](https://www.nuget.org/packages/XiHan.Framework.Protocols.Http)
* CloudEvents 协议适配器：[XiHan.Framework.Protocols.CloudEvents](https://www.nuget.org/packages/XiHan.Framework.Protocols.CloudEvents)

## 反馈与贡献

`XiHan.Framework.Protocols.Webhooks` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
