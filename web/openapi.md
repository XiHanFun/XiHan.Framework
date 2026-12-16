来源：https://framework.docs.xihanfun.com/web/openapi

# 规范化接口文档（OpenAPI）

这页讲怎样从操作契约发布 OpenAPI 文档：`MapXiHanOpenApi()` 从哪些输入生成文档、文档里的权限与认证方案怎样表达、面向人的文案从哪里来、怎样把一个大应用的文档拆成几组、普通端点怎样进文档、怎样接 Scalar 或 Swagger UI 这类查看器，以及不启动 HTTP 服务怎样导出同一份文档。读完这页，我们能发布一份与实际路由逐字一致、带权限标注、按调用方语言翻译的接口文档，并把它交给前端与生成客户端代码的工具。

前置知识：[操作契约](/web/operations)与 [HTTP 路由与载荷](/web/routing)。OpenAPI 与 REST 本身的基础见概念页 [REST 与 OpenAPI](/concepts/rest-openapi)。

## 概念

手写或用注解维护的接口文档总会和实现脱节：路由改了文档没改，字段加了必填没标，权限要求只写在代码里前端看不见。文档一旦不可信，前端就只能靠猜或者读后端源码。

框架的文档不是第二套描述。`MapXiHanOpenApi()` 读的是 `MapXiHanOperations()` 用的同一个操作登记表、`Kernel.Generators` 在编译期生成的同一份请求 / 响应 JSON Schema、同一个权限码注册表与宿主的端点表，路径与方法用同一条推导规则算出来。契约改了，文档跟着变，不需要人手同步；gRPC 的 `.proto` 与 MCP 的 tool 描述也来自这份 Schema，三种载体的字段定义天然一致。

> 图：OpenAPI 文档由运行中的登记表、编译期 Schema、权限注册表与端点表在请求时生成，按分组与区域缓存，不是另写的一套描述

这种做法的取舍：

- 好处：文档与路由、绑定、校验逐字一致；改契约就是改文档；同一份 Schema 同时服务 HTTP、gRPC、MCP。
- 代价：文档只能描述框架知道的东西。普通端点的 JSON 类型不另做推导，要引用某个操作的 Schema；想在文档里写一段与实现不一致的「设计稿」做不到，先设计后实现的团队要先写契约。
- 不适用：要对外发布一份与实现解耦、手工维护的 API 规格时，框架生成的文档可以作为起点导出，但维护在别处。

## 快速开始

