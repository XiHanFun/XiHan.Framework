来源：https://framework.docs.xihanfun.com/packages/localization-inmemory

# XiHan.Framework.Localization.InMemory

本地化的默认实现：汇集容器里注册的全部消息目录，按精确区域、同语言、默认区域、`en-US` 的回退链取模板并格式化，同时作为 `MessageScope` 的解析器让 `key.L()` 在任何地方可用。`Profiles.Minimal` 与 `Profiles.Standard` 都装配它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Localization.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `localization.resources@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryLocalizationFeature` |
| 配置节 | `XiHan:Localization` |
| 依赖 | `XiHan.Framework.Localization.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable |

## 概述

`InMemoryLocalizationFeature` 在装配时做三件事：从 `XiHan:Localization` 读 `LocalizationOptions`；注册原语层（`primitives`）与内核（`kernel`）的语言文件目录，这两层不能读嵌入资源，由本特性代为装载；登记 `InMemoryMessageLocalizer`，同一个实例既是 `IMessageLocalizer`（显式区域）也是 `IMessageResolver`（环境作用域）。

启动时，特性把本地化器以默认区域设为进程默认的 `MessageScope`，于是启动日志、异常与 `Error.Message` 都有默认语言的文案；每次调用的入口由内核把 Baggage `xihan.locale` 经 `InMemoryMessageLocalizer.Negotiate`（即 `LocalizationOptions.Negotiate`）协商成启用的区域，另装调用方区域的作用域，`key.L()` 与 `context.Localize`、Problem Details 因此是同一个区域。停止时不清除默认作用域，停机日志仍需要文案，下一个启动的应用会覆盖它。

`InMemoryMessageLocalizer` 持有容器里的目录登记表 `MessageCatalogRegistry`，每次查找取一份当时的目录快照，运行期按归属登记与撤回的目录（插件加载与卸载，ADR-0252）下一次查找就看得到；所有查找都在内存里完成，没有 IO。

## 何时使用

默认就用它：文案随程序集发布，改译文就重新发布。需要在运行期修改译文、由运营人员维护翻译时，换成 [Localization.Database](./localization-database)，它装配后顶替本包。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Localization.InMemory --prerelease
```

当前是预览版，安装要带 `--prerelease`；从源码或本地包源引用见[环境与安装](/getting-started/installation)。

用组合包时已经装配，不需要再写；只用内核时显式加入：

```csharp
builder.AddXiHan(xihan => xihan.UseFeature<InMemoryLocalizationFeature>());
```

## 配置

本包没有自己的配置键，只读 `XiHan:Localization:DefaultLocale` 与 `Locales`，见 [Localization.Abstractions](./localization-abstractions#配置)。默认区域不在启用列表里或区域名不合法时，装配时抛出 `ArgumentException`。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryLocalizationFeature` | 特性入口（`IHostedFeature`） |
| `InMemoryMessageLocalizer` | 实现 `IMessageLocalizer` 与 `IMessageResolver`；构造参数是目录集合与 `LocalizationOptions`，可在测试或工具里直接创建 |

## 使用示例

在测试或命令行工具里不经宿主直接创建本地化器：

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

## 行为与限制

- 回退链：精确区域 → 启用列表里同语言的其他区域 → 默认区域 → `en-US`。在链上的每个区域，按注册顺序查各目录，先注册的目录优先。
- 数字按命中区域换小数点与分组符：`{amount:N2}` 在 `de-DE` 得到 `1.234,50`。符号取自规范的固定表，与各语言 SDK 相同，不读操作系统的区域数据。
- 找不到键，或模板的占位符缺值时整条模板不采用：`Resolve` 无值，`Localize` 与 `key.L()` 返回 `MessageTemplate.Describe` 的描述（`kernel.feature.start_failed (id=…, reason=…)`）。
- 自由文本错误（`Error.Literal`）没有键，`Resolve(error, locale)` 无值，`Localize(error, locale)` 返回原文。
- `AddMessageCatalog` 要在 `Build()` 之前调用；容器建好之后的目录经 `MessageCatalogRegistry.Add(owner, catalogs)` 登记、`RemoveOwnedBy(owner)` 撤回，本地化器每次查找都读登记表，登记后即可见。用目录集合直接构造的本地化器（上例）目录固定。
- 通过 `Localization.Conformance` 的 `MessageLocalizerConformance`。

## 相关

- [国际化](/common/localization)
- [Localization.Abstractions](./localization-abstractions)
- [Localization.Database](./localization-database)
- [Profiles.Minimal](./profiles-minimal)
- 规范：RFC-0010《本地化》
