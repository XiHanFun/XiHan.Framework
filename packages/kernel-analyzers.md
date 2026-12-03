来源：https://framework.docs.xihanfun.com/packages/kernel-analyzers

# XiHan.Framework.Kernel.Analyzers

Roslyn 分析器：把公开 API 的稳定性标注与级别依赖、Stable 不用可选参数、类型命名、Internal API 的越界使用与 Ring 0/1 零反射这些规则交给编译器执行，诊断 XH0001～XH0008 全部是错误级。读完这页你能在自己的扩展包里启用同一套规则，并按每条诊断的错误与改正示例修掉它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Kernel.Analyzers` |
| 环层 | 工具链 |
| 能力 | — |
| 特性入口 | —（分析器 `PublicTypeAnalyzer`、`InternalApiUsageAnalyzer`、`ReflectionUsageAnalyzer`、`StabilityDependencyAnalyzer`、`OptionalParameterAnalyzer`） |
| 配置节 | —（范围由 MSBuild 属性 `XiHanFrameworkPackage`、`XiHanRing` 控制） |
| 依赖 | 只在构建期使用 `Microsoft.CodeAnalysis.CSharp`；目标 `netstandard2.0`，开发依赖，不进入运行时；包里带 `buildTransitive/XiHan.Framework.Kernel.Analyzers.props` |
| AOT | 不适用（编译期组件） |
| 稳定性 | —（编译期组件，不标注 `[ApiLevel]`） |

## 概念

框架的公开 API 有一套硬约束：每个公开类型标注稳定性（`[ApiLevel]`），`Stable` 的签名不能依赖还会变的 `Preview` / `Experimental` 类型，`Stable` 的方法不用可选参数（加参数会破坏二进制兼容），类型名不带归属前缀与空泛的后缀，原语层与内核不用反射。这些规则写在文档里会被遗忘，写进评审清单会漏看；分析器让编译器在每次构建时执行它们，违反即构建失败。

规则按项目的 MSBuild 属性生效，应用只引用分析器时只得到 XH0003，命名规则不会作用于应用代码：

> 图：规则按项目的 MSBuild 属性生效：引用分析器即得到 XH0003，XiHanFrameworkPackage 打开框架包规则，XiHanRing 为 0 或 1 才查反射

稳定性分级（`XiHan.Framework.Primitives.Stability`）：`Stable` = 0、`Preview` = 1、`Experimental` = 2、`Internal` = 3、`Deprecated` = 4；标注写成 `[ApiLevel(Stability.Preview, "<起始版本>")]`，可选的 `ScheduledStable` 写计划转为 Stable 的版本（[Primitives](/packages/primitives)）。

何时用：

- 向框架仓库提交正式包：已由 `framework/src/Directory.Build.props` 统一引用并设置 `XiHanFrameworkPackage=true`，不需要再做什么。
- 自己维护框架扩展包，想遵守同样的命名与稳定性规则：按下文启用。
- 应用想在编译期挡住对标注为 `Internal` 的 API 的使用：只引用分析器即可得到 XH0003。

## 快速开始

```bash
dotnet add package XiHan.Framework.Kernel.Analyzers
```

框架包对分析器的引用带 `PrivateAssets="all"`，不会传递给应用；应用要用 XH0003 时自己引用。扩展包要启用框架包规则时设置属性：

```xml
<PropertyGroup>
  <!-- 启用 XH0001 / XH0002 / XH0004 / XH0006～XH0008 -->
  <XiHanFrameworkPackage>true</XiHanFrameworkPackage>
