来源：https://framework.docs.xihanfun.com/startup/pipeline

# 执行管道

这一页讲每次调用经过的十一个固定阶段、各阶段由谁提供中间件、中间件的写法与登记方式、同一阶段内的排序规则、应用构建之后成组改动管道的办法，以及怎样打印最终顺序。读完这页，你能在认证、租户、授权、事务等环节前后插入自己的逻辑，并确定它一定排在你期望的位置。前置知识是[依赖注入](/startup/dependency-injection)，中间件的一般概念见[中间件](/concepts/middleware)。

## 概念

认证、限流、校验、事务这些横切逻辑如果靠动态代理拦截器或 AOP 特性实现，顺序由反射与注册细节决定，Native AOT 下还要额外的生成器支撑；靠 ASP.NET Core 中间件实现，又只对 HTTP 有效，gRPC、消息、作业各走一套。

框架把横切逻辑统一成一条与协议无关的管道：阶段的名字与顺序由规范规定，不可增删；每个子系统把自己的中间件挂到对应阶段；同一份管道服务于 HTTP、gRPC、MCP、命令行、消息与作业。最终顺序可打印、可复现。

| | 内核管道 | ASP.NET Core 中间件 | 拦截器 / 动态代理 |
| --- | --- | --- | --- |
| 覆盖的入口 | <span class="xd-good">所有协议、消息、作业、命令行</span> | <span class="xd-bad">只有 HTTP</span> | <span class="xd-mid">被代理的服务</span> |
| 顺序 | <span class="xd-good">固定阶段 + 确定的排序规则，可打印</span> | <span class="xd-mid">按 `Use` 的书写顺序</span> | <span class="xd-bad">取决于注册与反射细节</span> |
| Native AOT | <span class="xd-good">无反射</span> | <span class="xd-good">支持</span> | <span class="xd-bad">需要额外的生成器</span> |
| 失败表达 | <span class="xd-good">写 `Result` / `Error`，宿主按协议翻译</span> | <span class="xd-mid">直接写 HTTP 响应</span> | <span class="xd-mid">抛异常</span> |

### 十一个阶段

> 图：每次调用都按固定顺序穿过十一个阶段，入口不论来自哪种协议，业务都只在 Handle 阶段执行

阶段的名字与顺序由 XiHan 规范（RFC-0004）规定，定义在原语层的 `PipelineStage` 枚举里（`Ingress = 0` 到 `Egress = 10`），不能增删或调换：

| 阶段 | 职责 | 提供中间件的包 |
| --- | --- | --- |
| `Ingress` | 协议消息归一化、构造调用上下文 | 协议适配器在进入管道前完成，框架不在本阶段登记中间件 |
| `Observe` | 追踪、指标、日志、审计 | 内核 `ObserveMiddleware`；`Auditing.*` 的审计中间件 |
| `Resilience` | 截止时间、熔断、限流、并发上限 | 内核 `DeadlineMiddleware`、`ResilienceMiddleware`；配置了分区限流规则时阶段末尾另有缓存 Provider 的 `RateLimitMiddleware` |
| `Authenticate` | 解析主体 | `Security.*` 的 `AuthenticationMiddleware` |
| `Tenant` | 解析租户与隔离上下文 | `MultiTenancy.*` 的 `TenantResolutionMiddleware` |
| `Authorize` | 按权限或策略判定 | `Security.*` 的 `AuthorizationMiddleware`；配置了按主体或租户的分区限流规则时阶段开头另有缓存 Provider 的 `IdentityRateLimitMiddleware` |
| `Validate` | 按操作的 JSON Schema 与 `IValidatableObject` 校验请求 | 内核 `ValidationMiddleware` |
| `Idempotency` | 按幂等键去重 | `Caching.*` 的 `IdempotencyMiddleware` |
| `Transaction` | 开启与提交工作单元，提交前派发领域事件 | `Persistence.*` 的 `UnitOfWorkMiddleware` |
| `Handle` | 执行操作或端点处理器 | 处理器是管道的终点，在本阶段的中间件之后执行 |
| `Egress` | 把结果与错误翻译回协议 | 宿主与协议适配器在管道返回后完成 |

