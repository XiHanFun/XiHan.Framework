来源：https://framework.docs.xihanfun.com/web/operations

# 操作契约

这页讲框架对外暴露业务的核心方式：用 `[Operation]` 与 `IOperation<TRequest, TResponse>` 把一个业务动作声明成操作，由源生成器产出登记代码与 JSON Schema，再由协议适配器把同一份契约发布到 HTTP、gRPC、MCP、命令行与 AI 工具。读完这页，我们能从零写出一组操作并经 HTTP 调通，也清楚 `[Operation]` 每个选项的含义与边界。

前置知识：[特性与清单](/startup/features)、[执行管道](/startup/pipeline)。为什么不手写控制器，见概念页[动态 API](/concepts/dynamic-api)。

## 概念

传统写法里，控制器方法既是业务入口又是 HTTP 细节的载体：路由、状态码、模型绑定、权限特性都写在方法上。要再暴露给 gRPC、让大模型调用或做成命令行工具，就得各写一套入口，几套入口的校验与授权规则很难保持一致。

框架把业务入口从协议里抽出来。一个操作由四样东西构成：

- **操作 ID**：`<资源>.<动词>`，如 `todos.create`，是这个动作在全部协议上的名字。
- **请求与响应类型**：普通的记录类型，编译期生成 JSON Schema。
- **契约选项**：稳定性、暴露给哪些协议、需要的权限或策略、是否只读。
- **实现**：`HandleAsync(request, context)`，返回 `Result<TResponse>`。

HTTP 路由、gRPC 方法名、MCP tool 名与输入 Schema、命令行命令都由适配器从这份契约推导；授权、校验、事务在内核管道里做一次，对每种协议都成立。

> 图：一个操作只写一次：生成器在编译期产出登记代码与 Schema，特性把它登记进登记表，各协议适配器按 Expose 发布，调用都经调用器走同一条管道

### 操作与普通端点怎么选

操作不是唯一的入口。宿主里仍可以写 ASP.NET Core 的最小 API 端点，并让它经过内核管道（见[端点里使用框架](/web/endpoints)）。两者的取舍：

| 维度 | 操作 | 普通端点 |
| --- | --- | --- |
| 协议 | 一份契约发布到 HTTP、gRPC、MCP、命令行、AI 工具 | 只有 HTTP |
| 请求与响应 | JSON 对象，编译期生成 Schema 并校验 | 任意：文件、流、表单、重定向、HTML |
| 路由 | 由操作 ID 与请求形状推导，可用 `HttpRoute` 声明或用配置覆盖 | 自己写 |
| 授权 | 契约上声明 `Permission` / `Policy` | 端点上挂 `RequireXiHanPermission` 等 |
| OpenAPI | 自动、与路由逐字一致 | 要补描述元数据，JSON 类型只能引用操作的 Schema |
| 进程内调用 | `IOperationInvoker`，同一条管道 | 不适用 |

选择建议：业务读写一律写成操作；文件上传下载、服务器推送事件、接收第三方回调、返回 HTML 这类形态不是「JSON 进、JSON 出」的，写成普通端点。

## 快速开始

我们从一个空项目写一个待办接口：新建、查看、列出、完成四个操作，全部经 HTTP 调用。不需要数据库，数据放在内存里。

### 创建项目

```bash
dotnet new web -n TodoApi
cd TodoApi
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Kernel.Generators
```

三个包分别是：最小组合包（内核、ASP.NET Core 宿主与内存本地化）、HTTP 协议适配器、操作源生成器（只在编译期运行，不进运行时依赖）。确认项目文件里 `RootNamespace` 是 `TodoApi`，生成的登记代码放在这个命名空间下。

### 定义请求与响应

新建 `Todos.cs`。请求与响应都是记录类型，`[Required]`、`[StringLength]` 这类注解会在编译期折进请求的 JSON Schema：

```csharp
using System.ComponentModel.DataAnnotations;

namespace TodoApi;

public sealed record CreateTodoRequest([Required, StringLength(100)] string Title);

public sealed record TodoIdRequest(Guid Id);

public sealed record ListTodosRequest(bool? Done);

public sealed record TodoResponse(Guid Id, string Title, bool Done, DateTimeOffset CreatedAt);

public sealed record TodoListResponse(IReadOnlyList<TodoResponse> Items);
```

`TodoIdRequest` 有 `Id` 属性，HTTP 适配器据此把路径写成 `/todos/{id}`；`ListTodosRequest` 只有一个可空的布尔，列表请求从查询串 `?done=true` 读它。

### 准备存储与错误

新建 `TodoStore.cs`，一个进程内的存储，按单例注册：

