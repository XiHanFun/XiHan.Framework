来源：https://framework.docs.xihanfun.com/common/auditing

# 审计

这一章讲框架怎样把一次调用记成审计事件、哪些调用会被记录、处理器怎样补充动作与资源、怎样按条件分页查询，以及内存与数据库两种存储怎么选。读完后，我们能给应用加上「谁在什么时候对什么做了什么、结果如何」的操作日志，并知道生产环境里怎样控制数据量、保留与告警。前置知识是[执行管道](/startup/pipeline)、[操作契约](/web/operations)与[调用上下文](/startup/invocation-context)。

## 审计是什么

审计记录回答一个固定的问题：**谁**（主体、租户）在**什么时候**对**什么**（资源）做了**什么**（动作），**结果**如何。合规检查、安全分析与客服排障都要它。它和日志、链路不是一回事：

| | 审计事件 | 日志 | 链路与指标 |
| --- | --- | --- | --- |
| 面向谁 | 业务、合规、安全 | 开发与运维 | 运维与容量规划 |
| 粒度 | 每次被选中的调用一条，字段固定 | 任意多条，自由文本 | 每次调用一个 Span、计数与耗时 |
| 保留 | 按合规要求，常以月、年计 | 天到周 | 采样后保留，天到周 |
| 能不能丢 | 尽量不丢，但不能拖垮业务 | 可以按级别丢 | 可以按比例采样 |

靠业务代码在每个处理器里手写一条操作日志，格式不一、容易漏，而且被认证、授权、校验拒绝的请求根本到不了处理器。框架把审计放进管道：Observe 阶段的 `AuditMiddleware` 包住之后的全部阶段，调用结束时按规则生成事件，拒绝与失败同样被记下；处理器只在需要时补充动作名、资源与细节；事件交给有界的接收器，查询有统一契约，存储可换。

> 图：审计中间件包住 Observe 之后的全部阶段：调用结束时按规则生成事件，写进有界的接收器，再由查询契约分页读回

内核定义了审计事件 `AuditEvent` 与接收器 `IAuditSink`，默认注册的接收器丢弃全部事件。审计子系统在此之上补三件事：

- `AuditMiddleware`：挂在 Observe 阶段末尾，也就是内核的 `ObserveMiddleware` 之内，决定是否生成事件。
- 调用上下文上的 `SetAuditAction`、`SetAuditResource`、`AddAuditDetail`：让处理器补充信息。
- 查询契约 `IAuditTrail`：按条件分页读回。

能力 `auditing.trail@1` 的 Provider 同时实现 `IAuditSink` 与 `IAuditTrail`，被能力图谱选中时占住 `IAuditSink`、注册消息目录与选项，再把 `AuditMiddleware` 挂上管道。

**适合**：记录受保护操作的调用、登录与导出这类敏感动作、被拒绝的访问尝试。**不适合**：字段级的数据变更历史（审计事件只有管道产生的这一种，没有实体变更审计；要记录改了哪些字段，由处理器用 `AddAuditDetail` 写进细节，或在领域事件里自行实现）、高频只读接口的访问统计（用指标，见[日志与可观测性](/common/observability)）。

## 快速开始

`Profiles.Full` 已经装配默认实现 `InMemoryAuditingFeature`。用 `Profiles.Standard` 或自己组合时显式装配：

```bash
dotnet add package XiHan.Framework.Auditing.InMemory
```

```csharp
// 接在第一个应用的 Program.cs 上，只多一行 UseFeature
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<InMemoryAuditingFeature>()   // using XiHan.Framework.Auditing.InMemory;
    .UseFeature<OrdersFeature>());
```

`Program.cs` 的其余部分见[第一个应用](/getting-started/first-app)。一个受权限保护的操作，装配后不写任何审计代码就会被记录；下面再把导出报表记成单独的动作，带上资源名与行数：

