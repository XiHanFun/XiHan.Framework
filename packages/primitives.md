来源：https://framework.docs.xihanfun.com/packages/primitives

# XiHan.Framework.Primitives

原语层：零行为、零依赖的原语与契约，跨语言语义由 XiHan Spec 的 RFC-0001 定义。框架里所有包都引用它，应用代码里的 `Result`、`Error`、`InvocationContext`、清单模型都来自这里。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Primitives` |
| 环层 | Ring 0（原语） |
| 能力 | — |
| 特性入口 | — |
| 配置节 | — |
| 依赖 | 无 |
| AOT | 兼容 |
| 稳定性 | 冻结承诺：只增不改，跨大版本不破坏 |

## 概述

原语层只放跨语言都需要、并且十年内不应改变语义的类型：结果与错误、可选值、强类型标识、调用上下文、管道阶段、生命周期状态、稳定性标记、清单的对象模型与格式校验、消息键与模板。它不包含任何实现、基类、宿主、依赖注入、反射或序列化代码，也不引用任何包。

冻结规则：只允许新增类型与成员，不允许改签名、默认值与语义；公开面以 `PublicAPI.Shipped.txt` 为准，CI 禁止修改已发布的行。必须破坏时发布新包 `XiHan.Framework.Primitives.V2` 与旧包并存。

## 安装与启用

一般不单独引用：内核与所有子系统包都依赖它，组合包会带上它。只写共享契约的类库可以单独引用：

```bash
dotnet add package XiHan.Framework.Primitives --prerelease
```

当前是预览版，安装要带 `--prerelease`；从源码或本地包源引用见[环境与安装](/getting-started/installation)。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `Result` / `Result<T>` | 成功或携带 `Error` 的失败；值与错误可隐式转换；`default` 视为未初始化的失败 |
| `Error` / `ErrorCode` | 错误码 `<域>_<KIND>_<NNN>`、消息键、细节与内部错误；工厂方法校验 KIND 段；`Error.Literal` 承载线上还原与异常转换的文本 |
| `Maybe` / `Maybe<T>` | 类型层面的「可能没有」，`default` 即无值 |
| `ITypedId<TValue>` / `TypedId<TTag, TValue>` | 强类型标识，线上编码为底层值 |
| `InvocationContext` | 取消令牌、截止时间、W3C Trace、Baggage、作用域对象袋与作用域服务 |
| `TraceParent` | W3C `traceparent` 的解析与写出：`TryParse`、`ToString()`、`TraceId`、`SpanId`、`Sampled`；HTTP、消息信封与插件元数据共用一条文法 |
| `DeadlineText` | 截止时间文本的解析与写出（RFC-0003 规则 8）：`TryParse(text, out deadline)` 按文法整串匹配，必须有 `T`、秒与偏移，小数一到九位、比 100 纳秒细的部分截断，读不出返回 `false`；`Format(deadline)` 写成 UTC、七位小数加 `+00:00`。HTTP 的 `xihan-deadline` 与插件协议的 `deadline` 共用；`TryParse` 转给 `TimestampText` |
| `TimestampText` | RFC 3339 时间戳文本的解析（RFC-0003 规则 8 的读法）：`TryParse(text, out timestamp)` 按整串匹配、不裁剪空白，必须有 `T`（或 `t`）、秒与偏移（`Z`、`z` 或 `±HH:MM`），小数一到九位、比 100 纳秒细的部分截断，读出的是 UTC 时刻；不交给 `DateTimeOffset.TryParse`，没有偏移的文本不按本机时区读。截止时间的文本与消息信封的 `time` 共用，只有解析，没有写出 |
| `OperationId` | 操作 ID 的文法：`IsValid`、`Validate`、`ResourceOf`、`VerbOf`；`MaxLength` = 128 |
| `BaggageKeys` | 已登记的 Baggage 键：`xihan.tenant`、`xihan.principal`、`xihan.correlation`、`xihan.idempotency-key`、`xihan.locale`；值的约束 `MaxValueLength`（256）与 `IsAcceptableValue(value)`（非空、不超长、不含控制字符与孤立的代理项，ADR-0204、ADR-0321） |
| `UnicodeText` | 文本的 Unicode 判定（Stable）：`HasLoneSurrogate(text)` 判文本里有没有孤立的代理项（不在一对之中的 U+D800–U+DFFF 码元：单独的高或低代理项、颠倒的一对、末尾的高代理项），成对的是平面以外的一个字符、不算（RFC-0001「孤立的代理项」，ADR-0321）。宽松的编码（`Encoding.UTF8`、`Uri.EscapeDataString`、JSON 写出器）把孤立的代理项换成 U+FFFD，只差在它上面的两段文本编出相同的字节；标识、Baggage 的值与运营方配置的前缀后缀都用它拒收，从外部输入拼这类文本之前先用它判断 |
| `PipelineStage` / `PipelineStageExtensions` | 固定的十一个管道阶段及其清单名 |
| `LifecycleState` / `LifecycleStateExtensions` | 九个生命周期状态与合法迁移（`CanTransitionTo`、`IsServing`） |
| `Stability` / `ApiLevelAttribute` | 稳定性分级 |
| `FrameworkException` | 带错误码的异常基类，`ToError()` 转成 `Error` |
| `FrameworkInfo` | 框架名称、版本、规范版本、仓库与文档地址；版本由构建期常量提供 |
| `Redaction` | 机密遮蔽：`Mask`（`***`）与 `Redact(value)`（null 原样返回，其余一律 `***`）；选项与携带凭据的记录在 `ToString()` 里以它打印凭据 |
| `MessageTemplate` / `MessageArguments` / `MessageKeyExtensions` | 消息键文法、`{name}` / `{0}` 模板格式化、参数字典、`key.L()` |
| `IMessageResolver` / `MessageScope` | 消息解析器契约（`TryResolve` 解析，`Negotiate` 把调用方区域协商成启用区域，缺省原样返回）与环境作用域 |
| `Manifests.*` | 清单对象模型：`Manifest`、`CapabilityDeclaration`、`CapabilityRequirement`、`Binding`、`Contributions`、`PipelineContribution`、`ConfigContribution`、`ManifestKind`、`ManifestRole`，以及各字段的文法 `CapabilityId`、`ManifestId`、`ActivationEvent`（`IsValid`：`onStartup`、`onOperation:<模式>`、`onEvent:<模式>`，后者的模式可以带下划线） |

## 使用示例

结果与错误：

```csharp
using XiHan.Framework.Primitives;

