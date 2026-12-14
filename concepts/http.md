来源：https://framework.docs.xihanfun.com/concepts/http

# HTTP

这一页讲 HTTP 本身：一次请求与响应由什么组成，方法、状态码与头各表达什么，内容协商、幂等与安全方法是什么意思，以及失败时用 Problem Details（RFC 9457）表达错误的标准写法。最后讲框架怎样把操作映射成 HTTP 方法、路由与状态码。读完你能看懂任何一条 HTTP 交互，并预判框架里的一个操作在 HTTP 上长什么样。

## 概念

HTTP（超文本传输协议）是客户端与服务器之间一问一答的应用层协议：客户端发一条**请求**，服务器回一条**响应**，每一对请求与响应彼此独立，服务器默认不记得上一次请求（无状态）。浏览器打开网页、手机 App 调后端接口、服务之间互相调用，绝大多数都走 HTTP。

### 请求与响应

一条请求由四部分组成：方法、目标（路径加查询串）、头、可选的正文。一条响应由状态码、头、可选的正文组成。下面是一次下单的交互，`>` 开头是请求，`<` 开头是响应：

```http
> POST /orders HTTP/1.1
> Host: api.example.com
> Authorization: Bearer eyJhbGciOi...
> Content-Type: application/json
> Accept-Language: zh-CN
>
> {"name":"widget","amount":3}

< HTTP/1.1 201 Created
< Content-Type: application/json; charset=utf-8
<
< {"id":"0f8fad5b-d9cb-469f-a165-70867728950e","name":"widget","amount":3}
```

HTTP 有几个版本。HTTP/1.1 是文本格式，一个连接同一时间只处理一个请求；HTTP/2 改成二进制分帧，一个连接上可以同时跑多个请求（多路复用），还压缩头部，gRPC 就建在它上面；HTTP/3 把传输层换成基于 UDP 的 QUIC，弱网下更稳。三个版本的方法、状态码、头的语义完全相同，应用层面不用区分。

### 方法

方法说明「想对目标做什么」。

> 图：常用 HTTP 方法的语义，以及框架从操作 ID 推导路由时把哪些动词映射到哪个方法

### 安全与幂等

两个性质决定了客户端、代理与网关能怎样对待一个请求：

- **安全**：请求不改变服务器上的状态，只是读。GET、HEAD、OPTIONS 是安全的。爬虫、预取、缓存可以放心地发安全请求。
- **幂等**：同一个请求发一次和发多次，服务器最终的状态一样。安全方法都是幂等的，PUT（整体替换）与 DELETE（删除）也是。POST 不是：重复提交一次下单就多一张订单。

幂等之所以重要，是因为网络会出错。客户端发出请求后超时了，它不知道服务器到底处理了没有；如果请求是幂等的，直接重试即可，如果不是，重试可能造成重复扣款、重复下单。对 POST 这类非幂等请求，常见做法是让客户端带一个**幂等键**：服务器记住每个键第一次处理的结果，同一个键再来时直接返回那次的结果，跳过执行。

### 状态码

状态码是三位数字，第一位表示类别：

| 类别 | 含义 | 常见的码 |
| --- | --- | --- |
| 1xx | 信息，请求还在处理 | 101（切换协议，WebSocket 握手） |
| 2xx | 成功 | 200（成功）、201（已创建）、202（已接受，异步处理）、204（成功且没有正文） |
| 3xx | 重定向 | 301、302、304（未修改，用缓存） |
| 4xx | 客户端的问题，改请求才可能成功 | 400（请求不合法）、401（未认证）、403（已认证但无权限）、404（不存在）、409（冲突）、429（请求太频繁） |
| 5xx | 服务器的问题，客户端可以稍后重试 | 500（内部错误）、503（暂时不可用）、504（网关或上游超时） |

客户端、网关与监控都按类别做决策：4xx 不该自动重试，5xx 与 429 可以按 `Retry-After` 退避重试；网关按 503 把实例摘出负载均衡，监控把 5xx 计入故障率。所以状态码要如实反映失败的性质，不能一律返回 200 再在正文里写错误。

