来源：https://framework.docs.xihanfun.com/concepts/dynamic-api

# 动态 API

这一页讲「动态 API」：不手写控制器或端点，由框架按约定把业务代码自动发布成 HTTP 接口。先讲它解决什么问题、常见的两种实现思路（运行时反射约定与编译期生成）各自的代价，再讲框架怎样用操作契约加源生成器实现它、路由怎样推导，以及什么时候仍然该手写最小 API 端点。

前置知识：[HTTP](/concepts/http)、[REST 与 OpenAPI](/concepts/rest-openapi)。

## 概念

### 手写接口的重复劳动

在 ASP.NET Core 里发布一个 HTTP 接口，传统做法是写控制器或最小 API 端点：声明路由与方法、绑定参数、挂授权、调用业务服务、把结果翻译成状态码。业务逻辑其实在业务服务里，端点只是一层「把 HTTP 翻译成方法调用」的胶水：

```csharp
// 手写的端点：每个接口都要写一遍同样形状的胶水
app.MapPost("/orders", async (CreateOrderRequest request, OrderService orders) =>
{
    var order = await orders.CreateAsync(request);
    return Results.Created($"/orders/{order.Id}", order);
}).RequireAuthorization("orders.write");
```

接口一多，这层胶水就成了大量重复代码：路由风格靠人自觉统一，授权容易漏挂，改了业务方法签名还要同步改端点。要再把同一个业务暴露给 gRPC 或命令行，又得各写一套。

### 动态 API 是什么

动态 API 的思路是：**业务代码只写一次，HTTP 接口由框架按约定生成**。开发者写业务服务（或者某种标注过的业务入口），框架负责推导路由与 HTTP 方法、绑定参数、执行授权与校验、把结果翻译成 HTTP 响应。约定代替了胶水代码。

常见的实现思路有两种：

- **运行时约定**：应用启动时用反射扫描程序集，找出实现了某个接口或带某个标记的业务服务类，按类名推出资源路径，按方法名前缀推出 HTTP 方法（`GetXxx` 用 GET、`CreateXxx` 用 POST、`DeleteXxx` 用 DELETE……），再动态注册成端点。好处是零样板；代价是依赖反射、启动要扫描、难以 Native AOT 发布，而且接口面藏在约定里：方法改个名，路由就悄悄变了。
- **编译期生成**：用源生成器在编译时读取业务入口的声明，生成登记代码与参数描述，启动时直接执行生成的代码。同样零样板，但不需要反射，契约写错在编译时就报出来。

> 图：三种发布 HTTP 接口的方式：手写端点最灵活，运行时约定最省事但依赖反射，契约加源生成器在编译期完成推导

## 优缺点与适用场景

| 优势 | 局限 |
| --- | --- |
| 消除端点胶水代码，加一个接口只写业务 | 路由由约定决定，想要「不规则」的路径要另外配置 |
| 路由、状态码、授权的风格天然统一 | 约定是隐性的，新人要先理解约定才能预判接口长什么样 |
| 接口描述（如 OpenAPI）可以从同一份声明生成 | 适合「数据进、数据出」的接口，文件、流、HTML 等形态仍要手写 |
| 业务入口与协议解耦时，可以同时发布到多种协议 | 运行时约定的实现依赖反射，影响启动与 AOT |

适合动态 API 的场景：中后台、业务系统这类以增删改查与业务动作为主、接口数量多、风格要统一的应用。不适合的场景：接口形态各异的网关或代理、以文件与流为主的服务、对路径有严格既定格式要求的对外接口，这些手写端点更直接。

## 怎么取舍

- **约定要可见**：不论用哪种实现，都要能直接看到最终的接口面（OpenAPI 文档、路由列表），并纳入代码评审，否则「改名导致路由变化」这类问题只能在线上发现。
- **优先编译期**：需要 Native AOT、在意启动速度，或希望契约错误尽早暴露时，选编译期生成的实现。
- **不要一刀切**：业务读写走动态 API，文件上传下载、服务器推送、第三方回调这类形态特殊的接口手写，两者在同一个应用里并存。
- **约定之外留出口**：确实需要特定路径时，给单个接口指定路由，而不是放弃整套约定。

