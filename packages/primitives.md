来源：https://framework.docs.xihanfun.com/packages/primitives

# XiHan.Framework.Primitives

原语层：零行为、零依赖的原语与契约，跨语言语义由 XiHan 规范的 RFC-0001 定义。框架里所有包都引用它，应用代码里的 `Result`、`Error`、`Maybe`、`InvocationContext`、清单模型都来自这里。读完这页，你能看懂每一组原语的用途与边界，知道哪些类型可以放心长期依赖，并按原语的约定写自己的契约。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Primitives` |
| 环层 | Ring 0（原语） |
| 能力 | 无（不是能力包，没有清单） |
| 特性入口 | 无 |
| 配置节 | 无 |
| 依赖 | 无（只引用 .NET 基础类库） |
| AOT | 兼容，零反射 |
| 稳定性 | 整体冻结：只增不改；公开类型都是 `Stable`，只有 `NodeRoleName` 与 `Manifest.NodeRoles` 是 `Preview` |

## 概念

原语层只放跨语言都需要、并且长期不应改变语义的类型：结果与错误、可选值、强类型标识、调用上下文、管道阶段、生命周期状态、稳定性标记、清单的对象模型与格式校验、消息键与模板。它不包含实现、基类、宿主、依赖注入、反射或序列化代码，也不引用任何包。

为什么单独成一层：原语是所有包、所有语言 SDK、所有协议适配器共享的词汇。它一旦漂移，上面的一切都要跟着改；把它压到最小并冻结，内核与子系统才能各自演进。这也是[微内核](/concepts/microkernel)「内核只留最小机制」在类型层面的落点。

> 图：原语层的公开类型按用途分成八组，全部是 Stable，只有节点角色的文法与清单的 NodeRoles 是 Preview；上面的每一层都依赖它，它不依赖任何包

| 想做的事 | 用哪个原语 | 不要这样做 |
| --- | --- | --- |
| 表达可预期的失败（未找到、冲突、校验不过） | `Result` / `Result<T>` + `Error` | 抛异常、返回 `null` 或错误码整数 |
| 表达「可能没有」 | `Maybe<T>` | 返回 `null`、空字符串或默认实例 |
| 区分同为字符串或整数的不同标识 | `TypedId<TTag, TValue>` | 到处传裸 `string` / `long` |
| 面向人的文案 | 消息键常量 + `key.L()` | 在代码里写中文或英文句子 |
| 在调用之间传递截止时间、追踪与 Baggage | `InvocationContext` | 绑定 `HttpContext` 或线程静态变量 |

`Result` 与 `Error` 的线上 JSON 编码不在本包，在内核的 `ResultJson`（原语层不含序列化代码），见 [Kernel](/packages/kernel#主要类型)。

## 快速开始

一般不单独安装：内核与所有子系统包都依赖它，组合包会带上它。只写共享契约的类库可以单独引用：

```bash
dotnet add package XiHan.Framework.Primitives
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

返回 `Result` 表达失败，用 `Maybe` 表达没有，用强类型标识区分不同的 ID：

```csharp
using XiHan.Framework.Primitives;

namespace Shop.Inventory;

public static class InventoryErrors
{
    public const string OutOfStock = "SHOP_CONFLICT_001";
    public const string UnknownWarehouse = "SHOP_NOTFOUND_001";
}

public static class InventoryMessages
{
    public const string OutOfStock = "shop.inventory.out_of_stock";
    public const string UnknownWarehouse = "shop.inventory.unknown_warehouse";
}

public sealed class StockLedger
{
    private int _available = 10;

    public Result Reserve(int quantity)
    {
        if (quantity > _available)
        {
            return Error.Conflict(InventoryErrors.OutOfStock, InventoryMessages.OutOfStock,
                MessageArguments.Of(("requested", quantity), ("available", _available)));
        }

        _available -= quantity;
        return Result.Success();
    }
}

public sealed class WarehouseTag;

public static class Warehouses
{
    public static TypedId<WarehouseTag, string> Main { get; } = new("main");

    private static readonly Dictionary<string, int> _capacity = new(StringComparer.Ordinal) { ["main"] = 500 };

    // 没有是正常结果：Find 返回 Maybe
    public static Maybe<int> FindCapacity(TypedId<WarehouseTag, string> id)
        => _capacity.TryGetValue(id.Value, out var capacity) ? Maybe.Some(capacity) : default;

    // 必须有值：没有时是失败结果
    public static Result<int> GetCapacity(TypedId<WarehouseTag, string> id)
        => FindCapacity(id).ToResult(Error.NotFound(InventoryErrors.UnknownWarehouse, InventoryMessages.UnknownWarehouse,
            MessageArguments.Of(("id", id.Value))));
}
```

