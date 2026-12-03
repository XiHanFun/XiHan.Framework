来源：https://framework.docs.xihanfun.com/concepts/rest-openapi

# REST 与 OpenAPI

这一页讲 REST 这种架构风格的约束、怎样以资源为中心给接口建模、OpenAPI 与 JSON Schema 各描述什么，以及设计优先与代码优先两条路线的取舍。最后讲框架怎样从操作契约推导资源路由、生成 OpenAPI 3.1 文档，以及这种做法放弃了什么。读完你能判断一个接口设计得是否「像 REST」，也知道框架生成的接口文档从哪里来、能拿来做什么。

前置知识：[HTTP](/concepts/http)。

## 概念

### REST 是什么

REST（表现层状态转换）是 Roy Fielding 在 2000 年的博士论文里总结的一种架构风格，用来解释 Web 为什么能扩展到全球规模。它不是协议，也不是标准，而是一组约束：系统满足这些约束，就能获得相应的好处。

| 约束 | 意思 | 带来的好处 |
| --- | --- | --- |
| 客户端与服务器分离 | 界面与数据存储各自演进 | 前端、后端可以独立开发与部署 |
| 无状态 | 每个请求自带处理它所需的全部信息，服务器不保存会话 | 任意一台实例都能处理任意请求，便于水平扩展 |
| 可缓存 | 响应声明自己能不能缓存、缓存多久 | 减少重复请求，降低延迟与负载 |
| 统一接口 | 用一套通用的方式操作一切资源 | 客户端、代理、网关不必了解具体业务 |
| 分层系统 | 客户端不知道自己连的是服务器本身还是中间的代理、网关 | 可以随时插入负载均衡、缓存、安全网关 |
| 按需代码（可选） | 服务器可以下发脚本让客户端执行 | 扩展客户端能力，浏览器里的 JavaScript 就是例子 |

「统一接口」是 REST 与其他风格区别最大的一条，它又包括四点：用 URI 标识资源；客户端通过资源的**表示**（如一段 JSON）来读取与修改资源；每条消息自描述（方法、媒体类型、状态码说清了一切）；以及**超媒体作为应用状态的引擎**（HATEOAS），即响应里带着「下一步能做什么」的链接，客户端顺着链接走，不必事先写死 URL。

现实中大多数被称为「REST API」的接口只做到了前三点：以资源为中心、用好 HTTP 方法与状态码、正文用 JSON，响应里不带超媒体链接，客户端按文档拼 URL。这种务实的做法已经足以获得 REST 的大部分好处，也是本页后文讨论的对象。

### 资源建模

以资源为中心建模，就是先找出系统里的**名词**（订单、用户、商品），把它们作为路径；再用统一的 HTTP 方法表达对它们的**动作**，而不是把动作写进路径（`/getOrder`、`/createOrder`）。

> 图：以资源为中心建模：名词是路径，统一的方法表达动作，增删改查之外的业务动作写成冒号后缀的自定义动作；每行下方是框架里对应的操作 ID

几条常见约定：

- **集合与实例**：集合用复数名词（`/orders`），实例在集合下加标识（`/orders/{id}`）。
- **子资源**：从属关系明确时可以嵌套（`/orders/{id}/items`），一般不超过两层，太深就把子资源提升为顶层资源，用查询参数过滤。
- **过滤、排序与分页**：放在查询串里（`?status=paid&page=2`），它们描述「要集合的哪一部分」，不是新资源。
- **自定义动作**：取消订单、审批、导入这类增删改查表达不了的业务动作，与其硬塞进 `PUT`（把状态改成「已取消」），不如明确写成动作。Google 的 API 设计指南用冒号后缀表示自定义方法，如 `POST /orders/{id}:cancel`，冒号是 URI 路径里的合法字符。

### OpenAPI

OpenAPI 规范是描述 HTTP API 的标准格式，用一份 JSON 或 YAML 文档写清一个服务有哪些路径、每个路径支持哪些方法、参数与请求体长什么样、可能返回哪些状态码与响应、用什么方式认证。它的前身是 Swagger 规范，现在由 Linux 基金会下的 OpenAPI Initiative 维护。

一份 OpenAPI 文档的主要部分：

| 部分 | 内容 |
| --- | --- |
| `openapi` | 规范版本，如 `3.1.0` |
| `info` | 标题、说明、接口自己的版本 |
| `servers` | 服务地址 |
| `paths` | 每个路径与方法：`operationId`、参数、请求体、各状态码的响应 |
| `components` | 可复用的 Schema、响应、参数、认证方案 |
| `security` | 默认的认证要求 |

文档是机器可读的，围绕它形成了一整套工具：交互式文档查看器（可以在页面上直接试调接口）、各语言的客户端代码生成器、模拟服务器、契约测试与接口兼容性检查。前后端只要约定这一份文档，就能各自开发。

### JSON Schema

OpenAPI 用 JSON Schema 描述请求与响应的数据结构。JSON Schema 本身也是一份 JSON，声明一段数据应该是什么类型、有哪些属性、哪些必填、取值范围与格式：

