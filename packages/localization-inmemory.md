来源：https://framework.docs.xihanfun.com/packages/localization-inmemory

# XiHan.Framework.Localization.InMemory

本地化的默认实现：汇集容器里注册的全部消息目录，按精确区域、同语言、默认区域、`en-US` 的回退链取模板并格式化，同时作为 `MessageScope` 的解析器让 `key.L()` 在任何地方可用。`Profiles.Minimal`、`Profiles.Standard` 与 `Profiles.Full` 都装配它。读完你知道它什么时候够用、什么时候换数据库实现，以及怎样在测试和工具里直接用它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Localization.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `localization.resources@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryLocalizationFeature`（清单 ID `xihan.localization.inmemory`） |
| 配置节 | `XiHan:Localization` |
| 依赖 | `XiHan.Framework.Localization.Abstractions` |
| AOT | 兼容 |
| 稳定性 | 公开 API Stable；特性清单标 Preview |

## 概念

`InMemoryLocalizationFeature` 在装配时做三件事：

1. 从 `XiHan:Localization` 读 `LocalizationOptions`。
2. 注册原语层（`primitives`）与内核（`kernel`）的语言文件目录。这两层不能读嵌入资源，由本特性代为装载。
3. 登记 `InMemoryMessageLocalizer`，同一个实例既是 `IMessageLocalizer`（显式区域），也是 `IMessageResolver`（环境作用域）。

启动时，特性把本地化器以默认区域设为进程默认的 `MessageScope`，于是启动日志、异常与 `Error.Message` 都有默认语言的文案。每次调用的入口，内核把 Baggage `xihan.locale` 经 `InMemoryMessageLocalizer.Negotiate`（即 `LocalizationOptions.Negotiate`）协商成启用的区域，另装调用方区域的作用域；`key.L()`、`context.Localize` 与 Problem Details 因此是同一个区域。停止时不清除默认作用域：停机日志仍需要文案，下一个启动的应用会覆盖它。

`InMemoryMessageLocalizer` 持有容器里的目录登记表 `MessageCatalogRegistry`，每次查找取一份当时的目录快照，运行期按归属登记与撤回的目录（插件加载与卸载）下一次查找就看得到。所有查找都在内存里完成，没有 IO。

### 与数据库实现怎么选

> 图：内存本地化只读嵌入的目录，译文随版本发布；数据库本地化在它前面叠一层可在线修改的翻译，代价是依赖关系型持久化与缓存

默认就用本包：文案随程序集发布，改译文就重新发布，翻译跟着代码评审。需要运营人员在运行期修改译文、改完不发版就生效时，换成 [Localization.Database](/packages/localization-database)，它装配后顶替本包；两者的查找与格式化规则相同。

## 快速开始

```bash
dotnet add package XiHan.Framework.Localization.InMemory
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。用组合包时已经装配，不需要再写；只用内核、自己挑特性时显式加入：

```csharp
builder.AddXiHan(xihan => xihan.UseFeature<InMemoryLocalizationFeature>());
```

应用的语言文件与目录注册见[全球化和本地化的最小示例](/common/localization#最小示例)。

### 在测试或工具里直接使用

不经宿主直接创建本地化器，目录与选项都由你给出：

```csharp
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Localization.InMemory;
using XiHan.Framework.Primitives;

var orders = new MessageCatalog("orders", new Dictionary<string, IReadOnlyDictionary<string, string>>
{
    ["en-US"] = new Dictionary<string, string> { ["orders.order.not_found"] = "Order '{id}' was not found." },
    ["zh-CN"] = new Dictionary<string, string> { ["orders.order.not_found"] = "订单 '{id}' 不存在。" },
});
var localizer = new InMemoryMessageLocalizer([orders], new LocalizationOptions());

Console.WriteLine(localizer.Localize("orders.order.not_found", "zh-TW", MessageArguments.Of(("id", 1))));
// zh-TW 没有这条，同语言回退到 zh-CN：订单 '1' 不存在。

