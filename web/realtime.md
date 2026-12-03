来源：https://framework.docs.xihanfun.com/web/realtime

# 实时通信

这页讲怎样在 XiHan 应用里做实时推送：直接使用 ASP.NET Core SignalR，Hub 的认证交给内核已装配的认证处理器，Hub 方法里照常调用操作，多实例部署时用消息子系统把事件送到持有连接的实例。读完这页，我们能接入一个带认证的 Hub，并知道框架在这件事上做了什么、没做什么。

前置知识：[端点里使用框架](/web/endpoints#绕过管道的端点)、[认证](/security/authentication)与[发布与订阅](/messaging/pubsub)。

## 概念

WebSocket、Server-Sent Events（SSE）这类长连接和一次请求一次响应的调用不一样：连接可能持续几小时，不能受截止时间约束，应用正在停止时也不该被 503 打断，所以它们不能进内核管道。可一旦不进管道，Authenticate 阶段就管不到它们，而 Hub 又确实需要知道连接方是谁，否则推送会发给错误的人。

框架不包装 SignalR，也没有自己的 WebSocket、SSE 实现或推送抽象。它只解决衔接上的三件事：

- 让绕过管道的端点能用内核的认证处理器认证：ASP.NET Core 认证方案 `XiHan`。
- 让 Hub 方法能以连接的凭据建调用上下文，经完整管道调用操作。
- 让业务事件经消息子系统送到持有连接的实例：竞争订阅与广播订阅。

推送本身、连接与分组、横向扩展的背板都用 ASP.NET Core 现成的能力。

> 图：实时通信的分工：推送与连接用 SignalR 自己的能力，框架只负责认证衔接、在 Hub 里调用操作与跨实例送达事件

| 事项 | 由谁提供 |
| --- | --- |
| Hub、`MapHub`、`IHubContext<THub>`、分组、客户端库 | ASP.NET Core 共享框架自带的 SignalR，不需要额外的框架包 |
| SSE 端点 | ASP.NET Core 自带的能力；框架只负责它的认证 |
| Hub 与 SSE 端点的认证 | `Hosting.AspNetCore` 的认证方案 `XiHan`，复用内核已装配的 `ICredentialHandler`（JWT、OpenID Connect、ApiKey） |
| 会话是否仍有效 | 应用实现 `IInvocationAuthenticationFilter` |
| 在 Hub 里调用操作 | `HttpInvocation.CreateContext(httpContext, services)` 加 `IOperationInvoker` |
| 跨实例推送 | SignalR 自己的背板（如 Redis）或托管服务；业务事件经消息子系统送达 |
| Hub 基类、连接登记表、推送抽象 | 框架不提供 |

怎么选：要双向通信、分组、自动重连与多种传输回退时用 SignalR；只要服务端到客户端一个方向（进度、通知流）时 SSE 更轻。两者在框架里一视同仁：都是绕过管道的长连接端点，认证都走方案 `XiHan`，查询串令牌规则相同。

## 快速开始

在 Standard 组合上加一个需要认证的 Hub，三步：

1. `AddSignalR()`，并用 `AddAuthentication().AddXiHan(...)` 登记方案 `XiHan`；浏览器的 WebSocket 与 EventSource 带不了请求头，把 Hub 的路径前缀登记进 `QueryTokenPaths`。
2. `UseAuthentication()`、`UseAuthorization()` 放在 `UseXiHan()` 之前。
3. 映射 Hub 时用 `PipelineBypassMetadata.BypassXiHanPipeline(...)` 标注绕过内核管道，授权策略指定方案 `XiHan`。

```csharp{12-15,19-21,23-24}
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Hosting.AspNetCore.Authentication;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Profiles.Standard;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan.UseStandardProfile());

builder.Services.AddSignalR();
// 查询串 access_token 只在 /hubs 下接受：查询串会进访问日志与代理日志
builder.Services.AddAuthentication().AddXiHan(options => options.QueryTokenPaths.Add("/hubs"));
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.UseXiHan();

PipelineBypassMetadata.BypassXiHanPipeline(app.MapHub<NotificationHub>("/hubs/notifications"))
    .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = InvocationAuthenticationDefaults.AuthenticationScheme });

app.Run();

public sealed class NotificationHub : Hub;
```

主体沿用[端点里使用框架](/web/endpoints#快速开始)里 `appsettings.json` 的内存 API Key。启动后用 SignalR 的协商请求验证认证：

```bash
curl -i -X POST "localhost:5000/hubs/notifications/negotiate?negotiateVersion=1"
curl -i -X POST "localhost:5000/hubs/notifications/negotiate?negotiateVersion=1" -H "Authorization: ApiKey dev-alice-key"
```

第一条得到 401，响应头 `WWW-Authenticate: ApiKey`，正文为空（握手的质询由 ASP.NET Core 认证中间件写，不是 Problem Details）；第二条得到 200 与协商结果，`availableTransports` 列出 `WebSockets`、`ServerSentEvents`、`LongPolling`。

能带请求头的客户端（.NET、移动端）以 `Authorization` 头连接。浏览器客户端以 `/hubs/notifications?access_token=<令牌>` 连接，查询串令牌一律按 `Bearer` 方案处理，所以要装配以 `Bearer` 工作的 Provider（`Security.Jwt` 或 `Security.OpenIdConnect`）；只有 ApiKey 处理器时，`?access_token=dev-alice-key` 同样得到 401。连接成功后 `Context.UserIdentifier` 在 Hub 里可用，值是内核主体的 ID。

## 详细用法

### 方案 XiHan 的规则

方案的生效范围、取凭据的顺序、路径前缀的校验、主体的转换与登记方式，见[端点里使用框架](/web/endpoints#绕过管道的端点)的规则表，Hub 与 SSE 端点同样适用。几条与实时通信直接相关的：

- 方案只认带 `PipelineBypassMetadata` 的端点。忘了 `BypassXiHanPipeline` 时 Hub 走进内核管道，方案不给结果，握手按 `RequireAuthorization` 被拒。
- 查询串令牌只给带不了请求头的客户端用：查询串会进入访问日志与代理日志，所以 `QueryTokenPaths` 要限定到 Hub 的前缀，而不是整个站点；前缀不能为空也不能是 `/`。
- 只在握手时认证一次，连接建立后的消息不逐条认证。
- 声明转成 `ClaimsPrincipal`，`ClaimTypes.NameIdentifier` 是主体 ID，角色声明类型取 `XiHan:Security:RoleClaim`（缺省 `role`），所以 Hub 上的 `[Authorize(Roles = "editor")]` 按内核主体的角色判定。

### 会话门禁

令牌在有效期内、但对应的会话已经注销时，方案 `XiHan` 本身认不出来。应用实现 `IInvocationAuthenticationFilter` 做这类核对：内核处理器认证成功后按登记顺序调用，任一返回失败即 401。框架不判定会话，会话状态由应用提供。

```csharp
using XiHan.Framework.Hosting.AspNetCore.Authentication;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;

// 应用自己的会话表
public interface ISessionStatus
{
    bool IsActive(string sessionId);
}

public sealed class SessionGate(ISessionStatus sessions) : IInvocationAuthenticationFilter
{
    public ValueTask<Result> AuthenticatedAsync(Principal principal, InvocationContext context)
    {
        // 会话已注销按凭据无效拒绝：客户端据 401 重新登录
        var active = principal.ClaimValues("sid").All(sessions.IsActive);
        return ValueTask.FromResult(active ? Result.Success() : Result.Failure(Error.Denied(SecurityErrors.InvalidCredential, SecurityMessages.InvalidToken)));
    }
}
```

```csharp
builder.Services.AddSingleton<IInvocationAuthenticationFilter, SessionGate>();
```

`ISessionStatus` 是应用自己的接口，示例只说明挂点的写法。挂点只作用于方案 `XiHan`；管道内的会话门禁仍由应用写成 Authenticate 阶段的中间件，见[执行管道](/startup/pipeline)。

### 在 Hub 里调用操作

Hub 方法不在内核管道里，`HttpContext.FindXiHanContext()` 在这里是无值。要执行操作时以连接的 `HttpContext` 建调用上下文，再交给 `IOperationInvoker`。下例调用[操作契约](/web/operations#快速开始)里的 `todos.list`：

```csharp
using Microsoft.AspNetCore.SignalR;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Operations;

public sealed class TodosHub(IOperationInvoker operations, IServiceProvider services) : Hub
{
    public async Task<TodoListResponse> GetTodos()
    {
        var http = Context.GetHttpContext() ?? throw new HubException("The connection has no HTTP context.");
        // 凭据按方案 XiHan 的同一规则带上；调用经完整管道：重新认证、按契约授权、记审计
        var call = HttpInvocation.CreateContext(http, services);
        var result = await operations.InvokeAsync<ListTodosRequest, TodoListResponse>(call, ListTodos.Id, new ListTodosRequest(Done: null));
        return result.TryGetValue(out var todos) ? todos : throw new HubException(result.Error?.Code);
    }
}
```

上下文用 Hub 方法自己的服务作用域（构造函数注入的 `IServiceProvider`），不记入 `HttpContext.Items`。每次调用都重新认证，长连接上的令牌过期后，新的调用会被拒绝；失败结果是 `Result`，Hub 方法自己决定怎样告知客户端，上例把错误码放进 `HubException`。操作的调用器与错误码见[操作契约](/web/operations#在进程内调用操作)。

### 跨实例推送

`IHubContext<THub>` 只能推给连在本实例上的连接。多实例部署时：

- 推到其他实例上的连接要靠 SignalR 自己的横向扩展，如 Redis 背板或托管的 SignalR 服务；框架不提供背板。
- 业务事件借消息子系统跨进程送达。缺省的竞争订阅是工作队列，每条消息只交给一个实例的处理器（至少一次），这个实例经 `IHubContext<THub>` 推送，背板再转给其他实例上的连接。事件随业务数据在同一事务里写出时，用发件箱。

```csharp
using Microsoft.AspNetCore.SignalR;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

public sealed class TodoPushHandler(IHubContext<NotificationHub> hub) : IMessageHandler
{
    public async ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        await hub.Clients.All.SendAsync("todoChanged", delivery.Envelope.Subject, context.CancellationToken);
        return Result.Success();
    }
}
```

```csharp
using XiHan.Framework.Messaging.Abstractions;

builder.Services.AddMessageHandler<TodoPushHandler>("todos");
```

消息处理器经完整管道执行，信封扩展属性里的租户在这里已经进入调用上下文，按租户分组推送时从 `context.GetSecurity().Tenant` 取。主题、处理器与发件箱见[发布与订阅](/messaging/pubsub)与[领域事件与发件箱](/messaging/domain-events)。

有些事要在每个实例上各做一次，例如吊销会话后断开连在各个实例上的连接、清掉各实例的本地缓存：背板只转发推送，断不了别的实例上的连接。用广播订阅（`SubscriptionMode.Broadcast`）：发起的实例发布一条消息，每个在线实例的处理器各收到一份，各自处理连在自己身上的连接。

```csharp
using System.Text.Json.Serialization;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

// 应用自己的连接登记：断开本实例上属于这些会话的连接
public interface ILocalConnections
{
    ValueTask DisconnectAsync(IReadOnlyCollection<string> sessionIds, CancellationToken cancellationToken);
}

public sealed class SessionsRevokedHandler(ILocalConnections connections) : IMessageHandler
{
    public async ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        // 数据是被吊销的会话 ID；每个实例只断自己的连接，没有连接时什么也不做
        var sessionIds = System.Text.Json.JsonSerializer.Deserialize(delivery.Envelope.Data.Span, RealtimeJsonContext.Default.StringArray) ?? [];
        await connections.DisconnectAsync(sessionIds, context.CancellationToken);
        return Result.Success();
    }
}

[JsonSerializable(typeof(string[]))]
public sealed partial class RealtimeJsonContext : JsonSerializerContext;
```

```csharp
builder.Services.AddMessageHandler<SessionsRevokedHandler>("sessions.revoked", SubscriptionMode.Broadcast);
```

广播是尽力而为：实例不在线、重启、与代理断开期间的消息收不到（它上线时本来也没有这些连接），不回放历史；重试到上限后丢弃并记日志，不进死信。只装了内存代理的单实例部署里，广播就是本进程收到一次。两种订阅方式的完整语义见[发布与订阅](/messaging/pubsub#订阅方式)。

## 进阶与大型项目

- **连接与业务分开部署**：连接数大时把 Hub 放在单独的一组实例上，业务实例只发布消息，Hub 实例订阅后推送；两组实例共用同一个消息代理与 SignalR 背板。
- **按租户分组**：在 `OnConnectedAsync` 里按 `Context.User` 的租户声明把连接加入分组，推送时 `Clients.Group(...)`，不要推给 `All` 再让客户端过滤。
- **令牌寿命**：方案只在握手时认证，令牌过期不会断开已建立的连接。需要及时失效时，配合会话门禁与广播订阅主动断开，或让客户端在令牌刷新后重连。
- **查询串令牌只开到 Hub 前缀**：访问日志、反向代理日志里会留下查询串，令牌要短寿命，`QueryTokenPaths` 不要开到整个站点。
- **反向代理**：WebSocket 要求代理转发 `Upgrade` 头并放宽空闲超时；会话保持与否取决于是否只用 WebSocket 传输，见 SignalR 的横向扩展文档。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `IInvocationAuthenticationFilter` | 握手认证成功后的会话门禁 |
| `InvocationAuthenticationOptions.QueryTokenPaths` | 允许查询串令牌的路径前缀 |
| `HttpInvocation.CreateContext(httpContext, services)` | 在 Hub 或 SSE 端点里以连接的凭据建调用上下文 |
| `IOperationInvoker` | 从 Hub 方法调用操作，经完整管道 |
| `IMessageHandler` + `SubscriptionMode` | 把业务事件送到持有连接的实例 |

自己写 SSE 端点时同样用 `PipelineBypassMetadata.BypassXiHanPipeline` 标注，`RequireAuthorization` 指定方案 `XiHan`；要写错误响应时用 `ProblemResponse`，见[端点里使用框架](/web/endpoints#返回错误)。

## 常见问题

### 框架有没有 Hub 基类或者「给某个用户推消息」的服务

没有。SignalR 自带的 `IHubContext<THub>`、`Clients.User(userId)`、`Clients.Group(name)` 已经够用，`UserIdentifier` 就是内核主体的 ID。连接与用户、租户的对应关系由应用自己在 `OnConnectedAsync` 里登记（例如按租户加入分组），框架不替应用维护这张表。

### 令牌过期了，已建立的连接会断吗

不会自动断。方案 `XiHan` 只在握手时认证，连接建立后的消息不逐条认证；Hub 方法里经 `HttpInvocation.CreateContext` 发起的内核调用会重新认证，令牌过期后这些调用被拒，Hub 可以据此断开连接。要主动吊销，用上文的广播订阅让每个实例断开自己身上的连接。

### 浏览器连接总是 401

浏览器只能用查询串传令牌，查询串令牌按 `Bearer` 处理：确认装配了 `Security.Jwt` 或 `Security.OpenIdConnect`，Hub 的路径在 `QueryTokenPaths` 的某个前缀下，`access_token` 只出现一次。只有 ApiKey 处理器时浏览器连接不上。

### Hub 方法里能不能直接注入仓储读数据，不经过操作

技术上可以，但会绕过认证、租户、授权与事务：Hub 方法没有调用上下文，租户过滤与审计都不会发生。读写业务数据一律经 `IOperationInvoker` 调用操作，Hub 只做连接与推送。

## 延伸阅读

- 相关包：[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Messaging.Abstractions](/packages/messaging-abstractions)、[Security.Jwt](/packages/security-jwt)
- 下一页：[规范化接口文档](/web/openapi)，从同一份操作契约发布 OpenAPI 文档
- 相关章节：[端点里使用框架](/web/endpoints)、[认证](/security/authentication)、[发布与订阅](/messaging/pubsub)、[领域事件与发件箱](/messaging/domain-events)
- 官方文档：[ASP.NET Core SignalR 概述](https://learn.microsoft.com/zh-cn/aspnet/core/signalr/introduction)、[SignalR 的横向扩展](https://learn.microsoft.com/zh-cn/aspnet/core/signalr/scale)、[MDN：WebSocket API](https://developer.mozilla.org/zh-CN/docs/Web/API/WebSockets_API)、[MDN：服务器发送事件](https://developer.mozilla.org/zh-CN/docs/Web/API/Server-sent_events)