## 本框架怎么落地

框架的动态 API 是编译期生成的那一种：业务入口是**操作契约**（`[Operation]` 加 `IOperation<TRequest, TResponse>`），`Kernel.Generators` 在编译期生成登记代码与 JSON Schema，`MapXiHanOperations()` 在启动时按操作 ID 推导 HTTP 路由。不扫描程序集，运行期不反射，可以 Native AOT 发布。

> 图：框架的动态 API 分三步完成：编译期生成登记代码与 Schema，启动期登记并推导路由，运行期按路由调用；不扫描程序集、不用反射

### 写一个操作

```csharp
[Operation(Id, Expose = Expose.Http | Expose.Grpc | Expose.Mcp, Permission = "orders.write")]
public sealed class CreateOrder(OrderBook book) : IOperation<CreateOrderRequest, OrderResponse>
{
    public const string Id = "orders.create";

    public ValueTask<Result<OrderResponse>> HandleAsync(CreateOrderRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(book.Add(request.Name, request.Amount)));
}

[Operation(Id, Expose = Expose.Http, Permission = "orders.write")]
public sealed class CancelOrder : IOperation<CancelOrderRequest, OrderResponse>
{
    public const string Id = "orders.cancel";

    public ValueTask<Result<OrderResponse>> HandleAsync(CancelOrderRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new OrderResponse(request.Id, "cancelled", 0)));
}

public sealed record CreateOrderRequest(string Name, int Amount);

public sealed record CancelOrderRequest(Guid Id, string Reason);
```

与运行时约定相比，这里的约定是**显式**的：路由不看类名与方法名，而看写在常量里的操作 ID 与请求类型的形状；权限写在契约上，不会漏挂。请求与响应类型登记进项目的 `JsonSerializerContext`，漏登记时编译报 `XHG002`。

特性里调用生成器产出的 `AddGeneratedOperations()` 登记项目里的全部操作，`Program.cs` 映射一次：

```csharp
public void Configure(FeatureContext context)
{
    context.Services.AddSingleton<OrderBook>();
    context.AddPermission(new PermissionDefinition("orders.write", "Place orders"));
    context.AddGeneratedOperations();
}
```

```csharp
app.UseXiHan();
app.MapXiHanOperations();   // POST /orders、POST /orders/{id}:cancel
```

### 路由怎样推导

操作 ID 的形式是 `<资源>.<动词>`。资源段是路径，动词决定方法；请求类型有 `id` 属性时路径带 `/{id}`：

| 操作 | 请求 | 路由 | 成功状态码 |
| --- | --- | --- | --- |
| `orders.create` | 任意 | `POST /orders` | 201 |
| `orders.get` | 有 `id` | `GET /orders/{id}` | 200 |
| `orders.list` | 只有标量字段 | `GET /orders` | 200 |
| `orders.update` | 有 `id` | `PUT /orders/{id}` | 200 |
| `orders.delete` | 有 `id` | `DELETE /orders/{id}` | 200 |
| `orders.cancel` | 有 `id` | `POST /orders/{id}:cancel` | 200 |

GET 与 DELETE 不读请求体，请求带嵌套对象（分页、复合筛选）时改用 POST 加动词后缀，如 `POST /orders:list`。载荷由路由值、请求体与查询串合并成一个 JSON 对象，再按请求 Schema 校验、解码。需要特定路径时，在操作上写 `[Operation(..., HttpRoute = "/open/v1/orders")]`，或在 `XiHan:Protocols:Http:Routes:<操作 ID>` 覆盖单个操作；要给全部操作加前缀，用 `RoutePrefix`。规则全文见 [HTTP 路由与载荷](/web/routing)。

### 契约错误尽早暴露