```csharp
using XiHan.Framework.Auditing.Abstractions.Pipeline;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace MyApp.Orders;

public sealed record ExportOrdersRequest(string Month);

public sealed record ExportOrdersResponse(int Rows);

[Operation("orders.export", Expose = Expose.Http, Permission = "orders.read")]
public sealed class ExportOrders : IOperation<ExportOrdersRequest, ExportOrdersResponse>
{
    public ValueTask<Result<ExportOrdersResponse>> HandleAsync(ExportOrdersRequest request, InvocationContext context)
    {
        var rows = 1200;

        // 动作缺省是操作 ID；导出报表单独命名，查询时按动作区分
        context.SetAuditAction("orders.export-report");
        // 没有租户时租户段传 null（全局资源），不要传空串
        context.SetAuditResource(new ResourceName("global", "orders", context.GetSecurity().Tenant?.Id, "report", request.Month));
        context.AddAuditDetail("month", request.Month);
        context.AddAuditDetail("rows", rows);

        return ValueTask.FromResult(Result.Success(new ExportOrdersResponse(rows)));
    }
}
```

请求与响应类型要登记到项目里的 `JsonSerializerContext`，操作由 `Kernel.Generators` 生成登记代码，写法见[操作契约](/web/operations)；`OrdersFeature` 登记权限与生成的操作，写法见下文「记录调用来源」。运行后：

- 调用 `orders.export` 成功时，审计里多一条 `Action = orders.export-report`、`Resource = xrn:global:orders:<租户>:report/<月份>`（没有租户时租户段为空）、`Details` 含 `month` 与 `rows` 的事件。
- 没有 `orders.read` 权限的调用被授权阶段拒绝，同样留下一条 `Outcome` 为失败、错误码是授权错误码的事件。
- 内存实现缺省还把每条事件以 Information 级写成一行日志：

```text
info: XiHan.Framework.Auditing.InMemory.InMemoryAuditTrail[0]
      Audit orders.export-report success by alice in tenant acme on xrn:global:orders:acme:report/2026-11 (5978653a746fa20f0dce9f4a2f954bac).
```

## 审计事件

一条 `AuditEvent` 的字段与来源：

| 字段 | 类型 | 来源 |
| --- | --- | --- |
| `Timestamp` | `DateTimeOffset` | 调用结束时 `TimeProvider` 的 UTC 时刻 |
| `Action` | `string` | 显式声明的动作；没有时是当前操作的 ID |
| `Outcome` | `Result` | 管道写入的结果，见下文「结果怎么取」 |
| `TraceId` | `string` | 调用上下文的 trace-id，与 Problem Details、日志、链路一致 |
| `Resource` | `string?` | `SetAuditResource` 写入的 `xrn:` 资源名 |
| `PrincipalId` | `string?` | 认证后的主体 ID；为空表示匿名 |
| `TenantId` | `string?` | 解析出的租户 ID；为空表示不属于任何租户 |
| `Details` | `IReadOnlyDictionary<string, JsonElement>?` | `AddAuditDetail` 追加的键值，值是 JSON，经任何接收器写入再读回都是同一类型 |

事件本身不带调用来源（远端地址、User-Agent）与请求、响应的内容。需要的由应用写进细节，见下文「记录调用来源」。

## 哪些调用会被记录

中间件先找动作：处理器调用过 `SetAuditAction` 的，无论选择规则如何都记录；否则只看操作调用（上下文里有操作描述），按 `XiHan:Auditing:Selection` 决定。经 `UseXiHan()` 的普通端点、消息派发、作业运行这类不是操作的调用，没有显式动作就不记录。

| `Selection` | 记录的操作 |
| --- | --- |
| `Protected`（缺省） | 需要授权的操作：契约声明了 `Permission` 或 `Policy`（只用策略保护的操作同样记录） |
| `All` | 全部操作 |
| `None` | 只记显式声明了动作的调用 |

