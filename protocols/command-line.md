来源：https://framework.docs.xihanfun.com/protocols/command-line

# 命令行宿主

这一页讲命令行宿主（`Hosting.CommandLine`）：它怎样把命令行参数翻译成内核调用，内置命令有哪些，调用操作时载荷从哪里来、上下文选项有哪些，输出格式与退出码的约定，怎样写自己的命令，以及怎样经 stdio 提供 MCP。读完你能把同一份操作契约做成运维工具或批处理脚本里的命令，并让 MCP 客户端以子进程方式连接你的应用。前置知识是[装配入口](/startup/bootstrap)与[操作契约](/web/operations)；命令行与 HTTP、gRPC、MCP 共用一份契约的思路见 [gRPC](/protocols/grpc#一份契约-多个载体) 开头。

## 概念

### 为什么需要

每个后端系统最后都会长出一批「脚本」：初始化数据、批量修复、导出报表、给运维排障。它们通常绕开业务层直接连数据库，没有认证、没有授权、没有审计，一不小心就改错租户。另一类需求是把应用交给 AI 客户端当 MCP 服务端，桌面客户端要求以子进程方式经 stdin / stdout 通信，Web 宿主做不到。

命令行宿主解决这两件事。它跑在 .NET 通用宿主里，一次进程执行一条命令；同一份操作契约在命令行上就是一条命令，`invoke orders.create --name widget` 与 HTTP 一样经过完整的内核管道，Authenticate 阶段解释凭据，Authorize 阶段按契约判定，审计照常记录。

### 约定

- **stdout 只放命令输出**：成功的响应 JSON、`operations` 的列表、`graph` 的文本。日志、失败信息与弃用提示只写 stderr，脚本可以直接把 stdout 交给 `jq` 一类的工具。
- **一次进程一条命令**：`RunXiHanCommandLineAsync` 先启动宿主，再执行命令，最后按顺序停止宿主。[启动 Banner](/startup/bootstrap#启动-banner) 在命令行宿主上缺省不打印，用 `XiHan:Kernel:Banner:Enabled=true` 打开时也只写 stderr。
- **退出码表达结果**：0 成功，1～8 按错误码的 KIND 段，64 是用法错误。

### 与 `xihan` 工具的区别

`XiHan.Framework.Cli`（命令 `xihan`）是框架自带的开发工具：建项目、查文档、打包、给 AI 工具提供知识库。本页的命令行宿主是**你的应用**的命令行入口，命令来自你的操作与自定义命令。`xihan` 可以把 `graph`、`pipeline`、`operations`、`invoke` 转发给应用，见 [Cli 包](/packages/cli)。

## 最小示例

我们从零建一个命令行应用。三步：建控制台项目并引用包；写操作契约与能力包；在通用宿主上装配特性、登记内置命令并运行，返回值就是进程退出码。这个示例与仓库里的 `framework/samples/SimpleCli` 相同。

```bash
dotnet new console -n SimpleCli
cd SimpleCli
dotnet add package Microsoft.Extensions.Hosting
dotnet add package XiHan.Framework.Hosting.CommandLine
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Protocols.Mcp
dotnet add package XiHan.Framework.Kernel.Generators
```

`Kernel.Generators` 是源生成器，给它的 `PackageReference` 加上 `PrivateAssets="all"`；再把语言文件嵌入程序集：

```xml
<ItemGroup>
  <EmbeddedResource Include="Localization/*.json" LogicalName="Localization/%(Filename)%(Extension)" />
</ItemGroup>
```

操作把 `Expose` 写成 `CommandLine | Mcp`，一份契约同时是命令与 MCP tool：

::: code-group

```csharp [Greet.cs]
using System.Text.Json.Serialization;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace SimpleCli;

public sealed record GreetRequest(string Name, int Times = 1);

public sealed record GreetResponse(string Message, string TraceId);

[Operation(Id, Stability = Stability.Experimental, Expose = Expose.CommandLine | Expose.Mcp)]
public sealed class Greet : IOperation<GreetRequest, GreetResponse>
{
    public const string Id = "greetings.create";

    public ValueTask<Result<GreetResponse>> HandleAsync(GreetRequest request, InvocationContext context)
    {
        if (request.Times is < 1 or > 10)
        {
            return ValueTask.FromResult<Result<GreetResponse>>(Error.Validation("SAMPLES_VALIDATION_001", CliMessages.TimesInvalid, MessageArguments.Of(("times", request.Times))));
        }

        var message = string.Join(" ", Enumerable.Repeat($"Hello, {request.Name}!", request.Times));
        return ValueTask.FromResult(Result.Success(new GreetResponse(message, context.TraceId)));
    }
}

public static class CliMessages
{
    public const string GreetDescription = "greetings.create.description";
    public const string TimesInvalid = "samples.greet.times_invalid";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GreetRequest))]
[JsonSerializable(typeof(GreetResponse))]
public sealed partial class CliJsonContext : JsonSerializerContext;
```

```csharp [GreetingsFeature.cs]
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace SimpleCli;

public sealed class GreetingsFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.samples.greetings",
        Package = "SimpleCli",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(GreetingsFeature).FullName,
    };

    public void Configure(FeatureContext context) => context.AddGeneratedOperations();
}
```

```json [Localization/en-US.json]
{
  "greetings.create.description": "Greet someone by name, optionally several times.",
  "samples.greet.times_invalid": "The number of greetings must be between 1 and 10, but {times} was given."
}
```

:::

`Program.cs`：

```csharp
using Microsoft.Extensions.Hosting;
using SimpleCli;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Mcp;

var builder = Host.CreateApplicationBuilder(args);

// 同一份操作契约既是命令（greetings create --name Ada），也是 MCP tool（mcp 命令的 stdio 传输）
builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<McpProtocolFeature>()
    .UseFeature<GreetingsFeature>());

builder.Services.AddMessageCatalog(MessageCatalog.FromEmbeddedResources("samples", typeof(CliMessages)));
builder.Services.AddXiHanCommandLine();

return await builder.Build().RunXiHanCommandLineAsync(args);
```

运行：

```bash
dotnet run -- operations
dotnet run -- greetings create --name Ada --times 2
```

```text
greetings.create	Experimental	Mcp, CommandLine	-
{"message":"Hello, Ada! Hello, Ada!","traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}
```

`HostApplicationBuilder` 上的 `AddXiHan` 与 ASP.NET Core 宿主一样，先装载 `XIHAN_CONFIG_PATH` 目录里的 JSON 文件（可重载，紧接 `appsettings.{环境}.json` 插入），见[配置目录与热更新](/configuration/config-directory)。`AddXiHanCommandLine()` 清掉通用宿主的默认日志提供器，只留写 stderr 的控制台日志。

::: warning 操作声明了权限时用 Standard 组合
Minimal 组合不带授权能力。操作声明了 `Permission` 或 `Policy` 而没有装配 `security.authorization@1` 时，宿主启动失败（`KERNEL_VALIDATION_006`）。这类应用用 `UseStandardProfile()`，并按[认证](/security/authentication)配置凭据。
:::

## 详细用法

### 一条命令经过什么

> 图：一条命令一次进程：参数解析成命令与选项，invoke 把选项拼成载荷与调用上下文走完整管道，结果写 stdout、失败写 stderr，退出码按错误 KIND 给出

`RunXiHanCommandLineAsync(args, cancellationToken)` 启动宿主后交给 `CommandLineRunner`：解析参数，找到命令，在一个新的服务作用域里执行；命令结束后（无论成败）以不可取消的令牌停止宿主，特性按顺序关闭。Ctrl+C 取消当前命令（退出码 8），宿主仍正常停止。

### 内置命令

`AddXiHanCommandLine()` 登记前五个，`mcp` 由 `McpProtocolFeature` 登记（还要有 `AddXiHanCommandLine()` 才能运行）：

| 命令 | 输出（stdout） | 退出码 |
| --- | --- | --- |
| `help` | 用法与命令列表 | 0 |
| `graph` | 能力图谱的文本（`App.DescribeGraph()`） | 0 |
| `pipeline` | 管道阶段与中间件的文本（`App.DescribePipeline()`） | 0 |
| `operations` | 操作登记表，每个操作一行，见下文 | 0 |
| `invoke <操作 ID>` | 成功时一行响应 JSON | 0 或按错误 KIND |
| `mcp` | MCP 的 stdio 传输，见下文「MCP stdio」 | stdin 关闭时 0；选项不合法 64 |

`help` 按名字排序列出全部命令，说明按默认区域取文案，最后一行说明简写：

```text
Usage: SimpleCli <command> [arguments] [--option <value> ...]

Commands:
  graph         Print the capability graph.
  help          Show the commands.
  invoke        Invoke an operation exposed to the command line: invoke <operation-id> [--json <object> | --data <file>] [--<field> <value> ...] [--authorization '<scheme> <value>'] [--tenant <id>] [--locale <locale>] [--correlation <id>] [--timeout <seconds>].
  mcp           Serve MCP over stdio: one JSON-RPC message per line on stdin and stdout, logs on stderr.
  operations    List the registered operations.
  pipeline      Print the pipeline stages and middleware.
  <resource> <verb> [...]: shorthand for 'invoke <resource>.<verb>'.
```

没有命令时（包括只写了 `--help`）把用法写到 stderr 并返回 64；写了命令再带 `--help` 时把用法写到 stdout 并返回 0。帮助不逐个列出操作；带 `--help` 的命令行指向一个弃用的操作（`invoke <操作 ID> --help` 或简写 `<resource> <verb> --help`）时，帮助之后空一行，再写一句弃用提示。

`operations` 列出登记表里的全部操作，包括没有暴露给命令行的，用来核对各协议上的暴露情况。每行四列以制表符分隔：

```text
orders.create	Stable	Http, Grpc, Mcp, CommandLine	permission=orders.write
orders.list	Stable	Http, Grpc, Mcp, CommandLine	permission=orders.read
orders.search	Stable	Mcp	permission=orders.read
```

| 列 | 内容 |
| --- | --- |
| 操作 ID | |
| 稳定性 | `Experimental`、`Preview`、`Stable`、`Deprecated`、`Internal`；这一列就是弃用标注 |
| 暴露的协议 | `Expose` 的标志名，逗号分隔；`None` 表示只在进程内调用 |
| 授权要求 | `permission=<码>` 或 `policy=<名>`，声明了 `StepUpMaxAge` 时再加 `,stepUpMaxAge=<秒>`；都没有是 `-` |

### 参数解析

`CommandLineParser.Parse(args)` 的规则：

- 第一个不是选项的记号是命令名，其余是位置参数。
- `--name value` 与 `--name=value` 等价；`--name` 后面的记号不是选项时就是它的值。
- 后面不跟值的 `--flag` 记为 `"true"`；标志后面要接位置参数时写 `--flag=true`，或把标志放到最后。
- 同名选项可以重复，按出现顺序保留全部值。
- 单独的 `--` 之后全是位置参数。

命令名不是已登记的命令、且与下一个参数能拼成合法操作 ID 时，`<resource> <verb>` 等价于 `invoke <resource>.<verb>`，所以 `greetings create` 就是 `invoke greetings.create`。已登记的命令名优先，不当作资源段。都不是时是未知命令（`HOSTING_NOTFOUND_002`），退出码 64。

### 调用操作与载荷来源

`invoke <操作 ID>` 只接受 `Expose` 含 `CommandLine`、稳定性不是 `Internal` 的操作，其他操作得到 `HOSTING_NOTFOUND_001`、退出码 3。

契约里 `Stability = Stability.Deprecated` 的操作照常调用，stdout 的输出与退出码都不变；每次调用在建好调用上下文之后、进管道之前，往 stderr 写一行按调用方区域翻译的提示（消息键 `hosting.commandline.operation_deprecated`，英文是 `Operation 'orders.archive' is deprecated and will be removed in a future major version.`）。调用失败时这一行在失败的那一行 JSON 之前；用法错误与未暴露的操作没有发起调用，不写；`mcp` 命令不经 `invoke`，也不写。

载荷是一个 JSON 对象，按下面的优先顺序取第一个：

| 来源 | 写法 | 说明 |
| --- | --- | --- |
| `--json` | `--json '{"name":"Ada","times":2}'` | 必须是 JSON 对象，原样进入；文本严格编码成 UTF-8，有孤立的代理项是用法错误（只在 Windows 上会遇到：别的系统上命令行参数是字节，.NET 解码时已换掉） |
| `--data` | `--data request.json` 或 `--data @request.json` | 文件内容必须是 JSON 对象，原样进入；文件不存在是用法错误 |
| 字段选项 | `--name Ada --times 2` | 其余非保留选项拼成对象，值按请求 Schema 转换；没有字段时为 `{}`；选项的名字或值有孤立的代理项是用法错误 |

保留选项不进载荷：`json`、`data`、`authorization`、`tenant`、`correlation`、`locale`、`timeout`、`help`（`CommandLineInvocation.ReservedOptions`）。

字段选项的值按操作的请求 JSON Schema 转换，所以 `--times 2` 进载荷是 `"times":2`：

| Schema 声明 | 写成 |
| --- | --- |
| `string`，或没有约束类型 | 字符串，`--name 42` 仍是 `"name":"42"` |
| `boolean` | `true` 或 `false`，不跟值的 `--flag` 是 `true` |
| `integer`、`number` | JSON 数字 |
| `array` | 数组，元素按 `items` 转换，单个值也是一元数组 |

重复的非数组选项也成数组。对象字段不从文本解析，要传嵌套对象就用 `--json` 或 `--data`。转换不了的值（如 `--times abc`）不是用法错误：它留成字符串进管道，由 Validate 阶段报 `KERNEL_VALIDATION_003`，退出码 2。操作没有 Schema（手写 `AddOperation` 时没传 `OperationSchema`）时值都写字符串，这时请求类型要从字符串读数字，序列化上下文需要 `NumberHandling = JsonNumberHandling.AllowReadingFromString`。

### 调用上下文参数

| 选项 | 调用上下文 | 说明 |
| --- | --- | --- |
| `--tenant <id>` | Baggage `xihan.tenant` | |
| `--correlation <id>` | Baggage `xihan.correlation` | |
| `--locale <区域>` | Baggage `xihan.locale` | 规范化后写入，失败文案据此翻译（没有发起调用的失败也一样）；格式不合法时忽略 |
| `--timeout <秒>` | 截止时间 | 正数秒，可带小数，按宿主时钟换算成绝对时间；不是正数时为用法错误 |
| `--authorization '<方案> <值>'` | 凭据 | 没有选项时取环境变量 `XIHAN_AUTHORIZATION`；原样放入，由 Authenticate 阶段解释；格式不是「方案 空格 值」时为用法错误 |

每次调用生成新的 trace-id，调用来源记协议 `cli` 与操作 ID，没有远端地址。凭据放进环境变量可以不出现在进程列表与 shell 历史里：

```bash
export XIHAN_AUTHORIZATION="ApiKey dev-alice-key"
app orders create --name widget --amount 3 --tenant acme --locale zh-CN --timeout 30
```

这里的 `app` 指应用发布出的可执行文件。各项进入调用上下文后的含义见[调用上下文](/startup/invocation-context)。

### 输出与退出码

成功时把响应 JSON 写一行到 stdout，退出码 0：

```text
$ app invoke orders.create --name widget --amount 3 --authorization "ApiKey dev-alice-key"
{"id":"…","name":"widget","amount":3,"createdAt":"2026-12-03T08:32:55.0975747+00:00"}
```

失败时把一行 JSON 写到 stderr，stdout 为空：`{"code":"<错误码>","detail":"<文案>","traceId":"<trace-id>"}`。JSON 里的非 ASCII 字符与 `'` 都转义成 `\uXXXX`，用 JSON 解析器读就是原文。`detail` 按 `--locale` 翻译：合法的区域名规范化后与调用一样协商出启用的区域（`ja-jp` 协商成 `ja-JP`，`de-AT` 回退到 `de-DE`），没给或不合法时是默认区域。还没有建出调用上下文就返回的失败（用法错误、操作未暴露、未知命令、`mcp` 的会话选项不合法）同样按 `--locale` 翻译，它们没有 `traceId`。帮助的文案按默认区域。stderr 同时承载日志与弃用提示，读失败的脚本取 stderr 的最后一行再按 JSON 解析，不要把整个 stderr 当一行 JSON。

退出码由 `CommandLineExitCodes.For(error)` 按错误码的 KIND 段决定：

| 退出码 | 常量 | 情形 |
| --- | --- | --- |
| 0 | `Success` | 成功 |
| 1 | `Unexpected` | 其他 KIND（`UNEXPECTED` 等） |
| 2 | `Validation` | `VALIDATION` |
| 3 | `NotFound` | `NOTFOUND` |
| 4 | `Denied` | `DENIED`：认证失败与缺少权限都是它，不区分 HTTP 上的 401 与 403 |
| 5 | `Conflict` | `CONFLICT` |
| 6 | `Unavailable` | `UNAVAILABLE`，含限流 |
| 7 | `Timeout` | `TIMEOUT`，含 `--timeout` 到期 |
| 8 | `Cancelled` | `CANCELLED`，含 Ctrl+C |
| 64 | `Usage` | 用法错误 |

几个真实的失败：

| 命令 | stderr（JSON 里的 `\u0027` 是单引号） | 退出码 |
| --- | --- | --- |
| `app orders list`（没有凭据） | `{"code":"SECURITY_DENIED_001","detail":"This invocation requires authentication.","traceId":"…"}` | 4 |
| `app invoke orders.create --json '{"name":"w","amount":"x"}'` | `KERNEL_VALIDATION_003`，`detail` 指出 `$.amount: expected type \u0027integer\u0027 but found string` | 2 |
| `app invoke orders.search`（只暴露给 MCP） | `{"code":"HOSTING_NOTFOUND_001","detail":"Operation \u0027orders.search\u0027 is not registered or not exposed to the command line."}` | 3 |
| `app nope` | `{"code":"HOSTING_NOTFOUND_002","detail":"Unknown command \u0027nope\u0027. Run \u0027help\u0027 to list the commands."}` | 64 |
| `app invoke` | `HOSTING_VALIDATION_001`：`An operation ID is required: invoke <operation-id>.` | 64 |
| `app orders list --timeout -1` | `HOSTING_VALIDATION_001`：`The value of --timeout must be a positive number of seconds.` | 64 |
| `app orders list --authorization bad` | `HOSTING_VALIDATION_001`：`The value of --authorization must be '<scheme> <value>'.` | 64 |
| `app invoke orders.create --data missing.json` | `HOSTING_VALIDATION_001`：`The data file 'missing.json' does not exist.` | 64 |
| `app invoke orders.create --json '[1]'` | `HOSTING_VALIDATION_001`：`The value of --json must be a JSON object: …` | 64 |

用法错误都是 `HOSTING_VALIDATION_001`（未知命令除外），包括：`invoke` 缺操作 ID、`--json` 不是 JSON 对象或有孤立的代理项、字段选项的名字或值有孤立的代理项（消息键 `hosting.commandline.invoke_field_invalid`，原因里不写坏的名字）、`--data` 文件不存在、`--timeout` 或 `--authorization` 格式不对。错误码与 KIND 的全貌见[结果与错误处理](/web/errors#错误码)。

### 自定义命令

实现 `ICommand`（命令名、说明的消息键、执行），用 `AddXiHanCommand<TCommand>()` 登记。命令按单例登记，构造函数里只注入单例服务；作用域服务从 `context.Services` 取，它是这条命令的服务作用域。命令名重复时 `CommandLineRunner` 构造失败（`ArgumentException`）。`DescriptionKey` 要在某个消息目录里有文案，否则帮助里直接显示键。下例的 `CreateOrder`、`PlaceOrderRequest` 与 `OrdersJsonContext` 来自 [gRPC 快速开始](/protocols/grpc#快速开始)的订单契约。

```csharp
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Hosting.CommandLine.Runtime;
using XiHan.Framework.Kernel.Operations;

// 最简单的自定义命令：不调用操作，直接写 stdout
public sealed class VersionCommand : ICommand
{
    public string Name => "version";

    public string DescriptionKey => "acme.cli.version_description";

    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        var version = typeof(VersionCommand).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        await context.Output.WriteLineAsync(version);
        return CommandLineExitCodes.Success;
    }
}

// 调用操作的自定义命令：复用 invoke 的身份、租户、区域与时限选项，失败按同一份 JSON 写 stderr
public sealed class SeedOrdersCommand : ICommand
{
    public string Name => "seed";

    public string DescriptionKey => "acme.cli.seed_description";

    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        var name = context.Arguments.Count > 0 ? context.Arguments[0] : "sample";
        var invocation = CommandLineInvocation.Create(context, CreateOrder.Id);
        if (!invocation.TryGetValue(out var invocationContext))
        {
            return await CommandLineFailure.WriteAsync(context, invocation.Error!, CommandLineExitCodes.Usage);
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(new PlaceOrderRequest(name, 1), OrdersJsonContext.Default.PlaceOrderRequest);
        var response = await context.Services.GetRequiredService<IOperationInvoker>()
            .InvokeAsync(invocationContext, new OperationRequest(CreateOrder.Id, payload));
        if (!response.IsSuccess)
        {
            return await CommandLineFailure.WriteAsync(context.Error, response.Error!, context.Services, invocationContext);
        }

        await context.Output.WriteLineAsync(Encoding.UTF8.GetString(response.Payload.Span));
        return CommandLineExitCodes.Success;
    }
}
```

```csharp
builder.Services.AddXiHanCommandLine();
builder.Services.AddXiHanCommand<VersionCommand>();
builder.Services.AddXiHanCommand<SeedOrdersCommand>();
```

| 成员 | 作用 |
| --- | --- |
| `CommandContext.CommandLine` | 解析结果 `ParsedCommandLine`（`Command`、`Arguments`、`Options`、`Option(name)`、`OptionValues(name)`、`HasOption(name)`） |
| `CommandContext.Arguments`、`Option(name)`、`HasOption(name)` | 位置参数（不含命令名）与选项的快捷读法 |
| `CommandContext.Services` | 这条命令的服务作用域 |
| `CommandContext.Output`、`Error` | stdout 与 stderr |
| `CommandContext.CancellationToken` | Ctrl+C 时取消 |
| `CommandLineInvocation.Create(context, operationId)` | 按 `--authorization`、`--tenant`、`--locale` 等同一套选项建调用上下文，选项不合法时返回错误 |
| `CommandLineInvocation.Create(context, services, operationId)` | 同上，但在给定的服务作用域里建；一条命令里发起多次独立调用时每次一个作用域，`mcp` 命令就是这样为每个 `tools/call` 建上下文 |
| `CommandLineFailure.WriteAsync(...)` | 把错误写成 stderr 上的一行 JSON 并返回退出码，与 `invoke` 一致 |

### MCP stdio

装配了 `McpProtocolFeature` 时，`mcp` 命令以 stdio 提供 MCP 服务端：stdin 与 stdout 每行一条 JSON-RPC 消息，日志只写 stderr，stdin 关闭即结束会话、退出码 0。stdin 按 UTF-8 解码，与控制台代码页无关；答复只含 ASCII（非 ASCII 字符按 JSON 转义）。

```bash
XIHAN_AUTHORIZATION="ApiKey dev-alice-key" dotnet run -- mcp --tenant acme --locale zh-CN
```

`mcp` 命令接受与 `invoke` 相同的上下文选项，作用于整个会话里的每个 `tools/call`：凭据 `--authorization` 或环境变量 `XIHAN_AUTHORIZATION`（选项优先，MCP 规范要求 stdio 服务端从运行环境取凭据），`--tenant`、`--correlation`、`--locale`（`tools/list` 的标题与描述、失败文案按它翻译），`--timeout <秒>` 是每个 `tools/call` 的时限。启动时先按这些选项试建一次上下文，不合法就不进入会话、不读 stdin，stderr 写一行用法错误，退出码 64。stdio 列出的是 `Expose.Mcp` 的操作，与是否带 `Expose.CommandLine` 无关。

桌面客户端的配置通常是「命令 + 参数 + 环境变量」三项：命令填发布出的可执行文件，参数填 `mcp` 与需要的上下文选项，环境变量填 `XIHAN_AUTHORIZATION`。tool 的规则、错误码与 stdin 的读法见 [MCP](/protocols/mcp#stdio-传输)。

## 进阶与大型项目

### 发布与分发

- 命令行应用按普通控制台程序发布：`dotnet publish -c Release` 出可执行文件，交给运维或放进容器镜像；也可以打成 .NET 工具（`PackAsTool`）分发给团队。
- 每条命令都会完整启动与停止一次宿主，启动成本与 Web 应用相同。高频小命令（每秒多次）不适合放在这里，改成 HTTP 或 gRPC 调用常驻服务；批处理把多条记录放进一次调用的载荷里，用批量操作一次完成，不要在 shell 里循环调用单条命令。
- 命令行与 Web 用同一套配置来源：`appsettings.json`、环境变量与 `XIHAN_CONFIG_PATH` 目录。连生产库的命令要和生产服务读同一份配置，避免脚本连错环境。

### 在 CI 与脚本里用

- 凭据用 CI 的机密变量注入 `XIHAN_AUTHORIZATION`，不要写进命令行参数。给流水线单独建服务账号，只授需要的权限。
- 按退出码分支：2 是请求本身不对（不要重试），4 是凭据或权限问题，6、7 可以按退避重试，64 是脚本写错了。
- 读输出：stdout 是一行 JSON，用 `jq` 取字段；失败时取 stderr 的最后一行解析 `code`。用 `--correlation` 给一批命令打上同一个关联 ID，日志与审计里能一起查出来。

### 安全

命令行调用和 HTTP 一样经过认证与授权，命令行不是后门：没有凭据的调用就是匿名调用。需要「本机运维特权」时，给运维账号授权限，而不是在操作里按调用来源 `cli` 放行。审计记录的来源协议是 `cli`，能区分脚本与界面上的操作。

## 扩展与二次开发

- **自定义命令**：实现 `ICommand` 并 `AddXiHanCommand<T>()`，见上文。命令里调用操作一律经 `CommandLineInvocation` 与 `IOperationInvoker`，不要绕过管道直接调仓储。
- **自己驱动**：`CommandLineRunner` 是公开类型，`RunAsync(args, output, error, ct)` 可以把输出写到任意 `TextWriter`，测试命令时把 stdout 与 stderr 换成 `StringWriter`；`Commands` 列出已登记的命令。
- **复用解析与帮助**：`CommandLineParser.Parse(args)` 与 `CommandLineHelp.WriteAsync(writer, commands)` 都是公开的静态方法。
- **退出码**：`CommandLineExitCodes.For(error)` 把任意错误映射成退出码，自定义命令返回失败时用它，与内置命令一致。

## 常见问题

### 为什么不用 System.CommandLine 之类的解析库

命令行宿主的参数模型很小：一个命令名、若干 `--key value` 选项、位置参数，载荷的类型由操作的请求 Schema 决定而不是由参数定义决定。引入解析库要为每个操作生成一套参数定义，与契约形成第二份拷贝。自定义命令需要复杂解析时，在 `ExecuteAsync` 里对 `context.Arguments` 自行处理即可。

### 同一个可执行文件能既当 Web 服务又当命令行吗

可以，但两个宿主不同：Web 用 `WebApplication.CreateBuilder`，命令行用 `Host.CreateApplicationBuilder`。常见做法是按第一个参数分流（如 `app cli orders list` 走命令行，其余走 Web），或者把业务能力包放进类库，两个入口项目各自装配。两边 `AddXiHan` 的特性列表相同，操作就同时在 HTTP 与命令行上可用。

### 调用时报 `HOSTING_NOTFOUND_001`

操作没有登记，或 `Expose` 不含 `CommandLine`，或稳定性是 `Internal`。用 `operations` 命令看这个操作的暴露列，再回到契约上补 `Expose.CommandLine`。

### stderr 里的中文是 `此调…`

失败的那一行是 JSON，非 ASCII 字符按 JSON 转义。用 JSON 解析器（`jq -r .detail`）读出来就是中文；不要按纯文本显示。

### 帮助里我的命令说明显示成一串键

`DescriptionKey` 在消息目录里找不到文案。把键与译文写进应用的 `Localization/<区域>.json`，并用 `AddMessageCatalog` 注册。

## 延伸阅读

- 包参考：[Hosting.CommandLine](/packages/hosting-commandline)、[Protocols.Mcp](/packages/protocols-mcp)、[Cli](/packages/cli)
- 相关页：[装配入口](/startup/bootstrap)、[调用上下文](/startup/invocation-context)、[操作契约](/web/operations)、[结果与错误处理](/web/errors)、[MCP](/protocols/mcp)
- 概念：[动态 API](/concepts/dynamic-api)、[MCP](/concepts/mcp)
- 官方文档：[.NET 通用主机](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/generic-host)
- 下一章：[作业与计划](/scheduling/jobs)，按计划运行后台工作