```json
{
  "type": "object",
  "properties": {
    "name": { "type": "string", "minLength": 1 },
    "amount": { "type": "integer", "minimum": 1 }
  },
  "required": ["name", "amount"]
}
```

同一份 Schema 既是文档（告诉调用方该发什么），也能直接用来校验数据。OpenAPI 3.0 用的是 JSON Schema 的一个改动过的子集，两边的写法有出入；OpenAPI 3.1 与 JSON Schema draft 2020-12 完全兼容，同一份 Schema 可以原样在 API 文档、校验器与其他工具之间共用。

### 设计优先与代码优先

产出 OpenAPI 文档有两条路线：

| | 设计优先 | 代码优先 |
| --- | --- | --- |
| 顺序 | 先手写 OpenAPI 文档并评审，再按文档生成或编写服务端代码 | 先写代码，由代码生成文档 |
| 真源 | 文档 | 代码 |
| 好处 | 接口在写代码前就能评审，前后端可以完全并行；适合对外开放、多团队协作的 API | 文档与实现天然一致，不用维护两份；改代码即改文档，开发快 |
| 代价 | 文档与代码要靠生成或测试保持一致，否则会漂移；手写 YAML 繁琐 | 接口设计要在代码里完成，评审只能看生成出来的文档或代码差异 |

## 优缺点与适用场景

REST 风格加 OpenAPI 文档的组合：

| 优势 | 局限 |
| --- | --- |
| 建立在 HTTP 语义上，网关、缓存、监控、浏览器都能理解 | 资源模型表达不了所有业务，复杂动作要靠自定义动作补充 |
| 资源化的 URL 直观、可预测，易于学习 | 一个页面要的数据可能分散在多个资源里，需要多次请求 |
| OpenAPI 文档机器可读，客户端代码、文档站、测试都能从中生成 | 文本 JSON 的性能不如二进制协议；没有原生的流式调用 |
| 生态最大，几乎所有语言都有成熟工具 | 「REST」的边界模糊，团队之间对约定的理解常有分歧 |

面向浏览器、移动端与第三方开放平台的接口，REST 加 OpenAPI 几乎总是默认选择。服务之间高频、强类型的内部调用可以考虑 [gRPC](/concepts/grpc)；给 AI 模型调用的接口看 [MCP](/concepts/mcp)；需要事件推送的场景看 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)。

## 怎么取舍

- **资源还是动作**：能自然表达成「对某个资源的增删改查」的，用标准方法；业务动作（取消、审批、重试、导入）写成自定义动作，比把它伪装成「更新某个状态字段」更清楚，也更容易单独授权与审计。
- **PUT 还是 PATCH**：PUT 是整体替换，客户端要发完整的表示，语义简单、天然幂等；PATCH 是部分修改，省流量但要约定补丁格式与「没传的字段」怎么处理。字段不多时 PUT 更省心。
- **要不要做超媒体**：对外的通用平台、客户端需要在运行时发现能力时才值得做；内部前后端分离的应用，由 OpenAPI 文档承担「发现」的职责更实际。
- **设计优先还是代码优先**：对外开放、合作方多、接口评审先于实现的，选设计优先；内部应用、前后端同一团队、迭代快的，选代码优先，并把生成的文档纳入代码评审，弥补「看不到设计」的缺点。
- **接口怎么演进**：优先做加法（加可选字段、加新操作），不改已有字段的含义；要淘汰的接口先在文档里标弃用，给调用方留出调整的时间，再删除。

## 本框架怎么落地

框架走**代码优先**，真源是 C# 写的操作契约（见[操作契约](/web/operations)）。资源路由、JSON Schema 与 OpenAPI 文档都从契约推出，不需要另外维护。

### 资源与路由

