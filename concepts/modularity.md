来源：https://framework.docs.xihanfun.com/concepts/modularity

# 模块化

这一页讲模块化是什么：按能力拆分、模块边界与依赖方向，「按程序集扫描」和「按清单显式装配」两种模块系统各自的取舍，以及本框架怎样用能力包、特性与清单、环层规则来落地。读完你能决定一个应用该拆成哪几个模块、模块之间该怎样依赖。

## 是什么

模块化就是把一个系统拆成若干模块，每个模块负责一项完整的能力，并满足三件事：

- **边界**：模块对外只露出一小块契约（接口、请求与响应类型、事件），其余都是内部实现，外面看不到也碰不到。在 .NET 里，项目或 NuGet 包配合 `internal` 就能让编译器替你守住这条线。
- **内聚**：一项能力的代码集中在一个模块里，改一个业务规则只动一个模块。
- **依赖方向**：模块之间的依赖写得出来、没有环，并且指向更稳定的一侧：业务模块依赖抽象，抽象不依赖具体实现。

模块化讲的是代码怎么组织，与怎么部署是两回事。所有模块放在一个进程里一起发布，叫「模块化单体」；把模块拆成独立部署的服务，才是微服务。模块边界划清楚了，以后要把某个模块独立出去，切口就是现成的。

> 图：按技术分层时改一个业务要横穿每一层；按能力拆分时一个业务落在一个模块里，模块之间只经契约往来，依赖指向更稳定的一侧

## 解决什么问题

- **改动局部化**：一个需求落在一个模块里，评审、测试、回滚的范围都小。
- **并行开发**：模块之间只经契约往来，不同的人或团队可以同时改不同模块。
- **可替换**：模块依赖的是契约，契约背后的实现可以换，换的时候依赖方不动。
- **边界可执行**：依赖规则写进项目引用与架构测试，违规在编译或测试时就失败，而不是靠评审时有人记得。
- **为拆分留好切口**：需要独立扩缩或独立发布时，按模块边界拆成服务，改动最小。

## 优点与代价

| 优点 | 代价 |
| --- | --- |
| 改动局部，影响面可预期 | 要先想清楚边界，划错了跨模块改动反而更多 |
| 契约稳定，实现可换 | 契约本身要设计和维护，比直接调用多一层 |
| 依赖方向可以被工具检查 | 项目、包与依赖声明变多 |
| 模块可以单独测试 | 跨模块的业务流程要靠事件或编排串起来 |
| 拆服务时有现成切口 | 过度拆分会让一个小改动横跨好几个模块 |

## 适用与不适用

适合：

- 有多项业务能力、会持续演进的应用，比如订单、账单、库存、通知各成一块。
- 多人或多团队协作的代码库。
- 需要按客户或环境组合能力的产品：同一套模块，不同部署装配不同的子集。

不必：

- 只有几个接口的小服务或工具，一个模块就够，硬拆只会多出样板。
- 一次性的原型，先跑通，等边界清楚了再拆。

## 两种模块系统

框架层面的「模块系统」负责把模块装配进应用，常见两种做法：

- **按程序集扫描**：每个模块有一个模块类（通常继承框架基类），用标注写出它依赖的其他模块类；启动时扫描程序集发现模块，服务实现约定接口或加上标注就自动注册。好处是少写注册代码，代价是装配关系藏在约定里，依赖绑定到具体模块类型，漏注册多在第一次解析时才暴露，扫描依赖反射，对 Native AOT 与裁剪不友好。
- **按清单显式装配**：每个模块带一份结构化清单，写明提供什么能力、依赖什么能力；应用逐个写出要装配的模块，框架在启动前按清单求解依赖并报告缺失、成环与冲突，服务在模块的装配方法里一行一行显式注册。代价是多写几行，好处是装配关系是可校验、可打印的数据。

> 图：两种模块系统在每个环节上的取舍：扫描少写代码，清单把装配关系写成可校验、可打印的数据

## 怎么取舍

- **按业务能力拆，不按实体或技术层拆**。一个模块应当因为同一类原因而改动，最好有一个明确的负责人。「订单」是一个模块，「订单表」「订单控制器」不是。
- **先模块化单体，再考虑服务**。只有当某个模块确实需要独立发布、独立扩缩或独立的团队节奏时，才把它拆成服务；拆之前模块边界要已经稳定。
- **模块内部要不要分层，看规模**。小模块一个项目、按文件夹组织就够；大模块再拆领域、应用、基础设施几层，见[项目结构建议](/getting-started/project-structure)。
- **依赖只指向契约**。要用别的模块的东西，依赖它的契约或它提供的能力，不引用它的实现。两个模块互相需要对方时，把共享部分抽到第三个模块，让两边都依赖它。
- **装配显式优先**。扫描省下的那几行注册代码，换来的是看不见的装配关系和更晚暴露的错误；模块数量一多，显式清单更容易维护。

## 本框架怎么落地

本框架的模块单位叫**能力包**：一个包含一个或多个**特性**的 NuGet 包。框架里每个子系统的默认实现与 Provider 都是能力包，应用自己的业务模块也写成能力包。

