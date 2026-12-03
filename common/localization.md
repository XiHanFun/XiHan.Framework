来源：https://framework.docs.xihanfun.com/common/localization

# 全球化和本地化

这一章讲框架的文案与多语言：消息键、每种语言一个文件的语言文件、`key.L()` 怎样拿到调用方语言的文案、`Error` 怎样只带键与参数而由宿主在出口翻译、`Accept-Language` 怎样协商成启用的区域，以及怎样把翻译放进数据库让运营人员在线修改。读完你能给应用加多语言文案，也能给自己的能力包写出可翻译的错误消息。前置知识是[结果与错误处理](/web/errors)与[调用上下文](/startup/invocation-context)。

## 概念

多语言的难点不在翻译本身，而在文案散落各处：异常消息里一句、校验特性里一句、API 文档里一句，加一种语言要改几十个文件；更麻烦的是线程文化（`CultureInfo.CurrentUICulture`）在异步代码与后台任务里并不可靠，一条消息里的文案与它的错误详情可能是两种语言。

框架的做法是把文案彻底从代码里拿走：代码只引用消息键（如 `security.token.subject_missing`），文案按语言放在 `Localization/<区域>.json`，任何地方用 `key.L()` 取当前语言的文本；`Error` 只携带键与参数，由宿主在出口（Egress）按调用方语言翻译。调用的语言不靠线程文化传递，而是调用上下文 Baggage 里的一项，随调用链传到下游服务。于是同一次调用里的校验消息、Problem Details、OpenAPI 文案永远是同一种语言，加一种语言只是加一个文件。

> 图：调用方的语言在 Ingress 写进 Baggage，内核按它协商出启用的区域并装进 MessageScope；调用链里 key.L() 当场翻译，Error 只带键与参数、到 Egress 才翻译

- 默认语言是英文 `en-US`，它也是所有语言文件的基准。
- 区域是调用上下文 Baggage 里的 `xihan.locale`。HTTP 宿主从 `Accept-Language` 协商写入，内核在每次调用入口把它协商成启用的区域，再安装一个消息作用域 `MessageScope`，于是同一调用链里任何位置的 `key.L()` 都得到调用方语言，且与失败文案是同一种语言，下游服务经 Baggage 拿到同一个区域。
- 框架不设置 `CultureInfo.CurrentUICulture`，也不替换 `IStringLocalizerFactory`。Baggage 里的区域不在启用列表时（上游 `baggage` 头、命令行 `--locale` 原样带进来的），即使有它的语言文件也不用，按同语言的启用区域或默认区域出文案。
- 装配本地化的是能力 `localization.resources@1`。`Profiles.Minimal`、`Profiles.Standard` 与 `Profiles.Full` 都装配默认实现 `InMemoryLocalizationFeature`；需要运营人员在线改译文时换成 `DatabaseLocalizationFeature`。没有装配本地化时，文案退回键与参数的描述，代码照常运行。

### 内存还是数据库

> 图：内存本地化只读嵌入的目录，译文随版本发布；数据库本地化在它前面叠一层可在线修改的翻译，代价是依赖关系型持久化与缓存

