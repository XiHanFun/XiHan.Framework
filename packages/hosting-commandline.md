来源：https://framework.docs.xihanfun.com/packages/hosting-commandline

# XiHan.Framework.Hosting.CommandLine

命令行宿主：在 .NET 通用宿主里把命令行参数翻译成内核调用，内置 `help`、`graph`、`pipeline`、`operations`、`invoke` 命令，其他包与应用可以登记自己的命令。适用于运维工具、批处理脚本、CI 任务，以及要以 stdio 给 MCP 客户端当子进程的应用。用法教程见[命令行宿主](/protocols/command-line)。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Hosting.CommandLine` |
| 环层 | Ring 4（宿主） |
| 能力 | — |
| 特性入口 | 没有特性类，由 `services.AddXiHanCommandLine()` 登记 |
| 配置节 | 没有本包的配置节；环境变量 `XIHAN_CONFIG_PATH`（挂载的配置目录）、`XIHAN_AUTHORIZATION`（缺省凭据）；启动 Banner 读 `XiHan:Kernel:Banner` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Security.Abstractions`、`XiHan.Framework.Localization.Abstractions`；`Microsoft.Extensions.Hosting`、`Microsoft.Extensions.Configuration.Json`、`Microsoft.Extensions.Logging.Console` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | Preview |

## 概念

一次进程执行一条命令。`RunXiHanCommandLineAsync(args)` 启动宿主、解析参数、在新的服务作用域里执行命令、停止宿主，命令的返回值就是进程退出码。

`invoke <操作 ID>` 与简写 `<resource> <verb>` 把 `--json`、`--data` 或字段选项拼成载荷，把 `--tenant`、`--correlation`、`--locale`、`--timeout`、`--authorization` 翻译成调用上下文，经完整内核管道调用暴露给命令行（`Expose.CommandLine`）的操作。成功时响应 JSON 写到 stdout；失败时一行 `{"code","detail","traceId"}` 写到 stderr，退出码按错误码的 KIND 段决定：

> 图：退出码由 CommandLineExitCodes.For 按错误码的 KIND 段给出，用法错误固定为 64

