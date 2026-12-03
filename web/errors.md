来源：https://framework.docs.xihanfun.com/web/errors

# 结果与错误处理

这页讲框架怎样表达成功与失败：什么时候抛异常、什么时候返回 `Result`，错误码的文法与 KIND，`Error` 为什么只携带消息键而不是文案，以及宿主怎样把同一个错误翻译成 HTTP 状态、gRPC 状态、MCP 结果与命令行退出码。读完这页，我们能在操作里正确地返回一个「找不到」，并准确知道每种客户端会收到什么。

前置知识：[操作契约](/web/operations)与[执行管道](/startup/pipeline)。Problem Details 与状态码的基础见概念页 [HTTP](/concepts/http)。

## 概念

失败有两种。一种是程序或配置写错了：参数为 `null`、配置值非法、启动时缺少必需的绑定，这类失败应该尽早、尽响地暴露，不该被捕获后继续运行。另一种是业务里预期会发生的：订单找不到、库存不足、校验不通过、下游暂时不可用，这类失败是正常流程的一部分，调用方要能按类别处理。用异常统一表达两者，前者会被业务层的 `catch` 吞掉，后者让每个调用点都要猜可能抛什么。

框架把两者分开：

| 情形 | 表达方式 | 例子 |
| --- | --- | --- |
| 参数不合法、配置值非法 | `ArgumentException` 及其子类 | 读到负的超时；`RoutePrefix` 不以 `/` 开头 |
| 框架层面的编程或装配错误 | `FrameworkException(code, message, inner)` | 必需绑定缺失 `KERNEL_HOSTING_001`；两个操作撞路由 `PROTOCOLS_CONFLICT_002` |
| 调用方预期会处理的失败 | `Result` / `Result<T>` 携带 `Error` | 找不到、冲突、校验不通过、下游不可用 |
| 类型层面的「可能没有」 | `Maybe<T>` | 仓储 `FindAsync` 的返回值；它本身不表达失败 |

异常的消息面向开发与运维，是英文，不翻译。`Result` 的错误面向调用方，只带错误码、消息键与参数，由宿主翻译成调用方的语言。框架没有统一的响应信封：成功直接返回响应对象，失败返回 RFC 9457 Problem Details。

> 图：操作只返回带错误码与消息键的 Error；KIND 段决定各协议的状态，消息键按调用方语言在出口翻译成文案

这样做的好处是客户端只依赖错误码，文案可以随语言与版本变化而不破坏调用方；代价是每个可预期的失败都要定义错误码与消息键，比直接抛异常多写两行。

## 快速开始

