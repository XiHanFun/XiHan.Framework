来源：https://framework.docs.xihanfun.com/packages/kernel-generators

# XiHan.Framework.Kernel.Generators

Roslyn 源生成器：扫描标注 `[Operation]` 且实现 `IOperation<TRequest, TResponse>` 的类，在编译期生成操作登记代码 `GeneratedOperations` 与每个操作的请求、响应 JSON Schema。读完这页你能写出被生成器识别的操作，看懂生成的代码与 Schema，并处理它报的每条诊断。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Kernel.Generators` |
| 环层 | 工具链 |
| 能力 | — |
| 特性入口 | —（生成的扩展方法 `AddGeneratedOperations(this FeatureContext)`） |
| 配置节 | —（输出命名空间取 MSBuild 属性 `RootNamespace`） |
| 依赖 | 只在构建期使用 `Microsoft.CodeAnalysis.CSharp`；目标 `netstandard2.0`，开发依赖（`DevelopmentDependency`），打进包的 `analyzers/dotnet/cs`；生成的代码引用 `XiHan.Framework.Kernel` |
| AOT | 生成的代码 AOT 兼容（序列化元数据来自源生成的 `JsonSerializerContext`）；生成器本身是编译期组件 |
| 稳定性 | —（编译期组件）；输入特性 `OperationAttribute` 为 Stable，其中 `StepUpMaxAge`、`HttpRoute` 为 Preview；`OperationDefaultsAttribute` 为 Preview |

## 概述

内核零反射，运行期不读 `[Operation]`：操作要以 `OperationContract` 经 `FeatureContext.AddOperation<TOperation, TRequest, TResponse>(contract, requestInfo, responseInfo, schema)` 登记。手写这行登记容易与特性上的声明不一致，也写不出 JSON Schema；生成器把这件事在编译期做掉，HTTP 的 OpenAPI、gRPC 的方法描述、MCP 的 tool 描述、命令行与 AI 工具的参数，以及内核 Validate 阶段的契约校验，都用它生成的同一份 Schema（概念见[操作契约](/web/operations)）。

> 图：生成器在编译期把操作的特性、序列化上下文与注解折成登记代码和 JSON Schema；运行期内核与各协议只读登记表，不用反射

触发条件与输出：

- **触发**：当前项目里标注了 `XiHan.Framework.Kernel.Operations.OperationAttribute` 的类（增量生成器，按特性的元数据全名筛选）。没有这样的类时不生成文件。
- **输出**：一个文件 `GeneratedOperations.g.cs`，内容是 `internal static class GeneratedOperations`，带 `[GeneratedCode]` 与 `[ExcludeFromCodeCoverage]`：
  - 每个操作一个扩展方法 `Add<类名>(this FeatureContext)`，类名重复（不同命名空间的同名类）时依次加数字后缀 `2`、`3`……；
  - 登记全部操作的 `AddGeneratedOperations(this FeatureContext)`，在特性的 `Configure` 里调用一次；
  - 每个操作的请求与响应 JSON Schema（draft 2020-12），以 `OperationSchema` 随登记放进 `OperationDescriptor.Schema`。
- **命名空间**：项目的 `RootNamespace`；没有时取程序集名，再没有时为 `Generated`。去掉不能出现在标识符里的字符，数字开头或空的段补 `_`，C# 关键字段加 `@`（`Demo.event` → `Demo.@event`）。
- **顺序**：操作按类的显示名排序后生成，结果与文件顺序无关、可复现。
- **契约**：取自特性，写成 `new OperationContract(id) { … }`，只写非缺省值，枚举写成员名；`Expose` 取特性上的值，没写时取程序集缺省，再没有时为 `Expose.All`（`Http | Grpc | Mcp | CommandLine | Ai`）。落定的值写进生成的代码，运行期不读特性。

Schema 的生成规则：

| 来源 | 进 Schema 的方式 |
| --- | --- |
| 属性名 | 按序列化上下文的命名策略：`CamelCase`、`SnakeCaseLower`、`SnakeCaseUpper`、`KebabCaseLower`、`KebabCaseUpper`；`[JsonPropertyName]` 优先 |
| 属性顺序 | 基类的属性在前 |
| 可空性与 `required` | 按 C# 类型；嵌套对象进 `$defs` 并以 `$ref` 引用 |
| 整数 | `byte`、`sbyte`、`short`、`ushort`、`int`、`uint` 为 `integer` + `int32`；`long`、`ulong` 为 `int64`；`Int128`、`UInt128`、`BigInteger` 为不带 `format` 的 `integer` |
| 浮点 | `float` → `number` + `float`，`double` → `double`，`decimal` → `decimal`；`Half` 为不带 `format` 的 `number` |
| 字符串类 | `string`；`char` 为 `string`；`Guid` → `uuid`，`DateTime` / `DateTimeOffset` → `date-time`，`DateOnly` → `date`，`TimeOnly` → `time`，`TimeSpan` → `duration`，`Uri` → `uri`，`byte[]` → `contentEncoding: base64` |
| 字典与集合 | 字典（`IDictionary<TKey, TValue>` / `IReadOnlyDictionary<TKey, TValue>`，任何键类型）为 `object` + `additionalProperties`，与 System.Text.Json 写出的一样是 JSON 对象；其他集合为 `array` + `items` |
| 非字符串的字典键 | 键的文本形式写在 `propertyNames`：有符号整数 `pattern: ^-?[0-9]+$`，无符号整数 `^[0-9]+$`，浮点与 `decimal` 为数字文本的 `pattern`，`bool` 为 `enum: ["True", "False"]`，`char` 为单个字符，枚举为成员名（按上下文的 `DictionaryKeyPolicy` 改写），`Guid`、日期时间与 `Uri` 为对应的 `format`；`object`、`Version` 与带 `[JsonConverter]` 的键不加约束。System.Text.Json 不支持的键类型报 `XHG006`，形状照写 |
| `[JsonIgnore]` 与 `DefaultIgnoreCondition` | 只有 `Always`（不写条件即是）的属性不进 Schema；`WhenWriting` / `WhenReading` 的属性与 `WhenWritingDefault` 的值类型属性留在 `properties` 里但不进 `required`；`WhenWritingNull` 与不可空引用的 `WhenWritingDefault` 按可空契约照常；没有 `[JsonIgnore]` 时取序列化上下文的 `DefaultIgnoreCondition`，`Condition = Never` 覆盖它 |
| 任意 JSON | `object`、`JsonElement`、`JsonDocument`、`JsonNode` 与 `JsonValue` 为不加约束的 `{}`；`JsonObject` 为 `object` + `additionalProperties: {}`，`JsonArray` 为 `array` + `items: {}`，不按属性展开 |
| 可空标注 | `JsonNode?`、`Uri?`、`int?` 等只在 `type` 里加 `null`（`$ref` 为 `anyOf` 带 `null`），不改变形状；类型按命名空间与元数据名识别，别名与泛型实参不影响 |
| 根 `title` 与定义名 | 类型名（尊重 `JsonSerializable` 的 `TypeInfoPropertyName`）；封闭泛型为 `<外层名>Of<实参名>`，多个实参以 `And` 连接、嵌套递归，如 `PageResultOfUserResponse`；重名的定义依次加数字后缀 |
| 枚举 | 按字符串序列化（上下文 `UseStringEnumConverter`）的进 `$defs/<枚举类型名>`（`type: string` + `enum`）并以 `$ref` 引用，可空为 `anyOf` 带 `null`；整数枚举内联为 `integer`，`format` 按底层类型取 `int32` 或 `int64` |
| `[Required]` | 进 `required` 并去掉可空；字符串加 `minLength: 1`（`AllowEmptyStrings = true` 除外） |
| `[Range]` | 参数是 `int`、`long` 或 `double` 时为 `minimum` / `maximum`，`MinimumIsExclusive` / `MaximumIsExclusive` 为真时改写 `exclusiveMinimum` / `exclusiveMaximum`；以类型加字符串构造的重载不折进 Schema |
| `[StringLength]`、`[MinLength]`、`[MaxLength]`、`[Length]` | 字符串的 `minLength` / `maxLength`，集合的 `minItems` / `maxItems`；`[StringLength]` 的 `MinimumLength` 大于 0 时写 `minLength` |
| `[RegularExpression]` | 字符串的 `pattern` |
| XML 文档 | 类型的 `<summary>` 进根与 `$defs` 的 `description`，属性的 `<summary>` 进属性（没有时取位置记录主构造参数的 `<param>`）；`<remarks>` 不进；项目没开 `GenerateDocumentationFile` 时没有 |

`[EmailAddress]` 等其他 DataAnnotations 不折进 Schema。注解写在属性上或位置记录的主构造参数上都可以。

何时用、何时不用：

- 项目里有 `[Operation]`：引用本生成器，在特性里调用 `context.AddGeneratedOperations()`。
- 要在运行期按条件决定登记哪些操作：直接调用 `FeatureContext.AddOperation<…>`，`schema` 参数可省略，但 OpenAPI、MCP 与 Validate 阶段就没有 Schema 可用。
- 实体与仓储的登记由另一个生成器负责（[Persistence.Generators](/packages/persistence-generators)）。

## 快速开始

```bash
dotnet add package XiHan.Framework.Kernel.Generators
```

以包引用时它是开发依赖，只在编译期运行，不进入应用的运行时依赖。在框架仓库里以项目引用的分析器形式使用（`samples/SimpleApp` 就这样引用）：

```xml
<ProjectReference Include="../../src/XiHan.Framework.Kernel.Generators/XiHan.Framework.Kernel.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