</PropertyGroup>
```

分析器经 `build_property.*` 读取这两个属性，属性必须声明为编译器可见：包里的 `buildTransitive/XiHan.Framework.Kernel.Analyzers.props` 已把 `XiHanFrameworkPackage` 与 `XiHanRing` 声明为 `CompilerVisibleProperty`，以包引用分析器的项目只需设置属性。框架仓库内以项目引用分析器（`OutputItemType="Analyzer"`），由 `framework/src/Directory.Build.props` 声明同样的两项。

构建时违反规则的代码直接报错，错误行带帮助链接：

```text
Wrong.cs(5,21): error XH0001: Public type 'ReportExporter' must be annotated with [ApiLevel]
Wrong.cs(11,21): error XH0004: Type name 'ReportManager' uses the forbidden word 'Manager'
```

## 配置

| MSBuild 属性 | 值 | 作用 |
| --- | --- | --- |
| `XiHanFrameworkPackage` | `true`（不区分大小写） | 启用 XH0001、XH0002、XH0004、XH0006、XH0007、XH0008 |
| `XiHanRing` | `0` 或 `1` | 启用 XH0005；未设置或不是整数视为不在 Ring 0/1 |

`XiHanRing` 只有原语层（`0`）与内核（`1`）设置；更高环层允许反射，例如 `Plugins.InProcess` 在标注 `RequiresDynamicCode` 后使用。

## 规则

全部规则的类别是 `XiHan`、级别 Error、缺省启用，帮助链接指向本包 README。分析器跳过编译器生成的代码，**不带代码修复**（没有 `CodeFixProvider`），按下面的改正示例手改。

| 规则 | 范围 | 消息 |
| --- | --- | --- |
| `XH0001` | 框架包 | `Public type '{0}' must be annotated with [ApiLevel]` |
| `XH0002` | 框架包 | `Type name '{0}' must not start with 'XiHan' because the namespace already identifies ownership` |
| `XH0003` | 所有引用了分析器的项目 | `'{0}' is annotated with Internal stability and must not be used outside its own assembly` |
| `XH0004` | 框架包 | `Type name '{0}' uses the forbidden word '{1}'` |
| `XH0005` | Ring 0/1 | `'{0}' is a reflection API, which is forbidden in the primitives and kernel rings` |
| `XH0006` | 框架包 | `'{0}' is Stable but its signature references '{1}', which is {2}` |
| `XH0007` | 框架包 | `'{0}' is annotated {1}, which is higher than {2} on its containing type '{3}'` |
| `XH0008` | 框架包，程序集名以 `.Testing` / `.Conformance` 结尾的除外 | `'{0}' is Stable and must not declare the optional parameter '{1}'; use an overload or an options record` |

下面的示例都在设置了 `XiHanFrameworkPackage=true` 的扩展包里编译验证过（XH0005 在 `XiHanRing=1` 的项目里）。

### XH0001 公开类型缺少 ApiLevel

只看「有效公开」的类型（自身与全部包含类型都是 `public`）；编译里找不到 `ApiLevelAttribute`（没引用原语层）时不报。

```csharp
// 错
public sealed class ReportExporter;

// 对
[ApiLevel(Stability.Preview, "1.0")]
public sealed class ReportExporter;
```

### XH0002 类型名带 XiHan 前缀

归属由命名空间表达，类型名不重复它。

```csharp
[ApiLevel(Stability.Preview, "1.0")]
public sealed class XiHanReportWriter;   // 错

[ApiLevel(Stability.Preview, "1.0")]
public sealed class ReportWriter;        // 对
```

### XH0003 在定义程序集之外使用 Internal API

按 `[ApiLevel]` 的级别判定 `Internal`，以成员的原始定义判定，泛型实例化后仍能命中；类型或它的任一包含类型标为 Internal 时，类型名出现在源码里也报。程序集内部可以用自己的 Internal API；编译里没有 `ApiLevelAttribute` 时不查。

```csharp
// 另一个程序集里：[ApiLevel(Stability.Internal, "1.0")] public sealed class ReportCursor { public int Position { get; set; } }

[ApiLevel(Stability.Preview, "1.0")]
public sealed class ReportReader
{
    public int Peek(ReportCursor cursor) => cursor.Position;   // 错：用了别的程序集的 Internal 类型
}
```

改正：改用那个程序集公开的 `Preview` 或 `Stable` API；确实需要时请对方把类型改为公开级别。

### XH0004 类型名用了禁用词

禁用 `Default` 前缀，`Manager`、`Helper`、`Utils`、`Util`、`Common`、`Shared`、`Impl`、`Base` 后缀；名字恰好等于禁用词本身（如 `Base`）不算，一个类型只报一次。

```csharp
[ApiLevel(Stability.Preview, "1.0")]
public sealed class ReportManager;        // 错：Manager

[ApiLevel(Stability.Preview, "1.0")]
public sealed class DefaultReportStore;   // 错：默认角色写在清单的 role: default，不进类型名

[ApiLevel(Stability.Preview, "1.0")]
public sealed class ReportScheduler;      // 对：按职责命名

[ApiLevel(Stability.Preview, "1.0")]
public sealed class InMemoryReportStore;  // 对：按机制命名
```

### XH0005 Ring 0/1 使用反射

`System.Reflection` 命名空间下的一切都视为反射，只放行 `MemberInfo` 上的 `Name`、`DeclaringType`、`ReflectedType`、`MemberType`、`MetadataToken`、`IsCollectible`；`Activator` 的任何成员都是反射；`Type` 上的成员查找（`GetMethod(s)`、`GetProperty(ies)`、`GetField(s)`、`GetConstructor(s)`、`GetMember(s)`、`GetEvent(s)`、`GetNestedType(s)`、`GetInterface(s)`、`InvokeMember`、`MakeGenericType`、`GetCustomAttributes`、`GetCustomAttributesData`、`Assembly`、`Module`，以及带参数的 `Type.GetType(string)`）是反射，`object.GetType()` 不是。

```csharp
// 错（XiHanRing=1）
public static object Create(Type type) => Activator.CreateInstance(type)!;
public static bool HasName(Type type) => type.GetProperty("Name") is not null;

// 对：用工厂委托与源生成，读名字不算反射
public static T Create<T>(Func<T> factory) => factory();
public static string NameOf(object value) => value.GetType().Name;
```

### XH0006 Stable 签名依赖不稳定的类型

「生效级别」取符号自身的 `[ApiLevel]`，没有时逐层取包含类型的标注；没有任何标注的类型（BCL、第三方）不参与判定。检查基类、实现的接口、泛型约束、参数、返回值与属性、字段、事件的类型，泛型实参一并展开，引用其他程序集的类型时读元数据上的标注；同一个不稳定类型在一个签名里只报一次。

```csharp
[ApiLevel(Stability.Preview, "1.0")]
public sealed record ReportDraft(string Title);

