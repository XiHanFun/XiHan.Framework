来源：https://framework.docs.xihanfun.com/extending/feature

# 能力包与中间件

这一页讲框架的三条扩展轴各写什么，然后动手写一个应用自己的能力包（清单、权限码、操作登记）和一个管道中间件（阶段、位置与相对次序），再讲包 ID、清单 ID、能力 ID、错误码与健康项的命名规则，以及怎样替换框架的实现。读完你能把业务代码按能力包组织，并在管道的任一阶段插入自己的逻辑。前置知识是[特性与清单](/startup/features)与[执行管道](/startup/pipeline)。

## 概念

业务代码如果只是一堆 `AddXxx` 扩展方法和散落的端点，依赖什么、贡献什么、在哪个阶段生效都看不出来，`xihan graph` 也画不出它。框架把能力包作为扩展的主轴：业务代码与 Provider 一样是实现 `IFeature` 的特性，清单写依赖的能力与贡献点，`Configure` 里显式登记服务、权限、中间件、操作与消息处理，内核按能力图谱装配，不靠扫描、标记接口或拦截器。管道按固定阶段执行，中间件挂在某个阶段、按声明的次序排列，所以横切逻辑有确定的位置，能被工具展示，也能被测试宿主验证。

> 图：三条扩展轴接进内核的位置不同：能力包进能力图谱，插件经协议握手接进管道与登记表，协议适配器把登记表发布到线协议上

| 轴 | 写什么 | 怎样装配 | 适用 |
| --- | --- | --- | --- |
| 能力包 | 实现 `IFeature` 的特性与它的清单：子系统的 Provider、应用自己的业务能力包（操作、中间件、权限、消息处理） | 随应用编译，`UseFeature<T>()`；内核按清单的能力 ID 求解能力图谱后显式装配 | 绝大多数扩展 |
| 插件 | `kind: plugin` 的独立制品：进程内程序集、Wasm 模块或任意语言的子进程 | 运行期按目录发现、宿主授予权限、隔离运行（[插件总览](/plugins/overview)） | 第三方代码、不可信代码、跨语言实现、远程 Provider |
| 协议 | 协议适配器：把操作登记表里的契约发布到一种线协议上 | 作为能力包装配，在宿主上映射端点 | 需要现成协议之外的线协议 |

能力包是主轴：Provider 与业务代码都是特性，差别只在清单（Provider 的写法见[写一个 Provider](/extending/provider)）。插件不进入能力图谱，靠握手声明的操作、订阅与（Wasm 的）中间件接进宿主。协议适配器读 `OperationRegistry` 里的 `OperationDescriptor`（契约与 JSON Schema），按 `Expose` 过滤，把请求解码为 `OperationRequest`，经 `IOperationInvoker.InvokeAsync` 走完整管道，再把 `OperationResponse` 编码回线协议。`Expose` 的协议标志是固定枚举（`Http`、`Grpc`、`Mcp`、`CommandLine`、`Ai`），没有为第三方协议预留标志位，第三方协议适配器自己决定发布范围；现成的协议见 [gRPC](/protocols/grpc)、[MCP](/protocols/mcp)、[CloudEvents](/protocols/cloudevents) 与[命令行宿主](/protocols/command-line)。

## 快速开始：写一个应用能力包

一个「便签」能力包：依赖持久化与授权，定义一个权限码，贡献一个操作与一个中间件。

### 写操作契约

请求、响应与序列化上下文，加一个标注 `[Operation]` 的操作类；`Kernel.Generators` 在编译期生成登记代码与 JSON Schema（[Kernel.Generators](/packages/kernel-generators)）：

