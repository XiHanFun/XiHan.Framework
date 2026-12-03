来源：https://framework.docs.xihanfun.com/protocols/webhooks

# 入站 Webhook

这一页讲入站 Webhook 适配器：第三方回调怎样经接收方验签、以服务身份调用内部操作、再按对方的格式应答，原始报文怎样存下与批量重放，两种处理方式怎样选。读完你能把支付通知、短信回执这类回调接进来，而不用为每家写一个绕过管道的端点。前置知识是[操作契约](/web/operations)；Webhook 的一般概念（推送模型、签名、重试与幂等）见概念页 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)。

## 概念

### 为什么需要

操作的 HTTP 请求体只收 JSON：表单与 `text/plain` 是浏览器跨站也能发的简单请求，只收 JSON 能挡住跨站调用，这条规则不放宽。

第三方回调却五花八门：支付平台常用表单，短信网关可能是原始文本，签名夹在报文或头里，还要求你按它的格式应答（纯文本 `success`、它规定的 JSON），应答不对它就一直重试。为每家写一个普通端点，就要自己有界地读请求体、验签、进管道、应答，事务、审计与追踪接不上，报文也没地方留底，出了问题不能重放。

入站 Webhook 适配器把这些收成一条流水线：你只写验签、决定调哪个操作、怎样应答三件事。

### 与 CloudEvents、HTTP 操作的分工

| 入口 | 什么时候用 |
| --- | --- |
| `/webhooks/{kind}`（本页） | 对方是第三方平台，格式、签名规则与应答格式都由对方定，你改不了 |
| [`/events`](/protocols/cloudevents) | 对方能发 CloudEvents，事件交给消息处理器或消息代理 |
| [HTTP 操作端点](/web/routing) | 调用方持有本系统的凭据，按操作契约发 JSON |

入站 Webhook 不看操作的 `Expose`：接收方按操作 ID 调用，被调的操作通常是 `Expose.None`，外部任何协议上都调不到它，只能经过验签这一道门。

### 两种处理方式

| 方式 | 行为 | 何时用 |
| --- | --- | --- |
| `Dispatch` | 请求内调用操作，处理结果决定应答 | 对方要求同步确认，或处理很快 |
| `Defer` | 放进有上限的后台队列后立即应答，后台逐个处理 | 处理慢、对方要求几秒内应答 |

`Defer` 的队列只在本进程内（`DeferredCapacity`，缺省 1000）。队列满时按失败应答（`PROTOCOLS_UNAVAILABLE_004`），对方稍后重试；进程停止时还没处理的报文在存储里没有处理结果，用重放补上。需要跨进程的至少一次语义时，在被调用的操作里把工作交给消息子系统。

## 快速开始

我们接一个支付平台的回调：它以表单 POST，签名是 `HMAC-SHA256(密钥, 时间戳 + "." + 请求体)` 的十六进制，放在 `X-Timestamp` 与 `X-Signature` 头里，要求应答纯文本 `success`。四步：引用包；写被调用的内部操作；写接收方；登记接收方并映射端点。

```bash
dotnet new web -n Payments
cd Payments
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Protocols.Webhooks
dotnet add package XiHan.Framework.Kernel.Generators
```

内部操作只在进程内调用，处理必须幂等。`Payments.cs`：

```csharp
using System.Text.Json.Serialization;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace Payments;

public sealed record ConfirmPayment(string OrderNo, decimal Amount);

public sealed record PaymentConfirmed(string OrderNo, bool AlreadyConfirmed);

// 只在进程内调用：入站 Webhook 以服务身份调它，外部协议上调不到
[Operation(Id, Expose = Expose.None)]
public sealed class ConfirmPaymentOperation : IOperation<ConfirmPayment, PaymentConfirmed>
{
    public const string Id = "payments.confirm";

    public ValueTask<Result<PaymentConfirmed>> HandleAsync(ConfirmPayment request, InvocationContext context)
    {
        // 按订单号幂等：对方重试、后台处理与重放都可能让同一笔回调来多次
        return ValueTask.FromResult(Result.Success(new PaymentConfirmed(request.OrderNo, AlreadyConfirmed: false)));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ConfirmPayment))]
[JsonSerializable(typeof(PaymentConfirmed))]
internal sealed partial class PaymentsJsonContext : JsonSerializerContext;

public sealed class PaymentsFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.acme.payments",
        Package = "Payments",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(PaymentsFeature).FullName,
    };

    public void Configure(FeatureContext context) => context.AddGeneratedOperations();
}
```