消息键按当前区域取文案（`MessageScope.Current`：调用链里是调用方语言，否则是进程默认区域；找不到键时返回「键 (参数)」形式）：

```csharp
var text = InventoryMessages.OutOfStock.L(("requested", 3), ("available", 1));
```

文案放在应用消息目录的 `Localization/<区域>.json`，见[全球化和本地化](/common/localization)。

## 详细用法

### 主要类型

结果与错误：

| 类型 | 说明 |
| --- | --- |
| `Result` / `Result<T>` | 成功或携带 `Error` 的失败，互斥。`Success()`、`Success<T>(value)`（拒绝 `null`）、`Failure(error)`；`Error` 与值可以隐式转换成结果。`IsSuccess`、`IsFailure`、`Error`、`Match`、`Bind`，泛型版另有 `TryGetValue`、`ValueOr`、`ValueOrThrow`、`Map`、`ToResult()`。`default` 视为未初始化的失败（`PRIMITIVES_VALIDATION_002`） |
| `Error` | 错误码、消息键、细节（`Details`，只放 JSON 值）与内部错误（`Inner`）。工厂方法 `Validation`、`NotFound`、`Conflict`、`Denied`、`Unavailable`、`Unexpected` 核对错误码的 KIND 段与方法一致，不一致抛 `ArgumentException`；`Literal(code, text)` 承载线上还原与异常转换的文本。`Message` 按当前区域解析，`Kind` 取 KIND 段，`WithCode`、`WithText` 派生副本 |
| `ErrorCode` | 错误码文法 `<域>_<KIND>_<NNN>`：`IsValid`、`Validate`、`KindOf`、`DomainOf`；常量 `InvalidArgument`（`PRIMITIVES_VALIDATION_001`）与 `UninitializedResult`（`PRIMITIVES_VALIDATION_002`） |
| `FrameworkException` | 带错误码的异常基类，用于配置错误与编程错误；`Code`，`ToError()` 转成 `Error.Literal`，内部的 `FrameworkException` 转成 `Inner` |
| `ResultMessages` | 本包结果相关的消息键常量 |

可选值与标识：

| 类型 | 说明 |
| --- | --- |
| `Maybe` / `Maybe<T>` | 类型层面的「可能没有」，`default` 即无值。`Maybe.Some(value)`（拒绝 `null`）、`Maybe.None<T>()`、`Maybe.From(value)`（`null` 为无值）；`HasValue`、`TryGetValue`、`ValueOr`、`ValueOrThrow`、`Match`、`Map`、`Bind`、`ToResult(error)` |
| `TypedId<TTag, TValue>` / `ITypedId<TValue>` | 强类型标识：`TTag` 是只用于区分的空类型，`Value` 是底层值；线上编码为底层值，标签不上线 |

调用上下文：

| 类型 | 说明 |
| --- | --- |
| `InvocationContext` | 取消令牌、截止时间、W3C Trace、Baggage、调用内的对象袋与作用域服务，详见[调用上下文](/startup/invocation-context) |
| `BaggageKeys` | 已登记的 Baggage 键 `xihan.tenant`、`xihan.principal`、`xihan.correlation`、`xihan.idempotency-key`、`xihan.locale`；`Registered`、`IsWellFormed`、`IsRegistered`、`IsAcceptableValue`、`MaxValueLength`（256） |
| `TraceParent` | W3C `traceparent` 的解析与写出：`TryParse`、`ToString()`、`TraceId`、`SpanId`、`Sampled`；只认 `00-` 版本、小写十六进制、标识不全为零的写法。HTTP、消息信封与插件元数据共用这一条文法 |
| `DeadlineText` | 截止时间文本：`TryParse(text, out deadline)` 按整串匹配，必须有 `T`、秒与偏移，小数一到九位、比 100 纳秒细的部分截断，读不出返回 `false`；`Format(deadline)` 写成 UTC、七位小数加 `+00:00`。HTTP 的 `xihan-deadline` 与插件协议共用 |
| `TimestampText` | RFC 3339 时间戳文本的解析：`TryParse(text, out timestamp)`，文法与 `DeadlineText` 相同，读出 UTC 时刻；没有偏移的文本不按本机时区读。消息信封的 `time` 用它，只有解析没有写出 |

