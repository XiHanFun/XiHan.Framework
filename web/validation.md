来源：https://framework.docs.xihanfun.com/web/validation

# 数据校验

这页讲 Validate 阶段怎样校验操作的请求：先按编译期生成的 JSON Schema 校验载荷，再对实现 `IValidatableObject` 的请求执行自校验，失败时以字段级错误返回。读完这页，我们能给请求加约束、写一条 Schema 表达不了的业务规则，并看懂客户端收到的 400 响应。

前置知识：[操作契约](/web/operations)与[结果与错误处理](/web/errors)。

## 概念

进入业务代码的请求必须是合法的：必填字段都在、数字在范围内、字符串不超长。如果每个操作自己写一遍 `if` 检查，规则会散落各处，HTTP、gRPC、MCP、命令行四种入口还得各自保证一致；如果在运行期用反射读注解，Native AOT 下又跑不起来。

框架把校验放进内核管道的 Validate 阶段，对所有协议入口统一执行，分两步：

| 步骤 | 规则写在哪里 | 适合什么 | 失败码 |
| --- | --- | --- | --- |
| Schema 校验 | 请求类型上的 DataAnnotations，编译期折进 JSON Schema | 类型、必填、范围、长度、正则 | `KERNEL_VALIDATION_003` |
| 自校验 | 请求类型的 `IValidatableObject.Validate` | 字段之间的关系、业务黑名单、需要查服务的检查 | `KERNEL_VALIDATION_004` |

两步任一失败，调用以 `VALIDATION` 种类的结果结束，不进入 Handle 阶段，HTTP 上是 400 且带字段级 `errors`。

这样做的好处：同一份 Schema 既用于运行期校验，也写进 OpenAPI 文档与 MCP 的 `inputSchema`，前端、AI 工具与后端看到的约束一致；运行期零反射，可以 Native AOT 发布。代价是能折进 Schema 的注解有限，其余规则要写成自校验。框架不在运行期反射读取 DataAnnotations，也不集成 FluentValidation 这类在运行期用反射或表达式树构建规则的校验库。

> 图：Validate 阶段开头的 ValidationMiddleware 依次取载荷、按 Schema 校验、解码、自校验；任一步失败都以 VALIDATION 结束，不进入后面的阶段

## 快速开始