// 错：Stable 类型的方法生效级别是 Stable，签名引用了 Preview 的 ReportDraft
[ApiLevel(Stability.Stable, "1.0")]
public sealed class ReportPublisher
{
    public ReportDraft Publish(ReportDraft draft) => draft;
}

// 对：把这个成员单独标成 Preview（或把 ReportDraft 升为 Stable）
[ApiLevel(Stability.Stable, "1.0")]
public sealed class ReportPublisher
{
    [ApiLevel(Stability.Preview, "1.0")]
    public ReportDraft Publish(ReportDraft draft) => draft;
}
```

### XH0007 成员的级别高于所在类型

只比较 `Experimental` → `Preview` → `Stable` 三级：所在类型还会变，成员单独标成更稳定没有意义。

```csharp
[ApiLevel(Stability.Preview, "1.0")]
public sealed class ReportQueue
{
    [ApiLevel(Stability.Stable, "1.0")]   // 错：高于所在类型的 Preview
    public void Enqueue(string title) { }
}
```

改正：去掉成员上的标注（继承类型的 `Preview`），或把类型整体升为 `Stable`。

### XH0008 Stable 方法声明可选参数

只约束生效级别为 `Stable` 的公开方法、构造与索引器：`Preview` 升 `Stable` 时这条规则随之生效。重写与接口实现照原声明不报；调用方信息参数（`CallerArgumentExpression`、`CallerMemberName`、`CallerFilePath`、`CallerLineNumber`）不算可选参数。测试工具包（程序集名以 `.Testing` 或 `.Conformance` 结尾）不查。

```csharp
[ApiLevel(Stability.Stable, "1.0")]
public sealed class ReportFormatter
{
    public string Format(string title, int width = 80) => title.PadRight(width);   // 错
}

// 对：用重载，或把选项收进记录类型
[ApiLevel(Stability.Stable, "1.0")]
public sealed class ReportFormatter
{
    public string Format(string title) => Format(title, 80);

    public string Format(string title, int width) => title.PadRight(width);
}
```

## 进阶与大型项目

- **多个扩展包统一启用**：在扩展包仓库的 `Directory.Build.props` 里一次设置 `XiHanFrameworkPackage=true` 并引用分析器（框架仓库就是这样做的），测试项目与示例项目不设，命名规则不作用于它们。
- **与公开面文件配合**：分析器管「公开类型有没有标注、级别依赖对不对」，`Microsoft.CodeAnalysis.PublicApiAnalyzers` 的 `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt` 管「公开面变了没有」；两者一起用，把 `Preview` 改标为 `Stable` 时 XH0006～XH0008 立即检查新的约束（分级的含义见[核心概念](/getting-started/concepts#稳定性分级)）。
- **警告即错误**：全部规则本来就是 Error 级。框架仓库同时开 `TreatWarningsAsErrors`，也不允许以 `NoWarn` 关掉这些诊断。

## 扩展与二次开发

- 分析器只检查源码里的声明与调用，不检查经反射或动态代码间接触达的 API。
- 规则的单元测试在 `framework/test/XiHan.Framework.Kernel.Analyzers.Tests`，覆盖每条规则的报出与不报出两侧；同一测试项目核对包里带的 props：声明的属性与分析器实际读取的一致、打进 `buildTransitive/`。
- 想加自己的团队规则时另写分析器包，不改本包：本包的规则 ID 段 `XH` 留给框架。

## 常见问题

### 设置了 XiHanFrameworkPackage 但规则没有生效

属性要对编译器可见。以包引用时 `buildTransitive` 里的 props 会声明；以项目引用分析器时（`OutputItemType="Analyzer"`）不会自动导入 props，要在项目或 `Directory.Build.props` 里自己写 `<CompilerVisibleProperty Include="XiHanFrameworkPackage" />` 与 `XiHanRing`。

### 应用代码里出现了 XH0003

用到了某个库标注为 `Internal` 的类型或成员，这类 API 随时可能改，不该在定义程序集之外使用。换成公开级别的 API。

### 可以用 #pragma 关掉某一处吗

技术上可以，但框架仓库的规范要求这些门禁不放宽、不绕过；`Preview` 成员需要可选参数时，先确认它真的要升 `Stable`，到那时再改成重载。

## 延伸阅读

- [Primitives](/packages/primitives)（`ApiLevel` 与 `Stability`）、[Kernel.Generators](/packages/kernel-generators)
- [能力包与中间件](/extending/feature#命名规则)、[一致性套件与门禁](/testing/conformance#架构测试与门禁)
- 官方文档：[Roslyn 分析器概述](https://learn.microsoft.com/zh-cn/visualstudio/code-quality/roslyn-analyzers-overview)、[代码分析配置](https://learn.microsoft.com/zh-cn/dotnet/fundamentals/code-analysis/configuration-options)