写两个操作：一个取程序集缺省的暴露协议，一个写明暴露协议并要求二次验证：

```csharp
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

[assembly: OperationDefaults(Expose = Expose.Http)]

namespace Contoso.Notes;

/// <summary>
/// 新建便签的请求
/// </summary>
/// <param name="Title">标题</param>
public sealed record CreateNoteRequest([Required, StringLength(80)] string Title);

/// <summary>
/// 便签
/// </summary>
/// <param name="Id">便签 ID</param>
/// <param name="Title">标题</param>
public sealed record NoteResponse(Guid Id, string Title);

/// <summary>
/// 按 ID 取便签的请求
/// </summary>
public sealed record GetNoteRequest(Guid Id);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CreateNoteRequest))]
[JsonSerializable(typeof(GetNoteRequest))]
[JsonSerializable(typeof(NoteResponse))]
internal sealed partial class NotesJsonContext : JsonSerializerContext;

// 没写 Expose：取程序集缺省 Expose.Http
[Operation("notes.create", Stability = Stability.Preview, Permission = "notes.write")]
public sealed class CreateNote : IOperation<CreateNoteRequest, NoteResponse>
{
    public ValueTask<Result<NoteResponse>> HandleAsync(CreateNoteRequest request, InvocationContext context)
    {
        Result<NoteResponse> result = new NoteResponse(Guid.CreateVersion7(), request.Title);
        return ValueTask.FromResult(result);
    }
}

// 写明 Expose 时不看程序集缺省；StepUpMaxAge 要求最近 300 秒内做过二次验证
[Operation("notes.get", Expose = Expose.Http | Expose.Mcp, Permission = "notes.read", StepUpMaxAge = 300)]
public sealed class GetNote : IOperation<GetNoteRequest, NoteResponse>
{
    public ValueTask<Result<NoteResponse>> HandleAsync(GetNoteRequest request, InvocationContext context)
    {
        Result<NoteResponse> result = new NoteResponse(request.Id, "draft");
        return ValueTask.FromResult(result);
    }
}
```