- **特性是装配的最小单元**。它是实现 `IFeature` 的类，只有两个成员：清单 `Manifest` 与 `Configure(FeatureContext)`。特性没有基类，内核不扫描程序集，应用用 `UseFeature<T>()` 显式加入每一个特性，详见[特性与清单](/startup/features)。
- **清单按能力声明依赖**。`Requires` 写依赖的能力 ID 与接口版本（如 `persistence.relational@1`），不写包名或类型；可选依赖缺失时特性进入 `Degraded` 照常工作。业务包是能力的消费者，通常只写 `Requires`；希望别的包按能力 ID 依赖你时才写 `Provides`。
- **启动前求解**。`Build()` 收集全部清单，为每条依赖选出唯一的提供者并拓扑排序；缺失、成环、版本不符、多个候选、清单 ID 重复分别报 `KERNEL_CAPABILITY_001` 到 `005`。启动日志与命令行宿主的 `graph` 命令打印同一张图，见[能力图谱与 Provider](/startup/capabilities)。
- **`Configure` 里显式登记**。服务、中间件、权限码、操作都在这里一行一个地登记，源生成器产出的登记代码也要显式调用，见[依赖注入与控制反转](/concepts/dependency-injection)。

一个账单模块的清单：依赖关系型持久化，把消息能力声明为可选。

```csharp
public sealed class BillingFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.shop.billing",
        Package = "Shop.Billing",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            // 要的是「关系型持久化」这项能力，不是某个具体的数据库包
            new CapabilityRequirement(PersistenceCapabilities.Relational, PersistenceCapabilities.Version),
            // 有消息能力就发事件，没有也照常工作
            new CapabilityRequirement(MessagingCapabilities.Queue, MessagingCapabilities.Version) { Optional = true },
        ],
        Entry = typeof(BillingFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddSingleton<InvoiceNumbering>();
        if (!context.Node.IsDegraded)
        {
            // 消息能力在场时才登记依赖它的部分
        }
    }
}
```

应用里 `UseStandardProfile().UseFeature<BillingFeature>()` 就能跑起来：`persistence.relational` 由内存默认实现提供；上线时加入 SqlSugar 或 EF Core 的 Provider，`BillingFeature` 一行不改。

框架自己的包按**环层**组织，依赖只能指向更低的环，同环之间只经契约包（`.Abstractions` 与纯契约的 `Domain`）往来；组合包与工具链可以引用任何环。原语层不引用任何包，内核与抽象包只引用 `Microsoft.Extensions.*` 的抽象包和一份很短的白名单（`Microsoft.Extensions.Options`、`Microsoft.Extensions.Primitives`、`System.Threading.RateLimiting`）。这些规则由架构测试在 CI 里执行，不靠人记。

> 图：包按环层组织，依赖只能指向更低的环；工具链在环层之外，可以引用任何一环

包 ID、命名空间、配置节、能力 ID 都由同一张术语表推出：包 ID 是 `XiHan.Framework.<领域>[.<角色>]`，配置节是 `XiHan:<领域>`，完整文法见[能力包与中间件](/extending/feature#命名规则)。

## 何时该用，何时不该用

- **要加一项业务能力**：写一个能力包，清单写清依赖的能力；同一项能力里可以单独选用的部分（比如「核心」与「可选的导出」）拆成同一个包里的两个特性。
- **想让别的包按能力依赖你**：才在清单里写 `Provides`，并为它定义一个 `<领域>Capabilities` 常量类，见[能力图谱与 Provider](/startup/capabilities#应用自己的业务包要不要-provides)。
- **想少写几行 `UseFeature`**：用组合包，或自己写一个扩展方法把一组 `UseFeature` 包起来；不要用反射扫描程序集自动加入特性，那会失去可读、可裁剪与 Native AOT。
- **应用很小**：一个能力包装下全部操作就够了，不必为每个实体或每个接口建包。
- **模块要隔离运行、运行期加载或用别的语言写**：那不是能力包的场景，改用插件，见[微内核](/concepts/microkernel)。

## 延伸阅读

- 站内：[特性与清单](/startup/features)、[能力图谱与 Provider](/startup/capabilities)、[核心概念](/getting-started/concepts#环层与依赖规则)、[项目结构建议](/getting-started/project-structure)、[能力包与中间件](/extending/feature)、[微内核](/concepts/microkernel)、[渐进式框架](/concepts/progressive)
- [体系结构原则](https://learn.microsoft.com/zh-cn/dotnet/architecture/modern-web-apps-azure/architectural-principles)（Microsoft Learn：关注点分离、封装、依赖倒置、显式依赖）
- [NuGet 简介](https://learn.microsoft.com/zh-cn/nuget/what-is-nuget)（Microsoft Learn）
- [模块化编程](https://zh.wikipedia.org/wiki/模块化编程)、[关注点分离](https://zh.wikipedia.org/wiki/关注点分离)、[耦合性 (计算机科学)](https://zh.wikipedia.org/wiki/耦合性_%28计算机科学%29)（维基百科）