- 译文由开发维护、跟着代码评审与发布：用默认的 [Localization.InMemory](/packages/localization-inmemory)，什么都不用配。
- 运营或客户要自己改措辞，改完不发版就生效：用 [Localization.Database](/packages/localization-database)，见下文[数据库翻译 Provider](#数据库翻译-provider)。
- 两者的查找规则、回退链与格式化完全相同，换实现不改业务代码。

## 内置区域

| 区域 | 语言 |
| --- | --- |
| `en-US` | 英语（默认，语言文件的基准） |
| `zh-CN` | 简体中文 |
| `zh-TW` | 繁体中文 |
| `ja-JP` | 日语 |
| `ko-KR` | 韩语 |
| `de-DE` | 德语 |
| `es-ES` | 西班牙语 |
| `fr-FR` | 法语 |
| `pt-BR` | 葡萄牙语（巴西） |
| `ru-RU` | 俄语 |

这 10 种与 XiHan.UI 相同，常量在 `SupportedLocales`（`All` 是全部）。区域名的文法是 `^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$`，最长 35 个字符（`LocaleName.MaxLength`），比较不区分大小写；`LocaleName.Normalize` 把它规范成语言小写、地区大写、文字子标签首字母大写（`zh-cn` → `zh-CN`，`ZH-hant-tw` → `zh-Hant-TW`）。

## 消息键

消息键是一种专门的代码，文法：

```text
MessageKey = Domain ("." Segment)+
Domain     = Segment
Segment    = [a-z][a-z0-9_]*
```

即 `^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$`，最长 128 个字符（`MessageTemplate.MaxKeyLength`），`MessageTemplate.IsValidKey` 判定。首段是领域：框架包用术语表领域词的小写（`kernel`、`persistence`、`security`），应用用自己的小写标识。操作 ID 的资源段带连字符时，键里把连字符换成下划线：操作 `tenant-members.list` 的说明键是 `tenant_members.list.description`。

每个包或应用一个 `<领域>Messages` 静态类，只定义键常量，不含文案；键的含义与占位符名写在 XML 文档里，翻译的人看注释就知道每个占位符是什么：

```csharp
public static class OrdersMessages
{
    /// <summary>订单不存在。占位符：<c>id</c> 订单号</summary>
    public const string NotFound = "orders.order.not_found";

    /// <summary>订单合计。占位符：<c>0</c> 订单数，<c>1</c> 金额</summary>
    public const string Total = "orders.order.total";

    /// <summary>订单已发货。占位符：<c>id</c> 订单号</summary>
    public const string Shipped = "orders.order.shipped";

    /// <summary>下单操作的标题</summary>
    public const string CreateTitle = "orders.create.title";
}
```

## 语言文件与嵌入方式

每种语言一个文件 `Localization/<区域>.json`，内容是键到模板的平面 JSON 对象，以固定的逻辑名嵌入程序集：

```xml
<ItemGroup>
  <EmbeddedResource Include="Localization/*.json" LogicalName="Localization/%(Filename)%(Extension)" />
</ItemGroup>
```

`LogicalName` 不能省。`MessageCatalog.FromEmbeddedResources` 只认逻辑名以 `Localization/`（`MessageCatalog.DefaultResourcePrefix`）开头、以 `.json` 结尾的资源，文件名就是区域名；不写 `LogicalName` 时资源名会带上根命名空间（`SimpleApp.Localization.zh-CN.json`），目录装载不到它。

模板语法：

::: v-pre
| 写法 | 含义 |
| --- | --- |
| `{name}` | 按名字取参数 |
| `{0}`、`{1}` | 按位置取参数 |
| `{n:D5}`、`{n:x4}`、`{amount:F2}`、`{amount:N2}` | 带格式说明符：整数补零、十六进制（`X` 大写、`x` 小写）、定点小数、带千分位的定点小数。只认 `D`、`F`、`N`、`X`、`x` 加至多两位精度，其他写法（`{when:yyyy-MM-dd}`、`{n:E2}`）按无格式输出 |
| `{{`、`}}` | 输出单个花括号 |
:::

解析是严格的：模板里任一占位符缺值，整条模板都不采用，退回键与参数的描述，不会输出半截文案。

格式化的规则与各语言 SDK 逐字相同，插件的目录不论在宿主还是插件里格式化，写出的文本都一样：

- 区域只决定小数点与分组符：`{amount:N2}` 在 `de-DE` 得到 `1.234,50`，在 `fr-FR` 得到 `1 234,50`（分组符是窄不换行空格 U+202F），在 `ru-RU` 分组符是不换行空格 U+00A0。内置的 10 种区域的符号由规范给出，不读操作系统的区域数据；其他区域按不变文化（`.` 与 `,`）。
- 数组与对象写成紧凑的 JSON，对象的成员按名字排序：`[1,"a"]`、`{"a":1,"b":2}`。
- 日期时间、枚举、`Guid` 等不是跨语言的值，写成不变文化下的文本。框架不改线程文化，要按调用方语言显示日期，用 `LocaleName.CultureOf(locale)` 取 `CultureInfo` 先把它格式化成字符串，再作为参数传入：

```csharp
var shown = when.ToString("d", LocaleName.CultureOf(locale));
```

::: warning 开了 InvariantGlobalization 时
`InvariantGlobalization=true` 的应用（`framework/samples` 下的示例都这样设）没有区域数据，`LocaleName.CultureOf` 取不到文化时退回不变文化，日期按不变文化格式输出。模板里的数字不受影响，它们的符号来自规范的固定表。
:::

框架自己的包由架构测试保证 10 个文件齐全、各区域的占位符与 `en-US` 一致、键常量与 `en-US.json` 一一对应、`Error` 的调用点只用常量。这些检查只扫描框架源码；应用的语言文件要自己保持同步，缺了某个区域的键时按回退链取到其他区域的文案。

## 最小示例

我们给一个 Web 应用加一条可翻译的失败消息。四步：定义键常量；写两个语言文件并嵌入；注册目录；在端点里用键构造 `Error`，由宿主翻译。

```csharp
namespace SimpleApp;

/// <summary>
/// 示例应用的消息键
/// </summary>
public static class SampleMessages
{
    /// <summary>
    /// 示例资源不存在
    /// </summary>
    public const string ResourceMissing = "samples.resource.missing";

    /// <summary>
    /// 下单操作的标题，即 MCP tool 的 title 与 OpenAPI 的 summary
    /// </summary>
    public const string CreateOrderTitle = "orders.create.title";

    /// <summary>
    /// 订单名称只有空白
    /// </summary>
    public const string OrderNameBlank = "samples.order.name_blank";
}
```

`Localization/en-US.json` 与 `Localization/zh-CN.json`（其余八种各一个文件）：

```json
{
  "orders.create.title": "Place an order",
  "samples.order.name_blank": "The order name must not be blank.",
  "samples.resource.missing": "The sample resource does not exist."
}
```

```json
{
  "orders.create.title": "下单",
  "samples.order.name_blank": "订单名称不能只有空白。",
  "samples.resource.missing": "示例资源不存在。"
}
```

`Program.cs` 沿用[第一个应用](/getting-started/first-app)的骨架（组合包已装配默认的内存本地化），只多一行注册目录：

```csharp
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;

// builder.Build() 之前：应用自己的消息模板（SampleMessages）与译文（嵌入的 Localization/<区域>.json）
builder.Services.AddMessageCatalog(MessageCatalog.FromEmbeddedResources("samples", typeof(SampleMessages)));
```

端点 `/missing` 用键构造 `Error.NotFound("SAMPLES_NOTFOUND_001", SampleMessages.ResourceMissing)` 写进调用上下文，由宿主在 Egress 翻译，写法见[端点里使用框架](/web/endpoints#返回错误)。

```bash
curl -si -H "Accept-Language: zh-CN" http://localhost:5000/missing
```

得到 404，响应头 `Content-Language: zh-CN`，Problem Details 的 `detail` 是「示例资源不存在。」；不带 `Accept-Language` 时是英文。代码里没有出现任何一句文案。完整的可运行版本在 `framework/samples/SimpleApp`。

### 注册目录的规则

`AddMessageCatalog` 的参数是一个 `MessageCatalog`：`FromEmbeddedResources(name, anchor)` 的第一个参数是目录名，第二个参数是目录所在程序集里的任意类型；也可以用 `new MessageCatalog(name, templates)` 直接给出「区域 → 键 → 模板」。

- **同名目录合并为一份**：内容相同时什么都不变（多个 Provider 可能都带同一个抽象包的目录）；互为补充时区域与键取并集；同一键同一区域的模板不同时 `AddMessageCatalog` 抛出 `LOCALIZATION_CONFLICT_001`，应用启动失败。
- **按归属登记**：插件的目录以插件的清单 ID 为归属登记（`AddMessageCatalog(owner, catalog)` 与 `MessageCatalogRegistry.Add`），不与同名目录合并成一份、照同样的规则核对冲突，加载时登记、卸载时撤回（`RemoveOwnedBy`）。本地化器从 `MessageCatalogRegistry` 读目录，按归属登记的排在后面，不覆盖已有的键。
- 应用与插件的目录名不要与框架的重名。
- 目录不合法（JSON 错误、键或区域名不合法、程序集里没有任何语言文件）时抛出 `LOCALIZATION_VALIDATION_002`，应用启动失败。

| 目录 | 注册方 |
| --- | --- |
| 原语层 `primitives`、内核 `kernel` | 本地化特性（`InMemoryLocalizationFeature` 或 `DatabaseLocalizationFeature`）代为注册，它们自己不能读嵌入资源 |
| 子系统抽象包（`objectstorage`、`configuration` 等） | 对应的 Provider 在 `Configure` 里注册 |
| 应用、`Plugins.InProcess` 加载的插件 | 应用注册 |

同一个键出现在多个目录里时，查找先按区域、再按目录，见[回退链](#回退链)。

## 取文案：`key.L()` 与 `MessageScope`

消息键常量上的扩展方法 `L`（在 `XiHan.Framework.Primitives` 命名空间）按当前 `MessageScope` 解析。上面 `OrdersMessages` 的 `en-US.json` 模板是 `"Order '{id}' was not found."`、`"{0} orders, {1:N2} in total."` 等：

```csharp
using XiHan.Framework.Primitives;

var title = OrdersMessages.CreateTitle.L();                          // 无参数
var missing = OrdersMessages.NotFound.L(("id", orderId));            // 按名字对应 {id}
var total = OrdersMessages.Total.L(count, amount);                   // 按位置对应 {0}、{1}
var details = MessageArguments.Of(("id", orderId));
var same = OrdersMessages.NotFound.L(details);                       // 参数字典，也可直接作 Error 的 Details
```

当前作用域按下面的规则确定：

| 位置 | 作用域 | 区域 |
| --- | --- | --- |
| 调用链里（操作、管道中间件、宿主映射到管道里的端点、消息处理器、作业） | 内核在调用入口按 Baggage `xihan.locale` 安装 | 调用方区域 |
| 调用链之外（启动代码、后台线程） | 本地化特性启动时设置的进程默认作用域（`MessageScope.Default`） | 默认区域 |
| 都没有，或目录里找不到这个键 | — | 返回 `MessageTemplate.Describe(key, arguments)`，形如 `kernel.feature.start_failed (id=…, reason=…)`，参数按名字排序 |

需要在调用链之外按指定语言渲染（例如后台任务按收件人语言发邮件）时，临时安装一个作用域，`resolver` 传 `null` 沿用当前的解析器：

```csharp
using (MessageScope.Use(resolver: null, locale: recipientLocale))
{
    var subject = OrdersMessages.Shipped.L(("id", orderId));
}
```

作用域随 `AsyncLocal` 传到子任务，释放时恢复先前的作用域。

## IMessageLocalizer

需要显式区域、或要知道文案实际命中哪个区域时，注入 `IMessageLocalizer`。接口只有三个成员，其余形式是 `MessageLocalizerExtensions` 的扩展方法，由 `Resolve` 推出，各实现行为一致：

| 成员 | 返回 |
| --- | --- |
| `Resolve(key, locale, arguments)` | `Maybe<LocalizedText>`：文案与命中的区域；没有模板或占位符缺值时无值 |
| `Find(key, locale)` | 沿回退链取未格式化的模板 |
| `Options` | 当前的 `LocalizationOptions` |
| `Localize(key, locale, arguments)`（扩展） | 文案；解析不到时是键与参数的描述 |
| `Localize(key, context, arguments)`（扩展） | 按调用上下文的区域解析 |
| `Resolve(error, locale)` / `Localize(error, locale)` / `Localize(error, context)`（扩展） | 翻译 `Error`；自由文本错误没有键，`Resolve` 无值，`Localize` 返回原文 |

调用上下文上有等价的扩展方法 `context.Localize(key, arguments)` 与 `context.Localize(error)`，没有装配本地化时分别退回描述与 `Error.Message`。

```csharp
using XiHan.Framework.Localization.Abstractions.Messages;

var text = localizer.Resolve(OrdersMessages.NotFound, "zh-HK", MessageArguments.Of(("id", 42)));
if (text.TryGetValue(out var localized))
{
    // zh-HK 不在启用列表里，按同语言回退到 zh-CN
    Console.WriteLine($"{localized.Locale}: {localized.Text}");
}
```

## 回退链

`LocalizationOptions.FallbackChain(locale)` 给出查找顺序，`IMessageLocalizer` 与 `key.L()` 都按它取模板：

1. 请求的区域（规范化；不合法时用默认区域）。
2. 启用列表里同语言的其他区域，按启用列表的顺序。
3. 默认区域。
4. `en-US`：源语言，永远是最后一道回退。

链上去重并保持顺序。默认配置下请求 `zh-HK` 的链是 `zh-HK → zh-CN → zh-TW → en-US`，请求 `it-IT` 的链是 `it-IT → en-US`。占位符按实际命中区域的文化格式化。

同一个键出现在多个目录里时，外层沿回退链逐个区域找，内层按注册顺序问每个目录，第一个有这个键的就是结果。所以后注册的目录有请求区域的模板时，优先于先注册的目录里回退区域的模板；同一区域里先注册的目录优先，插件的目录不覆盖宿主在同一区域已有的模板。

## 错误的翻译

`Error` 只携带错误码、消息键与参数，`Details` 同时是模板参数：

```csharp
return Error.NotFound("ORDERS_NOTFOUND_001", OrdersMessages.NotFound, MessageArguments.Of(("id", id)));
```

- `Error.Message` 按进程默认区域渲染，用于日志与异常；没有默认作用域时是键与参数的描述。
- 宿主在 Egress 把失败写成 RFC 9457 Problem Details：`detail` 是 `IMessageLocalizer.Resolve(error, locale)` 的文案，响应头 `Content-Language` 是文案实际命中的区域（可能是回退链上的区域），字段级 `errors` 中带消息键的违规按同一区域翻译。没有装配本地化或错误是自由文本时，`detail` 是 `Error.Message`，不带 `Content-Language`。
- `Error.Literal(code, text)` 没有键、不翻译，只用于线上还原远端错误与把异常转换为错误。`WithCode` 换码时保留键与参数。
- 幂等记录保存消息键与字符串化的参数，回放时仍按回放请求的区域翻译。
- `FrameworkException`（配置与编程错误）的消息是英文，不走消息键。

gRPC 的 `grpc-message`、MCP 的 `isError` 文本、命令行的 stderr 一行 JSON 都按同一规则翻译，见[多协议暴露](/protocols/grpc)。错误码的分类与 Problem Details 的结构见[结果与错误处理](/web/errors)。

## 区域协商

调用的区域只有一个来源：Baggage `xihan.locale`。各宿主把调用方的语言写进它：

- HTTP 宿主：请求的 `baggage` 头里已有合法的 `xihan.locale` 时不覆盖；否则取 `Accept-Language` 的候选，按权重降序（同权重保持原顺序），跳过 `*`、权重为 0 与格式不合法的项，经 `LocalizationOptions.Negotiate` 协商成启用的区域写入 Baggage。没有装配本地化时取第一个合法候选并规范化，下游服务仍能拿到调用方语言。
- 命令行宿主：`--locale` 选项规范化后写入 Baggage。
- 消息信封与 CloudEvents 入站：扩展属性 `xihanlocale`。

`Negotiate` 分两轮：第一轮看任一候选是否精确命中启用列表；第二轮按语言子标签命中启用列表里第一个同语言的区域；都没有时用默认区域。精确命中优先于权重：`Accept-Language: fr-CA, de-DE;q=0.8` 协商出 `de-DE`，因为 `de-DE` 精确命中，而 `fr-CA` 只能按语言命中 `fr-FR`。

Baggage 随调用传播：HTTP 的 `baggage` 头、消息的扩展属性，于是跨服务的调用链用同一个区域。宿主尚未就绪返回 503 时还没有调用上下文，Problem Details 直接从 `Accept-Language` 协商。

## 配置

启用的区域与默认区域在配置节 `XiHan:Localization`：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Locales` | 逗号分隔的字符串 | 内置的 10 种 | 启用的区域，按优先级排列，同语言回退按这个顺序 |
| `DefaultLocale` | `string` | `en-US` | 默认区域，必须在启用列表里 |

```json
{
  "XiHan": {
    "Localization": {
      "DefaultLocale": "zh-CN",
      "Locales": "zh-CN,zh-TW,en-US"
    }
  }
}
```

::: warning Locales 要写成一个字符串
`Locales` 只按逗号分隔的字符串读取。写成 JSON 数组（`["zh-CN", "en-US"]`）读不到，静默按内置的 10 种启用。
:::

区域名不合法或默认区域不在列表里时，装配本地化特性抛出 `ArgumentException`，应用启动失败。键表与选项类型见 [Localization.Abstractions](/packages/localization-abstractions#配置)。

## 操作的标题与说明

操作在各协议上的显示文案取自消息目录里的约定键，键名由操作 ID 推出（连字符换成下划线）：`<操作 ID>.title` 与 `<操作 ID>.description` 见[操作契约](/web/operations#标题与描述)，权限、OpenAPI 标签与分组的键（`permissions.*`、`openapi.*`）见[规范化接口文档](/web/openapi#文案、标签与字段说明)。说明里不写授权要求，适配器按契约里的权限统一呈现；没有的键对应的字段不输出。

## 数据库翻译 Provider

`Localization.Database` 把翻译存进关系数据库，运营人员改了译文，应用不重新发布就生效。它是 `localization.resources@1` 的显式 Provider，装配后顶替默认的内存实现，依赖 `persistence.relational@1` 与 `caching.local@1`（翻译版本戳放在 `ICache` 里；Standard 组合包已带内存缓存，自己挑特性的宿主要加 `InMemoryCachingFeature`）。装配只多一行 `UseFeature<DatabaseLocalizationFeature>()`，EF Core 的实体登记与配置键（`XiHan:Localization:Database:*`）见 [Localization.Database](/packages/localization-database)。

查找规则：沿回退链的每个区域，先查数据库快照，再查嵌入的目录。数据库里没有的键或区域照常走嵌入目录与回退链。

快照在宿主进入服务状态后首次加载（之前只有嵌入目录的文案），最多 `MaxTranslations` 条。之后有两条路重新加载：按 `ChangeCheckIntervalSeconds`（缺省 1 秒）核对 `ICache` 里的翻译版本戳，变了就重读；按 `RefreshIntervalSeconds`（缺省 300 秒）周期刷新兜底，覆盖绕过写入方直接改表与版本戳丢失。加载失败时保留上一份快照，健康项 `localization.database.translations` 报 Degraded，应用仍在服务。

> 图：翻译在数据库里，跨实例只传一个版本戳：写入提交后换版本戳，各实例按核对间隔发现变化就整份重新加载，周期刷新兜底

查找是同步的，翻译仍在进程内快照里，`ICache` 只承载跨实例的信号。装了两级缓存（`Caching.Redis` + `Caching.Hybrid`）时核对版本戳是本机一级缓存命中，别的实例换了版本戳经 Redis 的变更通知让它失效；只装 Redis 时 `ICache` 仍是进程内的，别的实例只能等周期刷新。

写入用作用域服务 `MessageTranslationStore`，它经仓储读写，只能在调用的 Transaction 阶段内使用，所以放在操作里：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Localization.Database.Translations;
using XiHan.Framework.Primitives;

namespace Admin.Translations;

public sealed record TranslationItem(string Key, string Locale, string Template);

public sealed record SetTranslationsRequest(IReadOnlyList<TranslationItem> Items);

public sealed record SetTranslationsResponse(int Written, int Failed);

[Operation(Id, Permission = "translations.write")]
public sealed class SetTranslations(MessageTranslationStore store) : IOperation<SetTranslationsRequest, SetTranslationsResponse>
{
    public const string Id = "translations.set";

    public async ValueTask<Result<SetTranslationsResponse>> HandleAsync(SetTranslationsRequest request, InvocationContext context)
    {
        // 一次批量写入；同一批里重复的键与区域后者覆盖前者，逐项给出结果
        var entries = request.Items.Select(static i => new MessageTranslationEntry(i.Key, i.Locale, i.Template)).ToList();
        var results = await store.UpsertAsync(entries, context.CancellationToken);
        var written = results.Count(static r => r.IsSuccess);
        return new SetTranslationsResponse(written, results.Count - written);
    }
}
```

操作的登记、请求类型的序列化上下文与权限定义见[操作契约](/web/operations)。`MessageTranslationEntry` 在构造时校验：键必须符合消息键文法，区域规范化大小写，模板不能为空白，不合法抛出 `ArgumentException`。`RemoveAsync` 按键与区域批量删除，不存在的项返回 `LOCALIZATION_NOTFOUND_001`；`ListAsync(locale, skip, take)` 按键排序分页列出。

写入要等这次调用的事务提交后才落库，所以 `MessageTranslationStore` 在作用域释放时（调用已提交）才换版本戳：本实例立即重新加载，其他实例在 `ChangeCheckIntervalSeconds` 内重新加载，不用再手动调用 `ReloadAsync`。绕过 `MessageTranslationStore` 直接改表后，调用 `MessageTranslationLoader.PublishChangeAsync` 让所有实例重新加载；`ReloadAsync` 只重新加载本实例。缓存后端故障时的行为见包参考的[行为与限制](/packages/localization-database#行为与限制)。

本地化的错误码（目录不合法 `LOCALIZATION_VALIDATION_002`、目录冲突 `LOCALIZATION_CONFLICT_001`、翻译不存在 `LOCALIZATION_NOTFOUND_001`）汇总在 [Localization.Abstractions](/packages/localization-abstractions#错误码)；区域名、消息键不合法属于编程错误，在构造处抛出 `ArgumentException`。

## 大型项目建议

- **每个模块一个目录**：模块各有自己的 `<领域>Messages` 与 `Localization/` 目录，各自注册；目录名用模块的领域词，不与框架和别的模块重名。
- **翻译工作流**：`en-US.json` 是基准，开发只改它和自己的母语文件；其余语言交给翻译，按键比对缺了哪些（键常量与 `en-US.json` 一一对应，脚本很容易对出差异）。CI 里加一个检查：每个启用区域的文件都有 `en-US.json` 的全部键、占位符一致。
- **键一经发布不改名**：改措辞只改模板；键的含义变了就新起一个键，旧键随代码一起删除。数据库里按键覆盖的译文才不会失效。
- **多语言回退**：只启用真正会维护的语言，把最常用的同语言区域排在前面（如 `zh-CN,zh-TW`），让 `zh-HK`、`zh-SG` 这类没有文件的请求落到合适的译文上；`en-US` 永远是最后一道回退，所以它的文件必须完整。
- **数据库译文与嵌入文件分工**：嵌入文件是默认译文，随版本发布；数据库只存运营改过的条目。导出、审核、批量导入都走 `MessageTranslationStore` 的批量方法，导入后各实例在一个核对间隔内生效。
- **不要把用户数据放进模板**：参数按值插入，不会被再次解析；但别把用户输入当模板（当成键去查找），也别把整段 HTML 放进模板。

## 扩展

- **别的文案来源**：从文件、配置中心或远程服务读来的译文，构造成 `new MessageCatalog(name, templates)` 再 `AddMessageCatalog` 注册，查找规则与嵌入文件完全相同。运行期加载与卸载的一组译文用 `MessageCatalogRegistry.Add(owner, catalogs)` / `RemoveOwnedBy(owner)`。
- **自己的本地化实现**：写一个提供 `localization.resources@1` 的 Provider 包，登记 `IMessageLocalizer` 与 `IMessageResolver`（同一个实例同时作两者），注册 `primitives` 与 `kernel` 两个目录，启动时 `MessageScope.SetDefault` 设置进程默认作用域；再继承 `Localization.Conformance` 的 `MessageLocalizerConformance` 核对回退、格式化、`Error` 翻译与查找次序。写法参考 [Localization.Abstractions 的扩展点](/packages/localization-abstractions#扩展点)。

## 常见问题

### 能不能继续用 `IStringLocalizer` 与 `.resx`

框架不替换 `IStringLocalizerFactory`，你的 `.resx` 照常可用，但它靠线程文化，与调用上下文的区域是两套。要让两边一致，在读取 `IStringLocalizer` 之前按 `MessageScope.Current?.Locale` 设置 `CultureInfo.CurrentUICulture`；更省事的做法是把文案搬到 `Localization/<区域>.json`，用 `key.L()` 统一。

### 应用只需要中文，能不配 10 种语言吗

可以。`XiHan:Localization:Locales` 设成 `zh-CN`、`DefaultLocale` 设成 `zh-CN`，应用只写 `zh-CN.json`（`en-US.json` 建议保留作基准）。框架自己的文案仍有 10 种，不影响；没启用的区域即使有文件也不用。

### 返回的是 `orders.order.not_found (id=42)` 这样的文本

查找失败退回了描述。依次检查：目录有没有 `AddMessageCatalog`；`.csproj` 里有没有 `LogicalName`；JSON 里的键是否与常量一致；模板的占位符名与传入的参数名是否一致（缺一个整条模板就不采用）。

### 改了数据库里的译文，有的实例没生效

经 `MessageTranslationStore` 写入时各实例在 `ChangeCheckIntervalSeconds` 内重新加载，前提是各实例共享 `ICache`（两级缓存）。只装了内存缓存或只装 Redis 时，别的实例要等 `RefreshIntervalSeconds` 的周期刷新；直接改表后调用 `PublishChangeAsync`。

### 日期在中文请求里仍是英文格式

框架不改线程文化，模板也不格式化日期。按调用方区域先格式化成字符串：`when.ToString("d", LocaleName.CultureOf(locale))`，再作为参数传入。

## 延伸阅读

- 包参考：[Localization.Abstractions](/packages/localization-abstractions)、[Localization.InMemory](/packages/localization-inmemory)、[Localization.Database](/packages/localization-database)
- 错误与 Problem Details：[结果与错误处理](/web/errors)、[HTTP](/concepts/http)
- 文案出现的地方：[规范化接口文档](/web/openapi)、[MCP](/protocols/mcp)、[命令行宿主](/protocols/command-line)
- 数据库 Provider 依赖的持久化：[持久化与 Provider](/persistence/overview)
- [.NET 中的全球化和本地化](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/globalization-and-localization)
- [IETF 语言标签（维基百科）](https://zh.wikipedia.org/wiki/IETF语言标签)
- 下一页：[审计](/common/auditing)