接收方声明请求体上限与处理方式，做验签、派发、应答三件事。`PaymentNotifyReceiver.cs`：

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace Payments;

public sealed class PaymentNotifyReceiver(IConfiguration configuration) : IWebhookReceiver
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public long MaxBodyBytes => 64 * 1024;

    public WebhookProcessing Processing => WebhookProcessing.Dispatch;

    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        var secret = configuration["Payments:WebhookSecret"];
        var valid = secret is not null
            && webhook.Header("X-Timestamp").TryGetValue(out var timestamp)
            && webhook.Header("X-Signature").TryGetValue(out var signature)
            && long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            // 时效与接收时刻比，不与当前时刻比：重放时同一份报文还要能通过
            && (webhook.ReceivedAt - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() <= Tolerance
            && SignatureMatches(secret, timestamp, webhook.Body.Span, signature);
        return ValueTask.FromResult(valid
            ? Result.Success()
            : Result.Failure(Error.Denied(WebhooksErrors.SignatureInvalid, WebhooksMessages.SignatureInvalid, MessageArguments.Of(("kind", webhook.Kind)))));
    }

    public ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        var form = webhook.ReadForm();
        var orderNo = form.FirstOrDefault(static p => p.Key == "out_trade_no").Value;
        var amountText = form.FirstOrDefault(static p => p.Key == "total_amount").Value;
        if (orderNo is null || !decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            // 不关心的通知类型：不调用操作，按成功应答，对方就不再重试
            return ValueTask.FromResult(Result.Success(WebhookDispatch.Ignore));
        }

        var dispatch = WebhookDispatch.Invoke(ConfirmPaymentOperation.Id, new ConfirmPayment(orderNo, amount), PaymentsJsonContext.Default.ConfirmPayment) with
        {
            BusinessKey = orderNo,
            // /webhooks/payment/acme 以租户 acme 调用；/webhooks/payment 是平台调用
            Tenant = webhook.Subpath.Length > 0 ? webhook.Subpath : null,
        };
        return ValueTask.FromResult(Result.Success(dispatch));
    }

    public async ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken)
    {
        // 失败时写对方会重试的状态
        response.StatusCode = ack.IsSuccess ? StatusCodes.Status200OK : StatusCodes.Status500InternalServerError;
        response.ContentType = "text/plain";
        await response.WriteAsync(ack.IsSuccess ? "success" : "fail", cancellationToken);
    }

    private static bool SignatureMatches(string secret, string timestamp, ReadOnlySpan<byte> body, string signature)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed.AsSpan(prefix.Length));
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
        // 定长比较，不让耗时泄露签名前缀
        return signature.Length == expected.Length * 2
            && CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(signature));
    }
}
```

`appsettings.json` 里放密钥（生产环境放进密钥管理，不进仓库）：

```json
{
  "XiHan": { "MultiTenancy": { "Tenants": { "acme": { "DisplayName": "Acme Corp" } } } },
  "Payments": { "WebhookSecret": "s3cret" }
}
```

`Program.cs`：

```csharp
using Payments;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Webhooks;
using XiHan.Framework.Protocols.Webhooks.Inbound;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<WebhooksProtocolFeature>()
    .UseFeature<PaymentsFeature>());

builder.Services.AddWebhookReceiver<PaymentNotifyReceiver>("payment");   // /webhooks/payment、/webhooks/payment/{租户}

var app = builder.Build();
app.UseXiHan();
app.MapXiHanWebhooks();   // GET / POST /webhooks/{kind}/{**subpath}