Standard 组合加 HTTP 适配器时，启动日志打印的最终顺序是：

```text
observe      XiHan.Framework.Kernel.Diagnostics.ObserveMiddleware
resilience   XiHan.Framework.Kernel.Pipeline.DeadlineMiddleware
resilience   XiHan.Framework.Kernel.Resilience.ResilienceMiddleware
authenticate XiHan.Framework.Security.Abstractions.Authentication.AuthenticationMiddleware
tenant       XiHan.Framework.MultiTenancy.Abstractions.Resolution.TenantResolutionMiddleware
authorize    XiHan.Framework.Security.Abstractions.Authorization.AuthorizationMiddleware
validate     XiHan.Framework.Kernel.Validation.ValidationMiddleware
idempotency  XiHan.Framework.Caching.Abstractions.Idempotency.IdempotencyMiddleware
transaction  XiHan.Framework.Persistence.Abstractions.UnitOfWork.UnitOfWorkMiddleware
```

中间件属于哪个阶段只取决于登记时给的阶段，与 `UseFeature` 的书写顺序无关。没有装配某个子系统时，对应阶段就是空的，打印时不出现：Minimal 组合只有 Observe、Resilience、Validate 三个阶段有中间件。内核与框架包都不在 `Ingress`、`Handle`、`Egress` 登记中间件，这三个阶段留给应用与插件。

### 一次调用怎样走完管道

1. 协议适配器或派发器为本次调用创建服务作用域与 `InvocationContext`，写入截止时间、Trace、Baggage 与调用来源，操作调用还把操作描述与载荷放进上下文。
2. 调用经 `App.InvokeAsync` 进入管道。内核先设置 `IInvocationAccessor.Current`，并按 Baggage 里的区域安装消息作用域，让调用链里的 `key.L()` 取到调用方语言。
3. 中间件依次执行，每个中间件决定是否调用下一步。拒绝调用的中间件把失败结果写进上下文（`context.SetOutcome(error)`）并直接返回，后续阶段不再执行。
4. 处理器在所有中间件之内执行，结果写进上下文。
5. 管道返回后，宿主读取 `context.FindOutcome()`，把 `Result` 与 `Error` 翻译回协议：HTTP 为 RFC 9457 Problem Details，gRPC 为状态码与 `xihan-error-code` 尾部元数据，命令行为退出码与 stderr。

## 快速开始

一个「维护模式」中间件：开关打开时拒绝所有调用，宿主把它翻译成 503。

```csharp{15-17}
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace Shop.Maintenance;

public sealed class MaintenanceOptions
{
    public bool ReadOnly { get; init; }
}

public sealed class MaintenanceModeMiddleware(MaintenanceOptions options) : IPipelineMiddleware
{
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        if (options.ReadOnly)
        {
            // 写进结果后直接返回：后续阶段与处理器都不执行，宿主把它翻译成 503
            context.SetOutcome(Error.Unavailable("SHOP_UNAVAILABLE_001", ShopMessages.MaintenanceMode));
            return;
        }

        await nextStep(context);
    }
}

public static class ShopMessages
{
    public const string MaintenanceMode = "shop.maintenance.read_only";
}
```

在特性的 `Configure` 里登记，阶段与 `Placement` 二选一地放在阶段开头或末尾（缺省末尾）：

```csharp
public void Configure(FeatureContext context)
{
    context.Services.AddSingleton(new MaintenanceOptions { ReadOnly = true });
    // 归属本特性的清单 ID，内核同时以单例注册中间件类型
    context.AddMiddleware<MaintenanceModeMiddleware>(PipelineStage.Resilience, Placement.End);
}
```

把这个特性加进任一宿主，启动日志的 `resilience` 阶段末尾多出一行 `resilience   Shop.Maintenance.MaintenanceModeMiddleware`（阶段名加中间件的类型全名）；任何请求都得到：

```bash
curl -i -X POST localhost:5000/orders -H "Content-Type: application/json" -d '{"name":"widget","amount":1}'
```