消息与本地化：

| 类型 | 说明 |
| --- | --- |
| `MessageTemplate` | 消息键文法（`^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$`，首段是领域，最长 `MaxKeyLength` = 128）：`IsValidKey`、`ValidateKey`、`DomainOf`；模板 `{name}` / `{0}` 占位符（可带 `:format`）的 `Format`、`TryFormat`、`PlaceholdersOf`；`Describe(key, arguments)` 给出未解析时的「键 (参数)」形式 |
| `MessageArguments` | 参数字典：`Of(("name", value), …)` 按名字，`Positional(…)` 按位置 |
| `MessageKeyExtensions` | `key.L()`、`key.L(("name", value))`、`key.L(a, b)`：按 `MessageScope.Current` 取文案 |
| `IMessageResolver` | 消息解析器契约：`TryResolve(key, locale, arguments, out text)`；`Negotiate(locale)` 把调用方区域协商成启用的区域，缺省原样返回 |
| `MessageScope` | 环境作用域：`Current`、`Default`、`SetDefault(resolver, locale)`、`Use(resolver, locale)`（`using` 释放时恢复）、`Resolve(key, arguments)` |

状态、阶段与稳定性：

| 类型 | 说明 |
| --- | --- |
| `LifecycleState` / `LifecycleStateExtensions` | 九个生命周期状态；`CanTransitionTo`、`IsServing`（`Ready` 或 `Degraded`）、`IsTerminal`（`Stopped`），见[生命周期与健康](/startup/lifecycle) |
| `PipelineStage` / `PipelineStageExtensions` | 十一个管道阶段；`All`、`ToManifestName()`、`TryParse(name, out stage)`，见[执行管道](/startup/pipeline) |
| `Stability` / `ApiLevelAttribute` | 稳定性分级与标注，见下文 |
| `FrameworkInfo` | `Name`、`SpecVersion`、`Version`（构建期生成的常量，不经反射）、`Repository`、`Documentation` |

文本与文法：

| 类型 | 说明 |
| --- | --- |
| `OperationId` | 操作 ID 的文法 `<资源>.<动词>`：`IsValid`、`Validate`、`ResourceOf`、`VerbOf`，最长 128 个字符 |
| `UnicodeText` | `HasLoneSurrogate(text)` 判断文本里有没有孤立的代理项（不成对的 U+D800–U+DFFF 码元）。宽松的编码把它换成 U+FFFD，只差在它上面的两段文本编出相同的字节；标识、Baggage 的值与运营方配置的前缀后缀都用它拒收 |
| `Redaction` | 机密遮蔽：`Mask`（`***`）与 `Redact(value)`（`null` 原样返回，其余一律 `***`）；选项与携带凭据的记录在 `ToString()` 里以它打印口令、密钥、令牌与整串连接串 |

清单模型（命名空间 `XiHan.Framework.Primitives.Manifests`），与 `xihan.manifest.json` 的 Schema 一一对应：

| 类型 | 说明 |
| --- | --- |
| `Manifest` | 清单全部字段：`Id`、`Version`（SemVer）、`Primitives`、`Stability`、`Kind` 必填；`Package`、`Role`（缺省 `Provider`）、`Isolation`、`Provides`、`Requires`、`Bindings`、`Contributes`、`Activation`、`NodeRoles`（Preview）、`Permissions`、`Entry` 可选。单字段格式在设值时校验，不合抛 `ArgumentException`；`Validate()` 检查跨字段约束，见[特性与清单](/startup/features) |
| `ManifestKind` / `ManifestRole` / `PluginIsolation` | `Capability`、`Provider`、`Plugin`、`Host`、`Protocol`；`Provider`、`Default`；`InProcess`、`Wasm`、`OutOfProcess` |
| `CapabilityDeclaration` | 提供的能力 `id@version`：`Parse`、`TryParse` |
| `CapabilityRequirement` | 依赖的能力 `id@[^]version[?]`：`Parse`、`TryParse`、`Optional`、`IsSatisfiedBy(declaration)` |
| `Binding` | 资源绑定：`Name`、`Type`、`Required`（缺省 `true`） |
| `Contributions` / `PipelineContribution` / `ConfigContribution` | 贡献点：管道、操作、配置节、权限、健康条目 |
| `ManifestId` / `CapabilityId` / `ActivationEvent` | 字段的文法：清单 ID `xihan.<领域>.<名字>`、能力 ID `<领域>.<名字>`、激活事件 `onStartup` / `onOperation:<模式>` / `onEvent:<模式>` |
| `NodeRoleName` | 节点角色名的文法（Preview）：小写字母开头，只有小写字母、数字与连字符，最长 `MaxLength` = 64 |
| `ManifestMessages` | `Validate()` 失败时用的消息键常量 |