特性的 `Configure` 里先登记权限码，再调用生成的登记代码（清单的写法见[特性与清单](/startup/features)）：

```csharp
public void Configure(FeatureContext context)
{
    // 权限码先登记，契约里才能引用
    context.AddPermission(new PermissionDefinition("notes.write", "Write notes"));
    context.AddPermission(new PermissionDefinition("notes.read", "Read notes"));
    // 生成的登记代码：契约、序列化元数据与 JSON Schema
    context.AddGeneratedOperations();
}
```

完整的业务示例见 `samples/SimpleApp/Orders`（`CreateOrder`、`ListOrders` 与 `OrdersFeature`）。

## 生成的代码

项目开 `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` 后，生成的文件写到 `obj/<配置>/<目标框架>/generated/XiHan.Framework.Kernel.Generators/XiHan.Framework.Kernel.Generators.OperationGenerator/GeneratedOperations.g.cs`。上面的例子生成（省略了 XML 注释与 `global::` 前缀，Schema 文本折行）：

```csharp
// <auto-generated/>
#nullable enable

namespace Contoso.Notes;

[GeneratedCode("XiHan.Framework.Kernel.Generators", "<版本>")]
[ExcludeFromCodeCoverage]
internal static class GeneratedOperations
{
    public static FeatureContext AddCreateNote(this FeatureContext context)
        => context.AddOperation<CreateNote, CreateNoteRequest, NoteResponse>(
            new OperationContract(@"notes.create") { Stability = Stability.Preview, Expose = Expose.Http, Permission = @"notes.write" },
            NotesJsonContext.Default.CreateNoteRequest,
            NotesJsonContext.Default.NoteResponse,
            new OperationSchema(@"{""$schema"":""https://json-schema.org/draft/2020-12/schema"",""title"":""CreateNoteRequest"",
                ""description"":""新建便签的请求"",""type"":""object"",
                ""properties"":{""title"":{""description"":""标题"",""type"":""string"",""minLength"":1,""maxLength"":80}},""required"":[""title""]}",
                @"{…NoteResponse…}"));

    public static FeatureContext AddGetNote(this FeatureContext context)
        => context.AddOperation<GetNote, GetNoteRequest, NoteResponse>(
            new OperationContract(@"notes.get") { Expose = Expose.Http | Expose.Mcp, Permission = @"notes.read", StepUpMaxAge = 300 },
            NotesJsonContext.Default.GetNoteRequest,
            NotesJsonContext.Default.NoteResponse,
            new OperationSchema(@"{…GetNoteRequest…}", @"{…NoteResponse…}"));

    public static FeatureContext AddGeneratedOperations(this FeatureContext context)
    {
        context.AddCreateNote();
        context.AddGetNote();
        return context;
    }
}
```