### 头

头是「名字: 值」的键值对，携带正文以外的一切元数据。常用的几类：

| 用途 | 请求头 | 响应头 |
| --- | --- | --- |
| 正文的格式 | `Content-Type`（我发的是什么） | `Content-Type`（我回的是什么） |
| 内容协商 | `Accept`、`Accept-Language`、`Accept-Encoding` | `Content-Language`、`Vary` |
| 身份 | `Authorization` | `WWW-Authenticate`（401 时告诉客户端怎样认证） |
| 缓存 | `If-None-Match`、`If-Modified-Since` | `Cache-Control`、`ETag`、`Last-Modified` |
| 重试与限流 | — | `Retry-After` |
| 链路追踪 | `traceparent`、`baggage`（W3C 标准） | — |

### 内容协商

同一个资源可能有多种表示：JSON 或 XML，中文或英文，压缩或不压缩。客户端在 `Accept`、`Accept-Language`、`Accept-Encoding` 里列出自己能接受的选项（可以带 `q` 权重），服务器从中挑一个，并在 `Content-Type`、`Content-Language`、`Content-Encoding` 里说明挑了哪个。挑不出时可以回 406。现代 API 的数据格式基本统一成 JSON，内容协商主要用在语言与压缩上。

### Problem Details

失败时正文该长什么样，过去每个团队各写一套：`{"code":1001,"msg":"..."}`、`{"error":{"message":"..."}}`，客户端要为每个服务单独适配。RFC 9457（Problem Details for HTTP APIs）定义了统一的错误正文，媒体类型是 `application/problem+json`：

| 成员 | 含义 |
| --- | --- |
| `type` | 标识问题类型的 URI，同一类错误用同一个值 |
| `title` | 问题类型的简短说明 |
| `status` | HTTP 状态码 |
| `detail` | 这一次出错的具体说明，给人看 |
| `instance` | 出错的这一次请求的标识，常用请求路径 |

标准允许加扩展成员，例如机器可读的错误码、追踪 ID、字段级的校验错误。客户端只要认识这一种形状，就能处理所有服务的错误。

## 优缺点与适用场景

| 优势 | 局限 |
| --- | --- |
| 几乎所有语言、平台、网关、代理、防火墙都支持，调试工具（浏览器、curl）随手可得 | 文本与 JSON 比二进制编码体积大、解析慢 |
| 语义标准化：方法、状态码、缓存与认证的含义各方一致 | 一问一答的模型，服务器主动推送要另用 WebSocket、SSE |
| 无状态，易于水平扩展与负载均衡 | 每次请求都要带上身份等上下文 |

HTTP 加 JSON 是面向浏览器、移动端与第三方开放接口的首选。服务之间的高频内部调用对性能与强类型要求更高时，可以考虑 [gRPC](/concepts/grpc)；服务器要主动推送时看[实时通信](/web/realtime)。

## 怎么取舍

设计 HTTP 接口时最常纠结的几件事，建议如下：

- **用状态码还是「200 加业务码」**：用状态码，失败正文用 Problem Details，业务细分写进扩展成员里的错误码。这样网关、监控、重试库都能正确工作。
- **401 还是 403**：没带凭据或凭据无效（过期、签名不对）是 401，带 `WWW-Authenticate` 告诉客户端去重新登录或刷新令牌；身份没问题但没有权限是 403。混用会让客户端在没权限时反复刷新令牌。
- **429 还是 503**：调用方自己用超了额度是 429；服务端暂时扛不住（过载、熔断、依赖不可用）是 503。两者都可以带 `Retry-After`。
- **POST 要不要防重**：会产生副作用、客户端可能重试的 POST（下单、支付），都应该支持幂等键。

## 本框架怎么落地

框架的业务入口是与协议无关的**操作**（`[Operation]` 加 `IOperation<TRequest, TResponse>`，见[操作契约](/web/operations)）。HTTP 上的方法、路由、状态码、头与错误正文都由 `Hosting.AspNetCore`（宿主）与 `Protocols.Http`（协议适配器）按固定规则翻译，业务代码里不出现 HTTP。

