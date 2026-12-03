来源：https://framework.docs.xihanfun.com/packages/auditing-abstractions

# XiHan.Framework.Auditing.Abstractions

审计的抽象包：Observe 阶段的审计中间件、处理器补充动作、资源与细节的扩展、查询契约 `IAuditTrail` 与选项。读完这页，我们知道一次调用在什么条件下被记成审计事件，也能写出自己的审计存储 Provider。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Auditing.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `auditing.trail@1`（`AuditingCapabilities.Trail`、`AuditingCapabilities.Version`），本包不提供；Provider 是 `Auditing.InMemory`、`Auditing.Database` |
| 特性入口 | 无；被选中的 Provider 在装配时调用 `AddAuditing()` |
| 配置节 | `XiHan:Auditing` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`、`Microsoft.Extensions.Configuration.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable（全部公开类型 `[ApiLevel(Stable, "5.0")]`；内核里的 `AuditEvent`、`IAuditSink` 同为 Stable） |

## 概述

审计事件 `AuditEvent` 与接收器 `IAuditSink` 定义在内核的 `XiHan.Framework.Kernel.Diagnostics` 命名空间：内核默认注册一个丢弃全部事件的接收器，没有装配审计时管道照常工作。本包补上产生事件与读回事件的部分：

- **`AuditMiddleware`**：挂在 Observe 阶段末尾，包住之后的全部阶段。调用结束后决定要不要记录、记成什么，然后交给接收器。
- **`AuditInvocationExtensions`**：处理器和中间件在调用期间写入动作、资源名与细节，中间件在调用结束时读取。
- **`IAuditTrail`**：按时间、动作、主体、租户、trace-id、资源、成败过滤，按写入顺序升序分页。

本包不存储任何东西。应用代码只引用这里的扩展与查询契约，存储换成哪个 Provider 都不用改业务代码。用法的完整讲解见[审计](/common/auditing)。

## 何时使用

| 场景 | 选择 |
| --- | --- |
| 处理器里补充动作、资源、细节，或查询审计 | 引用本包（两个 Provider 都传递引用它） |
| 开发、测试、单实例只看近期 | 装配 [Auditing.InMemory](/packages/auditing-inmemory)；`Profiles.Full` 已带 |
| 生产、要留存、多实例共享、管理界面查询 | 装配 [Auditing.Database](/packages/auditing-database) |
| 写进专门的日志平台、数据仓库或归档存储 | 自写 Provider，见下文「扩展与二次开发」 |

## 安装与启用

```bash
dotnet add package XiHan.Framework.Auditing.Abstractions
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包没有特性入口，装配一个 Provider 才会挂上中间件：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<InMemoryAuditingFeature>());
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Auditing:Selection` | `Protected` / `All` / `None`（不区分大小写） | `Protected` | 没有显式动作时记哪些操作 |
| `XiHan:Auditing:IncludeSuccesses` | bool | `true` | 为 `false` 时只记失败，显式动作同样适用 |
| `XiHan:Auditing:Exclude` | 字符串列表：操作 ID，或以 `*` 结尾的前缀（`profile.*`、`my-*`） | 空 | 按 `Selection` 挑出的操作命中即不记；显式动作照记 |

```json
{ "XiHan": { "Auditing": { "Selection": "All", "IncludeSuccesses": false, "Exclude": [ "permissions.current", "profile.*" ] } } }
```

`AuditingOptions.FromConfiguration` 在 `AddAuditing()` 时读取一次，值不合法抛出 `ArgumentException`，应用在装配阶段失败：

- `Selection`、`IncludeSuccesses` 的值无法解析。
- `Exclude` 写成单个值而不是列表（环境变量写 `XiHan__Auditing__Exclude__0`）。
- `Exclude` 的某一项是空白、单独的 `*`、`*` 不在末尾，或含大写与其他字符。每一项要么是合法的操作 ID，要么是「小写资源名 + 可选的 `.` 与动作前缀 + `*`」。消息指出配置键与那一项。