操作 ID 的形式是 `<资源>.<动词>`，资源段就是 REST 里的资源名，动词决定 HTTP 方法与路径：标准动词 `create`、`get`、`list`、`update`、`delete` 落在集合与实例上，其他动词落成冒号后缀的自定义动作。请求类型有 `id` 属性时路径带 `/{id}`，作用在实例上；没有时作用在集合上。推导规则的全文、路由覆盖与统一前缀见 [HTTP 路由与载荷](/web/routing)，与 HTTP 方法、状态码的对应见 [HTTP](/concepts/http#方法与路由)。

### 从契约到 Schema 与 OpenAPI

> 图：框架走代码优先：C# 契约在编译期生成 JSON Schema，OpenAPI 文档、gRPC 的 .proto、MCP 的 tool 描述与运行期校验都读这同一份 Schema

`Kernel.Generators` 是一个源生成器，在编译期为每个操作的请求与响应类型生成 JSON Schema（draft 2020-12），并把类型与属性的 XML 文档注释写进 Schema 的 `description`。运行时 `MapXiHanOpenApi()`（命名空间 `XiHan.Framework.Protocols.Http.OpenApi`，包 `Protocols.Http`）把这些 Schema 组装成 OpenAPI 3.1 文档，缺省发布在 `GET /openapi.json`：

```csharp
using XiHan.Framework.Protocols.Http.OpenApi;

app.MapXiHanOperations();
app.MapXiHanOpenApi(new OpenApiOptions { Title = "Orders API", Version = "v1" });
```

文档里各部分与契约的对应：

| 文档内容 | 来自 |
| --- | --- |
| `paths` 与方法 | 与 `MapXiHanOperations()` 同一条路由推导规则 |
| `operationId` | 操作 ID，如 `orders.create` |
| `tags` | 资源段，如 `orders` |
| 参数与请求体 | 请求 Schema：路径模板里的 `{id}` 是路径参数，GET 与 DELETE 的其余属性是查询参数，POST、PUT、PATCH 的请求 Schema 整体是请求体 |
| 成功响应 | 响应 Schema；`create` 是 201，其余是 200 |
| `default` 响应 | `application/problem+json`，即[失败时的 Problem Details](/concepts/http#problem-details) |
| `deprecated` | 契约的稳定性是 `Stability.Deprecated` 时写 `true` |
| `x-xihan-permission`、`x-xihan-policy` | 契约上的权限码与策略名，前端据此隐藏无权的入口 |
| `securitySchemes` | 装配了 Bearer 方案的认证 Provider 时发布 `bearer` |
| `summary`、`description` | 消息目录里的 `<操作 ID>.title` 与 `.description`，按 `Accept-Language` 翻译 |

同一份 Schema 还生成 gRPC 的 `.proto`（`MapXiHanProto()`）与 MCP tool 的 `inputSchema`，管道的 Validate 阶段也按它校验请求，所以四处的字段定义不会互相矛盾。文档的分组、查看器接入与文案键见[规范化接口文档（OpenAPI）](/web/openapi)。

### 把文档纳入代码评审

代码优先的缺点是「设计」藏在代码里。框架提供不启动 HTTP 服务也能生成同一份文档的入口：`OpenApiDocumentSource.FromServices(...)` 组装输入，`OpenApiDocumentBuilder.Build(...)` 输出与 `/openapi.json` 逐字节相同的内容。把导出的文件提交进仓库，在 CI 里与新生成的比对，接口的每一处变化都会出现在代码评审的差异里，评审者看到的就是调用方将看到的契约。写法见[不经宿主导出文档](/web/openapi#不经宿主导出文档)。

### 这种做法放弃了什么

- **不支持设计优先**：框架不从 OpenAPI 文档生成操作，文档只能由契约生成。设计优先的团队可以先评审契约代码与它导出的文档。
- **不做超媒体**：响应里不带「下一步」链接，客户端按文档拼路径。
- **路由由规则推出**：路径风格统一、可预测，代价是不能随意起路径名；确有需要时用路由覆盖，见[覆盖与前缀](/web/routing#覆盖与前缀)。
- **不写 HTTP 缓存头**：操作的响应不带 `ETag` 与 `Cache-Control`。确实需要 HTTP 缓存的只读资源，可以写成[普通端点](/web/endpoints)自行设置。

## 常见问题

### 为什么路径里有冒号，如 `/orders/{id}:cancel`

这是 Google API 设计指南的自定义方法写法：冒号把资源路径与动作分开，避免动作名被误认为子资源（`/orders/{id}/cancel` 看起来像是订单下面有一个叫 cancel 的资源）。冒号是 URI 路径里的合法字符，浏览器、代理与 OpenAPI 工具都能正常处理。不喜欢这种风格时，用路由覆盖改成别的路径。

### 前端怎样根据文档拿到类型定义

用任意一款 OpenAPI 客户端代码生成器读 `/openapi.json`（或 CI 里导出的文件），生成带类型的请求函数与数据类型。文档里的 Schema 与实际绑定用的是同一份序列化元数据，属性名大小写与可空性都对得上。

### 文档地址能直接对外公开吗

文档端点不经内核管道、不鉴权。要限制访问，用 ASP.NET Core 的授权保护它，或只在开发环境映射，见[文档端点不鉴权，怎样限制访问](/web/openapi#文档端点不鉴权-怎样限制访问)。

## 延伸阅读

- 站内：[操作契约](/web/operations)、[HTTP 路由与载荷](/web/routing)、[规范化接口文档（OpenAPI）](/web/openapi)、[数据校验](/web/validation)
- 相关概念：[HTTP](/concepts/http)、[动态 API](/concepts/dynamic-api)、[gRPC](/concepts/grpc)
- [REST（MDN 术语）](https://developer.mozilla.org/zh-CN/docs/Glossary/REST)、[Web API 设计最佳做法（Azure 架构中心）](https://learn.microsoft.com/zh-cn/azure/architecture/best-practices/api-design)
- [OpenAPI 规范 3.1.0](https://spec.openapis.org/oas/v3.1.0.html)、[什么是 OpenAPI](https://www.openapis.org/what-is-openapi)、[ASP.NET Core 中的 OpenAPI 支持](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/openapi/overview)
- [JSON Schema draft 2020-12](https://json-schema.org/draft/2020-12)、[理解 JSON Schema](https://json-schema.org/understanding-json-schema/reference)
- [维基百科：表现层状态转换](https://zh.wikipedia.org/wiki/表现层状态转换)