`IncludeSuccesses` 缺省为 `true`；设为 `false` 后成功的调用不记录，只留失败，显式动作同样适用。两个键的值不区分大小写，取值不合法时装配阶段抛出 `ArgumentException`，应用启动失败。完整的判定顺序见 [Auditing.Abstractions](/packages/auditing-abstractions#记录条件)。

### 按操作排除

`Protected` 会把只用 `authenticated` 策略保护的只读查询也记下来（当前用户的权限、会话角色、我的登录日志……），前端每次加载都调的接口会让审计表涨得很快。`XiHan:Auditing:Exclude` 列出不想记的操作：

```json
{
  "XiHan": {
    "Auditing": {
      "Exclude": [ "permissions.current", "profile.*", "my-*" ]
    }
  }
}
```

- 每项是操作 ID（精确匹配），或以 `*` 结尾的前缀：`profile.*` 是资源 `profile` 的全部操作，`my-*` 是资源名以 `my-` 开头的全部操作；按序数比较，区分大小写。
- 只作用于按 `Selection` 挑出的操作：处理器调用了 `SetAuditAction` 的调用照样记录，排除不压掉代码要求留痕的动作。
- 不配置、或列表为空时不排除任何操作。
- 必须写成列表（环境变量写 `XiHan__Auditing__Exclude__0`）；写成单个值、某一项是空白、单独的 `*`、`*` 不在末尾、大写或其他字符，读选项时抛出 `ArgumentException`（消息指出配置键与那一项），应用启动失败。
- 不核对操作是否已登记：模块可以按配置开关，插件的操作可能在启动之后才登记，列了不存在的操作只是不命中。

## 补充动作、资源与细节

三个扩展都在 `XiHan.Framework.Auditing.Abstractions.Pipeline` 命名空间，可以在处理器里调用，也可以在排在 `AuditMiddleware` 之内的任何中间件里调用：

| 扩展 | 规则 |
| --- | --- |
| `SetAuditAction(action)` | 动作不能为空白，也不能有控制字符（含换行，能在日志里伪造一行）或孤立的代理项，否则抛 `ArgumentException`；声明后这次调用不受 `Selection` 与 `Exclude` 影响，非操作调用也记录；`IncludeSuccesses = false` 时成功的调用仍然不记 |
| `SetAuditResource(resource)` | 参数是 `ResourceName`，事件里存它的 `xrn:<partition>:<service>:<tenant>:<type>/<id>` 文本；全局资源的租户段传 `null`（文本里为空），传空串会因不合文法抛 `ArgumentException` |
| `AddAuditDetail(key, value)` | 键不能为空白，也不能有孤立的代理项，否则抛 `ArgumentException`；同名覆盖；值是 `JsonNode?`，字符串、数值、布尔、日期与 `Guid` 都能直接传（隐式转换），`null` 记为 JSON null；追加时即固化，事件里读回的是 `JsonElement` |

对应的读取方法 `FindAuditAction`、`FindAuditResource`、`FindAuditDetails`（返回此刻的只读副本）供中间件与测试使用。

::: warning 细节里不放敏感数据
细节原样进存储与日志（`LogEvents` 开启时日志里没有细节，但存储里有）。口令、令牌、身份证号、完整的请求体都不要写进细节；需要关联时写 ID 或摘要。
:::

## 结果怎么取

事件的 `Outcome` 按以下顺序确定：

1. 管道里已经写入结果的，用写入的结果。被授权拒绝、校验失败、处理器返回失败的调用都在这一步，错误码就是管道里的错误码。
2. 没有写入结果而抛出了异常的，记为失败：取消记 `KERNEL_CANCELLED_001`，其他异常记 `KERNEL_UNEXPECTED_001`。异常继续向外抛给 `ObserveMiddleware`，由它转成调用结果。
3. 正常返回却没有写结果的，记为成功。

写接收器时不带调用的取消令牌，被取消的调用同样留下记录。`IAuditSink.WriteAsync` 的契约与日志接收器相同：有界、不阻塞调用路径，返回只表示已接收；不抛出，接收不下或落地失败时由实现自己丢弃、计数并节流告警。两个内置实现的写入都不等待存储。接收器违反契约抛出的异常只以 Error 级写一条日志（`The audit sink failed to record '{Action}' for invocation '{TraceId}'.`），不改变调用结果。

`AuditMiddleware` 排在 `ObserveMiddleware` 之内：XGI 入口（gRPC、MCP、命令行 `invoke` 等）在 Observe 阶段定结果之前编码响应，编码失败时调用方拿到 `KERNEL_UNEXPECTED_001`，而审计看到的仍是编码之前的结果，见 [Kernel](/packages/kernel#行为与限制)。

## 主体与租户从哪里来

事件在调用结束时构造，此时 Authenticate 与 Tenant 阶段已经把安全上下文写好。中间件先看安全上下文，再按需回退到 Baggage：

- **主体**：已认证时取 `Principal.Id`，否则取 Baggage 的 `xihan.principal`，都没有为空（匿名）。
- **租户**：解析出租户时取 `TenantContext.Id`；Tenant 阶段没有运行过时（没有装配多租户，或调用在它之前就被拒绝）回退到 Baggage 的 `xihan.tenant`。
- 装配了多租户时 Tenant 阶段裁定过租户，被它拒绝的调用（租户不存在、已禁用、文法不对）记为没有租户。调用方自报的租户在结果的错误参数 `tenantId` 里，不会让失败的调用落进它自报的租户的审计。

HTTP 加 JWT 或 API Key 的调用走安全上下文这条路；HTTP 宿主会删掉调用方 `baggage` 请求头里的 `xihan.principal` 与 `xihan.tenant`，匿名的 HTTP 调用因此记为没有主体，不会被调用方自报的主体冒名。插件协议、消息派发、命令行这类只带 Baggage 的调用走回退路径。认证中间件不把主体回写到 Baggage：Baggage 是跨进程传播的载体，不是进程内状态的副本。

## 记录调用来源

审计事件本身不带来源字段。需要远端地址、User-Agent 或路由模板时，由应用读调用来源 `InvocationOrigin` 写进细节；它的成员见[调用上下文](/startup/invocation-context#调用来源)。中间件登记在 Ingress 阶段开头：Ingress 在 Observe 之外，被认证或授权拒绝的调用也能带上来源。

```csharp
using XiHan.Framework.Auditing.Abstractions.Pipeline;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace MyApp.Orders;

public sealed class AuditOriginMiddleware : IPipelineMiddleware
{
    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        if (context.FindOrigin().TryGetValue(out var origin))
        {
            context.AddAuditDetail("remoteAddress", origin.RemoteAddress);
            context.AddAuditDetail("userAgent", origin.UserAgent);
        }

        return nextStep(context);
    }
}
```

`OrdersFeature` 的 `Configure` 登记中间件、权限与生成的操作，清单的 `Contributes.Permissions` 里同样写上两个权限码：

```csharp
public void Configure(FeatureContext context)
{
    context.AddPermission(new PermissionDefinition("orders.read", "Read orders"));
    context.AddPermission(new PermissionDefinition("orders.write", "Write orders"));
    // Ingress 在 Observe 之外：被认证或授权拒绝的调用也带上来源细节
    context.AddMiddleware<AuditOriginMiddleware>(PipelineStage.Ingress, Placement.Beginning);
    context.AddGeneratedOperations();
}
```

`AddGeneratedOperations()` 由 `Kernel.Generators` 生成在项目的根命名空间（这里是 `MyApp`）。特性与清单的完整写法见[特性与清单](/startup/features)。中间件对每一个调用都会写细节，包括不会被记录的调用；细节只在上下文里，不被记录就随调用结束丢弃。

## 查询

`IAuditTrail.QueryAsync(AuditQuery, CancellationToken)` 返回 `Result<AuditPage>`。过滤项全部可选、取交集，结果按写入顺序升序；`AuditPage.ContinuationToken` 不透明，没有下一页时为 `null`，把它原样放进下一次查询的 `ContinuationToken` 即可续读。

| `AuditQuery` 成员 | 说明 |
| --- | --- |
| `From`、`To` | 时间范围，两端都包含；`From` 晚于 `To` 时查询不合法 |
| `Action`、`TraceId`、`Resource` | 区分大小写的精确匹配；`Resource` 是 `xrn:` 文本，查某个资源的全部历史 |
| `Principal` | `AuditPrincipalFilter`：缺省 `Any` 不过滤，`Anonymous` 只要匿名调用，`Of(id)` 只要某个主体 |
| `Tenant` | `AuditTenantFilter`：缺省 `Any` 不过滤，`Global` 只要不属于任何租户的事件，`Of(id)` 只要某个租户 |
| `Succeeded` | `true` 只取成功，`false` 只取失败 |
| `PageSize` | 缺省 100，取值 1 到 `AuditQuery.MaxPageSize`（1000） |
| `ContinuationToken` | 上一页返回的续页令牌 |

下例逐页统计某租户一段时间内失败调用的动作分布，只保留计数：

```csharp
using XiHan.Framework.Auditing.Abstractions.Trail;
using XiHan.Framework.Primitives;

namespace MyApp.Orders;

public sealed class FailureStatistics(IAuditTrail trail)
{
    // 逐页读取，只保留按动作的计数，不把整段审计装进内存
    public async ValueTask<Result<IReadOnlyDictionary<string, int>>> CountByActionAsync(string tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var query = new AuditQuery { Tenant = AuditTenantFilter.Of(tenantId), From = from, To = to, Succeeded = false, PageSize = AuditQuery.MaxPageSize, ContinuationToken = token };
            var page = await trail.QueryAsync(query, cancellationToken);
            if (!page.TryGetValue(out var current))
            {
                return page.Error!;
            }

            foreach (var auditEvent in current.Items)
            {
                counts[auditEvent.Action] = counts.GetValueOrDefault(auditEvent.Action) + 1;
            }

            token = current.ContinuationToken;
        }
        while (token is not null);

        return Result.Success<IReadOnlyDictionary<string, int>>(counts);
    }
}
```

`FailureStatistics` 以 `builder.Services.AddSingleton<FailureStatistics>()` 登记。查询不合法返回 `AUDITING_VALIDATION_001`，存储不可达返回 `AUDITING_UNAVAILABLE_001`，错误码表见 [Auditing.Abstractions](/packages/auditing-abstractions#行为与限制)。

::: warning 审计记录是平台级数据
审计记录不实现 `IMultiTenant`，`IAuditTrail` 不按当前租户自动过滤。给租户管理员看的界面必须显式传 `Tenant = AuditTenantFilter.Of(…)`，并且用当前调用方的租户，不要用请求参数里的；数据库存储里独立库租户的记录也落在应用的默认连接，靠租户列区分（规范 RFC-0015《审计》）。
:::

## 选择存储

> 图：两种内置存储的取舍：开发与单实例用内存，生产留痕与多实例共享用数据库

两个实现同时装配时，显式 Provider 顶替 `role: default` 的内存实现，内存实现既不绑定接收器也不挂中间件。选择建议：

- **开发、测试、单实例且只看近期**：`Auditing.InMemory`，零依赖，`Profiles.Full` 已带。
- **生产、要留存、多实例、管理界面要查**：`Auditing.Database`，与应用共用持久化 Provider。
- **要进专门的日志平台或数据仓库**：自写 Provider，见下文「扩展」。

### 内存存储

`Auditing.InMemory` 是默认实现：一个有界环形缓冲保留最近 `Capacity` 条事件（缺省 10000），满了丢最旧的。序号持续递增并用作续页令牌，最旧的记录被淘汰后已发出的令牌仍然有效。`LogEvents` 缺省开启，每条事件以 Information 级写一条日志，字段是动作、结果（成功为 `success`，失败为错误码）、主体、租户、资源与 trace-id。数据只在单个进程里，重启即失。细节见 [Auditing.InMemory](/packages/auditing-inmemory)。

### 数据库存储

`Auditing.Database` 依赖 `persistence.relational@1`，事件以 `AuditRecord` 经仓储落库，装配后顶替内存实现：

```bash
dotnet add package XiHan.Framework.Auditing.Database
```

```csharp
using SqlSugar;
using XiHan.Framework.Auditing.Database;
using XiHan.Framework.Persistence.SqlSugar;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    }))
    .UseFeature<DatabaseAuditingFeature>());
```

连接串来自绑定 `db`，写法见[资源绑定](/configuration/bindings)与[持久化与 Provider](/persistence/overview)。它的要点：

- `WriteAsync` 只把事件放进容量为 `QueueCapacity` 的队列，不等待、不抛出；后台攒够 `BatchSize` 条或到 `FlushIntervalSeconds` 就一次批量写入。
- 队列满了丢新到的并计入 `DroppedCount`；落库失败只记 Error 日志、计入 `FailedCount` 并丢弃该批，不重试：存储不可用时重试只会堆积，审计不能反过来拖垮业务。
- 读写都不经管道，在根提供者的新作用域里直接开一个不带租户的工作单元，返回即提交，不加入调用方的事务。审计在调用结束后才知道结果，此时 Transaction 阶段已经提交或回滚，失败的调用同样要记。
- 停止时先停循环、再停止接收，然后把队列里剩余的事件刷完。

写入流程、表结构、索引与四个计数见 [Auditing.Database](/packages/auditing-database)。

## 配置

```json
{
  "XiHan": {
    "Auditing": {
      "Selection": "Protected",
      "IncludeSuccesses": true,
      "Exclude": [ "permissions.current" ],
      "InMemory": { "Capacity": 10000, "LogEvents": true },
      "Database": { "QueueCapacity": 10000, "BatchSize": 100, "FlushIntervalSeconds": 1, "LogEvents": true }
    }
  }
}
```

| 键 | 类型 | 缺省 | 所属包 |
| --- | --- | --- | --- |
| `XiHan:Auditing:Selection` | `Protected` / `All` / `None` | `Protected` | [Auditing.Abstractions](/packages/auditing-abstractions#配置) |
| `XiHan:Auditing:IncludeSuccesses` | bool | `true` | 同上 |
| `XiHan:Auditing:Exclude` | 字符串列表 | 空 | 同上 |
| `XiHan:Auditing:InMemory:Capacity` | int，大于 0 | 10000 | [Auditing.InMemory](/packages/auditing-inmemory#配置) |
| `XiHan:Auditing:InMemory:LogEvents` | bool | `true` | 同上 |
| `XiHan:Auditing:Database:QueueCapacity` | int，大于 0 | 10000 | [Auditing.Database](/packages/auditing-database#配置) |
| `XiHan:Auditing:Database:BatchSize` | int，大于 0 | 100 | 同上 |
| `XiHan:Auditing:Database:FlushIntervalSeconds` | 秒，大于 0，可带小数 | 1 | 同上 |
| `XiHan:Auditing:Database:LogEvents` | bool | `true` | 同上 |

上面写出的都是缺省值。只有被选中的 Provider 的那一节生效；取值不合法时装配阶段抛出 `ArgumentException`，应用启动失败。

## 大型项目建议

**先估数据量。** 每天的审计条数约等于「被选中操作的调用量 × 失败或成功的比例」。`Protected` 加上 `Exclude` 去掉高频只读查询，通常比 `All` 少一到两个数量级；只关心失败与敏感动作时用 `IncludeSuccesses = false`，再对登录、导出、删除这类动作显式 `SetAuditAction`，它们不受这个开关之外的规则影响。

**保留与归档由应用负责。** 框架只追加、不删除审计记录，也没有内置的过期清理。按合规要求定保留期，用定时作业（见[作业与计划](/scheduling/jobs)）按 `Timestamp` 把过期的行导出到冷存储再删除，`Timestamp` 上有索引；量大的库用数据库自己的按月分区，删除整个分区比逐行删除便宜得多。归档前先确认没有审计查询还在读这段时间。

**控制写入压力。** 数据库实现一批一次 `AddRangeAsync`：峰值每秒几千条时把 `BatchSize` 调到几百，`QueueCapacity` 按「峰值速率 × 能容忍的存储停顿秒数」估算；队列只在内存里，进程崩溃会丢掉还没落库的事件，`FlushIntervalSeconds` 越短丢得越少。审计表最好与业务表分开连接或分开库（审计与业务共用 `persistence.relational@1` 的 Provider，分库按[资源绑定](/configuration/bindings)配置），避免审计的批量写入与业务事务争锁。

**多实例。** 各实例写同一张表，`Sequence` 取「上一个加一」与 UTC 时钟刻度的较大者，跨实例只按时钟大致有序。保持各节点时钟同步（NTP），续页才不会因为时钟偏差跳过别的节点刚写入、序号更小的记录；要严格的全局顺序时，查询按 `Timestamp` 范围分段读取。

**告警。** 审计丢了不影响业务，所以必须主动看：

- 日志：`Audit event '…' was dropped …`（Warning，10 秒最多一条）与 `Persisting a batch of … audit events failed`（Error）都要进告警。
- 指标：把数据库实现的 `PendingCount`、`PersistedCount`、`FailedCount`、`DroppedCount` 接到应用自己的 `Meter`，示例见 [Auditing.Database](/packages/auditing-database#使用示例)；`DroppedCount` 或 `FailedCount` 增长即告警，`PendingCount` 长期接近 `QueueCapacity` 说明存储跟不上。
- 健康：审计不可用不改变应用健康等级，清单不声明健康条目；需要在 `/health/details` 里看到时，应用自己写一个 `IHealthContributor`，示例见 [Auditing.Database](/packages/auditing-database#扩展与二次开发)。

**安全。** 查询接口只开放给有专门权限的管理员，租户管理员只能查自己的租户；审计表的写权限只给应用账号，运维账号只读，避免审计记录被事后改写。

## 扩展

- **自写存储 Provider**：实现 `IAuditSink` 与 `IAuditTrail`，被选中后调用 `AddAuditing()`，并通过 `Auditing.Conformance` 的 `AuditTrailConformance`，步骤与骨架代码见 [Auditing.Abstractions](/packages/auditing-abstractions#扩展与二次开发)，通用写法见[写一个 Provider](/extending/provider)。
- **补充统一的细节**：写一个管道中间件，在 Ingress 或 Observe 阶段为每次调用追加细节（来源、客户端版本），写法见上文「记录调用来源」与[能力包与中间件](/extending/feature#写一个管道中间件)。
- **计数与健康**：数据库实现公开四个计数，接指标与健康条目见 [Auditing.Database](/packages/auditing-database)。

## 与其他能力的关系

- 可观测性：`LogEvents` 的日志经 `Microsoft.Extensions.Logging` 输出，装配 OpenTelemetry 导出后随日志信号一起导出，见[日志与可观测性](/common/observability)；审计事件与链路共享同一个 trace-id，可以从审计事件跳到链路。
- 多租户：审计不参与租户分片，见[租户分片与分库](/multi-tenancy/sharding)。
- 测试：自写 Provider 继承 `Auditing.Conformance` 的 `AuditTrailConformance` 并通过全部用例，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 怎样查某次请求的审计

Problem Details、日志与审计事件共用 trace-id：拿到请求返回的 `traceId`，用 `AuditQuery { TraceId = … }` 精确查到那一条，再到链路系统看同一个 trace。

### 我的操作为什么没有被记录

依次检查：操作契约有没有声明 `Permission` 或 `Policy`（缺省的 `Protected` 只记需要授权的操作）；是否被 `Exclude` 的某一项命中；`IncludeSuccesses` 是否为 `false`；是不是普通端点或消息处理器（非操作调用只记显式动作）；有没有装配审计 Provider（没装配时内核的接收器丢弃全部事件）。用数据库实现时还要等一个刷写周期，测试里可以调用 `DatabaseAuditTrail.FlushAsync`。

### 被拒绝的请求为什么没有主体或租户

认证失败的调用没有已认证的主体；HTTP 宿主不信任调用方写在 `baggage` 头里的主体与租户，所以记为匿名。被 Tenant 阶段拒绝的调用记为没有租户，调用方自报的租户在错误参数 `tenantId` 里。

### 审计存储挂了，业务会受影响吗

不会。写入只进内存队列，不等待存储；队列满了丢弃并告警，落库失败只记日志。代价是这段时间的审计会丢，所以要按上文「大型项目建议」配好告警。

### 能把请求体整个记进审计吗

框架不这么做：请求体可能很大，也常带敏感字段。需要时在处理器里挑出关键字段写进细节；完整内容的留存交给专门的日志平台，并做好脱敏。

## 相关包与下一步

- [Auditing.Abstractions](/packages/auditing-abstractions)：事件、扩展、查询契约与选项
- [Auditing.InMemory](/packages/auditing-inmemory)：默认实现与容量
- [Auditing.Database](/packages/auditing-database)：数据库实现、表结构与计数
- 规范：RFC-0015《审计》
- 外部参考：[.NET 中的日志记录](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/logging)
- 下一页：[日志与可观测性](/common/observability)