stdout 只承载命令输出：`AddXiHanCommandLine()` 把日志改成只写 stderr，[启动 Banner](/startup/bootstrap#启动-banner) 缺省不打印、`XiHan:Kernel:Banner:Enabled=true` 打开时也写 stderr。命令输出可以放心地接管道、重定向，`mcp` 命令的 stdio 消息流也不会被日志弄乱。

## 何时使用

| 场景 | 选择 |
| --- | --- |
| 同一份操作契约要在终端、CI 脚本、定时任务里调用 | 本包 |
| MCP 客户端以子进程方式连接应用（stdio 传输） | 本包加 [Protocols.Mcp](/packages/protocols-mcp)，它登记 `mcp` 命令 |
| 对外提供网络服务（HTTP、gRPC、MCP over HTTP） | [Hosting.AspNetCore](/packages/hosting-aspnetcore) |
| 开发期的脚手架、包与清单检查 | 框架自带的 `xihan` 工具（[Cli](/packages/cli)，它自己也建在本包上） |

组合包都不调用 `AddXiHanCommandLine()`。`Profiles.Full` 经 `Protocols.Mcp` 间接引用了本包，但要以命令行方式运行仍需自己建通用宿主并调用它。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Hosting.CommandLine
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

```csharp
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Profiles.Minimal;

var builder = Host.CreateApplicationBuilder(args);
builder.AddXiHan(xihan => xihan.UseMinimalProfile());
builder.Services.AddXiHanCommandLine();

return await builder.Build().RunXiHanCommandLineAsync(args);
```

用的是本包的 `AddXiHan`：先把 `XIHAN_CONFIG_PATH` 目录里的 JSON 文件装成可重载的配置源（基础文件最先、其余按序数排序随后覆盖，紧接最后一个 `appsettings` 文件源插入，因而覆盖 appsettings、又被用户机密、环境变量与命令行参数覆盖），再交给内核装配应用。操作用了权限时选 `UseStandardProfile()`，Minimal 组合不带授权实现。

## 配置

| 项 | 缺省 | 说明 |
| --- | --- | --- |
| 环境变量 `XIHAN_CONFIG_PATH` | 无 | 挂载的配置目录（如 Kubernetes ConfigMap），只取顶层 `*.json`，以点开头的条目不算 |
| 环境变量 `XIHAN_AUTHORIZATION` | 无 | `invoke` 与 `mcp` 的缺省凭据，`--authorization` 优先 |
| `XiHan:Kernel:Banner:Enabled` | `false` | 以命令行运行时 Banner 缺省关闭；打开后写 stderr。应用在 `AddXiHanCommandLine()` 之后再登记的 Banner 选项优先 |

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `HostApplicationBuilderConfigurationExtensions` | `AddXiHan(configure)`：装载挂载的配置目录，登记 Banner 选项（应用版本取自入口程序集），再交给内核装配 |
| `CommandLineServiceCollectionExtensions` | `AddXiHanCommandLine()`：登记运行器、内置命令与本包的消息目录，日志只写 stderr，Banner 换成缺省关闭；幂等。`AddXiHanCommand<TCommand>()`：登记一个命令（单例，同一类型重复登记只算一次） |
| `CommandLineHostExtensions` | `RunXiHanCommandLineAsync(args, cancellationToken)`：启动宿主、执行命令、停止宿主，返回退出码；Ctrl+C 取消命令，退出码 8 |
| `Commands.ICommand` | 命令：`Name`、`DescriptionKey`（说明的消息键，帮助里按当前区域翻译）、`ExecuteAsync(CommandContext)` 返回退出码 |
| `Commands.CommandContext` | `CommandLine`（解析结果）、`Arguments`（命令名之后的位置参数）、`Option(name)`、`HasOption(name)`、`Services`（本次命令的作用域）、`Output` / `Error`、`CancellationToken` |
| `Commands.HelpCommand` | 内置的 `help`；`graph`、`pipeline`、`operations`、`invoke` 的实现不公开 |
| `Commands.CommandLineHelp` | `WriteAsync(writer, commands)`：用法行、按名字排序的命令列表与操作简写说明 |
| `Parsing.CommandLineParser`、`Parsing.ParsedCommandLine` | `Parse(args)`；`Command`、`Arguments`、`Options`、`Option(name)`（最后一个值）、`OptionValues(name)`（全部值）、`HasOption(name)` |
| `Runtime.CommandLineInvocation` | `Create(context, operationId)` 与 `Create(context, services, operationId)` 按选项建调用上下文，选项不合法返回 `HOSTING_VALIDATION_001`；后者给一条命令里发起多次独立调用的宿主（如 MCP stdio）每次用自己的作用域；`ReservedOptions`；`AuthorizationVariable` = `XIHAN_AUTHORIZATION` |
| `Runtime.CommandLineFailure` | 把失败写成 stderr 的一行 JSON 并返回退出码。`WriteAsync(error, failure, services, context, exitCode)`：按调用上下文的区域翻译 `detail`、带 `traceId`；`WriteAsync(command, failure, exitCode)`：给没有发起调用就返回的失败，`detail` 按 `--locale` 翻译（没给或不合法时按默认区域），不带 `traceId`，自写命令的用法错误用它 |
| `Runtime.CommandLineRunner` | 命令表与分发；`Commands`；`RunAsync(args, output, error, ct)`；命令名重复时构造抛 `ArgumentException` |
| `CommandLineExitCodes` | 退出码常量与 `For(error)`（按 KIND 映射） |
| `CommandLineErrors` | `UsageInvalid` = `HOSTING_VALIDATION_001`、`OperationNotExposed` = `HOSTING_NOTFOUND_001`、`CommandUnknown` = `HOSTING_NOTFOUND_002` |
| `CommandLineMessages` | 本包的消息键常量（`hosting.commandline.*`）与消息目录 `Catalog`，如弃用提示 `OperationDeprecated`、字段选项写不成载荷的 `InvokeFieldInvalid` |

## 使用示例

仓库里的 `framework/samples/SimpleCli` 装配了一个问候操作（`Expose = Expose.CommandLine | Expose.Mcp`）：

```bash
dotnet run -- help
dotnet run -- operations
dotnet run -- greetings create --name Ada --times 2
dotnet run -- invoke greetings.create --json '{"name":"Ada"}' --locale zh-CN
echo $?    # 退出码
```

给需要认证的应用传凭据时用环境变量，不写进命令行参数：

```bash
export XIHAN_AUTHORIZATION="ApiKey <密钥>"
my-tool orders cancel --id 42
```

一个自定义命令：

```csharp
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Commands;

public sealed class VersionCommand : ICommand
{
    public string Name => "version";

    public string DescriptionKey => "app.cli.version_description";

    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        await context.Output.WriteLineAsync(typeof(VersionCommand).Assembly.GetName().Version?.ToString());
        return CommandLineExitCodes.Success;
    }
}

// Program.cs
builder.Services.AddXiHanCommand<VersionCommand>();
```

`DescriptionKey` 要在应用的消息目录里有对应文案，否则帮助里原样打印键。参数解析、全部内置命令的输出与更完整的自定义命令示例见[命令行宿主](/protocols/command-line)。

## 行为与限制

- **解析**：第一个非选项记号是命令名；`--name value`、`--name=value`；后面不跟值的 `--flag` 记为 `true`，下一个记号不是选项就被当作它的值（标志后面要放位置参数时写 `--flag=true` 或把标志放到最后）；`--` 之后全是位置参数；值一律是字符串。
- **分发**：没有命令时（包括只写了 `--help`）帮助写 stderr、退出码 64；`help` 命令或写了命令再带 `--help` 时帮助写 stdout、退出码 0，`--help` 指向弃用的操作时帮助之后空一行写弃用提示；帮助按默认区域。命令名没登记、但 `<resource> <verb>` 能拼成操作 ID 时转成 `invoke <resource>.<verb>`，登记的命令名优先；都不成立时 `HOSTING_NOTFOUND_002`，退出码 64。
- **载荷**：按 `--json`（必须是 JSON 对象）> `--data <file>`（可写 `@file`）> 字段选项的顺序取。字段选项按操作的请求 Schema 写成布尔、整数、浮点或数组，转换不了的留字符串、由 Validate 阶段报 `KERNEL_VALIDATION_003`；重复的选项成数组；名字或值里有孤立的代理项时报 `HOSTING_VALIDATION_001`，不发起调用。操作没有 Schema 时值都是字符串，请求类型要从字符串读数字，序列化上下文需要 `NumberHandling = JsonNumberHandling.AllowReadingFromString`。
- **保留选项**：`json`、`data`、`authorization`、`tenant`、`correlation`、`locale`、`timeout`、`help` 不进载荷。
- **只调用暴露的操作**：不带 `Expose.CommandLine` 或内部的操作报 `HOSTING_NOTFOUND_001`，退出码 3。弃用的操作照常调用，stdout 与退出码不变，进管道之前在 stderr 写一行按调用方区域翻译的提示。
- **输出**：stdout 的 JSON 按严格转义写出，`'` 写成 `\u0027`、非 ASCII 字符写成 `\uXXXX`，内容不变，解析后与原文相同。
- **生命周期**：一次进程一条命令，命令在自己的服务作用域里执行；命令是单例，作用域服务从 `context.Services` 取。停止宿主不随 Ctrl+C 中断。

## 扩展点

| 扩展点 | 登记 | 用途 |
| --- | --- | --- |
| `ICommand` | `AddXiHanCommand<T>()` | 加命令：数据迁移、种子数据、导入导出、`mcp` 这样的长会话 |
| 消息目录 | `AddMessageCatalog(...)` | 自定义命令的说明与失败文案 |
| `CommandLineInvocation.Create` | 在命令里调用 | 自写命令也经内核管道调用操作，沿用 `--tenant`、`--locale` 等选项 |
| `CommandLineFailure.WriteAsync` | 在命令里调用 | 失败写成与内置命令一致的一行 JSON 和退出码 |

## 常见问题

### 为什么 stdout 里没有日志

`AddXiHanCommandLine()` 把日志提供程序换成只写 stderr 的控制台，这样 `my-tool ... | jq` 之类的管道拿到的只有命令输出。要看日志就看 stderr，或用 `Logging:LogLevel` 调级别。

### 同一个可执行文件能既当 Web 服务又当命令行吗

能，但要两套入口：按参数分支，一边建 `WebApplication` 走 [Hosting.AspNetCore](/packages/hosting-aspnetcore)，一边建通用宿主走本包。做法见[命令行宿主的常见问题](/protocols/command-line#同一个可执行文件能既当-web-服务又当命令行吗)。

## 延伸阅读

- [命令行宿主](/protocols/command-line)、[操作契约](/web/operations)、[结果与错误处理](/web/errors#错误码)
- [Protocols.Mcp](/packages/protocols-mcp)（`mcp` 命令）、[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Cli](/packages/cli)