[操作契约](/web/operations#快速开始)的待办示例里，`todos.get` 在找不到时返回 `NOTFOUND`。要点只有三步。

定义错误码与消息键（常量）：

```csharp
namespace TodoApi;

public static class TodoMessages
{
    public const string NotFound = "todos.not_found";
}

public static class TodoErrors
{
    public const string NotFoundCode = "TODOS_NOTFOUND_001";

    public static Error NotFound(Guid id)
        => Error.NotFound(NotFoundCode, TodoMessages.NotFound, MessageArguments.Of(("id", id)));
}
```

在语言文件里写文案（`Localization/en-US.json`、`Localization/zh-CN.json`，作为嵌入资源，并在特性里 `AddMessageCatalog`）：

```json
{ "todos.not_found": "待办 '{id}' 不存在。" }
```

操作里返回它：

```csharp
public ValueTask<Result<TodoResponse>> HandleAsync(TodoIdRequest request, InvocationContext context)
    => ValueTask.FromResult(store.Find(request.Id) is { } todo
        ? Result.Success(todo)
        : Result.Failure<TodoResponse>(TodoErrors.NotFound(request.Id)));
```

请求一个不存在的待办：

```bash
curl -i -H "Accept-Language: zh-CN" http://localhost:5000/todos/00000000-0000-0000-0000-000000000001
```

```json
{
  "type": "urn:xihan:error:TODOS_NOTFOUND_001",
  "title": "NOTFOUND",
  "status": 404,
  "detail": "待办 '00000000-0000-0000-0000-000000000001' 不存在。",
  "instance": "/todos/00000000-0000-0000-0000-000000000001",
  "code": "TODOS_NOTFOUND_001",
  "traceId": "ac8e2734f718838ef44601b8e53b6a35",
  "details": { "id": "00000000-0000-0000-0000-000000000001" }
}
```

响应头是 `Content-Type: application/problem+json` 与 `Content-Language: zh-CN`。去掉 `Accept-Language` 再请求，`detail` 变成英文，其余字段不变。同一个操作暴露到 gRPC 时是 `NotFound` 状态加尾部元数据 `xihan-error-code: TODOS_NOTFOUND_001`，到命令行时退出码 3。

## 详细用法

### Result、`Result<T>` 与 `Maybe<T>`

框架的端口都按 `Result` 约定返回：仓储的 `AddAsync`、消息的 `PublishAsync`、操作的 `HandleAsync`。

| 类型 | 用途 |
| --- | --- |
| `Result` | 没有返回值的成功，或携带 `Error` 的失败 |
| `Result<T>` | 成功时携带值（不能为 `null`，`Result.Success(null)` 抛出 `ArgumentNullException`），失败时携带 `Error` |
| `Maybe<T>` | 可能没有值；`default` 即无值；`ToResult(error)` 把无值转成失败 |

创建：`Result.Success()`、`Result.Success(value)`、`Result.Failure(error)`、`Result.Failure<T>(error)`；值与 `Error` 都能隐式转换成 `Result<T>`，`Error` 能隐式转换成 `Result`。读取与组合：

| 成员 | 说明 |
| --- | --- |
| `IsSuccess` / `IsFailure` | 是否成功 |
| `Error` | 失败时的错误，成功时为 `null` |
| `TryGetValue(out value)` | 成功时取出值 |
| `ValueOr(fallback)` / `ValueOrThrow()` | 取值或回退；`ValueOrThrow` 在失败时抛出 `FrameworkException` |
| `Map` / `Bind` / `Match` | 链式转换：`Map` 变换值，`Bind` 接另一个 `Result`，`Match` 分别处理成败 |
| `ToResult()` | `Result<T>` 去掉值 |
| `ThrowIfFailure()` | `Result` 失败时抛出，只用于启动期、配置期这类不可恢复的场合 |

`default(Result)` 与 `default(Result<T>)` 视为未初始化的失败（`PRIMITIVES_VALIDATION_002`），用来发现忘记赋值的分支。

用仓储时，「可能没有」与「没有算失败」在操作里一行接起来：

```csharp
var found = await orders.FindAsync(request.Id, context.CancellationToken);   // ValueTask<Maybe<Order>>

return found
    .ToResult(Error.NotFound(OrderErrors.NotFound, OrderMessages.NotFound, MessageArguments.Of(("id", request.Id))))
    .Map(static order => new OrderResponse(order.Id, order.Name, order.Amount));
```

### 错误码

错误码面向程序，文案面向人：客户端只应依赖错误码，不解析文案。文法：

```text
ErrorCode = Domain "_" Kind "_" Sequence
Domain    = 大写字母开头的大写字母与数字：KERNEL、PERSISTENCE、SECURITY … 或应用自己的域，如 TODOS
Kind      = VALIDATION | NOTFOUND | CONFLICT | DENIED | UNAVAILABLE | TIMEOUT | CANCELLED | UNEXPECTED | 领域自定义
Sequence  = 三位数字，域内唯一，发布后不复用
```

对应的正则是 `^[A-Z][A-Z0-9]*_[A-Z][A-Z0-9]*_[0-9]{3}$`。`ErrorCode.IsValid`、`ErrorCode.KindOf`、`ErrorCode.DomainOf` 解析与校验错误码，`ErrorCode.Validate` 不合法时抛出 `ArgumentException`。框架已登记的错误码以规范的 `conventions/error-codes.md` 为准，各包参考页列出本包会返回的错误码。

### KIND 与协议状态

KIND 决定每种协议上的状态。映射都按 KIND，应用自定义的域（如 `TODOS`）自动适用；HTTP 与 gRPC 在认证类错误上另有细分：

| KIND | HTTP 状态 | gRPC 状态 | 命令行退出码 |
| --- | --- | --- | --- |
| `VALIDATION` | 400 | `InvalidArgument` | 2 |
| `NOTFOUND` | 404 | `NotFound` | 3 |
| `CONFLICT` | 409 | `Aborted` | 5 |
| `DENIED` | 403；`SECURITY_DENIED_001`（未认证）、`SECURITY_DENIED_003`（凭据无效）、`SECURITY_DENIED_007`（需要二次验证）为 401 并带 `WWW-Authenticate` 质询 | `PermissionDenied`；同样三个码为 `Unauthenticated` | 4 |
| `UNAVAILABLE` | 503；限流 `KERNEL_UNAVAILABLE_002` 为 429。详情带 `retryAfter` 时两者都写 `Retry-After` 头 | `Unavailable` | 6 |
| `TIMEOUT` | 504 | `DeadlineExceeded` | 7 |
| `CANCELLED` | 408 | `Cancelled` | 8 |
| `UNEXPECTED` 与领域自定义的 KIND | 500 | `Internal` | 1 |

HTTP 的映射在 `Hosting.AspNetCore` 的 `ProblemResponse.StatusCodeFor`，命令行的在 `CommandLineExitCodes.For`；命令行的用法错误另有退出码 64。MCP 不走状态码：操作失败是 `isError: true` 的结果，文本是 `<错误码>: <文案>`。

截止时间到了一律是 `KERNEL_TIMEOUT_001`（504），即使调用方同时取消、下游把取消写成 `KERNEL_CANCELLED_001` 结果也一样；408 只表示调用方在截止时间到达之前自己取消，见[弹性与限流](/common/resilience)。

### Error

`Error` 不可变，由工厂方法创建。工厂方法校验错误码的 KIND 段与方法名一致，`Error.NotFound("TODOS_CONFLICT_001", ...)` 在构造时抛出 `ArgumentException`：

| 工厂方法 | KIND |
| --- | --- |
| `Error.Validation(code, messageKey[, details])` | `VALIDATION` |
| `Error.NotFound(code, messageKey[, details])` | `NOTFOUND` |
| `Error.Conflict(code, messageKey[, details])` | `CONFLICT` |
| `Error.Denied(code, messageKey[, details])` | `DENIED` |
| `Error.Unavailable(code, messageKey[, details])` | `UNAVAILABLE` |
| `Error.Unexpected(code, messageKey[, details[, inner]])` | `UNEXPECTED` |
| `new Error(code, messageKey, details, inner)` | 其他 KIND（`TIMEOUT`、`CANCELLED` 与领域自定义） |

| 成员 | 说明 |
| --- | --- |
| `Code` / `Kind` | 错误码与它的 KIND 段 |
| `MessageKey` | 消息键，文案在语言文件里；`Literal` 创建的错误为 `null` |
| `Text` | `Literal` 携带的现成文字，其他情况为 `null` |
| `Details` | 名字到值的字典；既是模板参数，也随 Problem Details 输出其中的标量 |
| `Inner` | 内部错误，进日志，不进 Problem Details |
| `Message` | 按进程默认区域渲染的文案，供日志使用 |
| `WithCode(code)` / `WithText(text)` | 换码或换文字，保留其他成员 |

### 错误只携带消息键

`Error` 的第二个参数是消息键常量，不是文案。文案放在所属项目的 `Localization/<区域>.json` 里，宿主在出口按调用方的区域翻译：同一个错误，`Accept-Language: zh-CN` 的调用方收到中文，未指定的收到默认区域（`en-US`）的文案。参数以 `MessageArguments.Of(("name", value))` 传入，模板里写 `{name}`；按位置的参数用 `MessageArguments.Positional(...)`，模板里写 `{0}`。消息键文法、语言文件格式与内置区域见[全球化和本地化](/common/localization)。

### Error.Literal 的边界

`Error.Literal(code, text[, details[, inner]])` 携带现成的文字而不是消息键。它只用于两种场合：从线上还原对端返回的错误（文字已经翻译过），以及把异常转换成错误（`FrameworkException.ToError()` 就是这样做的）。业务代码里的失败一律用消息键。

### 翻译成 Problem Details

HTTP 上的失败由 `UseXiHan()` 写成 Problem Details，成员按这个顺序输出：

| 成员 | 内容 |
| --- | --- |
| `type` | `urn:xihan:error:<错误码>` |
| `title` | KIND，如 `NOTFOUND` |
| `status` | 按上表的 HTTP 状态 |
| `detail` | 按调用方区域翻译的文案，同时写 `Content-Language` 头 |
| `instance` | 请求路径 |
| `code` | 错误码 |
| `traceId` | 本次调用的追踪 ID |
| `errors` | 只有 `VALIDATION` 有：字段 → 翻译后的消息数组，见[数据校验](/web/validation) |
| `details` | `Error.Details` 里的标量项（字符串、数字、布尔、`Guid`、日期时间等），不含 `errors` |

gRPC 以状态码加 `xihan-error-code` 尾部元数据表达，`grpc-message` 是翻译后的文案，见 [gRPC](/protocols/grpc)；MCP 见 [MCP](/protocols/mcp)；命令行以退出码加 stderr 上的一行 JSON（`code`、`detail`、`traceId`）表达，见[命令行宿主](/protocols/command-line)。

### 在端点里返回错误

最小 API 端点在 Handle 阶段内执行，把失败写进调用上下文（`httpContext.FindXiHanContext().ValueOrThrow().SetOutcome(error)`），由宿主统一翻译，写法见[端点里使用框架](/web/endpoints#返回错误)。操作不需要这样做：`HandleAsync` 返回的 `Result` 就是调用结果。

### 异常的处理

调用期间未处理的异常由 Observe 阶段捕获，记录日志并转成 `KERNEL_UNEXPECTED_001` 结果，调用方收到 500，看不到异常细节。所以操作里不要用异常表达业务失败：它会被记成一次意外错误，客户端拿不到有意义的错误码。

启动期的异常不转换：`AddXiHan` 与特性 `Configure` 里抛出的 `FrameworkException` / `ArgumentException` 直接让进程退出，消息里带错误码或配置键名，便于在部署日志里定位。

雪花标识生成器是一个特例：`NewId` 只能返回 `long`，没有机器位（`PERSISTENCE_UNAVAILABLE_005`）或时钟回拨超过阈值（`PERSISTENCE_UNAVAILABLE_004`）时只能抛出；`SnowflakeIdFeature` 在 Resilience 阶段把它们转成同码的 `UNAVAILABLE` 结果，调用方收到可重试的 503，见[标识生成](/persistence/identifiers)。

## 进阶与大型项目

- **按域分配错误码**：每个限界上下文一个域（`ORDERS`、`BILLING`），错误码常量集中在一个 `<域>Errors` 静态类里，序号只增不复用；已发布的错误码就是对外契约，客户端会按它写分支。
- **选对 KIND**：KIND 决定重试语义。`CONFLICT`（409）与 `UNAVAILABLE`（503/429）是网关与客户端的重试信号，`VALIDATION`、`NOTFOUND`、`DENIED` 不该重试。需要客户端退避时在详情里给 `retryAfter`（秒）。
- **详情不放敏感数据**：`Details` 的标量会原样进入响应，不要放凭据、个人数据或内部主机名；内部原因放 `Inner`，它只进日志。
- **按 `traceId` 排障**：Problem Details 的 `traceId` 与日志、Span 是同一个，客户端报错时让用户提供它。
- **多语言**：每个消息键在应用支持的每种区域都要有文案，缺了按回退链取默认区域，见[全球化和本地化](/common/localization)。

## 扩展与二次开发

- **自定义错误码与 KIND**：应用自己的域直接可用，不需要登记；领域自定义的 KIND（不在八个标准 KIND 里）用 `new Error(...)` 创建，在 HTTP 上是 500、gRPC 上是 `Internal`，所以对外的失败尽量用标准 KIND。
- **状态码映射**：映射由 KIND 唯一决定，框架不提供替换点。需要不同的状态码时换一个 KIND 合适的错误码。
- **在自己的代码里写同样的响应**：`ProblemResponse.FromError(error, instance, traceId[, detail])` 构造与框架相同的 Problem Details，`ProblemResponse.StatusCodeFor(error)` 给出状态码，`WriteTo(Utf8JsonWriter)` 写出正文。不经内核管道的端点（如 ASP.NET Core 的异常处理端点）需要与框架一致的错误形状时用它们。
- **中间件里结束调用**：管道中间件用 `context.SetOutcome(error)` 以失败结束调用，宿主同样翻译，见[执行管道](/startup/pipeline)。

## 常见问题

### `Error.Details` 里能放什么

模板参数与想随 Problem Details 输出的标量（字符串、数字、布尔、`Guid`、日期时间等）。嵌套对象与集合不输出到 `details`。不要放凭据或个人数据：它会原样进入响应。

### 需要带上内部原因怎么办

用 `Inner`：`Error.Unexpected(code, messageKey, null, inner)` 或 `new Error(code, messageKey, details, inner)`。`Inner` 进日志，不进 Problem Details。

### 客户端应该按什么判断错误

先按 HTTP 状态做大类处理（401 去登录、403 提示无权、429/503 退避重试），再按 `code` 做具体分支。不要解析 `detail`：它随语言变化。

### 为什么 `detail` 是英文

请求没有带 `Accept-Language`，或带的区域应用没有启用、消息键在该区域没有文案，按回退链落到默认区域。确认消息目录已用 `AddMessageCatalog` 注册、语言文件已作为嵌入资源打包。

## 延伸阅读

- [数据校验](/web/validation)：`VALIDATION` 错误的字段级 `errors`
- [端点里使用框架](/web/endpoints)：端点里返回错误
- [全球化和本地化](/common/localization)：消息键、语言文件与区域协商
- 相关包：[Primitives](/packages/primitives)（`Result`、`Error`、`Maybe`、`ErrorCode`、`MessageArguments`）、[Kernel](/packages/kernel)（内核错误码）、[Hosting.AspNetCore](/packages/hosting-aspnetcore)（`ProblemResponse`）
- 外部：[RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457)、[gRPC 状态码](https://grpc.io/docs/guides/status-codes/)