// 让 key.L() 在这段代码里按 ja-JP 解析；ja-JP 没有，经默认区域回退到英文
using (MessageScope.Use(localizer, "ja-JP"))
{
    Console.WriteLine("orders.order.not_found".L(("id", 2)));   // Order '2' was not found.
}
```

`new LocalizationOptions()` 是缺省选项：默认区域 `en-US`，启用内置的 10 种区域。

## 配置

本包没有自己的配置键，只读 `XiHan:Localization:DefaultLocale` 与 `XiHan:Localization:Locales`，见 [Localization.Abstractions](/packages/localization-abstractions#配置)。默认区域不在启用列表里或区域名不合法时，装配时抛出 `ArgumentException`。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryLocalizationFeature` | 特性入口（`IHostedFeature`） |
| `InMemoryMessageLocalizer` | 实现 `IMessageLocalizer` 与 `IMessageResolver`：`Options`、`Find`、`Resolve`、`TryResolve`、`Negotiate`。两个构造函数：目录集合 + `LocalizationOptions`（目录固定，测试与工具用）；`MessageCatalogRegistry` + `LocalizationOptions`（特性用，随登记表变化） |

## 行为与限制

- **回退链**：精确区域 → 启用列表里同语言的其他区域 → 默认区域 → `en-US`。在链上的每个区域，按注册顺序查各目录，先注册的目录优先。
- **数字格式**：按命中区域换小数点与分组符，`{amount:N2}` 在 `de-DE` 得到 `1.234,50`。符号取自规范的固定表，与各语言 SDK 相同，不读操作系统的区域数据。
- **缺键或缺参数**：整条模板不采用，`Resolve` 无值，`Localize` 与 `key.L()` 返回 `MessageTemplate.Describe` 的描述（`kernel.feature.start_failed (id=…, reason=…)`）。
- **自由文本错误**（`Error.Literal`）没有键，`Resolve(error, locale)` 无值，`Localize(error, locale)` 返回原文。
- **目录登记时机**：`AddMessageCatalog` 要在 `Build()` 之前调用；容器建好之后的目录经 `MessageCatalogRegistry.Add(owner, catalogs)` 登记、`RemoveOwnedBy(owner)` 撤回，本地化器每次查找都读登记表，登记后即可见。用目录集合直接构造的本地化器（上例）目录固定。
- 通过 `Localization.Conformance` 的 `MessageLocalizerConformance`。

## 进阶与大型项目

- **多实例**：每个实例的文案来自自己的程序集，滚动发布期间新旧实例可能给出不同的措辞，这是正常的；要求所有实例同时换译文时用数据库实现。
- **内存占用**：全部目录常驻内存，大小与各语言文件之和相当；查找没有 IO。
- **翻译工作流**：译文在源码仓库里，交给翻译的就是 `Localization/*.json`；评审时按键比对 `en-US.json` 与其他文件的差异。

## 扩展

本包本身没有扩展点：要换文案来源，注册新的 `MessageCatalog`；要换查找方式，写一个新的 `localization.resources@1` Provider，见 [Localization.Abstractions 的扩展点](/packages/localization-abstractions#扩展点)。本包的 `InMemoryMessageLocalizer` 可以作为一致性套件的参照实现。

## 常见问题

### 改了语言文件没生效

嵌入资源随程序集编译，改了 JSON 要重新构建；检查 `.csproj` 的 `EmbeddedResource` 是否带 `LogicalName`。

### 能在运行期加一组译文吗

可以：`MessageCatalogRegistry.Add(owner, catalogs)` 按归属登记，下一次查找就生效，`RemoveOwnedBy(owner)` 撤回。按归属登记的目录排在后面，不覆盖已有的键。要覆盖已有译文，用数据库实现。

### 自己挑特性时没有装它会怎样

没有装配 `localization.resources@1` 时，`key.L()` 与 `Error.Message` 返回键与参数的描述，Problem Details 不带 `Content-Language`，代码照常运行。

## 延伸阅读

- [全球化和本地化](/common/localization)
- [Localization.Abstractions](/packages/localization-abstractions)、[Localization.Database](/packages/localization-database)
- [Profiles.Minimal](/packages/profiles-minimal)
