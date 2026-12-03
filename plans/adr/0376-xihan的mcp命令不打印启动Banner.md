# ADR-0376 `xihan mcp` 不打印启动 Banner

## 状态

已采纳。改动范围：
- `Cli`：`McpCommand.CreateHost` 在装配内嵌应用之前登记关闭的 `StartupBannerOptions`。
- 文档站：Cli 包页的 `mcp` 进程行为、启动页的 Banner 一节。

规范、公开面、错误码、消息键、配置键都不变。

## 日期

2026-12-03

## 背景

`xihan mcp` 以 stdio 提供框架知识库的 MCP 服务。启动时 stdout 先出现一段启动 Banner（字符画 Logo、框架版本、运行时等十几行），之后才是 JSON-RPC 答复。

MCP 的 stdio 传输要求 stdout 只有协议消息：
- 规范 `protocol/mcp.md`「生命周期与传输」：答复是一行紧凑 JSON 写到 stdout，日志只写 stderr。
- RFC-0016「工具链」：`xihan mcp` 的 stdout 只有协议消息。

客户端按行把 stdout 解析成 JSON-RPC 消息，Banner 的每一行都解析不成。

## 查明的事实

- **Banner 从哪写出**：内核 `AppBuilder.Build` 以 `TryAddSingleton` 登记缺省的 `StartupBannerOptions`（`Enabled` 为真、`Output` 为空），`StartupBannerService` 在宿主的 `StartingAsync` 里打印，`Output` 为空时写 `Console.Out`（ADR-0129）。
- **为什么命令行宿主没事而 `xihan mcp` 有事**：命令行宿主的 `AddXiHanCommandLine()` 把选项换成缺省关闭、写 stderr（ADR-0129 决策）。`xihan mcp` 不是命令行宿主：`McpCommand.CreateHost` 用 `Host.CreateEmptyApplicationBuilder` 加内核的 `AddXiHan` 装一个最小应用（ADR-0076），没有经过那次替换，拿到的是内核的缺省选项。
- **顺序**：`McpCommand` 先 `host.StartAsync`（打印 Banner），再进入 `McpStdioTransport.RunAsync`，所以 Banner 总在第一条答复之前。
- **配置开关够不着**：空的宿主构建器不读 appsettings 与环境变量，配置里只有命令自己放进去的几个键，用户无法用 `XiHan:Kernel:Banner:Enabled=false` 关掉。
- **已有用例为什么没发现**：`McpCommandTests` 把 `StringWriter` 当作命令的 stdout 传进去，Banner 写的是进程的 `Console.Out`，不经这个写入器。
- **复现**：新用例 `McpStandardOutputTests.Mcp_WritesOnlyProtocolMessagesToStandardOutput_AndNoBanner` 像工具入口一样把进程的 stdout 与 stderr 交给命令。改动前失败：stdout 有 18 行，前面是 Logo，最后一行才是 `initialize` 的答复。
- **其他走 stdio 的入口**：`Protocols.Mcp` 的 `McpStdioCommand` 只在命令行宿主里登记，经过 `AddXiHanCommandLine()`，不受影响。

## 备选

1. **内嵌应用登记关闭的 Banner 选项**：采纳。在 `AddXiHan` 之前登记 `new StartupBannerOptions { Enabled = false }`，内核的 `TryAddSingleton` 不覆盖它。改动只在工具里，与命令行宿主缺省关闭是同一个结论。
2. **Banner 改写到 stderr**：否决。ADR-0129 备选 4 已经说明：MCP 客户端把服务端的 stderr 当日志收，每启动一次会话就多一段 Logo。版本不一致的提示也写 stderr，会被 Banner 淹没。而且空构建器不读配置，写 stderr 也没有办法再关掉。
3. **内嵌应用调用 `AddXiHanCommandLine()`**：否决。它还登记命令运行器、`graph` / `invoke` 等内置命令、本包的消息目录和写 stderr 的控制台日志。内嵌应用不是命令行宿主，多出来的日志会进 stderr，Banner 也只是换成写 stderr，仍要另外关。
4. **内核在 stdout 被重定向时自动不打印或改写 stderr**：否决。会改变所有 Web 与通用宿主的行为：容器里 stdout 总是重定向的，ADR-0129 定的是缺省写 stdout、由配置关闭。
5. **让内嵌应用读环境变量，由用户自己关 Banner**：否决。空构建器不读当前目录与环境里的 `XiHan` 配置是有意为之，项目自己的配置不该影响工具。缺省就坏、要用户另配才能用，不成立。

## 决策

1. `McpCommand.CreateHost` 在 `AddXiHan` 之前登记 `StartupBannerOptions { Enabled = false }`：`xihan mcp` 的 stdout 与 stderr 都没有 Banner，没有开关能打开。
2. stdout 只有 JSON-RPC 答复；stderr 只有版本不一致时的那一行提示。
3. 规范不改：规范早已要求 stdout 只有协议消息，这次是实现跟上规范。

## 影响

- **使用者**：`xihan mcp` 第一行输出就是协议消息，按行解析 stdout 的客户端不再在启动时遇到非 JSON 的行。
- **公开面**：没有变化。`StartupBannerOptions` 是内核已有的公开类型，这里只在工具内部登记一个实例。
- **测试**：新增集合 `ProcessConsoleGroup`（`DisableParallelization`），替换进程控制台的用例放进去，不与其他集合并行；执行命令会设置进程级默认消息作用域，也一并避开了与 `Cli` 集合的并发。
- **文档站**：Cli 包页 `mcp` 的进程行为写明不打印 Banner；启动页的 Banner 一节在命令行宿主一段之后补上 `xihan mcp`。
- **验证**（本机 Windows，Release）：
  - 新用例改动前失败、改动后通过。
  - CLI 与测试项目零警告构建，CLI 测试项目全部通过。
  - 用构建出的工具执行 `echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | XiHan.Framework.Cli mcp`，stdout 只有一行答复，stderr 为空。

## 没有解决的

- 内核的缺省仍是写 stdout。应用自己在空构建器上装配 XiHan、再自己经 stdout 讲协议时，要像这里一样自行关闭 Banner；框架没有在内核层面防住这种用法。