| 时机 | 检查 |
| --- | --- |
| 编译期 | 标了 `[Operation]` 却没实现 `IOperation<TRequest, TResponse>`（`XHG001`）、请求或响应类型没登记序列化（`XHG002`）、操作 ID 不合文法（`XHG003`）、`create` / `update` / `delete` 声明只读（`XHG005`） |
| 启动期 | 操作 ID 重复（`KERNEL_OPERATION_001`）、引用的权限码没有登记（`KERNEL_VALIDATION_005`）、两个操作推导出同一条路由（`PROTOCOLS_CONFLICT_002`） |

问题在部署之前就会出现，而不是等到第一个请求打过来。

### 不止 HTTP

同一个操作还能发布到其他协议，由 `Expose` 决定：`Grpc` 发布成 gRPC 方法 `Orders/Create`，`Mcp` 发布成 MCP 工具 `orders_create`，`CommandLine` 在命令行宿主里以 `invoke orders.create` 调用。授权、校验、事务都在内核管道里做一次，对每种协议都成立。见 [gRPC](/concepts/grpc) 与 [MCP](/concepts/mcp)。

### 端点随登记表变化

`MapXiHanOperations()` 加进路由表的是一个随操作登记表变化的端点集合（`OperationEndpointDataSource`）：插件在运行期加载时，它的操作随即有路由，卸载后随即没有，不需要重启宿主。

### 与手写端点并存

操作只覆盖「JSON 进、JSON 出」的接口。文件下载、服务器推送、返回 HTML 这类形态，照常写 ASP.NET Core 的最小 API 端点，它们同样经过 `UseXiHan()` 的内核管道，能用框架的授权与错误处理：

```csharp
app.MapXiHanOperations();

// 手写的最小 API 端点与操作端点并存
app.MapGet("/orders/{id}/receipt", (Guid id) => Results.Text($"receipt {id}"))
    .RequireXiHanPermission("orders.read");
```

两者怎么选见[操作与普通端点怎么选](/web/operations#操作与普通端点怎么选)，端点里的写法见[端点里使用框架](/web/endpoints)。框架不提供 MVC 控制器的约定发布，业务入口统一是操作。

## 常见问题

### 一个操作能不能有多个 HTTP 路由

不能。一个操作对应一个操作 ID，HTTP 上对应一条路由。需要两个动作就写两个操作，它们各有自己的权限与 Schema。

### 我想要 `GET /orders/search?keyword=...`，推导出来却是 `POST /orders:search`

自定义动词缺省按有副作用处理，用 POST。查询类的动词在 `[Operation]` 上声明 `ReadOnly = true`，请求只有标量字段时就会用 GET，如 `GET /orders:search`；路径要完全按自己的写法，用路由覆盖。

### 不用源生成器行不行

可以在特性里调用 `FeatureContext.AddOperation` 手写登记，契约与序列化元数据自己给出。不给 Schema 时 Validate 阶段不做 Schema 校验，OpenAPI 也只有路径与方法，所以一般都用生成器。见[生成器产出了什么](/web/operations#生成器产出了什么)。

## 延伸阅读

- 站内：[操作契约](/web/operations)、[HTTP 路由与载荷](/web/routing)、[端点里使用框架](/web/endpoints)、[规范化接口文档（OpenAPI）](/web/openapi)、[Kernel.Generators 包参考](/packages/kernel-generators)
- 相关概念：[REST 与 OpenAPI](/concepts/rest-openapi)、[HTTP](/concepts/http)、[.NET 与 ASP.NET Core](/concepts/dotnet)、[管道与中间件](/concepts/middleware)
- [ASP.NET Core 最小 API 概述](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/minimal-apis/overview)、[ASP.NET Core 中的路由](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/routing)
- [源生成器](https://learn.microsoft.com/zh-cn/dotnet/csharp/roslyn-sdk/source-generators-overview)、[System.Text.Json 源生成](https://learn.microsoft.com/zh-cn/dotnet/standard/serialization/system-text-json/source-generation)