### 稳定性分级

`Stability` 的五个级别是对使用者的承诺，以同一大版本内的小版本与补丁版本衡量：

| 级别 | 同一大版本内 | 破坏的要求 |
| --- | --- | --- |
| `Stable` | 不破坏 | 不允许；要去掉先转 `Deprecated`，到下一个大版本移除 |
| `Preview` | 小版本可以破坏，补丁版本不破坏 | 每一处破坏单独登记，并在更新日志给出迁移方式 |
| `Experimental` | 小版本可以破坏或移除，补丁版本不破坏 | 同 `Preview` |
| `Internal` | 不承诺 | 只供声明它的包自己使用，被其他包引用即构建失败 |
| `Deprecated` | 保留至少两个小版本，下一个大版本前的最后一个小版本升为编译错误 | 只在大版本移除 |

- **什么算破坏**：删除公开成员；改签名（参数、默认值、可空注解）；给要实现的接口或抽象类加抽象成员；改基类或加密封；签名不变但语义改变也算。
- **生效级别**：成员没有单独标注时取所在类型的级别，成员的级别不得高于所在类型。
- **只升不降**：级别可以从 `Experimental` 升到 `Preview` 再升到 `Stable`，不能降回去绕开破坏限制。
- **`Stable` 不依赖不稳定的类型**：`Stable` 成员的签名不得引用 `Preview` 或 `Experimental` 的类型。
- 编译期由 [Kernel.Analyzers](/packages/kernel-analyzers) 检查：XH0006（签名引用了不稳定的类型）、XH0007（成员级别高于所在类型）、XH0008（`Stable` 成员声明可选参数）。

`ApiLevelAttribute(stability, since)` 写在类型或成员上，`Since` 是开始提供的版本，`ScheduledStable` 可选地写计划转为 `Stable` 的版本。

原语层自身的规则比上表更严：整体冻结，只增不改，不适用 `Preview` 的破坏豁免；公开面以 `PublicAPI.Shipped.txt` 为准，必须破坏时发布新包 `XiHan.Framework.Primitives.V2` 与旧包并存。

### 行为与限制

| 规则 | 说明 |
| --- | --- |
| 成功值非空 | `Result.Success<T>(value)` 与 `Maybe.Some(value)` 拒绝 `null`；可能没有值时用 `Result<Maybe<T>>` |
| 查找的命名 | `Find…` 返回 `Maybe<T>`，没有是正常结果；`TryGet…` 只用于 `bool` 加 `out`；`Get…` 必定交出值，没有时是失败结果或编程错误 |
| 缺失用 `null` | 公开契约里可选的值缺失时用 `null`，不用空字符串或默认实例 |
| 错误码文法 | `^[A-Z][A-Z0-9]*_[A-Z][A-Z0-9]*_[0-9]{3}$`，首段是领域，第二段是 KIND |
| 消息键文法 | `^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$`，首段是领域，最长 128 个字符 |
| Baggage | 键名格式 `xihan.<name>`；各载体只收发已登记的键；已登记键的值不合 `IsAcceptableValue` 时外部输入里丢弃、`WithBaggage` 抛 `ArgumentException`，幂等键例外；主体只传 ID，敏感信息不进 Baggage |
| 文法按整串匹配 | 各文法都是整串匹配，不裁剪首尾空白，不换别的格式再试 |
| 清单校验 | 单字段在设值时校验；`Manifest.Validate()` 校验跨字段约束，失败为 `PRIMITIVES_VALIDATION_001` |
| 消息文案 | `ResultMessages` 与 `ManifestMessages` 的文案在包内 10 种区域的 `Localization/<区域>.json`，只是嵌入资源，由本地化 Provider 装载；`IMessageResolver.Negotiate` 协商出的区域由内核按调用的 Baggage 安装 |

