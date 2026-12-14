来源：https://framework.docs.xihanfun.com/packages/protocols-http

# XiHan.Framework.Protocols.Http

HTTP 协议适配器，提供 `protocols.http@1`：按操作 ID 推导路由（操作可以用 `HttpRoute` 声明自己的，部署配置可以再覆盖），把路由值、JSON 请求体与查询串绑定成操作载荷，在 ASP.NET Core 宿主的内核管道内执行操作，并从同一份契约生成 OpenAPI 3.1 文档。适用于要经 REST 暴露操作契约的应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Protocols.Http` |
| 环层 | Ring 5（协议与插件） |
| 能力 | 提供 `protocols.http@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `HttpProtocolFeature`（清单 ID `xihan.protocols.http`） |
| 配置节 | `XiHan:Protocols:Http` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Hosting.AspNetCore`、`XiHan.Framework.Localization.Abstractions`；共享框架 `Microsoft.AspNetCore.App` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | 清单 Stable；路由与绑定（`Routing.*`、`HttpProtocolOptions`、`HttpErrors`）Stable，OpenAPI（`OpenApi.*`）与 `HttpMessages` Preview |

## 概念

`HttpProtocolFeature` 只登记选项与本包的消息目录；端点由应用在 `UseXiHan()` 之后调用 `MapXiHanOperations()` 映射。每个 `Expose` 含 `Http`、稳定性不是 `Stability.Internal` 的操作对应一个端点，路由按操作 ID 推导：`create` → `POST /{resource}`，`list` → `GET /{resource}`，请求含 `id` 时 `get` / `update` / `delete` 带 `/{id}` 段，其他动词是 `POST …:{verb}` 自定义动词，带嵌套对象的 `get` / `list` / `delete` 改用 POST，声明只读的自定义动词走 GET。是否含 `id`、是否有嵌套对象读源生成的序列化元数据，不用反射。推导规则的完整说明见 [HTTP 路由与载荷](/web/routing#路由推导)。

> 图：Protocols.Http 从操作登记表与配置算出一张路由表，操作端点与 OpenAPI 文档都用它；请求进来后在 UseXiHan 的管道里按阶段绑定、校验、执行

端点元数据带着操作描述、载荷绑定委托（`OperationPayloadBinder`）与响应写出委托（`OperationResponseWriter`）。`UseXiHan()` 把描述放进上下文，Authorize 阶段按契约判定；载荷到 Validate 阶段才读请求体并绑定，再按 Schema 校验，匿名或无权限的调用不会让宿主缓冲请求体。成功时 `create` 返回 201、其余 200：端点只编码响应，由 `UseXiHan()` 在管道结束（Transaction 阶段的派发与提交完成）之后写出，提交失败的调用拿到的是失败；失败由宿主写成 Problem Details。带幂等键的请求重放时端点不执行，`UseXiHan()` 用同一个写出委托写出首次的状态码与正文（[幂等键](/caching/locks#幂等键)）。

端点跟随操作登记表：`MapXiHanOperations()` 映射的是一个随登记表变化的端点集合，插件运行期加载的操作登记之后立即有路由，撤回之后随即没有，返回值上的约定作用于此后出现的端点。映射时已登记的两个操作推导出同一条路由，启动失败；此后登记的一组与已有的或组内的冲突，整组不登记，登记返回 `PROTOCOLS_CONFLICT_002`。

`MapXiHanOpenApi()` 按需从登记表、`Kernel.Generators` 生成的 Schema、权限码注册表、已装配的认证处理器与宿主的普通端点生成 OpenAPI 3.1 并缓存，登记表或分组来源变了即重新生成。文档带 `x-xihan-permission` / `x-xihan-policy` 扩展与权限定义组件，按区域给出操作文案、标签与字段说明，支持分组文档；运行期才有的归属由应用登记的 `IOpenApiGroupSource` 分组。写法见[规范化接口文档](/web/openapi)。

怎么选：

| 需求 | 用什么 |
| --- | --- |
| 操作给浏览器、前端或第三方经 REST 调用 | 本包 |
| 服务之间的高性能调用、流式 | [Protocols.Grpc](./protocols-grpc)，同一份契约 |
| 给 AI 代理当工具 | [Protocols.Mcp](./protocols-mcp)，同一份契约 |
| 普通最小 API 端点（下载、回调） | 不需要本包也能运行；要进 OpenAPI 文档时由本包收录 |
| 调用其他服务的 HTTP 客户端 | 本包不提供，用 `IHttpClientFactory` |

## 快速开始

```bash
dotnet add package XiHan.Framework.Protocols.Http
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Full` 已包含本包，`UseFullProfile()` 会装配 `HttpProtocolFeature`；用 Minimal 或 Standard 组合时自己装配：

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.OpenApi;
using XiHan.Framework.Protocols.Http.Routing;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<HttpProtocolFeature>());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanOperations();   // 操作端点
app.MapXiHanOpenApi();      // GET /openapi.json
```