```csharp
using System.Collections.Concurrent;

namespace TodoApi;

public sealed class TodoStore
{
    private readonly ConcurrentDictionary<Guid, TodoResponse> _items = new();

    public TodoResponse Add(string title)
    {
        var todo = new TodoResponse(Guid.NewGuid(), title, false, DateTimeOffset.UtcNow);
        _items[todo.Id] = todo;
        return todo;
    }

    public TodoResponse? Find(Guid id) => _items.GetValueOrDefault(id);

    public IReadOnlyList<TodoResponse> List(bool? done)
        => [.. _items.Values.Where(t => done is null || t.Done == done).OrderBy(t => t.CreatedAt)];

    public TodoResponse? Complete(Guid id)
        => _items.TryGetValue(id, out var todo) ? _items[id] = todo with { Done = true } : null;
}
```

找不到待办时操作返回一个 `NOTFOUND` 错误。错误只携带错误码、消息键与参数，文案放在语言文件里，宿主按调用方的 `Accept-Language` 翻译。新建 `TodoMessages.cs` 与两个语言文件：

::: code-group

```csharp [TodoMessages.cs]
namespace TodoApi;

public static class TodoMessages
{
    public const string NotFound = "todos.not_found";
}
```

```json [Localization/en-US.json]
{ "todos.not_found": "Todo '{id}' was not found." }
```

```json [Localization/zh-CN.json]
{ "todos.not_found": "待办 '{id}' 不存在。" }
```

:::

语言文件要作为嵌入资源打进程序集，在 `TodoApi.csproj` 里加一段：

```xml
<ItemGroup>
  <EmbeddedResource Include="Localization/*.json" LogicalName="Localization/%(Filename)%(Extension)" />
</ItemGroup>
```

### 写操作

新建 `TodoOperations.cs`。每个操作一个类，`[Operation]` 写契约，`IOperation<TRequest, TResponse>` 写实现；依赖从构造函数注入：

```csharp{6,9,26-28}
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace TodoApi;

[Operation(Id, Expose = Expose.Http)]
public sealed class CreateTodo(TodoStore store) : IOperation<CreateTodoRequest, TodoResponse>
{
    public const string Id = "todos.create";

    public ValueTask<Result<TodoResponse>> HandleAsync(CreateTodoRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(store.Add(request.Title)));
}

[Operation(Id, Expose = Expose.Http)]
public sealed class GetTodo(TodoStore store) : IOperation<TodoIdRequest, TodoResponse>
{
    public const string Id = "todos.get";

    public ValueTask<Result<TodoResponse>> HandleAsync(TodoIdRequest request, InvocationContext context)
        => ValueTask.FromResult(store.Find(request.Id) is { } todo
            ? Result.Success(todo)
            : Result.Failure<TodoResponse>(TodoErrors.NotFound(request.Id)));
}

[Operation(Id, Expose = Expose.Http)]
public sealed class ListTodos(TodoStore store) : IOperation<ListTodosRequest, TodoListResponse>
{
    public const string Id = "todos.list";

    public ValueTask<Result<TodoListResponse>> HandleAsync(ListTodosRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new TodoListResponse(store.List(request.Done))));
}

[Operation(Id, Expose = Expose.Http)]
public sealed class CompleteTodo(TodoStore store) : IOperation<TodoIdRequest, TodoResponse>
{
    public const string Id = "todos.complete";

    public ValueTask<Result<TodoResponse>> HandleAsync(TodoIdRequest request, InvocationContext context)
        => ValueTask.FromResult(store.Complete(request.Id) is { } todo
            ? Result.Success(todo)
            : Result.Failure<TodoResponse>(TodoErrors.NotFound(request.Id)));
}

public static class TodoErrors
{
    public const string NotFoundCode = "TODOS_NOTFOUND_001";

    public static Error NotFound(Guid id)
        => Error.NotFound(NotFoundCode, TodoMessages.NotFound, MessageArguments.Of(("id", id)));
}
```