### 错误码

| 错误码 | 情形 |
| --- | --- |
| `PRIMITIVES_VALIDATION_001` | 原语参数非法：清单跨字段约束不满足（插件没有声明隔离方式、非插件声明了隔离方式或权限、重复的提供或依赖或绑定、插件声明了节点角色）等 |
| `PRIMITIVES_VALIDATION_002` | 使用了未初始化的 `Result`（`default` 值） |

## 进阶与大型项目

- **契约程序集只引用原语与抽象**：模块之间共享的请求、响应、错误码与消息键常量放进只引用本包（以及需要的 `.Abstractions`）的契约程序集，调用方不必带上实现。
- **错误码按模块分领域**：每个模块一个领域前缀（`SHOP`、`BILLING`），常量集中在 `<模块>Errors`，消息键集中在 `<模块>Messages`；错误码一经发布就是对外契约，客户端会按它分支。
- **标识一律强类型**：跨模块传递的 ID 用 `TypedId` 或自己的值类型，避免把订单 ID 当成客户 ID 传进去这类错误在编译期就被挡住。
- **自己的公开 API 也标稳定性**：扩展包同样用 `[ApiLevel]` 标注，并启用 [Kernel.Analyzers](/packages/kernel-analyzers) 让编译器守住级别规则。
- **一致性向量**：XiHan 规范的 `conformance/vectors/primitives/` 收录错误码格式、生命周期迁移、能力依赖文本、Baggage 键与值、操作 ID、`traceparent` 与 Result 的线上编码；其他语言 SDK 的同名原语通过同一套向量，跨语言系统的行为因此一致。

## 扩展与二次开发

原语层冻结，本身没有可替换的实现。可以接入的位置：

| 扩展点 | 用途 |
| --- | --- |
| `IMessageResolver` | 自己的消息目录（数据库、远程配置）；一般直接用本地化 Provider，见[全球化和本地化](/common/localization) |
| `ITypedId<TValue>` | 自己的标识值类型 |
| `ApiLevelAttribute` | 给扩展包的公开 API 标注稳定性 |
| `Error` 工厂与 `ErrorCode` | 按文法定义本模块的错误码 |

## 常见问题

### 什么时候返回 `Result`，什么时候抛异常

调用方能处理的失败（未找到、冲突、校验不过、暂不可用）返回 `Result`，宿主会把它翻译成协议的错误响应；配置错误与编程错误（参数为 `null`、文法不对）抛异常，`FrameworkException` 带错误码，消息是英文、不本地化。

### `Maybe<T>` 和可空引用类型有什么区别

`Maybe<T>` 在类型层面表达「可能没有」，调用方必须处理无值的情况，值类型与引用类型写法一致，线上编码与 `null` 等价。可空引用类型只是编译器提示。公开契约里「查找」这类结果用 `Maybe`，可选的输入参数用可空类型。

### 为什么 `Error.Conflict("SHOP_NOTFOUND_001", …)` 抛异常

工厂方法核对错误码的 KIND 段：`Conflict` 只接受 `<域>_CONFLICT_<NNN>`。按失败的种类选工厂方法，或改错误码。

### 原语层为什么不提供序列化

原语层保持零行为、零依赖与零反射。.NET 里 `Result` 与 `Error` 的线上 JSON 编码在内核的 `ResultJson`，经源生成的元数据读写。

## 延伸阅读

- [Kernel](/packages/kernel)、[Kernel.Analyzers](/packages/kernel-analyzers)
- [调用上下文](/startup/invocation-context)、[生命周期与健康](/startup/lifecycle)、[执行管道](/startup/pipeline)、[特性与清单](/startup/features)
- [结果与错误处理](/web/errors)、[全球化和本地化](/common/localization)
- 概念：[微内核](/concepts/microkernel)、[语言中立规范与多语言 SDK](/concepts/language-neutral)
- 规范：RFC-0001《原语层》、RFC-0003《调用上下文与传播》、RFC-0010《本地化》