```csharp
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace Contoso.Notes;

public sealed record CreateNoteRequest([Required, StringLength(80)] string Title);

public sealed record NoteResponse(Guid Id, string Title);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CreateNoteRequest))]
[JsonSerializable(typeof(NoteResponse))]
internal sealed partial class NotesJsonContext : JsonSerializerContext;

// 契约：操作 ID、稳定性、暴露到哪些协议、调用方要持有的权限码
[Operation("notes.create", Stability = Stability.Preview, Expose = Expose.Http | Expose.Mcp, Permission = "notes.write")]
public sealed class CreateNote : IOperation<CreateNoteRequest, NoteResponse>
{
    public ValueTask<Result<NoteResponse>> HandleAsync(CreateNoteRequest request, InvocationContext context)
    {
        Result<NoteResponse> result = new NoteResponse(Guid.CreateVersion7(), request.Title);
        return ValueTask.FromResult(result);
    }
}
```

### 写特性与清单

清单写依赖的能力与贡献点，`Configure` 里登记权限码、中间件与生成的操作：

```csharp
using Contoso.Correlation;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Security.Abstractions;

namespace Contoso.Notes;

public sealed class NotesFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.contoso.notes",
        Package = "Contoso.Notes",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(PersistenceCapabilities.Relational, PersistenceCapabilities.Version),
            new CapabilityRequirement(SecurityCapabilities.Authorization, SecurityCapabilities.Version),
        ],
        Contributes = new Contributions
        {
            Pipeline = [new PipelineContribution(typeof(RequireCorrelationMiddleware).FullName!, PipelineStage.Validate)],
            Permissions = ["notes.write"],
        },
        Entry = typeof(NotesFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 权限码先登记，操作契约里的 Permission 才能引用；引用了没登记的码，装配完成时启动失败（KERNEL_VALIDATION_005）
        context.AddPermission(new PermissionDefinition("notes.write", "Write notes"));
        context.AddMiddleware<RequireCorrelationMiddleware>(PipelineStage.Validate);
        // Kernel.Generators 从 [Operation] 生成的登记代码与 JSON Schema，在项目的 RootNamespace 里
        context.AddGeneratedOperations();
    }
}
```

### 装配并运行

应用里 `builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<NotesFeature>())`，再 `app.MapXiHanOperations()`：

- `notes.create` 按路由约定成为 `POST /notes`，同一份契约也出现在 MCP 的 tool 列表里；
- `xihan graph` 能看到 `xihan.contoso.notes` 依赖的能力分别由谁提供；
- 没有 `notes.write` 权限的主体在 Authorize 阶段被拒；
- `title` 超过 80 个字符在 Validate 阶段按 Schema 拒绝（[数据校验](/web/validation)）。