> 图：一次 HTTP 调用：宿主把请求头翻译成调用上下文，管道先认证授权、再读请求体校验，操作只处理业务；成功写 201 与 JSON，失败写 Problem Details

### 方法与路由

`MapXiHanOperations()` 按操作 ID `<资源>.<动词>` 与请求的形状推导方法和路由（`HttpRouteConvention.Derive`）：

| 操作 | 请求 | 推导结果 |
| --- | --- | --- |
| `orders.create` | 任意 | `POST /orders` |
| `orders.list` | 只有标量字段 | `GET /orders` |
| `orders.get` | 有 `id` | `GET /orders/{id}` |
| `orders.update` | 有 `id` | `PUT /orders/{id}` |
| `orders.delete` | 有 `id` | `DELETE /orders/{id}` |
| `orders.cancel` | 有 `id` | `POST /orders/{id}:cancel` |
| `orders.list` | 带嵌套对象（如分页对象） | `POST /orders:list` |

GET 与 DELETE 不读请求体，所以请求带嵌套对象时改用 POST；自定义动词声明了只读（`ReadOnly = true`）且只有标量字段时用 GET。推导规则的全貌、操作上声明的 `HttpRoute`、路由覆盖 `XiHan:Protocols:Http:Routes:<操作 ID>` 与统一前缀 `RoutePrefix` 见 [HTTP 路由与载荷](/web/routing)。PATCH 不在推导结果里，需要时写进 `HttpRoute` 或路由覆盖。

### 状态码

成功时 `create` 返回 201，其余动词返回 200（`HttpRouteConvention.SuccessStatusCode`），正文是响应类型的 JSON。失败时状态码由错误码的 KIND 段决定（`ProblemResponse.StatusCodeFor`）：

| KIND | 状态码 |
| --- | --- |
| `VALIDATION` | 400 |
| `NOTFOUND` | 404 |
| `CONFLICT` | 409 |
| `DENIED` | 403；未认证 `SECURITY_DENIED_001`、凭据无效 `SECURITY_DENIED_003` 与需要二次验证 `SECURITY_DENIED_007` 为 401 |
| `UNAVAILABLE` | 503；限流 `KERNEL_UNAVAILABLE_002` 为 429 |
| `TIMEOUT` | 504 |
| `CANCELLED` | 408 |
| `UNEXPECTED` 与其他 | 500 |

应用自定义的错误码（如 `SHOP_NOTFOUND_001`）只要 KIND 段合规，就自动得到正确的状态码。错误码的文法与 `Error` 的写法见[结果与错误处理](/web/errors)。

### 头与调用上下文

宿主把请求头翻译成内核的调用上下文，业务代码从上下文读，不碰 `HttpContext`：

| 请求头 | 进入上下文的什么 |
| --- | --- |
| `traceparent` | 追踪标识（W3C Trace Context） |
| `baggage` | 已登记的键：关联 ID `xihan.correlation`、幂等键 `xihan.idempotency-key`、区域 `xihan.locale` |
| `xihan-deadline`，没有时 `grpc-timeout` | 截止时间 |
| `Accept-Language` | 协商出的区域，写进 Baggage `xihan.locale` |
| `Authorization` | 凭据，由 Authenticate 阶段解释 |