给[操作契约](/web/operations#快速开始)里的待办请求加两类约束：标题必填、不超过 100 个字符（注解，进 Schema）；标题不能只有空白（自校验）。

```csharp{6,8-15}
using System.ComponentModel.DataAnnotations;
using XiHan.Framework.Primitives;

namespace TodoApi;

public sealed record CreateTodoRequest([Required, StringLength(100)] string Title) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Schema 只约束长度，表达不了「全是空白」；文案走消息键，按调用方语言取
        if (string.IsNullOrWhiteSpace(Title))
        {
            yield return new ValidationResult(TodoMessages.TitleBlank.L(), [nameof(Title)]);
        }
    }
}
```

消息键与语言文件：

::: code-group

```csharp [TodoMessages.cs]
namespace TodoApi;

public static class TodoMessages
{
    public const string NotFound = "todos.not_found";

    public const string TitleBlank = "todos.title_blank";
}
```

```json [Localization/en-US.json]
{
  "todos.not_found": "Todo '{id}' was not found.",
  "todos.title_blank": "The title must not be blank."
}
```

```json [Localization/zh-CN.json]
{
  "todos.not_found": "待办 '{id}' 不存在。",
  "todos.title_blank": "标题不能只有空白。"
}
```

:::

操作本身不写任何检查，`HandleAsync` 拿到的请求一定合法。运行后发三个坏请求：

```bash
curl -X POST http://localhost:5000/todos -H "Content-Type: application/json" -H "Accept-Language: zh-CN" -d '{}'
curl -X POST http://localhost:5000/todos -H "Content-Type: application/json" -H "Accept-Language: zh-CN" -d '{"title":5}'
curl -X POST http://localhost:5000/todos -H "Content-Type: application/json" -H "Accept-Language: zh-CN" -d '{"title":"   "}'
```

前两个被 Schema 拒绝（`KERNEL_VALIDATION_003`），`errors` 分别是 `{"title":["缺少必填属性 'title'"]}` 与 `{"title":["期望类型 'string'，实际是 number"]}`。第三个 Schema 通过（长度是 3），自校验拒绝：

```json
{
  "type": "urn:xihan:error:KERNEL_VALIDATION_004",
  "title": "VALIDATION",
  "status": 400,
  "detail": "操作 'todos.create' 的请求无效：$.title: 标题不能只有空白。",
  "instance": "/todos",
  "code": "KERNEL_VALIDATION_004",
  "traceId": "32b96b9259dcb2a758b84ede84bdfaf6",
  "errors": { "title": ["标题不能只有空白。"] },
  "details": { "id": "todos.create", "reason": "$.title: 标题不能只有空白。" }
}
```

两种拒绝的 `errors` 形状相同，前端表单据此定位字段。

## 详细用法

### 校验的执行顺序

内核的内置中间件 `ValidationMiddleware` 登记在 Validate 阶段开头，只处理带操作描述的调用：

| 步骤 | 做什么 | 失败码 |
| --- | --- | --- |
| 取载荷 | HTTP、gRPC、MCP、命令行进来的调用用协议适配器绑定好的 JSON 载荷（空载荷视为 `{}`）；类型化调用（`IOperationInvoker.InvokeAsync<TRequest, TResponse>`）只在描述带 Schema 时按序列化元数据把请求对象严格编码一次，没有 Schema 时不经 JSON | 载荷不是合法 JSON（含类型化请求里有孤立的代理项、浮点是 NaN）：`KERNEL_VALIDATION_001`，`reason` 为 `$` |
| Schema 校验 | 操作带 Schema 时按请求 Schema 校验载荷 | `KERNEL_VALIDATION_003` |
| 解码 | 解码成请求对象并记录在上下文 | `KERNEL_VALIDATION_001`，`reason` 是出错的字段路径 |
| 自校验 | 请求实现了 `IValidatableObject` 时调用 `Validate`，每条 `ValidationResult` 按成员名列为违规 | `KERNEL_VALIDATION_004` |

任一步失败，调用不进入 Idempotency、Transaction 与 Handle 阶段。HTTP 的载荷在这一步才绑定（路由值、请求体与查询串，排在授权之后），绑定失败（请求体超限、不是 JSON）同样写成 Problem Details，见 [HTTP 路由与载荷](/web/routing#绑定失败)。管道阶段的全貌见[执行管道](/startup/pipeline)。

### 用注解声明约束

请求类型上的 DataAnnotations 由 `Kernel.Generators` 在编译期折进请求 Schema，位置记录的主构造参数上的注解同样生效。折进去的有四类：

| 注解 | Schema 关键字 |
| --- | --- |
| `[Required]` | 进 `required`；字符串另加 `minLength: 1` |
| `[Range]` | `minimum` / `maximum`（或开区间） |
| `[StringLength]`、`[MinLength]`、`[MaxLength]`、`[Length]` | 字符串的 `minLength` / `maxLength`，集合的 `minItems` / `maxItems` |
| `[RegularExpression]` | `pattern` |

完整对照与边界见 [Kernel.Generators](/packages/kernel-generators)。

必填的判定：带 `required` 修饰符的属性，以及位置记录里不可空且没有默认值的构造参数，本身就进 `required`，不需要 `[Required]`；普通的不可空属性不进，要必填就加 `required` 修饰符或 `[Required]`。`[EmailAddress]`、`[Url]` 等注解不折进 Schema，写成自校验。

### Schema 校验支持的关键字

`JsonSchemaValidator` 断言这些关键字：`type`（含可空）、`properties`、`required`、`additionalProperties`、`items`、`enum`、`const`、`anyOf` / `oneOf` / `allOf`、`$ref`（`$defs`）、`minimum` / `maximum` 与 `exclusiveMinimum` / `exclusiveMaximum`、`minLength` / `maxLength`、`pattern`、`minItems` / `maxItems`。`format` 等其他关键字不断言：`Guid` 属性收到 `abc` 能通过 Schema，在解码时以 `KERNEL_VALIDATION_001` 失败。

| 上限 | 值 | 说明 |
| --- | --- | --- |
| `JsonSchemaValidator.MaxViolations` | 32 | 一次最多报告的违规条数，自校验同样受它约束 |
| `JsonSchemaValidator.MaxDepth` | 64 | 校验的嵌套深度上限 |

请求里多出 Schema 没有声明的属性不算违规（生成的 Schema 不写 `additionalProperties: false`），解码时被忽略。

### 自校验

Schema 表达不了的规则写在请求类型的 `IValidatableObject.Validate` 里：

- `ValidationContext` 带请求类型名与本次调用的服务提供器，`validationContext.GetService(typeof(T))` 能取到作用域服务。
- `ErrorMessage` 是应用自己的文案，用 `key.L()` 取，得到的是调用方的语言；对应的键要写进应用的语言文件。`ErrorMessage` 为空时宿主用内核的兜底文案（`kernel.validation.invalid`）。
- `MemberNames` 里的成员名按 camelCase 转换后成为字段级错误的键（不看序列化上下文的命名策略）；没有成员名的违规挂在请求根上。
- 自校验在 Schema 通过之后才执行，方法体里可以假定注解约束已经满足。
- 嵌套对象不会被自动递归校验，需要时自己调用子对象的 `Validate`。

### 失败结果

校验失败的 `Error` 带这些细节：

| 细节 | 内容 |
| --- | --- |
| `id` | 操作 ID |
| `reason` | 第一条违规的文本 |
| `violations` | 全部违规的文本，每条形如 `$.path: reason` |
| `errors` | 违规对象（`SchemaViolation`）：字段路径、原因、消息键与参数 |

宿主把 `errors` 翻译成调用方语言并按字段分组，写进 Problem Details 的 `errors`；`id` 与 `reason` 这类标量进 `details`。字段键是去掉根 `$` 的点分路径（`lines[0].sku` 这类嵌套字段同样适用）；缺少必填属性的违规挂在缺失属性自己的路径上。

Schema 违规的文案是内核的消息键（`kernel.validation.required`、`kernel.validation.min_length` 等），按调用方语言翻译。另有 `KERNEL_VALIDATION_002`，是类型化调用的请求或响应类型与登记不符，属于编程错误。各协议上的表现：HTTP 400，gRPC `InvalidArgument`，命令行退出码 2，MCP `isError` 结果，见[结果与错误处理](/web/errors#kind-与协议状态)。

### 不经过校验的路径

- `IOperationInvoker.ExecuteAsync` 用于调用方已经在管道内的场合，直接执行操作，不校验；要校验就用 `InvokeAsync`。
- 普通端点（不是操作）没有请求 Schema，`ValidationMiddleware` 不处理它们，参数校验由端点自己做。
- `XiHan:Kernel:UseBuiltInMiddleware=false` 时 `ValidationMiddleware` 不登记，应用需要自己在 Validate 阶段提供校验。
- 响应不校验：响应 Schema 用于 OpenAPI、gRPC 的 protobuf 映射与 MCP 的 `outputSchema`，运行期不断言。

## 进阶与大型项目

- **规则放在哪一层**：格式与范围放注解（进 Schema，前端与 AI 工具也看得见）；跨字段规则放自校验；需要查数据库的唯一性检查放进操作本身，以 `CONFLICT` 返回，不要放在自校验里（Validate 阶段在事务之外，查到的结果在提交前可能已经变了）。
- **共享规则**：多个请求共用的约束写成共享的记录类型（如 `PageRequest`），它进 `$defs`，各请求引用同一份定义。
- **前端复用**：OpenAPI 文档里的 Schema 与运行期校验用的是同一份，前端可以直接据此生成表单校验，避免两份规则走样，见[规范化接口文档](/web/openapi)。
- **性能**：同一操作的 Schema 只解析一次并缓存；违规数与深度有上限，恶意的超大请求不会让校验无界运行。请求体大小由 HTTP 适配器的 `MaxRequestBodyBytes` 先行限制。

## 扩展与二次开发

需要额外的校验（如按租户配置的业务规则、全局的敏感词检查）时，在 Validate 阶段末尾登记应用自己的中间件。内置中间件在阶段开头，所以到这里请求已经解码，用 `context.FindOperationRequest()` 取请求对象（`Maybe<object>`），失败用 `context.SetOutcome(error)` 结束调用：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace TodoApi;

public sealed class TitleRulesMiddleware(BannedWords banned) : IPipelineMiddleware
{
    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        // Validate 阶段开头的内置中间件已经解码请求，这里拿到的是合法的请求对象
        if (context.FindOperationRequest().TryGetValue(out var request)
            && request is CreateTodoRequest create
            && banned.Matches(create.Title))
        {
            context.SetOutcome(Error.Validation(TodoErrors.TitleBannedCode, TodoMessages.TitleBanned));
            return ValueTask.CompletedTask;
        }

        return nextStep(context);
    }
}
```

在特性的 `Configure` 里登记（中间件按单例注册，需要作用域服务时从 `context.Services` 取）：

```csharp
context.Services.AddSingleton<BannedWords>();
context.AddMiddleware<TitleRulesMiddleware>(PipelineStage.Validate);
```

启动日志里的管道顺序会多一行：

```text
validate     XiHan.Framework.Kernel.Validation.ValidationMiddleware
validate     TodoApi.TitleRulesMiddleware
```

请求 `{"title":"buy spam"}` 得到 400 `TODOS_VALIDATION_001`。不在特性里登记时，也可以在宿主上用 `ConfigurePipeline(pipeline => pipeline.UseAt<TitleRulesMiddleware>(PipelineStage.Validate))`。中间件的完整写法见[执行管道](/startup/pipeline)与[能力包与中间件](/extending/feature)。

## 常见问题

### 校验错误的文案能自定义吗

Schema 违规的文案是内核的消息键，按调用方语言翻译，不按字段自定义。需要业务化的提示就把规则放进自校验，用自己的消息键。

### 嵌套对象与集合里的字段怎么报

字段键是点分路径，如 `lines[0].sku`。嵌套对象进 `$defs`，它们属性上的注解同样折进对应的定义；自校验要自己递归调用子对象的 `Validate`。

### 为什么 `Guid` 字段收到乱码报的是 `KERNEL_VALIDATION_001` 而不是 003

Schema 里 `Guid` 是带 `format: uuid` 的字符串，`format` 不断言，所以 Schema 校验通过，到解码时才失败。解码失败的错误只有 `reason`（字段路径，如 `$.id`），没有字段级 `errors`。

### 响应也会校验吗

不会。响应 Schema 运行期不断言；类型化调用的响应类型与登记不符时报 `KERNEL_VALIDATION_002`，那是编程错误。

### 能用 FluentValidation 吗

框架不集成它。可以在自校验里调用任何不依赖运行期反射的校验代码；如果项目不需要 Native AOT，也可以在 Validate 阶段末尾写中间件调用它，但它的规则不会进 Schema，前端与 OpenAPI 看不到。

## 延伸阅读

- [操作契约](/web/operations)：请求与响应的形状
- [结果与错误处理](/web/errors)：`VALIDATION` 在各协议上的表现
- [HTTP 路由与载荷](/web/routing)：载荷绑定与绑定失败
- 相关包：[Kernel](/packages/kernel)（`ValidationMiddleware`、`SchemaViolation`、`JsonSchemaValidator`）、[Kernel.Generators](/packages/kernel-generators)（注解折进 Schema）、[Primitives](/packages/primitives)（`Error.Validation` 与 `L()`）
- 外部：[JSON Schema](https://json-schema.org/)、[System.ComponentModel.DataAnnotations](https://learn.microsoft.com/zh-cn/dotnet/api/system.componentmodel.dataannotations)