namespace Shop.Inventory;

public static class InventoryErrors
{
    public const string OutOfStock = "SHOP_CONFLICT_001";
}

public static class InventoryMessages
{
    public const string OutOfStock = "shop.inventory.out_of_stock";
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
```

强类型标识：

```csharp
using XiHan.Framework.Primitives;

namespace Shop.Inventory;

public sealed class WarehouseTag;

public static class Warehouses
{
    public static TypedId<WarehouseTag, string> Main { get; } = new("main");
}
```

消息键取当前区域的文案（按 `MessageScope.Current`：调用链里是调用方语言，否则是进程默认区域；找不到键时返回「键 (参数)」）：

```csharp
var text = InventoryMessages.OutOfStock.L(("requested", 3), ("available", 1));
```

## 行为与限制

| 规则 | 说明 |
| --- | --- |
| 成功值非空 | `Result.Success<T>(value)` 拒绝 `null`；可能没有值时用 `Result<Maybe<T>>` |
| 消息键文法 | `^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$`，首段是领域，最长 128 个字符（`MessageTemplate.MaxKeyLength`） |
| Baggage 键 | 键名格式 `xihan.<name>`（`BaggageKeys.IsWellFormed`），登记表见 `BaggageKeys.Registered`；各载体入站只收已登记的键、出站只写已登记的键（`BaggageKeys.IsRegistered`），格式合法的其他键只在进程内可用；已登记键的值不合 `IsAcceptableValue`（含有孤立的代理项）时入站丢弃这个成员、`WithBaggage` 抛 `ArgumentException`，幂等键照旧留着交给 Idempotency 阶段；主体只传 ID，敏感信息不进 Baggage |
| 清单校验 | `Manifest.Validate()` 校验字段格式与跨字段约束，失败为 `PRIMITIVES_VALIDATION_001` |
| 消息文案 | `ManifestMessages` 与 `ResultMessages` 是本包的消息键常量，文案在 `Localization/<区域>.json`，只是嵌入资源，由 `Localization.InMemory` 代为装载；`IMessageResolver.Negotiate` 协商出的区域由内核按调用的 Baggage 安装，本地化特性设进程默认 |
| 遮蔽 | `Redaction` 供选项与携带凭据的记录在 `ToString()` 里打印口令、密钥、令牌与整串连接串（RFC-0014） |

| 错误码 | 情形 |
| --- | --- |
| `PRIMITIVES_VALIDATION_001` | 原语参数非法：空错误码、空消息键、清单跨字段约束等 |
| `PRIMITIVES_VALIDATION_002` | 使用了未初始化的 `Result`（`default` 值） |

一致性向量在 XiHan Spec 的 `conformance/vectors/primitives/`：错误码格式、生命周期迁移、能力依赖文本、Baggage 键（值的约束另有以码元写出孤立与成对代理项的 `acceptableUtf16` / `unacceptableUtf16`）、操作 ID（含 128 个字符的上限两侧），单元测试直接回放；截止时间文本的文法回放 `plugin/deadlines.json` 的合法、不合法与写出三部分。Go SDK 的 `primitives` 包通过同一套向量。

## 相关

- [结果与错误](/web/errors)
- [国际化](/common/localization)
- [生命周期与健康](/startup/lifecycle)
- [Kernel](./kernel)
- 规范：RFC-0001《原语》、RFC-0003《调用上下文与传播》、RFC-0010《本地化》