响应方向，宿主在 401 时写 `WWW-Authenticate` 质询，在 429 与 503 且错误带 `retryAfter` 时写 `Retry-After`，在翻译了错误文案时写 `Content-Language`。完整的映射规则见 [ASP.NET Core 宿主](/web/hosting#请求如何变成调用上下文)。

### 内容协商

- **请求**：操作的请求体只收 JSON。`POST`、`PUT`、`PATCH` 带请求体时，`Content-Type` 必须是 `application/json` 或以 `+json` 结尾，否则 400 `PROTOCOLS_VALIDATION_012`。表单与 `text/plain` 是浏览器跨站也能直接发出的「简单请求」，只收 JSON 就挡住了这条跨站调用的路。要接收表单回调用 [Webhook](/concepts/cloudevents-webhooks)。
- **响应**：操作的成功正文只有 JSON 一种表示，不按 `Accept` 切换格式。
- **语言**：按 `Accept-Language` 与启用的区域协商，Problem Details 的 `detail` 翻译成协商出的语言，`Content-Language` 标出实际命中的区域，错误码不随语言变化，见[全球化和本地化](/common/localization)。

### 幂等

按推导规则，`update` 用 PUT、`delete` 用 DELETE，方法本身的幂等语义与操作一致。`create` 与自定义动词用 POST，要防重时客户端在 `baggage` 头里带幂等键：

```http
POST /orders HTTP/1.1
Content-Type: application/json
baggage: xihan.idempotency-key=7d3f9c2e-order-42

{"name":"widget","amount":3}
```

管道的 Idempotency 阶段按「租户、主体、幂等键」去重：首次调用照常执行并记下结果，处理中的重复调用被拒绝，处理完之后的重复调用直接回放首次的结果、不执行操作。机制与配置见[分布式锁与幂等](/caching/locks#幂等键)。

### Problem Details

失败一律写成 `application/problem+json`。标准成员之外，框架加了四个扩展成员：`code`（错误码，客户端只依赖它）、`traceId`（追踪 ID，排障用）、`errors`（校验错误的字段级明细）、`details`（错误里的标量参数）。

```json
{
  "type": "urn:xihan:error:SECURITY_DENIED_004",
  "title": "DENIED",
  "status": 403,
  "detail": "缺少权限 'orders.write'。",
  "instance": "/orders",
  "code": "SECURITY_DENIED_004",
  "traceId": "0af7651916cd43dd8448eb211c80319c",
  "details": { "permission": "orders.write" }
}
```

`type` 是 `urn:xihan:error:<错误码>`，`title` 是错误码的 KIND 段。框架没有统一的成功响应信封：成功直接返回响应对象，失败返回 Problem Details，客户端按状态码分支即可。各成员的细节见 [ASP.NET Core 宿主](/web/hosting#problem-details)。

## 常见问题

### 为什么校验失败是 400，不是 422

错误码的 KIND 只有一个 `VALIDATION`，统一映射到 400。客户端要区分「格式不对」与「业务规则不满足」，看 `code` 与 `errors`，不看 400 与 422 的差别。

### 能不能所有接口都返回 200，在正文里放错误码

框架不支持这种写法，状态码总按 KIND 映射。原因见上文「怎么取舍」：网关、监控、重试库与 OpenAPI 客户端生成器都依赖状态码。

### 想要 PATCH 做部分更新

把方法写进路由覆盖，如 `"orders.rename": "PATCH /orders/{id}"`。载荷仍是路由值、请求体与查询串合并成的 JSON 对象，「只改传了的字段」的语义由操作自己实现。

## 延伸阅读

- 站内：[HTTP 路由与载荷](/web/routing)、[结果与错误处理](/web/errors)、[ASP.NET Core 宿主](/web/hosting)、[分布式锁与幂等](/caching/locks)
- 相关概念：[REST 与 OpenAPI](/concepts/rest-openapi)、[gRPC](/concepts/grpc)、[动态 API](/concepts/dynamic-api)
- [HTTP 概述](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Guides/Overview)、[HTTP 请求方法](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Reference/Methods)、[HTTP 响应状态码](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Reference/Status)、[HTTP 标头](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Reference/Headers)、[内容协商](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Guides/Content_negotiation)
- [幂等（MDN 术语）](https://developer.mozilla.org/zh-CN/docs/Glossary/Idempotent)、[安全方法（MDN 术语）](https://developer.mozilla.org/zh-CN/docs/Glossary/Safe/HTTP)
- [RFC 9110：HTTP 语义](https://www.rfc-editor.org/rfc/rfc9110.html)、[RFC 9457：HTTP API 的 Problem Details](https://www.rfc-editor.org/rfc/rfc9457.html)、[RFC 6585：429 等补充状态码](https://www.rfc-editor.org/rfc/rfc6585.html)
- [维基百科：超文本传输协议](https://zh.wikipedia.org/wiki/超文本传输协议)