app.Run();
```

`dotnet run` 之后模拟平台发一笔签了名的通知：

```bash
ts=$(date +%s)
body='out_trade_no=A1001&total_amount=9.90'
sig=$(printf '%s' "$ts.$body" | openssl dgst -sha256 -hmac s3cret | sed 's/^.* //')
curl -s -w " %{http_code}\n" -X POST http://localhost:5000/webhooks/payment \
  -H "Content-Type: application/x-www-form-urlencoded" -H "X-Timestamp: $ts" -H "X-Signature: $sig" -d "$body"
```

输出 `success 200`：报文已存下、验签通过、`payments.confirm` 以服务身份执行。把签名改掉一个字符，输出 `fail 500`，由接收方按对方的格式应答，对方会重试；发到 `/webhooks/payment/acme` 则以租户 `acme` 调用。没有登记的类型与超限的请求体在交给接收方之前就被拒绝，写成 Problem Details：

```json
{"type":"urn:xihan:error:PROTOCOLS_NOTFOUND_005","title":"NOTFOUND","status":404,"detail":"No webhook receiver is registered for kind 'unknown'.","instance":"/webhooks/unknown","code":"PROTOCOLS_NOTFOUND_005","traceId":"…","details":{"kind":"unknown"}}
```

请求体超过 `MaxBodyBytes`（这里是 65536 字节）时是 400 `PROTOCOLS_VALIDATION_017`：「The webhook request body of kind 'payment' is larger than 65536 bytes.」。

## 详细用法

### 一次回调经过什么

> 图：入站 Webhook：先挡住不认识的类型、来源与超大请求体，原始报文写进存储后才交给接收方验签，通过后以服务身份调用内部操作，最后由接收方按对方的格式应答

| 顺序 | 步骤 | 不过时 |
| --- | --- | --- |
| 1 | 应用在服务状态 | 503，Problem Details |
| 2 | 类型登记了接收方 | 404 `PROTOCOLS_NOTFOUND_005` |
| 3 | 每个来源地址钩子都放行（不读请求体） | 403 `PROTOCOLS_DENIED_002` |
| 4 | 请求体不超过接收方的 `MaxBodyBytes` | 400 `PROTOCOLS_VALIDATION_017`，报文不进存储 |
| 5 | 原始报文写进存储 | 503 `PROTOCOLS_UNAVAILABLE_003`，不验签、不处理 |
| 6 | 接收方 `VerifyAsync` 验签，结果回写存储 | 接收方 `WriteAckAsync` 应答（`Verified` 为假） |
| 7 | `Dispatch`：派发并调用操作，结果回写存储；`Defer`：放进后台队列 | 接收方 `WriteAckAsync` 应答 |

端点不经宿主的内核管道：`Authorization` 与 `Cookie` 都不解释，能证明发送方是谁的只有验签。走到存储之前的拒绝还不知道报文真伪，由端点写成 Problem Details；之后都由接收方按对方的格式应答。接收方抛出的异常（不是取消引起的）记 Error 日志，结果是 `KERNEL_UNEXPECTED_001`（参数 `stage` 是 `verify` 或 `dispatch`），同样经 `WriteAckAsync` 按失败应答。

### 端点

`MapXiHanWebhooks()` 在 `/webhooks/{kind}/{**subpath}` 上映射 `GET` 与 `POST`（端点名 `xihan.protocols.webhooks`）；`MapXiHanWebhooks(prefix)` 换前缀，前缀必须以 `/` 开头、不以 `/` 结尾。没有装配 `WebhooksProtocolFeature` 时抛 `FrameworkException`；节点没有 `http` 角色时返回空的路由组。

有的平台用 `GET` 做地址校验握手：验过以后 `DispatchAsync` 返回 `WebhookDispatch.Ignore`，`WriteAckAsync` 从 `ack.Webhook.ReadQuery()` 取挑战串回显即可。

### 接收方

一种回调一个接收方，按类型登记，类型就是路由段：

```csharp
builder.Services.AddWebhookReceiver<PaymentNotifyReceiver>("payment");   // /webhooks/payment
```

类型必须匹配 `^[a-z][a-z0-9]*(-[a-z0-9]+)*$`，最多 64 个字符（`WebhookKind.IsValid` / `Validate`）。接收方是作用域服务，可以注入仓储去查商户密钥；同一个实现可以按不同类型登记多次。`IWebhookReceiver` 的成员：

| 成员 | 作用 |
| --- | --- |
| `MaxBodyBytes` | 请求体上限，超过直接 400，报文不进存储 |
| `Processing` | `WebhookProcessing.Dispatch` 或 `Defer` |
| `VerifyAsync(webhook, ct)` | 按原始字节验签；不通过返回错误，可用 `WebhooksErrors.SignatureInvalid`（`PROTOCOLS_DENIED_003`） |
| `DispatchAsync(webhook, ct)` | 决定调哪个操作：`WebhookDispatch.Invoke(...)`，或 `WebhookDispatch.Ignore`（握手、心跳、不关心的事件） |
| `WriteAckAsync(response, ack, ct)` | 按对方格式写响应，状态码与正文都由你定 |

### 原始报文 `InboundWebhook`

| 成员 | 说明 |
| --- | --- |
| `Id` | 报文标识，也是这次调用的关联 ID |
| `Kind`、`Subpath` | 类型与 `{kind}` 之后的子路径（同一类型下区分商户账号、租户之类） |
| `Method`、`Path`、`QueryString` | 请求行 |
| `Headers`、`Header(name)` | 头（不含 `Cookie`）；`Header` 按名字取第一个值 |
| `ContentType`、`Body` | 内容类型与原始请求体 |
| `RemoteAddress`、`ReceivedAt` | 来源地址与接收时刻 |
| `ReadForm()`、`ReadQuery()`、`ReadText()` | 按表单、查询串、文本读 |

签名里有时间戳的，时效要和 `ReceivedAt` 比，不要和当前时刻比，否则重放就过不了验签。

### 派发 `WebhookDispatch`

- `WebhookDispatch.Invoke<TRequest>(operationId, request, typeInfo)`：按源生成的 `JsonTypeInfo` 把请求写成载荷；`Invoke(operationId, payload)` 直接给 UTF-8 JSON 载荷。
- `BusinessKey`：业务键（订单号、流水号），随处理结果写进存储、出现在重放结果里，按它查报文。
- `Tenant`：给出时以那个租户调用；没给即平台调用。
- `WebhookDispatch.Ignore`：不调用操作，按成功应答。

### 应答 `WebhookAck`

`WriteAckAsync` 拿到的 `WebhookAck` 覆盖四种情形：验签不通过（`Verified` 为假，`Outcome` 是验签的错误）；同步派发完成（`Outcome` 是处理结果）；交给了后台（`Deferred` 为真、成功）；后台队列满（`Outcome` 是 `PROTOCOLS_UNAVAILABLE_004`）。`IsSuccess` 等于 `Outcome.IsSuccess`；`Response` 是被调用操作的响应载荷（UTF-8 JSON），只在同步派发调用了操作且成功时有，对方要求回显业务数据时从这里取。失败时应当写对方会重试的状态。

### 服务身份

内部操作在新作用域里经完整管道调用，事务、审计与追踪都照常：

- 主体是认证方案 `Webhook`（`WebhookIdentity.Scheme`）、ID 为接收方类型的服务主体。要求全局登录的应用照常放行，审计记得到是哪种回调做的。
- 关联 ID（Baggage `xihan.correlation`）是报文 `Id`，日志、审计与存储里的记录能对上。
- `Tenant` 给出时以那个租户调用（Baggage `xihan.tenant`）；没给即平台调用。
- 调用来源的协议是 `webhooks`、目标是类型。来源地址与 User-Agent 只在请求内（`Dispatch`）的调用里带上，后台处理与重放的调用不带。

### 存储与重放

原始报文在验签之前写进存储钩子 `IInboundWebhookStore`，验签与处理的结果随后回写：

| 方法 | 时机 |
| --- | --- |
| `SaveAsync(webhook, ct)` | 验签之前；失败即 503，不验签、不处理 |
| `RecordVerificationAsync(id, result, ct)` | 验签之后，`WebhookVerificationResult` 带结果与时刻 |
| `RecordProcessingAsync(id, result, ct)` | 处理之后，`WebhookProcessingResult` 带第几次、操作 ID、业务键、结果与时刻 |
| `FindManyAsync(ids, ct)` | 重放时一次批量取出报文与两项结果 |

回写失败只记 Error 日志、不改变应答：失败的应答只会让对方再发一次，记录与实际不符时以重放补上。缺省的 `InMemoryInboundWebhookStore` 是有上限的环形缓冲（`StoreCapacity`，缺省 1000 条），重启即丢。

`WebhookReplayer.ReplayAsync(ids, ct)` 用存下的原始报文再走一遍接收方：

- 先去重；空集合直接返回空结果；超过 `MaxReplayBatchSize`（缺省 100）整批失败，`PROTOCOLS_VALIDATION_018`；存储读不出整批失败，`PROTOCOLS_UNAVAILABLE_003`。
- 一次 `FindManyAsync` 取出全部报文，再逐项处理，结果按顺序逐项给出（`WebhookReplayResult`：`Id`、`Outcome`、`BusinessKey`）：找不到报文是 `PROTOCOLS_NOTFOUND_006`，类型已经没有接收方是 `PROTOCOLS_NOTFOUND_005`。
- 每项重新验签，通过后派发、调用操作并回写处理结果，「第几次」在上一次的基础上加一。

同一笔回调可能因对方重试、后台处理与重放被处理多次，**被调用的操作必须幂等**，例如按订单号判断是否已经确认。

### 配置

配置节 `XiHan:Protocols:Webhooks`（`WebhooksProtocolOptions`），三个值都至少为 1：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `StoreCapacity` | int | 1000 | 缺省内存存储保留的报文条数 |
| `DeferredCapacity` | int | 1000 | `Defer` 后台队列的容量 |
| `MaxReplayBatchSize` | int | 100 | 一次重放的报文数上限 |

## 进阶与大型项目

### 密钥轮换

平台轮换签名密钥时通常有一段新旧并存期。接收方在 `VerifyAsync` 里依次用当前密钥与上一把密钥验签，任一通过即通过；并存期结束后删掉旧密钥。密钥按商户或租户区分时，从 `Subpath` 或报文字段找出商户，再从仓储或密钥管理里取它的密钥，接收方是作用域服务，可以直接注入。重放会重新验签，所以旧密钥要保留到重放窗口之外，或者重放前确认那批报文签名所用的密钥仍可用。

### 重放的治理

- 把重放做成一个要权限的操作，运维经 HTTP 或命令行调用，审计记得到是谁重放了哪些报文：

  ```csharp
  public sealed record ReplayWebhooksRequest(IReadOnlyList<string> Ids);

  public sealed record ReplayItem(string Id, bool Succeeded, string? Code, string? BusinessKey);

  public sealed record ReplayWebhooksResponse(IReadOnlyList<ReplayItem> Items);

  // 路由是 POST /webhooks:replay；命令行是 invoke webhooks.replay
  [Operation(Id, Expose = Expose.Http | Expose.CommandLine, Permission = "webhooks.replay")]
  public sealed class ReplayWebhooks(WebhookReplayer replayer) : IOperation<ReplayWebhooksRequest, ReplayWebhooksResponse>
  {
      public const string Id = "webhooks.replay";

      public async ValueTask<Result<ReplayWebhooksResponse>> HandleAsync(ReplayWebhooksRequest request, InvocationContext context)
      {
          var replayed = await replayer.ReplayAsync([.. request.Ids], context.CancellationToken);
          if (!replayed.TryGetValue(out var results))
          {
              return replayed.Error!;
          }

          return new ReplayWebhooksResponse([.. results.Select(static r => new ReplayItem(r.Id, r.Outcome.IsSuccess, r.Outcome.Error?.Code, r.BusinessKey))]);
      }
  }
  ```

- 生产环境实现持久化的 `IInboundWebhookStore`（数据库表），按业务键建索引，配一个按保留期清理的后台作业；先于本特性登记即替换缺省的内存实现。报文里有个人信息与签名，按数据保护要求设保留期与访问权限。
- 要找「处理失败的报文」，在自己的存储里按 `Processing.Outcome` 查，再把 ID 批量交给重放；不要循环单条重放。

### 来源限制与限流

- 来源 IP 白名单：实现 `IWebhookSourceFilter`（`AllowsAsync(kind, address, ct)`），`services.AddWebhookSourceFilter<T>()` 登记；在读请求体之前判定，任一钩子不放行即 403。
- 按来源地址限流：复用[分区限流](/caching/rate-limiting)，配一条 `Protocols` 含 `webhooks`、`PartitionBy` 含 `address` 的规则。它只作用于请求内的调用；后台处理与重放的调用没有来源地址，不按地址分区。
- 端点上不能挂 `RequireXiHanPermission` 之类的要求（发送方没有本系统的凭据，端点也不经内核管道），挂了即启动失败（`SECURITY_VALIDATION_008`）。要额外限制，用 ASP.NET Core 的约定（`RequireHost`、网络层白名单）。

### 部署

- 经反向代理时，来源地址要靠转发头还原（ASP.NET Core 的转发头中间件），否则白名单看到的都是代理的地址。
- 分开接口节点与后台节点部署时（`XiHan:Hosting:Roles`，见[按节点角色启动](/startup/lifecycle#按节点角色启动)），没有 `http` 角色的节点不映射入站端点。
- `Defer` 的队列在进程内，多实例时每个实例各有一个；实例重启丢掉的报文靠存储与重放补上，所以用 `Defer` 时更需要持久化存储。

## 扩展与二次开发

- **接收方**：`IWebhookReceiver` 是唯一必须实现的扩展点；一个实现可以按多个类型登记。
- **存储**：实现 `IInboundWebhookStore` 替换缺省的内存实现，四个方法都按报文 ID 工作，`FindManyAsync` 是批量读。
- **来源钩子**：`IWebhookSourceFilter` 可以登记多个，全部放行才继续。
- **重放**：`WebhookReplayer` 是单例，任何操作、后台作业或命令都可以注入它。
- **文案**：拒绝与验签失败的文案在消息目录 `protocols.webhooks` 里（如 `protocols.webhooks.signature_invalid`），应用可以覆盖译文，见[全球化和本地化](/common/localization)。

## 常见问题

### 验签总是失败

先确认用的是**原始字节**：`webhook.Body` 就是对方发来的字节，不要先按表单解析再拼回去（字段顺序、编码会变）。再确认时间戳与 `ReceivedAt` 比较、密钥没有多余空白、十六进制或 Base64 的格式与对方一致。

### 对方说一直收不到 `success`

看接收方的 `WriteAckAsync`：失败时写了对方会重试的状态，对方就会重试。验签失败、操作返回失败、后台队列满都会以失败应答；在存储里查这笔报文的验签与处理结果就知道是哪一步。

### 同一笔通知被处理了两次

正常：对方重试、后台处理与重放都会让同一笔回调来多次。让被调用的操作按业务键幂等，见上文「存储与重放」。

### 回调要以某个租户执行

在 `DispatchAsync` 里给 `Tenant`：从 `Subpath`（如 `/webhooks/payment/acme`）或报文字段里取出租户。没给就是平台调用，操作看到的是平台上下文。

### `Profiles.Full` 组合包里有它吗

没有。`Profiles.Full` 不包含入站 Webhook，需要单独 `dotnet add package XiHan.Framework.Protocols.Webhooks` 并 `UseFeature<WebhooksProtocolFeature>()`。

## 延伸阅读

- 概念：[CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)
- 包参考：[Protocols.Webhooks](/packages/protocols-webhooks)
- 相关页：[操作契约](/web/operations)、[CloudEvents](/protocols/cloudevents)、[分区限流](/caching/rate-limiting)、[按节点角色启动](/startup/lifecycle#按节点角色启动)
- 下一步：[命令行宿主](/protocols/command-line)，同一份契约在终端里当命令