- `Expose = Expose.Http` 只在 HTTP 上发布；去掉它就暴露给全部协议（见下文 [Expose](#expose)）。
- 失败返回 `Error`，不抛异常。错误码的形式是 `<领域>_<KIND>_<三位序号>`，`NOTFOUND` 决定了 HTTP 上是 404，见[结果与错误处理](/web/errors)。
- 操作类按作用域注册，每次调用一个新实例。

### 登记序列化类型

内核不经反射序列化。新建 `TodosJsonContext.cs`，把全部请求与响应类型登记到源生成的序列化上下文；生成器从这里取类型元数据，漏登记时编译报 `XHG002`：

```csharp
using System.Text.Json.Serialization;

namespace TodoApi;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CreateTodoRequest))]
[JsonSerializable(typeof(TodoIdRequest))]
[JsonSerializable(typeof(ListTodosRequest))]
[JsonSerializable(typeof(TodoResponse))]
[JsonSerializable(typeof(TodoListResponse))]
internal sealed partial class TodosJsonContext : JsonSerializerContext;
```

### 写特性

新建 `TodosFeature.cs`。特性是内核装配的单元：清单声明它依赖内核的宿主能力，`Configure` 注册存储与消息目录，再调用生成器产出的 `AddGeneratedOperations()` 登记四个操作：

```csharp{26}
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace TodoApi;

public sealed class TodosFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.todo.todos",
        Package = "TodoApi",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(TodosFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddSingleton<TodoStore>();
        context.Services.AddMessageCatalog(MessageCatalog.FromEmbeddedResources("todos", typeof(TodoMessages)));
        context.AddGeneratedOperations();
    }
}
```

清单的全部字段见[特性与清单](/startup/features)。

### 改写 Program.cs

```csharp
using TodoApi;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<TodosFeature>());

var app = builder.Build();

app.UseXiHan();            // HTTP 请求进入内核管道
app.MapXiHanOperations();  // 按操作登记表映射路由

app.Run();
```

### 运行并调用

```bash
dotnet run --urls http://localhost:5000
```

四个操作推导出的路由是：

| 操作 | 路由 | 成功状态码 |
| --- | --- | --- |
| `todos.create` | `POST /todos` | 201 |
| `todos.get` | `GET /todos/{id}` | 200 |
| `todos.list` | `GET /todos` | 200 |
| `todos.complete` | `POST /todos/{id}:complete` | 200 |

新建一条待办：

```bash
curl -i -X POST http://localhost:5000/todos -H "Content-Type: application/json" -d '{"title":"Write the first operation"}'
```

```text
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8

{"id":"bddf9c5e-92f9-4cd4-b0e0-9cbf6e2da33b","title":"Write the first operation","done":false,"createdAt":"2026-12-03T08:30:23.6964354+00:00"}
```

把返回的 `id` 代入，完成它、再按状态过滤列表：

```bash
curl -X POST "http://localhost:5000/todos/bddf9c5e-92f9-4cd4-b0e0-9cbf6e2da33b:complete"
curl "http://localhost:5000/todos?done=true"
```

```text
{"id":"bddf9c5e-92f9-4cd4-b0e0-9cbf6e2da33b","title":"Write the first operation","done":true,"createdAt":"…"}
{"items":[{"id":"bddf9c5e-92f9-4cd4-b0e0-9cbf6e2da33b","title":"Write the first operation","done":true,"createdAt":"…"}]}
```

查一个不存在的待办，宿主把 `Error` 写成 RFC 9457 Problem Details，`detail` 按 `Accept-Language` 取 `zh-CN.json` 里的文案：

```bash
curl -i http://localhost:5000/todos/00000000-0000-0000-0000-000000000001 -H "Accept-Language: zh-CN"
```

```text
HTTP/1.1 404 Not Found
Content-Type: application/problem+json
Content-Language: zh-CN

{"type":"urn:xihan:error:TODOS_NOTFOUND_001","title":"NOTFOUND","status":404,
 "detail":"待办 '00000000-0000-0000-0000-000000000001' 不存在。",
 "instance":"/todos/00000000-0000-0000-0000-000000000001","code":"TODOS_NOTFOUND_001",
 "traceId":"ac8e2734f718838ef44601b8e53b6a35","details":{"id":"00000000-0000-0000-0000-000000000001"}}
```

不带 `title` 的请求不会进入 `HandleAsync`：Validate 阶段按生成的 Schema 拒绝，得到 400 `KERNEL_VALIDATION_003`，`errors` 里是 `{"title":["缺少必填属性 'title'"]}`。

::: tip 输出里的中文
上面为便于阅读把 JSON 排了版、还原了中文。实际响应里非 ASCII 字符按 System.Text.Json 的缺省编码写成 `\uXXXX` 转义，客户端解析后是同一个字符串。
:::

到这里，一个操作从契约到 HTTP 的全过程就走通了。下面逐项讲每个部件。

## 详细用法

### 操作 ID

操作 ID 是 `<资源>.<动词>` 两段，用 `.` 分隔；每段以小写字母开头，由小写字母与数字组成，多个词用 `-` 连接。全长不超过 128 个字符。文法（`OperationId`）是：

```text
^[a-z][a-z0-9]*(-[a-z0-9]+)*\.[a-z][a-z0-9]*(-[a-z0-9]+)*$
```

| 写法 | 是否合法 | 说明 |
| --- | --- | --- |
| `todos.create`、`order-lines.list`、`users.list-online` | 合法 | 资源约定用复数名词，动词用小写动词 |
| `Todos.Create` | 不合法 | 不能有大写 |
| `order_lines.list` | 不合法 | 多词用 `-`，不用 `_` |
| `shop.orders.create` | 不合法 | 只能有两段 |
| `todos` | 不合法 | 缺动词 |

`[Operation]` 里写错 ID，编译期报 `XHG003`；手写登记时 `new OperationContract(id)` 抛出 `ArgumentException`。`OperationId.IsValid(id)`、`ResourceOf(id)`、`VerbOf(id)` 可以在工具代码里核对与拆分。

各协议上的名字都从 ID 推导：

| 动词 | HTTP | gRPC | MCP tool |
| --- | --- | --- | --- |
| `create` | `POST /{resource}`（201） | `{Resource}/Create` | `{resource}_create` |
| `get` | `GET /{resource}/{id}` | `{Resource}/Get` | `{resource}_get` |
| `list` | `GET /{resource}` | `{Resource}/List` | `{resource}_list` |
| `update` | `PUT /{resource}/{id}` | `{Resource}/Update` | `{resource}_update` |
| `delete` | `DELETE /{resource}/{id}` | `{Resource}/Delete` | `{resource}_delete` |
| 其他 | `POST /{resource}/{id}:{verb}` 或 `POST /{resource}:{verb}` | `{Resource}/{Verb}` | `{resource}_{verb}` |

gRPC 的服务名与方法名是各段的 PascalCase（`order-lines` → `OrderLines`）。命令行上是 `invoke <操作 ID>`，或简写成 `<resource> <verb>`。HTTP 路由还取决于请求是否有 `id` 属性、是否带嵌套对象，完整规则与流程图见 [HTTP 路由与载荷](/web/routing#路由推导)。

### `[Operation]` 的全部选项

`[Operation]` 是给源生成器看的契约声明，运行期不读它；生成器把它翻译成 `OperationContract` 登记。

| 属性 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Id` | `string` | 构造参数，必填 | 操作 ID |
| `Stability` | `Stability` | `Stable` | 稳定性，见下表 |
| `Expose` | `Expose` | 程序集级缺省，再无则 `Expose.All` | 发布到哪些协议 |
| `Permission` | `string?` | 无 | 调用所需的权限码，Authorize 阶段判定；与 `Policy` 二选一 |
| `Policy` | `string?` | 无 | 调用所需的授权策略名，如内置的 `authenticated`（只要求已登录）；与 `Permission` 二选一 |
| `ReadOnly` | `bool` | `false` | 声明非标准动词的操作只读（不改变状态、可重复调用），如 `tree`、`list-online`；`create` / `update` / `delete` 不能声明（`XHG005`） |
| `StepUpMaxAge` | `int` | `0` | 二次验证的有效期（秒）：调用者最近一次认证距今不得超过它，与权限或策略一同判定；0 表示没有要求，负数报 `XHG007`，见[二次验证](/security/authorization#二次验证) |
| `HttpRoute` | `string?` | 按操作 ID 推导 | HTTP 路由，`/template` 或 `METHOD /template`，只影响 HTTP，见[在操作上声明路由](/web/routing#在操作上声明路由) |

`Permission` 与 `Policy` 同时写、或写成空白字符串，登记时 `OperationContract` 抛出 `ArgumentException`，应用启动失败。

`Stability` 对各协议的影响：

| 取值 | 效果 |
| --- | --- |
| `Stable` | 正常发布 |
| `Preview`、`Experimental` | 正常发布；OpenAPI 里带 `x-xihan-stability` |
| `Deprecated` | 照常执行；OpenAPI 带 `deprecated: true`，`/operations.proto` 里的 `rpc` 带 `option deprecated = true;`，命令行调用时在 stderr 写一行提示 |
| `Internal` | 任何协议都不发布，只能在进程内经 `IOperationInvoker` 调用 |

### Expose

`Expose` 是标志位枚举，用 `|` 组合：

| 值 | 发布到 |
| --- | --- |
| `Http` | `Protocols.Http` 的路由与 OpenAPI 文档 |
| `Grpc` | `Protocols.Grpc` 的一元方法与 `/operations.proto` |
| `Mcp` | `Protocols.Mcp` 的 tool |
| `CommandLine` | `Hosting.CommandLine` 的命令 |
| `Ai` | 能力 `ai.tools@1` 的工具目录，供模型调用 |
| `All` | 上面五个的组合 |
| `None` | 不发布到任何协议，仍可在进程内经调用器调用 |

`All` 的取值固定：框架日后支持的协议不会自动包含在内，要在那样的协议上发布须显式写出它的标志。

### 程序集级缺省

不写 `Expose` 时取程序集级缺省，一个项目只写一次：

```csharp
using XiHan.Framework.Kernel.Operations;

[assembly: OperationDefaults(Expose = Expose.Http | Expose.Grpc)]
```

既没写 `Expose` 又没有程序集级缺省时，操作暴露给全部协议。想强制每个操作写明协议，在 `.editorconfig` 里打开缺省关闭的诊断 `XHG004`：

```ini
[*.cs]
dotnet_diagnostic.XHG004.severity = error
```

### 请求与响应的形状

请求与响应都是 JSON 对象，规则来自 `Kernel.Generators` 生成的 JSON Schema（draft 2020-12）：

- 属性名按序列化上下文的命名策略，快速开始里是 camelCase。
- 带 `required` 修饰符的属性，以及位置记录里不可空且没有默认值的构造参数，进 Schema 的 `required`；普通的不可空属性不进，要必填就加 `required` 修饰符或 `[Required]`。
- 嵌套对象进 `$defs`，封闭泛型的定义名带实参名（如 `PageResultOfOrderResponse`）。
- `[Required]`、`[Range]`、长度类注解（`[StringLength]`、`[MinLength]`、`[MaxLength]`、`[Length]`）与 `[RegularExpression]` 折进 Schema，由 Validate 阶段执行；其他注解不折进，需要时实现 `IValidatableObject`，见[数据校验](/web/validation)。
- 项目开启 `GenerateDocumentationFile` 时，类型与属性的 `<summary>`（位置记录取主构造参数的 `<param>`）折进 Schema 的 `description`，OpenAPI 与 MCP 的字段说明由此而来。

注解到 Schema 关键字的对照表见 [Kernel.Generators](/packages/kernel-generators)。没有任何字段的请求写一个空记录（`public sealed record ListOrdersRequest;`），它同样要登记进序列化上下文。

请求的形状会影响 HTTP 路由：有 `id` 属性是对单个实例的动作，有嵌套对象的 `get` / `list` / `delete` 改用 POST。设计请求时先想好它在 HTTP 上的样子，见 [HTTP 路由与载荷](/web/routing)。

### 只读操作

只读由契约推出：动词是 `get` 或 `list`，或以 `ReadOnly = true` 声明的非标准动词，`OperationContract.IsReadOnly` 为真。只读会影响：

- HTTP：没有嵌套对象的只读自定义动词走 `GET /{resource}:{verb}`。
- MCP：tool 的 `readOnlyHint`、`idempotentHint` 为真，`destructiveHint` 为假。
- 持久化：装配了持久化时，Transaction 阶段为只读操作开只读工作单元，不开数据库事务；处理器里的新增、更新、删除以 `PERSISTENCE_UNEXPECTED_001` 拒绝（操作实现的缺陷，HTTP 500）。只读操作要写数据（记访问次数、补建缺失的行）就不要声明只读，见[工作单元与事务](/persistence/unit-of-work)。

### HandleAsync 的约定

- 返回 `Result<TResponse>`。可恢复的失败返回 `Error`，写法见[结果与错误处理](/web/errors)。
- 抛出的异常由 Observe 阶段翻译成 `KERNEL_UNEXPECTED_001`（HTTP 500），按缺陷记录日志；不要用异常表达业务失败。
- 取消令牌用 `context.CancellationToken`，它同时受调用方取消与截止时间约束。追踪 ID、租户、主体都从 `InvocationContext` 取，见[调用上下文](/startup/invocation-context)。
- 操作类按作用域注册，构造函数注入所需服务。

### 生成器产出了什么

`Kernel.Generators` 为项目里每个 `[Operation]` 类生成一个扩展方法，全部放在项目 `RootNamespace` 下的 `internal static class GeneratedOperations` 里：

```csharp
// 生成的代码（节选）
internal static class GeneratedOperations
{
    public static FeatureContext AddCreateTodo(this FeatureContext context)
        => context.AddOperation<CreateTodo, CreateTodoRequest, TodoResponse>(
            new OperationContract("todos.create") { Expose = Expose.Http },
            TodosJsonContext.Default.CreateTodoRequest,
            TodosJsonContext.Default.TodoResponse,
            new OperationSchema(/* 请求 Schema */, /* 响应 Schema */));

    // AddGetTodo、AddListTodos、AddCompleteTodo …

    public static FeatureContext AddGeneratedOperations(this FeatureContext context)
    {
        context.AddCompleteTodo();
        context.AddCreateTodo();
        // …
        return context;
    }
}
```

特性里调用 `AddGeneratedOperations()` 一次登记全部操作，也可以只调用某几个 `Add<类名>()`。因为类是 `internal`，只有本项目的特性能调用。

契约写错时编译期报错：

| 诊断 | 级别 | 含义 |
| --- | --- | --- |
| `XHG001` | 错误 | 标了 `[Operation]` 的类没有实现 `IOperation<TRequest, TResponse>` |
| `XHG002` | 错误 | 请求或响应类型没有登记进项目里任何 `JsonSerializerContext` |
| `XHG003` | 错误 | 操作 ID 不合文法 |
| `XHG004` | 警告，缺省关闭 | 没写 `Expose`，程序集也没有缺省，暴露给全部协议 |
| `XHG005` | 错误 | `create` / `update` / `delete` 声明了 `ReadOnly` |
| `XHG006` | 警告 | 字典的键类型 System.Text.Json 不支持，运行期会失败 |
| `XHG007` | 错误 | `StepUpMaxAge` 是负数 |
| `XHG008` | 错误 | `HttpRoute` 不是 `/template` 或 `METHOD /template` |
| `XHG009` | 错误 | 声明了 `HttpRoute`，但操作没有暴露给 HTTP |

### 手写登记

不用生成器时（契约来自别处、做框架扩展），在特性里调用 `FeatureContext.AddOperation`，契约、序列化元数据与可选的 Schema 自己给出：

```csharp
context.AddOperation<CreateTodo, CreateTodoRequest, TodoResponse>(
    new OperationContract(CreateTodo.Id) { Expose = Expose.Http },
    TodosJsonContext.Default.CreateTodoRequest,
    TodosJsonContext.Default.TodoResponse);
```

不给 `OperationSchema` 时 Validate 阶段不做 Schema 校验（仍会解码与自校验），OpenAPI 只发布路径、方法与 `operationId`。

### 登记表的规则

操作登记表 `OperationRegistry` 在装配期收集全部操作：

| 规则 | 失败时 |
| --- | --- |
| 操作 ID 唯一 | `KERNEL_OPERATION_001`，配置期异常 |
| 容量上限 10000 个操作 | `KERNEL_OPERATION_002`，配置期异常 |
| `Permission` 引用的权限码已用 `context.AddPermission` 登记（可以在别的特性里） | 装配完成时一次核对，`KERNEL_VALIDATION_005`，启动失败并一次列出全部 |
| `Policy` 引用的策略存在 | 授权能力启动时核对，`SECURITY_VALIDATION_004`，启动失败 |
| 两个操作在 HTTP 上推导出同一条路由 | `MapXiHanOperations()` 时 `PROTOCOLS_CONFLICT_002`，启动失败 |

装配完成之后才登记的操作（插件运行期加载）在登记时逐组核对，见[隔离级别与清单](/plugins/overview)。

### 标题与描述

面向人的标题与描述不写在契约里，放在消息目录，按约定键查找：

| 键 | 用途 |
| --- | --- |
| `<操作 ID>.title` | 短语，如「新建待办」；OpenAPI 的 `summary`、MCP tool 的 `title` |
| `<操作 ID>.description` | 行为与规则；OpenAPI 与 MCP tool 的 `description` |

键里操作 ID 的 `-` 换成 `_`（`order_lines.list.description`）。描述里不写授权要求，适配器按契约统一附上。文案写在应用的 `Localization/<区域>.json` 里：

```json
{
  "todos.create.title": "新建待办",
  "todos.create.description": "按标题新建一条未完成的待办。"
}
```

消息键的约定见[全球化和本地化](/common/localization)。

### 一次调用经过什么

协议适配器把线上消息翻译成 `OperationRequest`（操作 ID 加 UTF-8 JSON 载荷）交给 `IOperationInvoker`，调用器把操作描述与载荷放进调用上下文，让调用走完整条管道：

- Authorize 阶段按契约的 `Permission` / `Policy` / `StepUpMaxAge` 判定；端点或路由组上另加的授权要求与它叠加，全部满足才放行。
- Validate 阶段取载荷、按请求 Schema 校验、解码成请求对象、执行 `IValidatableObject`。
- Transaction 阶段开启工作单元（装配了持久化时）。
- Handle 阶段执行 `HandleAsync`；成功的响应先经全部 `IOperationResponseFilter` 过滤，再编码成 JSON。

中间件与端点里可以从上下文读当前操作：`context.FindOperation()` 得到 `OperationDescriptor`（契约、归属特性、请求与响应类型、Schema），`context.FindOperationRequest()` 得到解码后的请求对象，`context.FindOperationPayload()` 得到原始载荷。三个方法都返回 `Maybe<T>`，当前调用不是操作时为无值。

### 在进程内调用操作

后台任务、测试或另一个入口需要调用操作时，经 `IOperationInvoker` 走同一条管道，不要直接 `new` 操作类（那样会丢掉授权、校验与事务）：

```csharp
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace TodoApi;

public sealed class TodoSeeder(IServiceScopeFactory scopes)
{
    public async Task<Result<TodoResponse>> SeedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, cancellationToken);
        var invoker = scope.ServiceProvider.GetRequiredService<IOperationInvoker>();
        return await invoker.InvokeAsync<CreateTodoRequest, TodoResponse>(context, CreateTodo.Id, new CreateTodoRequest("seed"));
    }
}
```

| 方法 | 语义 |
| --- | --- |
| `InvokeAsync(context, OperationRequest)` | 以 JSON 载荷调用，经完整管道；返回 `OperationResponse`（结果加响应载荷） |
| `InvokeAsync<TRequest, TResponse>(context, id, request)` | 类型化调用，经完整管道，不经 JSON 编解码；描述带 Schema 时请求在 Validate 阶段按序列化元数据编码一次再校验 |
| `ExecuteAsync(...)` 两种重载 | 调用方已在管道内（如宿主端点）时直接执行，不再经过管道、不校验 |

这样构造的上下文没有凭据与租户，经过 Authenticate 阶段时是匿名调用，带 `Permission` 的操作会被拒绝。后台调用需要身份时用 `context.SetCredential(new AuthenticationCredential(scheme, value))` 放入凭据；需要租户时用带 `InvocationContextOptions` 的重载，在 `Baggage` 里给出 `BaggageKeys.Tenant`。细节见[认证](/security/authentication)与[租户解析与隔离](/multi-tenancy/resolution)。

调用器的错误码：

| 错误码 | 含义 |
| --- | --- |
| `KERNEL_NOTFOUND_001` | 操作没有登记，调用不进管道 |
| `KERNEL_VALIDATION_001` | 载荷不是 JSON、为 `null` 或解码失败；`reason` 是 JSON 路径，如 `$.id` |
| `KERNEL_VALIDATION_002` | 类型化调用的请求或响应类型与登记不符（编程错误） |
| `KERNEL_VALIDATION_003` / `004` | 不满足请求 Schema / 自校验失败 |
| `KERNEL_UNEXPECTED_001` | 处理器抛出异常，或响应写不成合法的 JSON 文本 |

::: details 响应写不出的边界
以 JSON 载荷调用时，响应编码在管道结束后进行。写不成合法的 JSON 文本（浮点成员是 NaN 或无穷、字符串里有孤立的代理项、写出的文本嵌套超过 64 层或某一层有重复成员）时，调用以 `KERNEL_UNEXPECTED_001` 结束、没有载荷，HTTP 上是 500；不会把孤立的代理项悄悄写成 U+FFFD 照常成功。类型化调用不经 JSON，交出处理器返回的对象。
:::

## 进阶与大型项目

### 组织操作

- 一个限界上下文一个特性，特性所在的项目放它的全部操作、请求响应类型与序列化上下文；`AddGeneratedOperations()` 只登记本项目的操作，不会误登记别的项目。
- 资源段按业务对象命名并保持稳定：操作 ID 出现在路由、gRPC 方法名、MCP tool 名、OpenAPI 的 `operationId` 与客户端生成的方法名里，改名等于改所有协议上的接口。
- 每个项目写一行 `[assembly: OperationDefaults(Expose = …)]`，并在 CI 里把 `XHG004` 设成错误，避免新操作意外暴露给 MCP 或 AI 工具。

### 演进与版本

- 加可选字段、加新操作是兼容的；删字段、改类型、把可选改成必填是破坏性的。
- 需要破坏性变化时，新写一个操作（新动词或新资源段）与新请求类型，旧操作标 `Stability = Stability.Deprecated` 并保留到约定的下线时间；各协议会把它标成弃用。
- 需要整体的 URL 版本段时，用 `XiHan:Protocols:Http:RoutePrefix`（如 `/api/v1`）或在网关上加前缀；只有一部分接口要版本段时，在它们的 `HttpRoute` 里写上，见 [HTTP 路由与载荷](/web/routing#版本化路由)。

### 多宿主与节点角色

同一份代码可以部署成 Web 节点与后台节点：节点配置了 `XiHan:Hosting:Roles` 且不含 `http` 时，`MapXiHanOperations()` 不映射任何操作端点，操作照样在登记表里，后台任务仍可经 `IOperationInvoker` 调用。见[生命周期](/startup/lifecycle)。

### 性能

- 进程内优先用类型化的 `InvokeAsync<TRequest, TResponse>`，它不经 JSON 编解码（只在有 Schema 时为校验编码一次请求）。
- 生成器在编译期产出 Schema 与登记代码，启动不扫描程序集、运行期不反射，可以 Native AOT 发布。
- 操作类是作用域服务，构造函数里不要做重活；需要缓存的数据放单例服务里注入。

## 扩展与二次开发

### 响应过滤器

`IOperationResponseFilter` 在操作成功之后、响应写进上下文之前被调用，适合按调用者裁剪响应（字段级掩码）。调用器从本次调用的作用域里取出全部过滤器，按登记顺序调用，后一个拿到前一个的输出；HTTP、gRPC、MCP 编码出去的与类型化调用拿到的都是过滤后的响应，失败的调用不过滤。

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace TodoApi;

public sealed class AnonymousTodoFilter : IOperationResponseFilter
{
    public ValueTask<object> FilterAsync(InvocationContext context, OperationDescriptor operation, object response)
        => ValueTask.FromResult<object>(
            response is TodoResponse todo && !context.GetSecurity().Principal.IsAuthenticated
                ? todo with { Title = "***" }
                : response);
}

// 特性的 Configure 里：
// context.Services.AddScoped<IOperationResponseFilter, AnonymousTodoFilter>();
```