```text
HTTP/1.1 503 Service Unavailable
Content-Type: application/problem+json

{"type":"urn:xihan:error:SHOP_UNAVAILABLE_001","title":"UNAVAILABLE","status":503,
 "detail":"...","instance":"/orders","code":"SHOP_UNAVAILABLE_001","traceId":"..."}
```

`detail` 的文案来自消息键 `shop.maintenance.read_only`，放在应用消息目录的 `Localization/<区域>.json` 里，见[全球化和本地化](/common/localization)。

## 详细用法

### 写中间件的规则

`IPipelineMiddleware` 只有一个方法 `ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)`，`PipelineStep` 是委托 `ValueTask (InvocationContext context)`。

- 中间件在每次调用时从 `context.Services` 解析，不缓存调用级状态；需要作用域服务时在 `InvokeAsync` 里从 `context.Services` 取，见[依赖注入](/startup/dependency-injection#中间件只能依赖单例)。
- 失败用 `Error` 表达并写进上下文，不抛异常；错误码按 `<域>_<KIND>_<NNN>` 文法，文案以消息键引用，见[结果与错误处理](/web/errors)。
- `nextStep` 之后的代码在下游全部完成后执行，可以读 `context.FindOutcome()` 观察结果，但不要改写别的阶段已经写入的结果。
- 调用上下文的安全信息（`context.GetSecurity()`）在 Authenticate 与 Tenant 阶段之后才有值，之前读到的是匿名上下文。
- 要给下游换取消令牌或加 Baggage 时，用 `context.WithCancellation(...)` / `context.WithBaggage(...)` 派生一个上下文传给 `nextStep`，不改原来的上下文，见[调用上下文](/startup/invocation-context)。

### 内置中间件

`XiHan:Kernel:UseBuiltInMiddleware` 为 `true`（缺省）时，内核以自己的清单 ID `xihan.kernel.core` 为归属、在各自阶段开头登记四个中间件：

| 阶段 | 中间件 | 做什么 |
| --- | --- | --- |
| `Observe` | `ObserveMiddleware` | 为每次调用开启名为 `xihan.invoke` 的 Activity，记录 `xihan.invocations` 计数与 `xihan.invocation.duration` 耗时（毫秒），操作调用时都带标签 `xihan.operation`（操作 ID）；把未处理异常转成 `KERNEL_UNEXPECTED_001` 结果（HTTP 为 500，异常记进日志并带 trace-id） |
| `Resilience` | `DeadlineMiddleware` | 按调用的截止时间取消下游：开始时已过期报 `KERNEL_TIMEOUT_001`；截止令牌触发即超时，外部取消报 `KERNEL_CANCELLED_001`；下游写下的取消结果在截止令牌已触发时改写为超时 |
| `Resilience` | `ResilienceMiddleware` | 按操作 ID 的熔断 → 固定窗口限流 → 并发上限，拒绝码 `KERNEL_UNAVAILABLE_004` / `002` / `003`；只作用于带操作描述的调用，没有配置限制的操作直接透传 |
| `Validate` | `ValidationMiddleware` | 按操作的请求 JSON Schema 校验载荷（`KERNEL_VALIDATION_003`），再对实现 `IValidatableObject` 的请求执行自校验（`KERNEL_VALIDATION_004`），不通过不进 Handle |

`ResilienceMiddleware` 的限制在配置节 `XiHan:Kernel:Resilience`：节本身的键是默认策略（`PermitLimit`、`WindowSeconds`、`QueueLimit`、`ConcurrencyLimit`、`ConcurrencyQueueLimit`、`FailureThreshold`、`BreakSeconds`），`Operations:<操作 ID>` 下同名键覆盖该操作；都不写时没有任何限制。语义与取舍见[弹性与限流](/common/resilience)。

`UseBuiltInMiddleware=false` 时四个都不登记，`XiHan:Kernel:Resilience` 也不读取，适用于完全自定义 Observe、Resilience 与 Validate 的宿主。关掉后要自己负责未处理异常的翻译与截止时间。

### 登记中间件

两个入口写进同一个 `PipelineBuilder`，规则相同：

| 入口 | 归属（owner） | 用途 |
| --- | --- | --- |
| 特性 `FeatureContext.AddMiddleware<T>(stage)` / `(stage, placement)` | 特性的清单 ID | 能力包贡献的中间件 |
| 应用 `AppBuilder.ConfigurePipeline(p => p.UseAt<T>(…))`；特性也可以直接用 `FeatureContext.Pipeline` | 调用方给出，缺省 `app`（`PipelineBuilder.AppOwner`） | 应用自己的中间件 |

应用不经特性直接登记时，按类型登记的中间件与特性登记的一样，构建应用时内核以单例补登记进容器；应用自己注册过就沿用它的注册：

```csharp
builder.Services.AddSingleton(new MaintenanceOptions { ReadOnly = false });
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .ConfigurePipeline(pipeline => pipeline.UseAt<MaintenanceModeMiddleware>(PipelineStage.Resilience)));
```

`PipelineBuilder` 的登记方法：

| 方法 | 用途 |
| --- | --- |
| `UseAt<T>(stage)`、`UseAt<T>(stage, placement)`、`UseAt<T>(stage, placement, owner)` | 按类型登记到指定阶段；省略 `placement` 取 `Placement.End`，省略 `owner` 取 `"app"` |
| `Use<T>()` | 不指定阶段，归入 `Transaction` 阶段末尾 |
| `UseInstance<T>(instance, stage[, placement[, owner]])` | 登记一个已创建的实例，不进容器，每次调用用同一个实例 |
| `UseNamedInstance(name, instance, stage[, placement[, owner]])` | 同一类型登记多个实例，按名字区分，打印为 `类型名[名字]` |
| `Before<T, TOther>()`、`After<T, TOther>()` | 同阶段内的次序约束 |
| `Before(名字, 目标)`、`After(名字, 目标)` | 按名字的次序约束：名字是 `UseNamedInstance` 的实例名，或只登记一次的中间件类型全名 |
| `UseOwned(owner, configure)` | 一次登记同一归属的一组中间件与它们的约束，全进或全不进、立即核对；应用构建之后改管道只能用它 |
| `RemoveOwnedBy(owner)` | 按归属撤回登记的全部中间件，返回个数；没有该归属时返回 0 |

清单里的 `Contributes.Pipeline` 用 `PipelineContribution` 声明中间件归属的阶段，供插件宿主与读清单的工具读取；`graph` 与 `pipeline` 命令不读它，打印的是能力图谱与实际登记的管道。真正生效的仍是 `Configure` 里的登记，两者应保持一致。

### 排序规则

> 图：同一阶段内的排序：前四条排出可复现的基准次序，次序约束最后生效；归属的字典序不表达依赖

同一阶段内的中间件按以下顺序排定，结果确定、可复现：

1. `Placement`：`Beginning` 在前，`End` 在后。
2. 归属：按清单 ID（或 `app`）的序数字典序。
3. 登记顺序。
4. 最后应用 `Before` / `After` 约束做稳定拓扑排序：约束只调整必要的相对位置，其余保持基准次序。

内核的内置中间件都登记在各自阶段的开头。注意第 2 条：同样登记在开头、归属字典序更小的中间件（例如归属 `app`）会排在内置中间件之前；要排在它们之后，用 `End` 或写约束。

::: warning 跨包依赖必须写约束
归属字典序只保证结果可复现，不表达依赖：`xihan.basicapp.identity` 会排在 `xihan.security.jwt` 之前。同一阶段里一个中间件要用到另一个包中间件的产出时，必须用 `After` / `Before` 声明。例如应用在 Authenticate 阶段登记了自己的 `SessionGateMiddleware`（应用侧的示例类型，框架没有它），要读 `AuthenticationMiddleware` 认证出的主体，就写 `pipeline.After<SessionGateMiddleware, AuthenticationMiddleware>()`。内核不按清单的 `Requires` 推导中间件次序。约束只在同一阶段内有效，引用别的阶段的中间件报 `KERNEL_PIPELINE_003`。
:::

同一类型默认只能登记一次；需要多个实例时用 `UseNamedInstance`，此时不能再用按类型的 `Before` / `After` 约束它，改用按名字的 `Before(名字, 目标)` / `After(名字, 目标)`。Wasm 插件清单里的 `before` / `after` 就是这样落到管道上的，见 [Wasm 插件](/plugins/wasm)。

报错分两个时机：

| 时机 | 情形 | 错误码 |
| --- | --- | --- |
| 登记时立即报 | 同一类型重复登记、约束的主体未登记或按名字有歧义、按类型约束一个有多个实例的类型 | `KERNEL_PIPELINE_003` |
| 登记时立即报 | 未知阶段 | `KERNEL_PIPELINE_002` |
| 排序时报（`Describe`、`Dump`、`Build`） | 约束目标未登记、同一个名字对应多个中间件、不在同一阶段 | `KERNEL_PIPELINE_003` |
| 排序时报 | 约束成环，消息列出全部仍被卡住的中间件 | `KERNEL_PIPELINE_001` |

排序类错误在第一次排序时抛出：启动时打印管道（Information 级别开启时）或第一次调用构建管道。在 CI 里跑一次 `pipeline` 命令可以提前发现。错误是配置错误，消息是英文原文。

### 运行期改动

应用构建之后，管道可以按归属成组地加进或撤出中间件。Wasm 插件的运行期加载与卸载就是这样把它贡献的中间件接进、撤出管道的；应用一般用不到这两个方法。

```csharp
// pipeline 是装配时拿到的 PipelineBuilder（FeatureContext.Pipeline 或 AppBuilder.Pipeline），应用构建之后仍可以成组改动
// 一组中间件归属同一个清单 ID：组内只能登记这个归属的中间件，约束只能挂在组内的中间件上（目标可以在组外）
pipeline.UseOwned("xihan.plugins.audit", group => group
    .UseNamedInstance("xihan.plugins.audit:trail", new AuditTrailMiddleware(), PipelineStage.Observe, Placement.End, owner: "xihan.plugins.audit")
    .After("xihan.plugins.audit:trail", typeof(ObserveMiddleware).FullName!));

// 撤回同一归属的全部中间件，返回撤回的个数
var removed = pipeline.RemoveOwnedBy("xihan.plugins.audit");
```

- 全进或全不进：回调返回后、撤回之后立即排一次整条管道，约束目标未登记、有歧义、跨阶段（`KERNEL_PIPELINE_003`）或成环（`KERNEL_PIPELINE_001`）就整体还原、抛出，管道不变。
- 一组一个归属：组内登记的归属都必须是 `owner`，组不能嵌套，组内不能撤回。
- 撤回不留悬空约束：别的归属的中间件以约束引用了要撤回的中间件时，`RemoveOwnedBy` 什么都不撤、报 `KERNEL_PIPELINE_003`，先撤回引用方。
- 应用构建之后，`Use*`、`Before` / `After` 单独调用报 `KERNEL_PIPELINE_003`（它们不立即核对，构建之后这样改会让下一次调用才失败）；组内也只能按实例登记，按类型登记的进不了已经建好的容器。
- 管道按版本构建：每次改动版本前进，改动后的第一次调用重建委托（并发的调用只重建一次）。每次调用在进入管道时取一次委托，已经在执行的调用按进入时的管道走完，改动返回之后开始的调用一定经过改动后的管道。
- 同一归属撤回后再成组登记同样的中间件，按排序规则回到原来的位置。
- `PipelineBuilder` 的全部成员线程安全；打印反映当前版本。

### 打印与检查

| 方式 | 输出 |
| --- | --- |
| 启动日志（Information 级别） | `Pipeline:` 后一行一个中间件：阶段名左对齐占 13 列，后接类型全名 |
| 命令行宿主 `pipeline` 命令 | 与启动日志相同 |
| `App.DescribePipeline()`、`PipelineBuilder.Dump()` | 同上，返回字符串 |
| `PipelineBuilder.Describe()` | `MiddlewareDescriptor` 列表：类型 `Middleware`、阶段 `Stage`、`Placement`、归属 `Owner`、名字 `Name` 与按类型的约束 `Before` / `After`（`Type` 列表），按属性读取 |

`PipelineStageExtensions` 给出阶段的清单写法：`All` 是按顺序的全部阶段，`ToManifestName()` 得到小写名（`authenticate`），`TryParse(name, out stage)` 反向解析；清单与插件声明阶段时用的就是这些名字。

### 绕过管道的端点

ASP.NET Core 宿主里，`app.UseXiHan()` 之后映射的最小 API 端点在 Handle 阶段内执行，同样经过认证、租户、授权与事务。探针端点（`MapXiHanHealth`）与标记为绕过管道的端点（`PipelineBypassMetadata`）不经过管道；这类端点需要认证时使用 ASP.NET Core 方案 `XiHan`，见[端点里使用框架](/web/endpoints)与[认证](/security/authentication)。

## 进阶与大型项目

- **按阶段放，不按模块放**：一个中间件挂到哪个阶段由它要读什么、要拦什么决定。要读主体就在 `Authorize` 及以后；要在事务之外就在 `Transaction` 之前；只做观测的放 `Observe`。
- **跨团队的中间件写约束**：几个团队各自的能力包往同一阶段挂中间件时，相互依赖一律写 `Before` / `After`，不要靠清单 ID 的字典序碰巧排对。
- **CI 里比对管道**：和图谱一样，把 `pipeline` 命令的输出存进仓库，管道顺序的变化在评审时就能看到。
- **性能**：管道委托按版本构建一次、所有调用共享；中间件按类型每次调用从容器解析，单例的解析开销很小。不要在中间件里做每次调用都要的重活（读文件、建连接），放进单例在启动时准备好。
- **只对部分调用生效**：读操作描述或 `FindOrigin()` 判断，不相关的直接 `await nextStep(context)`。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `IPipelineMiddleware` | 写自己的中间件 |
| `FeatureContext.AddMiddleware<T>` | 能力包把中间件挂到阶段，归属为清单 ID |
| `AppBuilder.ConfigurePipeline` | 应用自己的中间件与约束，归属缺省 `app` |
| `Placement`、`Before` / `After` | 控制阶段内位置 |
| `UseOwned` / `RemoveOwnedBy` | 运行期成组接入、撤出（插件宿主用） |
| `UseBuiltInMiddleware=false` | 换掉内置的 Observe、截止时间、Resilience、Validate 四个中间件 |

写成能力包发布的完整流程见[能力包与中间件](/extending/feature)。

## 常见问题

### 我想在授权之后、事务之前做一件事，挂到哪个阶段

挂到 `Validate` 或 `Idempotency` 阶段，用 `Placement` 决定在阶段内的开头或末尾。阶段之间的顺序是固定的，所以挂在 `Authorize` 之后的任何阶段都保证能读到已判定的主体与租户。

### 能不能只对某些操作生效

管道对每次调用都执行，中间件自己决定是否放行：读 `context` 里的操作描述或 `FindOrigin()` 判断来源与目标，不相关的调用直接 `await nextStep(context)`。框架不提供按操作挂中间件的注册方式，这样做保证顺序只由阶段决定。

### 我的中间件排到了内置中间件前面

它也登记在阶段开头，而归属的字典序更小（应用直接登记时归属是 `app`）。改用 `Placement.End`，或写 `After<我的中间件, DeadlineMiddleware>()` 这类约束。

### 怎样在测试里验证中间件的短路行为

用 `XiHan.Framework.Testing` 的 `TestHost.StartAsync` 装配只含你的特性的应用，再 `InvokeAsync` 传一个标记「是否到达」的处理器，断言结果与标记，见[单元与集成测试](/testing/basics)。

## 延伸阅读

- 包参考：[Kernel](/packages/kernel)、[Primitives](/packages/primitives)
- 下一页：[调用上下文](/startup/invocation-context)，看中间件与处理器共享的那个对象里有什么
- 各阶段的细节：[数据校验](/web/validation)（Validate）、[弹性与限流](/common/resilience)（Resilience）、[工作单元与事务](/persistence/unit-of-work)（Transaction）、[分布式锁与幂等](/caching/locks)（Idempotency）、[审计](/common/auditing)（Observe）、[日志与可观测性](/common/observability)
- 概念：[中间件](/concepts/middleware)、[微内核](/concepts/microkernel)
- 官方文档：[ASP.NET Core 中间件](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/middleware/)、[RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457)