在代码里构造 `AuditingOptions { Exclude = … }` 时，`init` 访问器做同样的校验。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `AuditingCapabilities` | 能力 ID `auditing.trail` 与接口版本 1 |
| `AuditingOptions` | `Selection`、`IncludeSuccesses`、`Exclude`；`ConfigurationSection` 为 `XiHan:Auditing`；`FromConfiguration(IConfiguration)` |
| `AuditSelection` | `Protected`（契约声明了 `Permission` 或 `Policy`）、`All`、`None`（只记显式动作） |
| `AuditingFeatureContextExtensions` | `AddAuditing(this FeatureContext)`：注册消息目录 `auditing` 与选项，把 `AuditMiddleware` 挂到 Observe 阶段末尾 |
| `Pipeline.AuditMiddleware` | Observe 阶段末尾的审计中间件，由 `AddAuditing()` 登记，应用不直接使用 |
| `Pipeline.AuditInvocationExtensions` | `SetAuditAction`、`SetAuditResource`、`AddAuditDetail`，以及读取用的 `FindAuditAction`、`FindAuditResource`、`FindAuditDetails`（返回此刻的只读副本） |
| `Trail.IAuditTrail` | `QueryAsync(AuditQuery, CancellationToken)` → `Result<AuditPage>` |
| `Trail.AuditQuery` | 过滤项 `From`、`To`、`Action`、`Principal`、`Tenant`、`TraceId`、`Resource`、`Succeeded`，分页 `PageSize`（缺省 100）、`ContinuationToken`；常量 `MaxPageSize`（1000）、`Revision`（1）；`Validate(int supportedRevision)`、`Matches(AuditEvent)` |
| `Trail.AuditPrincipalFilter` | `Any`（缺省，不过滤）、`Anonymous`（只要匿名）、`Of(principalId)`；`IsAny`、`PrincipalId`、`Matches(string?)` |
| `Trail.AuditTenantFilter` | `Any`（缺省，不过滤）、`Global`（只要不属于任何租户的事件）、`Of(tenantId)`；`IsAny`、`TenantId`、`Matches(string?)` |
| `Trail.AuditPage` | `Items`（按写入顺序升序）与 `ContinuationToken`（没有下一页为 `null`） |
| `AuditingErrors`、`AuditingMessages` | 错误码与消息键，见下文「行为与限制」 |

内核里的相关类型：

| 类型 | 说明 |
| --- | --- |
| `Kernel.Diagnostics.AuditEvent` | `Timestamp`、`Action`、`Outcome`、`TraceId`、`Resource`、`PrincipalId`、`TenantId`、`Details` |
| `Kernel.Diagnostics.IAuditSink` | `WriteAsync(AuditEvent, CancellationToken)`：有界、不阻塞、不抛出，返回只表示已接收 |
| `Kernel.Security.ResourceName` | `SetAuditResource` 的参数：`Partition`、`Service`、`Tenant`（`null` 为全局资源）、`Type`、`Id`，文本形式 `xrn:<partition>:<service>:<tenant>:<type>/<id>` |

## 使用示例

在处理器里补充资源与原因，动作沿用操作 ID：

```csharp
using XiHan.Framework.Auditing.Abstractions.Pipeline;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace MyApp.Orders;

public sealed record CancelOrderRequest(string Id, string Reason);

public sealed record CancelOrderResponse(string Id);

[Operation("orders.cancel", Expose = Expose.Http, Permission = "orders.write")]
public sealed class CancelOrder : IOperation<CancelOrderRequest, CancelOrderResponse>
{
    public ValueTask<Result<CancelOrderResponse>> HandleAsync(CancelOrderRequest request, InvocationContext context)
    {
        // 动作取操作 ID（orders.cancel），这里只补资源与原因
        context.SetAuditResource(new ResourceName("global", "orders", context.GetSecurity().Tenant?.Id, "order", request.Id));
        context.AddAuditDetail("reason", request.Reason);
        return ValueTask.FromResult(Result.Success(new CancelOrderResponse(request.Id)));
    }
}
```