完整的业务能力包示例是 `samples/SimpleApp/Orders/OrdersFeature.cs`：它依赖宿主、持久化、消息队列、授权与租户上下文，登记生成的仓储、领域事件到消息的映射、消息处理器、权限码与生成的操作。应用能力包通常不写 `Provides`；要让别的能力包按能力 ID 依赖它时再声明，能力 ID 的文法见[命名规则](#命名规则)。

## 详细用法

### 清单字段

| 字段 | 必填 | 写法 |
| --- | --- | --- |
| `Id` | 是 | 清单 ID，`xihan.<领域>.<名字>`，见命名规则 |
| `Version` | 是 | 包的版本文本 |
| `Primitives` | 是 | 依赖的原语层大版本，写 `1` |
| `Stability` | 是 | 特性整体的稳定性 |
| `Kind` | 是 | `Capability`（业务能力包）、`Provider`、`Plugin`、`Host`、`Protocol` |
| `Role` | 否 | `Provider`（缺省）或 `Default`；只在多个特性提供同一能力时参与选择 |
| `Package`、`Entry` | 否 | 包 ID 与特性类型全名，供工具展示 |
| `Provides` | 否 | `new CapabilityDeclaration(id, version)`：本特性实现了的能力 |
| `Requires` | 否 | `new CapabilityRequirement(id, version)`，可选依赖加 `{ Optional = true }`；缺失报 `KERNEL_CAPABILITY_001`，成环报 `KERNEL_CAPABILITY_002` |
| `Bindings` | 否 | 外部资源的绑定名与类型（[资源绑定](/configuration/bindings)） |
| `Contributes` | 否 | 贡献点：`Pipeline`（中间件类型全名与阶段）、`Operations`、`Permissions`、`Config`（`XiHan:<领域>` 配置节）、`Health`（健康项名） |

清单是数据，`Configure` 是行为：`Contributes` 供 `xihan graph`、`xihan pipeline` 这类读清单的工具展示与核对，实际生效的是 `Configure` 里的登记，两边要一致。

### FeatureContext

| 成员 | 用途 |
| --- | --- |
| `Services`、`Configuration` | 登记服务、读配置 |
| `Manifest`、`Node` | 本特性的清单与求解结果；`Node.IsSelectedFor(能力)` 判断本特性是不是这个能力被选中的提供者 |
| `AddMiddleware<T>(stage)`、`AddMiddleware<T>(stage, placement)` | 把中间件以单例登记进某个阶段，归属为本特性的清单 ID |
| `Pipeline` | 管道构建器：`Before<T, TOther>()`、`After<T, TOther>()` 等相对约束 |
| `AddOperation<TOperation, TRequest, TResponse>(…)` | 手写登记操作；生成器生成的 `AddGeneratedOperations()` 内部就是它 |
| `AddPermission(definition)`、`Permissions` | 登记权限码 |
| `Operations` | 操作登记表 |
| `GetBinding(name)`、`FindBinding(name)`、`Bindings` | 读清单声明的资源绑定 |
| `AddStartupCheck(check)` | 容器建好后、任何特性启动之前执行的核对，抛出即拒绝启动 |

### 写一个管道中间件

中间件实现 `IPipelineMiddleware.InvokeAsync(InvocationContext context, PipelineStep nextStep)`：调用 `nextStep(context)` 进入下游，不调用即短路；短路时用 `context.SetOutcome(...)` 写入失败结果，预期内的失败不抛异常。管道的阶段依次是 `Ingress → Observe → Resilience → Authenticate → Tenant → Authorize → Validate → Idempotency → Transaction → Handle → Egress`，中间件挂在 Handle 之外的某个阶段。

上面能力包用到的中间件要求调用方带关联 ID：

```csharp
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace Contoso.Correlation;

public static class CorrelationMessages
{
    public const string Missing = "contoso.correlation.missing";
}

public sealed class RequireCorrelationMiddleware : IPipelineMiddleware
{
    public const string ErrorCode = "CONTOSO_VALIDATION_001";

    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        if (!context.TryGetBaggage(BaggageKeys.Correlation, out _))
        {
            // 短路：写入失败结果，不调用下游
            context.SetOutcome(Error.Validation(ErrorCode, CorrelationMessages.Missing));
            return ValueTask.CompletedTask;
        }

        return nextStep(context);
    }
}
```

接进管道的步骤：

1. **写中间件类**。它以单例登记，构造函数只注入单例；要用 Scoped 服务时在 `InvokeAsync` 里从 `context.Services` 解析。
2. **在特性的 `Configure` 里登记**：`context.AddMiddleware<T>(stage, placement)`。`Placement.End`（缺省）与 `Placement.Beginning` 决定在阶段内的基准位置。
3. **需要时约束相对次序**：`context.Pipeline.Before<TMiddleware, TOther>()` / `After<TMiddleware, TOther>()`，也可以按名字 `Before(middleware, other)` 约束只登记一次的宿主中间件类型全名或插件中间件 `<清单 ID>:<名字>`。
4. **在清单 `Contributes.Pipeline` 里声明** `new PipelineContribution(typeof(T).FullName!, stage)`，与第 2 步的阶段一致。
5. **用测试宿主验证放行与短路**（[单元与集成测试](/testing/basics#测一个中间件)）。

> 图：中间件挂在某个阶段；阶段内先按位置、归属的清单 ID、登记顺序排出基准次序，再按 Before / After 约束调整，约束不能跨阶段

阶段内的次序这样确定：先按位置（`Beginning` 在前）、再按归属的清单 ID（序数比较）、再按登记顺序排出基准次序，然后按 `Before` / `After` 约束做稳定的拓扑排序。所以同阶段里不同包的中间件顺序与 `UseFeature` 的调用顺序无关，结果可复现、可打印。约束成环报 `KERNEL_PIPELINE_001`，约束跨了阶段报 `KERNEL_PIPELINE_003`，都在构建管道时报出。

`Error.Validation(code, messageKey, details)` 只携带键与参数，宿主在 Egress 按调用方区域翻译；应用的 `CorrelationMessages.Missing` 要在应用自己的消息目录里有译文（[全球化和本地化](/common/localization)）。阶段按职责选：补充 Baggage 或观测放 Observe，与身份有关的放 Authenticate 之后，与请求形状有关的放 Validate。不要把业务逻辑写进中间件：它看得到上下文与结果，但不该解析载荷；按请求内容判断的逻辑写成操作或请求类型的自校验（[数据校验](/web/validation)）。Wasm 插件也能贡献中间件，语义是 before / after 两次钩子、看不到载荷、失败即关闭（[Wasm 插件](/plugins/wasm)）。

### 命名规则

向框架仓库提交的包由规范 `conventions/package-ids.md` 的文法与 `conventions/vocabulary.md` 的术语表推出，架构测试 `PackageIds_FollowGrammar` 与 `Namespaces_MatchFolders` 执行：

```text
PackageId  = "XiHan.Framework." Segment
Segment    = "Primitives" | "Kernel" [ "." KernelTool ] | "Domain" | "Testing" | "Cli"
           | Subsystem "." Role
           | "Hosting." Host | "Protocols." Protocol | "Plugins." ( Isolation | "Protocol" | "Conformance" ) | "Profiles." Profile
Subsystem  = 术语表中除结构词以外的领域词
Role       = "Abstractions" | "Conformance" | "Generators" | Mechanism | Technology
KernelTool = "Analyzers" | "Generators"
Mechanism  = "InMemory" | "FileSystem" | "Database" | "Embedded" | ...
Technology = 官方拼写的技术名（EntityFrameworkCore、SqlSugar、RabbitMQ、Redis、S3、AliyunOss）
Host       = "AspNetCore" | "CommandLine"
Protocol   = "Http" | "Grpc" | "Mcp" | "CloudEvents" | "Webhooks"
Isolation  = "InProcess" | "OutOfProcess" | "Wasm"
Profile    = "Minimal" | "Standard" | "Full"
```

`Protocol` 是闭集，加协议要改文法。术语表是唯一事实源：一个领域一个词，包名与命名空间用 PascalCase 领域词，能力 ID 用小写，配置节用 `XiHan:<领域>`，错误码域用大写。表里的 `Search`、`Actors` 是保留的领域词，还没有包。

| 对象 | 规则 | 示例 |
| --- | --- | --- |
| 包 ID | 领域在前、角色在后；实现包按机制或技术（官方拼写）命名；角色段禁用 `Default`、`Core`、`Common`、`Shared`、`Base`、`Impl`、`Util`、`Utils`、`Helper`、`Manager`、`Bus`、`Engine`；非品牌缩写两字母全大写（`AI`），更长用 Pascal（`Jwt`、`Mcp`）；版本不进包名 | `XiHan.Framework.Caching.Redis`、`XiHan.Framework.Persistence.Conformance` |
| 默认实现 | 「默认」是清单的 `role: default`，不进包名，也不进类型名 | `Caching.InMemory` 的 `InMemoryCachingFeature` |
| 命名空间 | 等于包 ID，子命名空间最多一层、按功能区命名、与目录同名；包根只放能力常量、错误码、消息键、选项、特性入口与登记扩展 | `XiHan.Framework.Caching.Abstractions.Stores` |
| 类型名 | 不带 `XiHan` 前缀（XH0002），不用 `Default` 前缀与 `Manager`、`Helper`、`Util(s)`、`Common`、`Shared`、`Impl`、`Base` 后缀（XH0004），公开类型标 `[ApiLevel]`（XH0001） | `RedisCacheStore` |
| 清单 ID | `^xihan\.[a-z][a-z0-9]*\.[a-z][a-z0-9-]*$` | `xihan.caching.redis` |
| 能力 ID | `<领域>.<能力>`（`^[a-z][a-z0-9]*\.[a-z][a-z0-9-]*$`），引用时带接口版本 `@1`、`@^1`，可选依赖加 `?`；接口变化只加新版本并存，一经发布不改 | `persistence.relational@1`、`multitenancy.context@^1?` |
| 操作 ID | `<资源>.<动作>`，资源是小写复数名词、连字符分隔，不超过 128 个字符 | `orders.create`、`order-lines.list` |
| 权限码 | `^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$`：小写、点分、至少两段 | `notes.write` |
| 错误码 | `<领域大写>_<KIND>_<三位序号>`（`^[A-Z][A-Z0-9]*_[A-Z][A-Z0-9]*_[0-9]{3}$`），KIND 为 `VALIDATION`、`NOTFOUND`、`CONFLICT`、`DENIED`、`UNAVAILABLE`、`TIMEOUT`、`CANCELLED`、`UNEXPECTED` 或领域自定义；序号一经发布不复用 | `CACHING_UNAVAILABLE_001` |
| 健康项 | `^[a-z][a-z0-9.-]*$`，约定 `<领域>.<机制>.<对象>` | `caching.redis.connection` |
| 配置节 | `XiHan:<领域>`（`^XiHan:[A-Z][A-Za-z0-9]*(:[A-Z][A-Za-z0-9]*)*$`），Provider 在其下用自己的子键 | `XiHan:Caching:Redis` |
| 消息键 | `^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$`，约定 `<领域>.<对象>.<情形>`，一种语言一个文件 `Localization/<区域>.json` | `contoso.correlation.missing` |
| Baggage 键 | `^xihan\.[a-z][a-z0-9-]*$` | `xihan.correlation` |

框架外的扩展包不受 `XiHan.Framework.*` 包名文法约束，但清单 ID、能力 ID、操作 ID、权限码、错误码与健康项的文法由内核在运行期校验，照样适用；想让编译器执行同样的类型命名规则，按 [Kernel.Analyzers](/packages/kernel-analyzers) 启用分析器。

### 公开 API 的规则

扩展包要给别人用时，照框架自己的公开面规则写：

- 公开类型标 `[ApiLevel(Stability.X, "<起始版本>")]`；`Stable` 的签名不引用 `Preview` / `Experimental` 的类型，`Stable` 的方法不用可选参数（[Kernel.Analyzers](/packages/kernel-analyzers)）。
- 用 `Microsoft.CodeAnalysis.PublicApiAnalyzers` 维护 `PublicAPI.Shipped.txt` 与 `PublicAPI.Unshipped.txt`：公开面的每次变化都在评审里可见，已发布的 `Stable` 行不改。
- 可恢复的失败返回 `Result` / `Error`，异步 API 接受并传递 `CancellationToken`；对已有对象按标识执行的操作提供以集合为入参的批量方法。
- 文案不写在代码里：错误只带消息键与参数，译文放进 `Localization/<区域>.json`。

## 进阶与大型项目

- **按业务边界拆能力包**：每个包一份清单、各自声明依赖；共享的实体与契约放在它们都依赖的包里。拆得太细没有收益，一个包也完全可以，`samples/SimpleApp` 的订单就是一个能力包。
- **用能力 ID 解耦能力包之间的依赖**：一个能力包要用另一个能力包的服务时，被依赖方在清单里 `Provides` 一个应用自己的能力 ID（如 `contoso.billing`），依赖方 `Requires` 它，而不是直接引用对方的特性类型；换实现时只换提供者。
- **中间件的数量与开销**：每次调用都经过全部中间件，按职责合并相近的逻辑；耗时的检查放在能早短路的阶段之后、Handle 之前。`xihan pipeline` 打印实际的次序与归属，排查顺序问题先看它。
- **管道外的工作**：后台循环、单例存储里的数据库访问不经过管道，自己开工作单元（[在管道外开工作单元](/persistence/unit-of-work#在管道外开工作单元)）。

## 扩展与二次开发

替换框架的实现有四种办法，按影响面从小到大：

| 想换什么 | 做法 |
| --- | --- |
| 某个能力的整套实现（存储、缓存、消息） | 写一个 Provider 并 `UseFeature`，它在能力求解时顶替 `role: default` 的默认实现；同一能力有多个 Provider 时用 `XiHan:Providers:<能力 ID>` 配置或 `AppBuilder.UseProvider(capabilityId, manifestId)`（优先于配置）指定（[写一个 Provider](/extending/provider)） |
| 某个服务 | 默认实现用 `TryAdd` 登记的服务，在特性装配之前登记自己的实现即可；用 `Add` 直接登记的，按 .NET 依赖注入的规则后登记的生效 |
| 管道里加一段横切逻辑 | 写中间件挂进合适的阶段；应用级的不必写能力包，用 `AppBuilder.ConfigurePipeline(p => p.UseAt<T>(stage))`，归属为 `app` |
| 关掉内建中间件自己组管道 | `XiHan:Kernel:UseBuiltInMiddleware` 设为 `false`（缺省 `true`），只在完全清楚每个阶段职责时这样做 |

框架的类型多是 `sealed`，扩展靠接口、选项与登记，不靠继承；接口的新能力以单独的可选接口出现，Provider 能做就实现（[跟上抽象包的演进](/extending/provider#跟上抽象包的演进)）。

## 常见问题

### 业务代码一定要写成能力包吗

不一定，最小 API 端点、普通服务照常可用（[端点里使用框架](/web/endpoints)）。但只有能力包里登记的操作才经完整管道、被协议适配器统一发布、进入 `xihan graph` 与 OpenAPI；只有清单声明的依赖才被内核在启动时核对。业务按能力包组织，端点只做协议层的事。

### 中间件登记了却没有执行

先用 `xihan pipeline` 看它是否在预期的阶段；再看前面的中间件是否已经短路（结果里有失败就不会进入下游）；最后确认特性真的被装配了（`xihan graph` 里有它的清单 ID）。

### 启动报 KERNEL_VALIDATION_005

操作契约的 `Permission` 引用了没登记的权限码。在同一个特性的 `Configure` 里先 `AddPermission`，再登记操作。

## 延伸阅读

- 包参考：[Kernel](/packages/kernel)、[Kernel.Generators](/packages/kernel-generators)、[Kernel.Analyzers](/packages/kernel-analyzers)、[Testing](/packages/testing)
- 相关章节：[特性与清单](/startup/features)、[执行管道](/startup/pipeline)、[操作契约](/web/operations)、[授权与权限](/security/authorization)、[全球化和本地化](/common/localization)、[写一个 Provider](/extending/provider)
- 规范：RFC-0002《清单》、RFC-0004《管道阶段与排序》、RFC-0010《本地化》
- 下一步：[For Agents](/agents/agents)讲怎样让编码助手按版本查证框架、用 MCP 与 `xihan` 工具开发
- 官方文档：[ASP.NET Core 中间件](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/middleware/)、[.NET 依赖注入](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/dependency-injection)