从写操作到用 curl 调通的完整过程见[操作契约](/web/operations#快速开始)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Protocols:Http:RoutePrefix` | string | 空 | 全部操作路由的前缀，以 `/` 开头、不以 `/` 结尾 |
| `XiHan:Protocols:Http:Routes:<操作 ID>` | string | — | `METHOD /template` 显式覆盖，优先于操作声明的 `HttpRoute` 与推导；方法限 `GET`、`POST`、`PUT`、`PATCH`、`DELETE` |
| `XiHan:Protocols:Http:MaxRequestBodyBytes` | long，大于 0 | 4194304（4 MiB） | 操作端点请求体的上限，超过即 400 `PROTOCOLS_VALIDATION_011`；只管操作端点，应用自己映射的端点照 Kestrel 的限制 |

```json
{
  "XiHan": {
    "Protocols": {
      "Http": {
        "RoutePrefix": "/api",
        "Routes": { "todos.export": "POST /todos:export" }
      }
    }
  }
}
```

OpenAPI 的标题、版本、`servers` 与分组不走配置，由传给 `MapXiHanOpenApi` 的 `OpenApiOptions` 指定，见[规范化接口文档](/web/openapi#文档选项)。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `HttpProtocolFeature` | 特性入口 |
| `HttpProtocolOptions` | `RoutePrefix`、`Routes`、`MaxRequestBodyBytes`；`RouteFor(descriptor)` 给出最终路由（覆盖 → 声明 → 推导，再加前缀）；`FromConfiguration` |
| `Routing.OperationEndpointRouteBuilderExtensions` | `MapXiHanOperations()`，返回这组操作端点的约定构建器（`IEndpointConventionBuilder`），加在上面的约定作用于每个操作端点 |
| `Routing.HttpRouteConvention` | 推导规则：`Derive`、`HasIdentifier`、`HasNestedFields`、`SuccessStatusCode`；常量 `IdentifierProperty` = `id` |
| `Routing.HttpRoute` | 方法与模板；`Parse("POST /todos:export")` |
| `Routing.OperationRequestBinder` | `BindAsync`：路由值、请求体、查询串合并成载荷 |
| `OpenApi.OpenApiEndpointRouteBuilderExtensions` | `MapXiHanOpenApi(options, pattern)`、`GetXiHanOpenApiDocuments(options, pattern)`、`GroupPattern`；常量 `DefaultPattern` = `/openapi.json`、`FullDocumentName` = `all` |
| `OpenApi.OpenApiOptions`、`OpenApi.OpenApiServer`、`OpenApi.OpenApiGroup` | 文档标题、版本、`servers` 与分组 |
| `OpenApi.IOpenApiGroupSource` | 运行期的分组：当前的分组与变更令牌，应用在容器里登记，给插件这类运行期才有的归属分组 |
| `OpenApi.OpenApiDocumentLink` | 一份文档的名字、标题与地址，给文档界面登记 |
| `OpenApi.OpenApiEndpointConventionBuilderExtensions` | `WithXiHanOperationSchema(request, response)`：普通端点声明引用哪个操作的 Schema |
| `OpenApi.OpenApiDocumentSource`、`OpenApi.OpenApiDocumentBuilder` | 不经宿主生成文档：`FromServices(...)` 组装输入，`Build(source)` 生成字节 |
| `HttpErrors` | `PROTOCOLS_CONFLICT_002`、`PROTOCOLS_VALIDATION_010`、`PROTOCOLS_VALIDATION_011`、`PROTOCOLS_VALIDATION_012` |
| `HttpMessages` | 生成器文案的消息键（`protocols.http.openapi_*`） |

## 行为与限制

- `MapXiHanOperations()` 必须在 `UseXiHan()` 之后；端点内取不到调用上下文或载荷来源时抛出 `FrameworkException`（`KERNEL_HOSTING_004`）。
- 没有 `http` 节点角色的节点上 `MapXiHanOperations()` 与 `MapXiHanOpenApi()` 返回不含端点的路由组，路由的整组核对照样挂上，见[生命周期与健康](/startup/lifecycle#按节点角色启动)。
- 只有 `POST`、`PUT`、`PATCH` 读请求体，请求体必须是 JSON 对象；路由值优先于请求体，请求体优先于查询串。
- OpenAPI 文档端点绕过内核管道、不鉴权；文档按 `(分组, 区域)` 各缓存一份，装配了本地化时按 `Accept-Language` 协商区域。
- 普通端点的 JSON 类型只引用已登记操作的 Schema，不做第二套推导。
- 路由推导与载荷绑定的规则（实例级与集合级、嵌套对象改用 POST、只读的自定义动词走 GET、路由值与查询串按属性类型写成 JSON）见 [HTTP 路由与载荷](/web/routing)。是否含 `id`、是否有嵌套对象看请求的序列化元数据，没有类型化元数据的插件代理看请求 Schema 的 `properties`。
- 响应：端点在 Handle 阶段编码响应，`UseXiHan()` 在管道成功结束之后用挂在端点元数据上的 `OperationResponseWriter` 写出；幂等回放时端点不执行，同样由它写出首次的状态码与正文；失败写成 RFC 9457 Problem Details，见 [ASP.NET Core 宿主](/web/hosting#problem-details)。授权在 Authorize 阶段按契约的权限或策略判定（描述经端点元数据进入上下文）。
- OpenAPI：文档的输入、认证方案、权限扩展、按区域的文案与分组、普通端点的收录规则与不经宿主的导出入口，都在[规范化接口文档](/web/openapi)里。

| 情形 | 何时 | 错误码 |
| --- | --- | --- |
| 两个操作得到同一条路由，或两条路由只差参数名、大小写 | `MapXiHanOperations()` | `PROTOCOLS_CONFLICT_002` |
| 普通端点与操作共用一条路由 | 第一次请求文档 | `PROTOCOLS_CONFLICT_002` |
| 普通端点的 JSON 类型引用不到操作的 Schema | 第一次请求文档 | `PROTOCOLS_VALIDATION_010` |
| 请求体超过 `MaxRequestBodyBytes` | 绑定 | `PROTOCOLS_VALIDATION_011`（400） |
| 有请求体而 `Content-Type` 不是 JSON 类型 | 绑定 | `PROTOCOLS_VALIDATION_012`（400） |
| 请求体不是 JSON 对象 | 绑定 | `KERNEL_VALIDATION_001`（400） |
| 前缀、路由文本或操作 ID 不合法 | 读取配置 | `ArgumentException` |
| 操作声明的 `HttpRoute` 模板解析不了（如花括号不配对） | `MapXiHanOperations()` | `ArgumentException` |

## 进阶与大型项目

- **统一前缀**：用 `RoutePrefix`（如 `/api`）给全部操作加前缀，探针、OpenAPI 与普通端点不受影响；网关剥前缀时改用 `UsePathBase`，两种做法的取舍见 [HTTP 路由与载荷](/web/routing#网关后部署)。
- **不用推导的路由要少**：`HttpRoute` 与 `Routes` 都让路由与操作 ID 脱钩，客户端生成器与文档里的路径都会跟着变；只在推导结果冲突、地址是对外契约或必须保留既有地址时使用。写得进代码的用 `HttpRoute`，`Routes` 留给部署时的差异。
- **请求体上限**：`MaxRequestBodyBytes` 管操作端点，Kestrel 的 `MaxRequestBodySize` 管全部端点；上传大文件走对象存储的预签名地址，不经操作端点。
- **插件**：插件运行期登记的操作立即有路由、撤回即消失；同一组里有路由冲突时整组不登记，插件的运维要看登记结果里的 `PROTOCOLS_CONFLICT_002`。
- **文档纳入评审**：用 `OpenApiDocumentSource` + `OpenApiDocumentBuilder` 在 CI 里导出文档比对，见[规范化接口文档](/web/openapi#不经宿主导出文档)。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `[Operation(HttpRoute = …)]` | 操作声明自己的路由 |
| `XiHan:Protocols:Http:Routes` | 不改代码换掉某个操作的路由 |
| `MapXiHanOperations()` 的返回值 | 给全部操作端点加约定（如 `RequireHost`、限流、CORS 策略） |
| `IOpenApiGroupSource` | 运行期的文档分组 |
| `WithXiHanOperationSchema` | 普通端点引用操作的 Schema 进文档 |
| `HttpRouteConvention`、`OperationRequestBinder` | 自己写网关或客户端生成工具时复用推导与绑定规则 |
| `IOperationResponseFilter` | 所有协议共用的响应过滤，见[操作契约](/web/operations#扩展与二次开发) |

本包不提供「改写推导规则」的钩子：路由规则是跨语言的约定，各语言 SDK 与网关按同一条规则推导。

## 常见问题

### 启动时报 `PROTOCOLS_CONFLICT_002`

两个操作推导出了同一条路由。典型情况：没有 `id` 的 `things.get` 与 `things.list` 都推导为 `GET /things`。给其中一个换路由即可：

```json
{
  "XiHan": {
    "Protocols": {
      "Http": {
        "Routes": { "things.get": "GET /things:current" }
      }
    }
  }
}
```

### 请求体超了上限，为什么是 400 而不是 413

超限按调用的失败结果处理，写成带错误码 `PROTOCOLS_VALIDATION_011` 的 Problem Details，客户端与其他绑定失败用同一套解析；服务器在读到一半报 413 时也按超过处理。见 [HTTP 路由与载荷](/web/routing#绑定失败)。

### 操作在 OpenAPI 里有，调用却是 404

多半是请求路径少了 `RoutePrefix`，或者当前节点没有 `http` 角色。文档的 `paths` 已经包含前缀，照文档里的路径调用即可。

## 延伸阅读

- 使用指南：[HTTP 路由与载荷](/web/routing)、[操作契约](/web/operations)、[ASP.NET Core 宿主](/web/hosting)、[规范化接口文档](/web/openapi)
- 相关包：[Hosting.AspNetCore](./hosting-aspnetcore)、[Kernel.Generators](./kernel-generators)、[Protocols.Grpc](./protocols-grpc)、[Protocols.Mcp](./protocols-mcp)、[Protocols.CloudEvents](./protocols-cloudevents)
- 概念：[HTTP](/concepts/http)、[REST 与 OpenAPI](/concepts/rest-openapi)、[动态 API](/concepts/dynamic-api)
- 规范：`spec/protocol/http.md`《HTTP 载体》、`spec/conventions/operation-ids.md`《操作 ID》、RFC-0011《操作契约与 XGI》