接[操作契约](/web/operations#快速开始)里的 TodoApi，`Program.cs` 在 `MapXiHanOperations()` 之后多一行：

```csharp
using XiHan.Framework.Protocols.Http.OpenApi;

app.MapXiHanOperations();
app.MapXiHanOpenApi(new OpenApiOptions { Title = "Todo API", Version = "v1" });   // GET /openapi.json
```

`MapXiHanOpenApi` 在 `Protocols.Http` 包里，应用要 `UseFeature<HttpProtocolFeature>()`。启动后：

```bash
curl -s localhost:5000/openapi.json
```

文档里 `todos.create` 这一节（截取）：

```json
{
  "openapi": "3.1.0",
  "info": { "title": "Todo API", "version": "v1" },
  "paths": {
    "/todos": {
      "post": {
        "operationId": "todos.create",
        "tags": ["todos"],
        "requestBody": {
          "required": true,
          "content": {
            "application/json": {
              "schema": {
                "title": "CreateTodoRequest",
                "type": "object",
                "properties": { "title": { "type": "string", "minLength": 1, "maxLength": 100 } },
                "required": ["title"]
              }
            }
          }
        },
        "responses": {
          "201": { "description": "Success", "content": { "application/json": { "schema": { "title": "TodoResponse" } } } },
          "default": {
            "description": "Error",
            "content": { "application/problem+json": { "schema": { "$ref": "#/components/schemas/ProblemDetails" } } }
          }
        }
      }
    }
  }
}
```

路径、方法与状态码和[路由推导](/web/routing#路由推导)的结果一致（`create` 是 `POST /todos`、201）；`[Required, StringLength(100)]` 成了 `minLength` 与 `maxLength`；失败一律是 Problem Details。带 `Accept-Language: zh-CN` 再请求，响应头是 `Content-Language: zh-CN`，`Success` / `Error` 换成中文。要在文档里显示操作的标题与说明，往消息目录加 `todos.create.title` 与 `todos.create.description`，见下文「文案、标签与字段说明」。

## 详细用法

### 文档从哪里来

`MapXiHanOpenApi(options, pattern)` 发布 OpenAPI 3.1 文档，`pattern` 缺省 `/openapi.json`。文档在请求时生成并缓存，这时全部特性已装配、端点都已映射；操作登记表或分组来源变了（插件运行期加载与卸载），缓存随即丢掉，下一次请求重新生成。文档端点带 `PipelineBypassMetadata`，不经内核管道、不鉴权；需要限制访问时由宿主自己处理（见常见问题）。

| 文档内容 | 来源 |
| --- | --- |
| `paths` 与方法 | 与 `MapXiHanOperations()` 同一条路由推导（含覆盖与前缀） |
| `operationId`、`tags` | 操作 ID；资源段 |
| 路径参数、查询参数、请求体 | 请求 Schema：模板里的 `{name}` 是必填路径参数，GET / DELETE 的其余属性是查询参数，POST / PUT / PATCH 的请求 Schema 整体作 `requestBody` |
| 成功响应 | 状态码同 HTTP 映射（`create` 201，其余 200），正文是响应 Schema |
| `default` 响应 | `application/problem+json`，引用 `components/schemas/ProblemDetails` |
| `components/schemas` | Schema 里的 `$defs` 提升而来；字符串枚举也是一个组件。同名组件取说明最多的一份：别的程序集里的操作引用一个类型时，生成的那份读不到它的 XML 注释、没有说明 |
| `x-xihan-stability` | 稳定性不是 `Stable` 的操作 |
| `deprecated` | 契约的 `Stability` 为 `Stability.Deprecated` 的操作另写 OpenAPI 标准的 `"deprecated": true`，文档界面与客户端生成器据此标成弃用；其余级别不写，`x-xihan-stability` 照旧 |
| `x-xihan-permission` / `x-xihan-policy` | 契约或端点上的权限码 / 策略名 |
| `x-xihan-step-up-max-age` | 契约声明的二次验证有效期（秒），见[二次验证](/security/authorization#二次验证) |
| `summary`、`description`、字段说明 | 消息目录与 XML 文档注释，按区域翻译 |

没有 Schema 的操作只发布路径、方法与 `operationId`。只给 gRPC、MCP 的操作与 `Stability.Internal` 的操作不进文档。

同一份 Schema 的三个载体：

| 载体 | 从 Schema 得到什么 | 入口 |
| --- | --- | --- |
| OpenAPI | 参数、请求体、响应与组件 | `MapXiHanOpenApi()`，`GET /openapi.json` |
| gRPC | protobuf 消息与线格式，`.proto` 由同一份描述生成 | `MapXiHanProto()`，`GET /operations.proto`，见 [gRPC](/protocols/grpc) |
| MCP | tool 的 `inputSchema` / `outputSchema` | `MapXiHanMcp()`，`tools/list`，见 [MCP](/protocols/mcp) |

### 文档选项

```csharp
using XiHan.Framework.Protocols.Http.OpenApi;

var openApi = new OpenApiOptions
{
    Title = "Todo API",
    Version = "v1",
    Servers = [new OpenApiServer("https://api.example.com") { Description = "生产" }],
};
app.MapXiHanOpenApi(openApi);
```

| 属性 | 缺省 | 说明 |
| --- | --- | --- |
| `Title` | 宿主的应用名 | `info.title` |
| `Version` | 框架版本 | `info.version`，写应用自己的接口版本 |
| `Servers` | 空，不写 `servers` | `OpenApiServer(Url)` 列表，`Description` 用初始化器给 |
| `Groups` | 空 | 分组，见下文 |

`MapXiHanOpenApi` 的第二个参数 `pattern` 决定文档地址，缺省 `/openapi.json`；分组文档的地址由它派生。

### 权限与认证方案

契约有 `Permission` 的操作带 `x-xihan-permission`（权限码），有 `Policy` 的带 `x-xihan-policy`（策略名），都没有时不写。`components` 下的 `x-xihan-permissions` 按权限码（序数排序）列出权限定义，收录范围是文档里已发布操作引用的权限码与内核 `PermissionRegistry` 登记的全部权限的并集：只在 gRPC、MCP 上暴露的操作或端点级 `RequireXiHanPermission` 用到的权限也在里面，前端据此隐藏无权的入口、生成授权界面；被引用却没登记的只有 `code`。权限码不是 OAuth scope，所以不占用标准的 `security` / `securitySchemes`。

装配了以 `Bearer` 方案工作的认证 Provider（`Security.Jwt`、`Security.OpenIdConnect`）时，文档发布 `components.securitySchemes.bearer`（`type: http`、`scheme: bearer`、`bearerFormat: JWT`）并挂全局 `security: [{ "bearer": [] }]`，没有权限也没有策略要求的操作标 `security: []`。ApiKey 等其他方案不发布。查看器据此显示「授权」按钮，把令牌带进试调请求。权限码与策略的定义见[授权与权限](/security/authorization)。

### 文案、标签与字段说明

文档里面向人的文字都来自消息目录，装配了本地化时按 `Accept-Language` 协商出的区域分别生成、分别缓存，响应带 `Content-Language`，缺省区域是 `en-US`；没有装配本地化时只有一份文档，没有这些文案。键里的 `-` 一律换成 `_`。

| 键 | 用于 |
| --- | --- |
| `<操作 ID>.title` | 操作的 `summary`；MCP `tools/list` 的 `title` 用同一个键 |
| `<操作 ID>.description` | 操作的 `description`；MCP 的 `description` 用同一个键 |
| `permissions.<权限码>.name` / `.description` | 授权行里的显示名，`x-xihan-permissions` 的 `displayName` / `description`；没有时取权限定义的 |
| `openapi.tags.<资源段>.name` / `.description` | 顶层 `tags` 的 `x-displayName` / `description`；`name` 仍是资源码 |
| `openapi.groups.<组名>.name` / `.description` | 分组文档的 `info.title` / `info.description` 与 `x-tagGroups` 的组名 |
| `openapi.schemas.<Schema 名>.description` | 覆盖根或组件的说明 |
| `openapi.schemas.<Schema 名>.properties.<属性名>` | 覆盖属性的说明 |

`summary` 与 `description` 各自没有就不写，不互相顶替。授权要求由生成器附在 `description` 末尾，空一行：权限是「需要权限 <码>（<显示名>）」，命名策略是「需要策略 <名>」，`authenticated` 策略是「需要登录」，文案在框架目录 `protocols.http.openapi_*`。应用的 `.description` 里不要再手写权限要求。

字段说明的源语言文案是 DTO 的 XML 文档注释：`Kernel.Generators` 把类型与属性的 `<summary>`（位置记录取主构造参数的 `<param>`）折进 Schema 的 `description`，参数、请求体与成功响应据此写说明，成功响应没有根说明时写按区域的「成功」。项目要开启 `GenerateDocumentationFile`。某个区域要换文案时才写 `openapi.schemas.*` 覆盖，Schema 名与属性名都转成 snake_case（`ConstraintRuleDto` → `constraint_rule_dto`，`ruleType` → `rule_type`）。

应用的文案放在 `Localization/<区域>.json`，登记方式见[全球化和本地化](/common/localization)：

```json
{
  "todos.create.title": "新建待办",
  "todos.create.description": "按标题新建一条待办。",
  "permissions.todos.export.name": "导出待办",
  "openapi.tags.todos.name": "待办"
}
```

### 分组

`OpenApiOptions.Groups` 声明分组，每组另发一份文档：

```csharp
using XiHan.Framework.Protocols.Http.OpenApi;

var openApi = new OpenApiOptions
{
    Groups =
    [
        // 名字、排序、所属特性的清单 ID、额外标签（让没有操作的普通端点入组）
        new OpenApiGroup("todos", 1, ["xihan.todo.todos"]),
        new OpenApiGroup("system", 2, [], ["system"]),
    ],
};
app.MapXiHanOpenApi(openApi);   // /openapi.json、/openapi/todos.json、/openapi/system.json

foreach (var link in app.GetXiHanOpenApiDocuments(openApi))
{
    // 交给文档查看器登记：link.Name、link.Title、link.Url
    app.Logger.LogInformation("OpenAPI document {Name}: {Url}", link.Name, link.Url);
}
```

| 规则 | 说明 |
| --- | --- |
| 组名 | 匹配 `^[a-z][a-z0-9-]*$`、互不重复且不能是 `all`（全量文档的名字），违反时构造 `OpenApiOptions` 就抛出 `ArgumentException` |
| 操作入组 | 按归属特性的清单 ID；一个特性只能属于一个组 |
| 普通端点入组 | 按标签；组的标签是组内操作的资源段加额外标签 |
| 全量文档 | 带 `x-tagGroups`，按排序再按名字列出各组，一个标签只归排序靠前的那一组，没进任何组的标签归入最后的「其他」组 |
| 分组文档地址 | `pattern` 去掉 `.json` 后接 `/<组名>.json`，只含本组的操作、端点、组件与引用到的权限码；按请求时的分组答复，不是当时的组名为 404 |

`GetXiHanOpenApiDocuments(options, pattern)` 列出调用时全部文档的名字、缺省区域的标题与地址（`OpenApiDocumentLink`），全量文档排在最前，参数要与 `MapXiHanOpenApi` 一致。

插件这类归属运行期才有，写不进 `OpenApiOptions.Groups`。应用在容器里登记一个 `IOpenApiGroupSource`：`Groups` 给出当前的分组，`GetChangeToken()` 在分组变了时触发。生成文档时，选项里的分组在前，各来源的按登记顺序在后，合在一起按上表的规则核对，不合规则即生成失败（`ArgumentException`）。令牌触发后文档缓存丢掉，分组文档的地址立即按新的分组答复；`GetXiHanOpenApiDocuments` 只列调用时的分组，已经登记到文档界面的列表不会补上之后加入的，全量文档里照样有它们。

### 普通端点

宿主里不是操作的最小 API 端点也能进文档。收录条件：有路由模板与 HTTP 方法元数据，带 `Accepts` 或 `Produces` 描述元数据之一，没有 `ExcludeFromDescription()`。SignalR Hub、探针、重定向、静态资源没有描述元数据，不会进文档。路由参数写成 `string` 类型的路径参数；`WithName` 作 `operationId`，`WithSummary`、`WithDescription`、`WithTags` 照搬；`RequireXiHan*` 的要求写成 `x-xihan-permission` / `x-xihan-policy`。

请求体与响应按内容类型写：`multipart/form-data` 是含 `format: binary` 属性（`file`，多文件为 `files`）的对象，表单是对象，`text/*` 与 `string` 是字符串，其余二进制是 `format: binary` 的字符串。JSON 类型不做第二套 Schema 推导，只引用已登记操作的根 Schema：用 `WithXiHanOperationSchema(request:, response:)` 显式声明同哪个操作的请求或响应，没有声明时按 `Accepts<T>` / `Produces<T>` 的类型与操作的请求、响应类型自动匹配（取 ID 最小且有 Schema 的操作）。被引用的根 Schema 提升成组件，操作自己的请求或响应也引用这个组件。

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Protocols.Http.OpenApi;

app.MapGet("/todos/{id}/receipt", (Guid id) => Results.Text($"receipt {id}"))
    .WithName("todos.receipt")
    .WithTags("todos")
    .Produces<string>(StatusCodes.Status200OK, "text/plain")
    .RequireXiHanPermission("todos.export");

// 响应正文同 todos.get 的响应 Schema：文档里引用同一个组件，不另推导
app.MapGet("/todos/sample", () => new TodoResponse(Guid.NewGuid(), "sample", false, DateTimeOffset.UtcNow))
    .WithName("todos.sample")
    .Produces<TodoResponse>()
    .WithXiHanOperationSchema(response: "todos.get");
```

第二个端点进文档后，`todos.get` 的 200 响应与它都写成 `{"$ref": "#/components/schemas/TodoResponse"}`。

JSON 类型引用不到任何操作的 Schema 时，文档生成以 `PROTOCOLS_VALIDATION_010` 失败；普通端点与操作共用一条路由时以 `PROTOCOLS_CONFLICT_002` 失败。两种失败都在第一次请求文档时暴露（请求得到 500，日志里是错误码与端点名），修正办法是补 `WithXiHanOperationSchema`、登记对应的操作，或给端点加 `ExcludeFromDescription()`。端点自身的写法见[端点里使用框架](/web/endpoints#端点与-openapi-文档)。

### 接入查看器

框架只发布文档，不内置文档界面。Scalar、Swagger UI、Redoc 这类查看器都只需要一个文档地址，把 `/openapi.json`（分组时是 `GetXiHanOpenApiDocuments` 列出的每个地址）交给它们即可。最简单的做法是放一个静态页面，在页面里引用查看器的脚本并指向文档地址：

::: code-group

```html [Scalar]
<!doctype html>
<html lang="zh-CN">
  <head>
    <meta charset="utf-8" />
    <title>Todo API</title>
  </head>
  <body>
    <div id="app"></div>
    <script src="https://cdn.jsdelivr.net/npm/@scalar/api-reference"></script>
    <script>
      Scalar.createApiReference("#app", { url: "/openapi.json" });
    </script>
  </body>
</html>
```

```html [Swagger UI]
<!doctype html>
<html lang="zh-CN">
  <head>
    <meta charset="utf-8" />
    <title>Todo API</title>
    <link rel="stylesheet" href="https://cdn.jsdelivr.net/npm/swagger-ui-dist/swagger-ui.css" />
  </head>
  <body>
    <div id="swagger-ui"></div>
    <script src="https://cdn.jsdelivr.net/npm/swagger-ui-dist/swagger-ui-bundle.js"></script>
    <script>
      SwaggerUIBundle({ url: "/openapi.json", dom_id: "#swagger-ui" });
    </script>
  </body>
</html>
```

:::

把页面放在 `wwwroot/docs/index.html`，并在 `UseXiHan()` 之前启用静态文件，页面本身就不经内核管道：

```csharp
app.UseStaticFiles();
app.UseXiHan();
```

用 `Scalar.AspNetCore`、`Swashbuckle.AspNetCore.SwaggerUI` 这类 ASP.NET Core 集成包也可以，它们的登记方式按各自的文档，框架这一侧只提供文档地址与 `GetXiHanOpenApiDocuments` 给出的分组列表。查看器试调时发出的请求与普通请求一样经过内核管道：带 `Authorization` 头才能调用有权限要求的操作，`Accept-Language` 决定错误文案的语言。

生成客户端代码的工具（如 Kiota、NSwag、openapi-generator）直接读 `/openapi.json`；文档里的 `operationId` 是操作 ID，生成的方法名与后端一致。

### 不经宿主导出文档

`OpenApiDocumentSource.FromServices(services, options, endpoints, locale, group)` 从容器组装与 `MapXiHanOpenApi` 相同的输入，`OpenApiDocumentBuilder.Build(source)` 生成 UTF-8 字节，与 `/openapi.json` 逐字节一致。测试与导出工具用这一对入口，不必发 HTTP 请求：

```csharp
using Microsoft.AspNetCore.Routing;
using XiHan.Framework.Protocols.Http.OpenApi;

// 应用已启动（特性装配完成、端点表定型），openApi 与 MapXiHanOpenApi 用的同一个
var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(static source => source.Endpoints).ToList();
var document = OpenApiDocumentBuilder.Build(OpenApiDocumentSource.FromServices(app.Services, openApi, endpoints, "zh-CN"));
await File.WriteAllBytesAsync("openapi.zh-CN.json", document);
```

| 参数 | 说明 |
| --- | --- |
| `options` | `OpenApiOptions`，为 `null` 时标题取应用名、版本取框架版本 |
| `endpoints` | 宿主的端点表，普通端点与认证方案由此而来 |
| `locale` | 文案的区域；为 `null` 时取本地化的默认区域 |
| `group` | 分组名；为 `null` 时是全量文档，不存在的组名抛出 `ArgumentException` |

只想看登记表时自己构造来源：`OpenApiDocumentBuilder.Build(new OpenApiDocumentSource(registry, httpOptions))`，第二个参数是 `HttpProtocolOptions`（路由覆盖与前缀）；`Permissions`、`Title`、`Version` 用初始化器给，标题与版本缺省是框架名与框架版本，`Permissions` 不给时权限定义只按引用写。这样生成的文档不含普通端点、认证方案与文案，适合单元测试里核对路由推导。测试里启动应用的写法见[单元与集成测试](/testing/basics)。

## 进阶与大型项目

- **把文档纳入评审**：在 CI 里用「不经宿主导出文档」的写法生成 `openapi.json`，与仓库里提交的文件比对，不一致就失败；接口的每一处变化都会出现在代码评审的差异里。
- **按团队或模块分组**：每个业务模块一个特性、一个分组，前端各团队只登记自己的组；全量文档用 `x-tagGroups` 保留整体视图。插件的分组用 `IOpenApiGroupSource` 在运行期补上。
- **版本号写接口版本**：`Version` 写应用自己的接口版本（如 `v1`），不要沿用缺省的框架版本；路由的版本化见 [HTTP 路由与载荷](/web/routing#版本化路由)。
- **生产环境的文档入口**：文档会暴露全部接口与权限码。对外服务只在内网或开发环境映射，或用下文的办法保护全量文档端点。
- **多语言**：每种区域各生成、各缓存一份，区域越多首次请求越多；消息目录的热更新不会让缓存失效，发版重启后生效。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `IOpenApiGroupSource` | 运行期的分组来源（如插件），分组变了触发 `GetChangeToken()` |
| `WithXiHanOperationSchema(request:, response:)` | 让普通端点引用某个操作的请求或响应 Schema |
| `OpenApiDocumentSource` + `OpenApiDocumentBuilder` | 在测试、导出工具或自定义端点里生成同一份文档 |
| `GetXiHanOpenApiDocuments` | 把全部文档地址交给查看器或网关 |
| 消息目录里的 `openapi.*`、`permissions.*` 键 | 改标签、分组、字段与权限的显示文案 |

框架没有「文档过滤器」一类的钩子改写生成结果：文档必须与路由一致，想改内容就改契约或文案。

## 常见问题

### 文档端点不鉴权，怎样限制访问

文档端点带 `PipelineBypassMetadata`，与[端点里使用框架](/web/endpoints#绕过管道的端点)里绕过管道的端点是同一类：`MapXiHanOpenApi()` 返回的是全量文档端点的 `IEndpointConventionBuilder`，可以用 ASP.NET Core 自己的 `RequireAuthorization` 配合认证方案 `XiHan` 保护。这个返回值管不到分组文档：`/openapi/<组名>.json` 是另一条带组名参数的路由，声明了分组时它仍然敞开。要连分组文档一起限制，在反向代理上只对内网放行，或者只在开发环境调用 `MapXiHanOpenApi()`。

### 改了消息目录或权限定义，文档没变

文档按组与区域分别缓存，只在操作登记表或分组来源变了时重新生成。消息目录与配置目录的热更新不在其中，不会让文档缓存失效；开发时重启应用即可。插件不受影响：宿主先登记插件的消息目录、再登记它的代理操作，操作登记表一变文档就重新生成，生成时目录已经在了。

### 怎样让某个操作不出现在文档里

三种办法：`Expose` 里去掉 `Http`（它就不在 HTTP 上发布，自然也不进文档）；`Stability = Stability.Internal`（任何协议都不发布）；或者把它放进一个单独的分组，前端只登记其他组的文档。没有「只隐藏文档、保留端点」的开关，文档与路由始终一致。

### 请求文档得到 500

多半是某个返回 JSON 的普通端点引用不到操作的 Schema（`PROTOCOLS_VALIDATION_010`），或普通端点与操作共用一条路由（`PROTOCOLS_CONFLICT_002`）。日志里有错误码与端点名；给端点加 `WithXiHanOperationSchema` 或 `ExcludeFromDescription()`。

### 为什么请求体的属性名是 camelCase，而我的 C# 属性是 PascalCase

Schema 的属性名按序列化上下文的命名策略生成，示例用的是 `JsonKnownNamingPolicy.CamelCase`。文档与实际绑定用的是同一份序列化元数据，所以客户端按文档发请求一定能被绑定；要换命名风格，改 `JsonSourceGenerationOptions`，文档随之变化。

## 延伸阅读

- 相关包：[Protocols.Http](/packages/protocols-http)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Kernel](/packages/kernel)、[Kernel.Generators](/packages/kernel-generators)
- 下一页：[结果与错误处理](/web/errors)，文档里的 `default` 响应就是它的 Problem Details 形状
- 同一份契约的其他载体：[gRPC](/protocols/grpc)、[MCP](/protocols/mcp)、[命令行宿主](/protocols/command-line)
- 相关章节：[操作契约](/web/operations)、[HTTP 路由与载荷](/web/routing)、[端点里使用框架](/web/endpoints)、[授权与权限](/security/authorization)、[全球化和本地化](/common/localization)
- 概念：[REST 与 OpenAPI](/concepts/rest-openapi)、[动态 API](/concepts/dynamic-api)
- 官方文档：[OpenAPI 规范 3.1](https://spec.openapis.org/oas/v3.1.0)、[Scalar](https://scalar.com/)、[Swagger UI](https://swagger.io/tools/swagger-ui/)、[JSON Schema](https://json-schema.org/)