非操作调用（作业、消息处理器）显式声明动作就会被记录。测试里可以这样验证：

```csharp
[Fact]
public async Task ExplicitAction_IsRecorded()
{
    await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryAuditingFeature>());

    // 非操作调用没有动作就不记录；显式声明后一定记录
    await host.InvokeAsync(static context =>
    {
        context.SetAuditAction("reports.rebuild");
        return ValueTask.CompletedTask;
    });

    var trail = host.Services.GetRequiredService<IAuditTrail>();
    var page = (await trail.QueryAsync(new AuditQuery { Action = "reports.rebuild" }, CancellationToken.None)).ValueOrThrow();
    Assert.Single(page.Items);
}
```

`TestHost` 来自 `XiHan.Framework.Testing`，见[单元与集成测试](/testing/basics)。分页查询的完整写法见[审计](/common/auditing#查询)。

## 记录条件

中间件在调用结束时依次判定：

> 图：AuditMiddleware 在调用结束时依次判定：先找动作，再看成功的调用要不要记，最后写进接收器

- **动作**：处理器或中间件调用过 `SetAuditAction` 的，取显式动作，不看 `Selection` 与 `Exclude`；否则只看操作调用：`All` 选中全部操作，`Protected` 选中契约声明了 `Permission` 或 `Policy` 的操作，`None` 一个也不选；选中后再去掉 `Exclude` 命中的操作，动作取操作 ID。非操作调用没有显式动作不记录。
- **结果**：管道写入的 outcome 优先；没写入而抛出了 `OperationCanceledException` 记 `KERNEL_CANCELLED_001`，其他异常记 `KERNEL_UNEXPECTED_001`（异常是 `FrameworkException` 时它的错误作为内层错误），异常照常向外抛；正常返回却没写结果视为成功。
- **成功是否记录**：`IncludeSuccesses` 为 `false` 时成功的调用到此为止，显式动作也不例外。
- **主体**：已认证时取 `Principal.Id`，否则取 Baggage 的 `xihan.principal`。
- **租户**：解析出租户时取 `TenantContext.Id`；Tenant 阶段没有运行过时回退到 Baggage 的 `xihan.tenant`，运行过就不回退（被它拒绝的调用没有租户）。
- **写入**：`Timestamp` 取 `TimeProvider` 的 UTC 时刻；`WriteAsync` 传 `CancellationToken.None`，被取消的调用同样记录。

`Exclude` 的前缀匹配按序数比较、区分大小写，`profile.*` 命中 `profile.get`、`profile.update`，不命中 `profiles.get`；`my-*` 命中资源名以 `my-` 开头的全部操作。

## 行为与限制

- 接收器抛出的异常以 Error 级记一条日志（`The audit sink failed to record '{Action}' for invocation '{TraceId}'.`），不影响调用结果。这是兜底：契约要求 `WriteAsync` 不抛出。
- 显式动作不能只有空白、有控制字符（`char.IsControl`，含换行）或孤立的代理项，否则 `SetAuditAction` 抛 `ArgumentException`：动作是程序给的，不合法是编程错误。从外部输入拼动作的代码先去掉控制字符，用 `UnicodeText.HasLoneSurrogate` 判断代理项。
- 细节的键不能只有空白或有孤立的代理项，否则 `AddAuditDetail` 抛 `ArgumentException`。值是 `JsonNode?`，追加时深拷贝并固化成 `JsonElement`，之后再改传入的节点不影响事件；同名覆盖。事件的 `Details` 是 `IReadOnlyDictionary<string, JsonElement>`，内存与数据库读回同一类型。
- `SetAuditResource` 存 `ResourceName` 的 `xrn:` 文本，可按 `AuditQuery.Resource` 精确查询。`ResourceName` 构造时校验各段文法：租户段传 `null` 表示全局资源，传空串会抛 `ArgumentException`。
- 事件不带调用来源 `InvocationOrigin`，需要时由应用写进细节，见[审计](/common/auditing#记录调用来源)。
- 查询：过滤项取交集，字符串都是区分大小写的精确匹配，`From`、`To` 两端包含；页大小 1 到 1000，缺省 100；续页令牌由实现自行生成与校验。`Validate` 先核对修订号：查询用到了 Provider 编译时不认识的条件，返回 `KERNEL_VALIDATION_007`。

| 错误码 | 消息键 | 英文模板 | 含义 |
| --- | --- | --- | --- |
| `AUDITING_VALIDATION_001` | `auditing.query.invalid` | `The audit query is invalid: {reason}` | 页大小越界、起止颠倒或续页令牌不可识别 |
| `AUDITING_UNAVAILABLE_001` | `auditing.trail.unavailable` | `The audit trail is unavailable: {reason}` | 审计存储不可达 |

消息目录 `auditing` 随包内置各区域的文案，由 `AddAuditing()` 注册。

## 扩展与二次开发

自写存储 Provider 的步骤与 `InMemoryAuditingFeature` 相同，通用写法见[写一个 Provider](/extending/provider)：

1. 清单声明 `Provides = [new CapabilityDeclaration(AuditingCapabilities.Trail, AuditingCapabilities.Version)]`、`Kind = ManifestKind.Provider`、`Role = ManifestRole.Provider`，依赖 `kernel.hosting@1` 与存储需要的能力。
2. `Configure` 里把存储登记为单例；`context.Node.IsSelectedFor(AuditingCapabilities.Trail)` 为真时，用 `TryAddSingleton` 把同一个实例登记为 `IAuditSink` 与 `IAuditTrail`。特性先于内核的默认注册配置，所以 `TryAdd` 能先于丢弃实现占住接收器。
3. 同一分支里调用 `context.AddAuditing()`。没被选中时不要调用，否则中间件会挂两次。
4. `WriteAsync` 必须有界、不阻塞调用路径、不抛出：接收不下（队列满、已停止）或落地失败时自己丢弃、计数并节流告警。
5. `QueryAsync` 先调用 `query.Validate(AuditQuery.Revision)`，续页令牌不可识别时返回 `AUDITING_VALIDATION_001`，存储不可达时返回 `AUDITING_UNAVAILABLE_001`；结果按写入顺序升序。
6. 测试项目继承 `Auditing.Conformance` 的 `AuditTrailConformance` 并通过全部用例。

下面是一个写进归档存储的骨架，后台任务从 `Pending` 取事件写出：

```csharp
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Auditing.Abstractions;
using XiHan.Framework.Auditing.Abstractions.Trail;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Diagnostics;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace MyApp.Auditing;

public sealed class ArchiveAuditTrail : IAuditSink, IAuditTrail
{
    // 有界队列：满了丢新到的并计数，不阻塞调用路径
    private readonly Channel<AuditEvent> _queue = Channel.CreateBounded<AuditEvent>(new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.Wait });
    private long _dropped;

    public long DroppedCount => Interlocked.Read(ref _dropped);

    // 后台任务从这里取事件写进归档存储
    public ChannelReader<AuditEvent> Pending => _queue.Reader;

    public ValueTask WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        if (!_queue.Writer.TryWrite(auditEvent))
        {
            Interlocked.Increment(ref _dropped);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<Result<AuditPage>> QueryAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var validation = query.Validate(AuditQuery.Revision);
        if (validation.IsFailure)
        {
            return ValueTask.FromResult<Result<AuditPage>>(validation.Error!);
        }

        if (query.ContinuationToken is { } token && !long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return ValueTask.FromResult<Result<AuditPage>>(Error.Validation(AuditingErrors.QueryInvalid, AuditingMessages.QueryInvalid, MessageArguments.Of(("reason", "continuation token is not recognized"))));
        }

        // 按 query 的过滤项查归档存储，按写入顺序升序、多取一条判断下一页
        return ValueTask.FromResult(Result.Success(new AuditPage { Items = [] }));
    }
}

public sealed class ArchiveAuditingFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "myapp.auditing.archive",
        Package = "MyApp",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(AuditingCapabilities.Trail, AuditingCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(ArchiveAuditingFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddSingleton<ArchiveAuditTrail>();
        if (context.Node.IsSelectedFor(AuditingCapabilities.Trail))
        {
            // 特性先于内核的默认注册配置，TryAdd 能先于丢弃实现占住接收器
            context.Services.TryAddSingleton<IAuditSink>(static sp => sp.GetRequiredService<ArchiveAuditTrail>());
            context.Services.TryAddSingleton<IAuditTrail>(static sp => sp.GetRequiredService<ArchiveAuditTrail>());
            context.AddAuditing();
        }
    }
}
```

一致性测试只需给出接收器与查询端，套件的六个用例覆盖写入顺序与全部字段、过滤取交集、续页、非法查询、取消的令牌不抛出、全局与匿名的过滤：

```csharp
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Auditing.Abstractions.Trail;
using XiHan.Framework.Auditing.Conformance;
using XiHan.Framework.Auditing.InMemory;
using XiHan.Framework.Kernel.Diagnostics;

namespace MyApp.Tests;

public sealed class MyAuditTrailConformanceTests : AuditTrailConformance
{
    private sealed class Fixture : AuditTrailFixture
    {
        // 换成自己的实现；同一个实例既是接收器也是查询端
        private readonly InMemoryAuditTrail _trail = new(new InMemoryAuditingOptions(), NullLoggerFactory.Instance);

        public override IAuditSink Sink => _trail;

        public override IAuditTrail Trail => _trail;
    }

    protected override Task<AuditTrailFixture> CreateFixtureAsync() => Task.FromResult<AuditTrailFixture>(new Fixture());
}
```

写入只进队列的实现，夹具里的接收器要在写入后立即落库，套件写完就查；写法见 [Auditing.Database](/packages/auditing-database#扩展与二次开发)。套件与向量的总览见[一致性套件与门禁](/testing/conformance)。

除了换存储，常见的扩展是写一个管道中间件，为每次调用补充统一的细节，见[审计](/common/auditing#记录调用来源)。

## 常见问题

### 只装了本包，为什么什么都没记

本包没有特性入口，中间件由被选中的 Provider 调用 `AddAuditing()` 挂上。没有装配 Provider 时，内核的接收器丢弃全部事件，`IAuditTrail` 也没有注册。

### 两个 Provider 都装了会记两份吗

不会。能力图谱只为 `auditing.trail` 选中一个 Provider：显式 Provider（如 `Auditing.Database`）顶替 `role: default` 的内存实现，没被选中的那个既不占接收器也不挂中间件。选择规则见[能力图谱与 Provider](/startup/capabilities#选择-provider)。

### `SetAuditAction` 写在哪里都行吗

只要在 `AuditMiddleware` 读取之前写进同一个调用上下文：处理器、任何阶段的中间件在调用下游之前写都可以。在 Observe 之外（Ingress）的中间件于下游返回之后再写就晚了，那时审计已经记完；处理器启动的后台任务在调用结束之后写，同样读不到。

### 查询为什么要先调 `Validate`

`AuditQuery` 以后可能增加条件。`Validate(AuditQuery.Revision)` 把 Provider 编译时认识的修订号与查询实际用到的条件比较：老 Provider 遇到新条件时返回 `KERNEL_VALIDATION_007`，而不是悄悄忽略条件、返回比预期多的数据。

## 相关

- [审计](/common/auditing)
- [Auditing.InMemory](/packages/auditing-inmemory)
- [Auditing.Database](/packages/auditing-database)
- [Kernel](/packages/kernel)
- 规范：RFC-0015《审计》