要点：`notes.create` 的 `Expose` 来自程序集缺省；`notes.get` 的 `Stability` 是缺省的 `Stable`，所以不写；`title` 进 `required`、带 `minLength: 1` 与 `maxLength: 80`，`description` 取自 `<param>`；`Guid` 的 `id` 为 `format: uuid`。

## 输入

| 输入 | 成员 | 说明 |
| --- | --- | --- |
| `OperationAttribute(string id)`（`XiHan.Framework.Kernel.Operations`，类上） | `Id` | 操作 ID，文法 `<资源>.<动作>`（[操作 ID](/web/operations)） |
| | `Stability` | 缺省 `Stable` |
| | `Expose` | 暴露到哪些协议；不写取程序集缺省 |
| | `ReadOnly` | 声明只读：协议据此推导（MCP 的 `readOnlyHint`、HTTP 的 `GET`）；`get` / `list` 本来就是只读 |
| | `Policy`、`Permission` | 调用方要满足的策略名或持有的权限码，二选一 |
| | `StepUpMaxAge` | 二次验证的有效期（秒），0 表示没有要求，不能为负（Preview） |
| | `HttpRoute` | HTTP 路由，`/template` 或 `METHOD /template`，代替按操作 ID 推导的那一条（Preview），见[在操作上声明路由](/web/routing#在操作上声明路由) |
| `OperationDefaultsAttribute`（程序集级） | `Expose` | 本程序集里没写 `Expose` 的操作取这个值；没写 `Expose` 的 `[assembly: OperationDefaults]` 视为 `Expose.All` |
| `JsonSerializerContext`（当前项目） | `[JsonSerializable(typeof(T))]` | 请求与响应类型必须在某个上下文里登记；读取它的命名策略、`UseStringEnumConverter`、`DictionaryKeyPolicy`、`DefaultIgnoreCondition` 与 `Converters` |
| 请求与响应类型 | DataAnnotations、XML 文档 | 折进 Schema，见上表 |
| MSBuild | `RootNamespace` | 生成类的命名空间 |

被生成器识别的类必须实现 `IOperation<TRequest, TResponse>`；生成器只看当前项目里的操作与序列化上下文，引用的其他程序集里的 `JsonSerializerContext` 不参与解析。

## 配置

| 设置 | 位置 | 作用 |
| --- | --- | --- |
| `RootNamespace` | 项目文件 | `GeneratedOperations` 所在的命名空间 |
| `GenerateDocumentationFile` | 项目文件 | 开启后 XML 文档进 Schema 的 `description` |
| `EmitCompilerGeneratedFiles` | 项目文件 | 把生成的文件写到 `obj/` 下，便于查看与评审 |
| `[assembly: OperationDefaults(Expose = …)]` | 源码，程序集级 | 本程序集里没写 `Expose` 的操作取这个值 |
| `dotnet_diagnostic.XHG004.severity = error` | `.editorconfig` | 打开缺省关闭的 XHG004，强制每个操作写明暴露协议或声明程序集缺省 |

## 诊断

全部诊断的类别是 `XiHan`，帮助链接指向本包 README。一个操作按 XHG003 → XHG001 → XHG005 → XHG007 → XHG008 → XHG004 → XHG009 → XHG002 的顺序核对，报了错误级的诊断就不为它生成登记代码；XHG006 在生成 Schema 时报出，同一操作的同一种键类型只报一次。生成器不带代码修复。

| ID | 级别 | 消息 |
| --- | --- | --- |
| `XHG001` | Error | `Class '{0}' is annotated with [Operation] but does not implement IOperation<TRequest, TResponse>` |
| `XHG002` | Error | `Type '{0}' used by operation '{1}' is not registered with [JsonSerializable] in any JsonSerializerContext of this project` |
| `XHG003` | Error | `Operation ID '{0}' on class '{1}' is not valid; expected '<resource>.<verb>' such as 'orders.create'` |
| `XHG004` | Warning，缺省关闭 | `Operation '{0}' does not set Expose and the assembly has no [assembly: OperationDefaults(Expose = ...)], so it is exposed on every protocol; set Expose explicitly or declare an assembly default` |
| `XHG005` | Error | `Operation '{0}' declares ReadOnly = true, but the '{1}' verb changes state` |
| `XHG006` | Warning | `Dictionary key type '{0}' used by operation '{1}' is not supported by System.Text.Json and fails at run time; …` |
| `XHG007` | Error | `Operation '{0}' declares StepUpMaxAge = {1}; use a positive number of seconds, or 0 for no step-up requirement` |
| `XHG008` | Error | `Operation '{0}' declares HttpRoute = '{1}'; use '/template' or 'METHOD /template' with GET, POST, PUT, PATCH or DELETE` |
| `XHG009` | Error | `Operation '{0}' declares HttpRoute but is not exposed to HTTP; add Expose.Http or remove HttpRoute` |

::: details XHG001 类没有实现 IOperation
```csharp
// 错：标注了 [Operation]，但没有实现接口
[Operation("notes.create")]
public sealed class CreateNote;

// 对
[Operation("notes.create")]
public sealed class CreateNote : IOperation<CreateNoteRequest, NoteResponse> { /* HandleAsync */ }
```
:::

::: details XHG002 请求或响应类型没有登记序列化元数据
```csharp
// 错：NotesJsonContext 里没有 [JsonSerializable(typeof(NoteResponse))]
[JsonSerializable(typeof(CreateNoteRequest))]
internal sealed partial class NotesJsonContext : JsonSerializerContext;

// 对：请求与响应都登记在当前项目的某个上下文里
[JsonSerializable(typeof(CreateNoteRequest))]
[JsonSerializable(typeof(NoteResponse))]
internal sealed partial class NotesJsonContext : JsonSerializerContext;
```
类型登记在被引用的程序集的上下文里也会报：生成器只认当前项目的上下文，在本项目里再登记一次。
:::

::: details XHG003 操作 ID 不合文法
文法是 `^[a-z][a-z0-9]*(-[a-z0-9]+)*\.[a-z][a-z0-9]*(-[a-z0-9]+)*$`（整串匹配）：小写、点分两段、段内可用连字符。
```csharp
[Operation("Notes.Create")]   // 错：大写
[Operation("notes")]          // 错：只有一段
[Operation("notes.create")]   // 对
[Operation("order-lines.list")] // 对
```
:::

::: details XHG004 隐式暴露到全部协议（缺省关闭）
```csharp
// 报：没写 Expose，程序集也没有 OperationDefaults，于是 Expose.All
[Operation("notes.create")]

// 对：写明协议，或在程序集上声明缺省
[Operation("notes.create", Expose = Expose.Http)]
[assembly: OperationDefaults(Expose = Expose.Http)]
```
:::

::: details XHG005 改变状态的动词声明了只读
`create`、`update`、`delete` 三个动词不能声明 `ReadOnly = true`（契约构造在运行期也会抛出，这里提前到编译期）。
```csharp
[Operation("notes.update", ReadOnly = true)]   // 错
[Operation("notes.export", ReadOnly = true)]   // 对：非标准动词可以声明只读；请求没有嵌套对象时 HTTP 改用 GET
```
:::

::: details XHG006 System.Text.Json 不支持的字典键
记录、类、`Nullable<T>`、`BigInteger` 等做字典键时运行期序列化会抛出；代码与 Schema 照常生成。键类型带 `[JsonConverter]`（能读写属性名的转换器）或上下文登记了 `Converters` 时不报。
```csharp
public sealed record Stats(Dictionary<Point, int> Counts);   // 报：Point 是记录
public sealed record Stats(Dictionary<string, int> Counts);  // 对：改用字符串、数字、bool、枚举、Guid 或日期时间做键
```
:::

::: details XHG007 二次验证有效期为负
```csharp
[Operation("notes.delete", StepUpMaxAge = -1)]    // 错
[Operation("notes.delete", StepUpMaxAge = 300)]   // 对：300 秒内做过二次验证
[Operation("notes.delete")]                       // 对：没有要求（0）
```
:::

::: details XHG008 HttpRoute 的写法不对
只认 `/template` 与 `METHOD /template`，方法与模板之间一个空格。
```csharp
[Operation("notes.export", HttpRoute = "notes/export")]        // 错：模板不以 / 开头
[Operation("notes.export", HttpRoute = "HEAD /notes/export")]  // 错：不支持的方法
[Operation("notes.export", HttpRoute = "/notes/export")]       // 对：方法照推导规则
[Operation("notes.export", HttpRoute = "GET /notes/export")]   // 对
```
:::

::: details XHG009 没有暴露给 HTTP 的操作声明了 HttpRoute
路由永远不会生效。没写 `Expose` 时看程序集缺省。
```csharp
[Operation("notes.export", Expose = Expose.Mcp, HttpRoute = "/notes/export")]                // 错
[Operation("notes.export", Expose = Expose.Http | Expose.Mcp, HttpRoute = "/notes/export")]  // 对
```
:::

## 进阶与大型项目

- **每个程序集一份登记**：`GeneratedOperations` 是 `internal` 的，只在特性所在的程序集里调用，不进入公开面。操作分散在几个项目时，各项目各自生成、各自的特性调用自己的 `AddGeneratedOperations()`；要让别的程序集登记本项目的操作，在本项目里包一个公开的扩展方法转调它。
- **程序集缺省统一暴露面**：一个项目只服务一种协议时用 `[assembly: OperationDefaults(Expose = …)]` 统一声明，再在 `.editorconfig` 打开 XHG004，新加的操作漏写暴露协议即编译失败。
- **评审 Schema**：开 `EmitCompilerGeneratedFiles` 后生成的文件随构建更新，代码评审时能直接看到契约与 Schema 的变化；生成器是增量的，只在操作、序列化上下文或注解变化时重新生成。
- **序列化上下文按领域拆分**：大的项目可以有多个 `JsonSerializerContext`，生成器按类型找到登记它的那个上下文；同一类型登记在几个上下文里时取找到的第一个，命名策略以那个上下文为准。

## 扩展与二次开发

- 不用特性的登记：`FeatureContext.AddOperation<TOperation, TRequest, TResponse>(contract, requestInfo, responseInfo)` 与带 `OperationSchema? schema` 的重载可以直接调用，适合运行期按配置决定登记哪些操作的场景（[操作契约](/web/operations)）。
- 插件声明的操作由插件宿主在握手时登记，不经过本生成器（[插件总览](/plugins/overview)）。
- 生成器的单元测试在框架仓库的 `framework/test/XiHan.Framework.Kernel.Generators.Tests`，加新的 Schema 规则时照那里的写法覆盖报出与不报出两侧。

## 常见问题

### 调用 AddGeneratedOperations 编译报「找不到」

生成的类在项目的 `RootNamespace` 里；特性的命名空间不同时加对应的 `using`。项目里没有任何 `[Operation]`，或全部操作都报了错误级诊断时，也不会有这个方法。

### Schema 里属性名的大小写与预期不同

属性名按登记该类型的 `JsonSerializerContext` 的命名策略；没设 `PropertyNamingPolicy` 时原样用 C# 属性名。用 `[JsonPropertyName]` 单独改名。

### 加了 [EmailAddress] 但 Schema 里没有

只有 `[Required]`、`[Range]`、长度类注解与 `[RegularExpression]` 折进 Schema；其他校验写成请求类型的自校验（[数据校验](/web/validation)）。

## 延伸阅读

- [操作契约](/web/operations)、[数据校验](/web/validation)、[HTTP 路由与载荷](/web/routing)、[序列化与 Native AOT](/common/serialization)
- [Kernel](/packages/kernel)、[Kernel.Analyzers](/packages/kernel-analyzers)、[Persistence.Generators](/packages/persistence-generators)
- 规范：RFC-0011《操作契约与 XGI》
- 官方文档：[源生成器](https://learn.microsoft.com/zh-cn/dotnet/csharp/roslyn-sdk/source-generators-overview)、[System.Text.Json 源生成](https://learn.microsoft.com/zh-cn/dotnet/standard/serialization/system-text-json/source-generation)、[JSON Schema](https://json-schema.org/)