返回值必须是操作响应类型的实例（可以是新实例），否则调用器抛出 `InvalidOperationException`。

### 按操作工作的中间件

管道中间件可以按当前操作改变行为：在 Validate 阶段之后用 `context.FindOperation()` 取契约、`context.FindOperationRequest()` 取解码后的请求，失败时用 `context.SetOutcome(error)` 结束调用。登记方式与示例见[数据校验](/web/validation#扩展与二次开发)与[执行管道](/startup/pipeline)。

### 其他扩展点

- 不用生成器的契约来源（如从描述文件生成）：`FeatureContext.AddOperation` 手写登记。
- 进程外插件的操作由宿主登记成代理操作，同样经管道与各协议发布，见[插件](/plugins/overview)。
- 自己的能力包与管道中间件怎样组织，见[能力包与中间件](/extending/feature)。

## 常见问题

### 启动后访问 `/todos` 返回 404

逐项检查：特性的 `Configure` 调用了 `AddGeneratedOperations()`；项目引用了 `Kernel.Generators`；操作的 `Expose` 含 `Http` 且稳定性不是 `Internal`；`Program.cs` 加入了 `HttpProtocolFeature`，并调用了 `MapXiHanOperations()`；节点角色里有 `http`（或没有配置角色）。

### 编译报 `XHG002`

请求或响应类型没有出现在任何 `[JsonSerializable(typeof(...))]` 里。把它加进项目的序列化上下文；嵌套类型由 System.Text.Json 的生成器自动带上，不必逐个登记。

### 一个操作能不能有多个 HTTP 路由

不能。一个操作对应一条操作 ID，HTTP 上对应一条路由。需要两个动作就写两个操作（`orders.create` 与 `orders.cancel`），它们各有自己的权限与 Schema；要换路由用 `HttpRoute` 声明，见 [HTTP 路由与载荷](/web/routing#在操作上声明路由)。

### 操作能返回文件或流吗

不能。操作的响应是一个 JSON 对象，这样它才能同时成为 gRPC 消息、MCP 结果与命令行输出。文件下载、流式响应写成普通端点，在端点里照样能用框架的上下文、授权与错误，见[端点里使用框架](/web/endpoints)。

### 为什么 `HandleAsync` 不建议抛异常

异常会被翻译成 `KERNEL_UNEXPECTED_001`，调用方只看到 500，看不到具体原因，日志里也按缺陷记录。可预期的失败（找不到、冲突、参数不合业务规则）返回带错误码的 `Error`，调用方拿到对应的状态码与可翻译的文案。

## 延伸阅读

- [HTTP 路由与载荷](/web/routing)：操作 ID 与请求形状怎样决定路由，载荷从哪里来
- [数据校验](/web/validation)、[结果与错误处理](/web/errors)、[规范化接口文档](/web/openapi)
- 同一份契约的其他载体：[gRPC](/protocols/grpc)、[MCP](/protocols/mcp)、[命令行宿主](/protocols/command-line)、[工具与知识库](/ai/tools)
- [授权与权限](/security/authorization)、[工作单元与事务](/persistence/unit-of-work)
- 相关包：[Kernel](/packages/kernel)、[Kernel.Generators](/packages/kernel-generators)、[Protocols.Http](/packages/protocols-http)
- 概念：[动态 API](/concepts/dynamic-api)、[REST 与 OpenAPI](/concepts/rest-openapi)
- 外部：[System.Text.Json 源生成](https://learn.microsoft.com/zh-cn/dotnet/standard/serialization/system-text-json/source-generation)、[JSON Schema](https://json-schema.org/)
