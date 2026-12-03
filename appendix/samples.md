来源：https://framework.docs.xihanfun.com/appendix/samples

# 示例说明

框架仓库的 `framework/samples/` 下是一组可运行的示例。它们不是演示用的玩具：应用与 .NET 插件示例都在框架的解决方案里随构建编译，插件与远程 Provider 示例由测试项目加载并跑一致性用例，文档里的代码片段大多出自这里。这一页说明每个示例演示什么、怎样运行，以及读教程时该在什么时候打开哪一个。

> 图：示例分三组：三个应用宿主演示同一套框架在 Web、命令行与 Kubernetes 上的用法；插件示例覆盖进程内、进程外与 Wasm 三种隔离级别；CacheGoPlugin 演示用别的语言实现一个 Provider

## 一览

| 示例 | 组合包或类型 | 演示什么 | 外部设施 |
| --- | --- | --- | --- |
| `SimpleApp` | Standard | 订单的两个操作契约同时经 HTTP、gRPC 与 MCP 暴露；入站 CloudEvents 交给消息处理器；租户、ApiKey 认证、权限、事务、领域事件与事务性发件箱；CI 以 Native AOT 发布它做冒烟 | 无 |
| `SimpleCli` | Minimal | 同一份操作契约作为命令行命令与 MCP stdio tool | 无 |
| `KubernetesApp` | Full | 探针、优雅停机、ConfigMap 热更新、Lease 领导选举；`deploy/` 是 `xihan pack` 生成的部署产物 | 本地无；集群验证需要 kind 或任意 Kubernetes |
| `SamplePlugin` | 进程内插件 | .NET 写的进程内插件：按清单申请权限、运行期自检、在插件私有容器里登记服务 | 无 |
| `EchoPlugin` | 进程外插件 | .NET 写的进程外插件子进程：握手、操作、经宿主回调调用与发布、事件订阅、崩溃与收尾 | 无 |
| `EchoGoPlugin` | 进程外插件 | 用 Go SDK 写的进程外插件，在 .NET 宿主里提供操作、订阅与健康项 | Go 工具链 |
| `CacheGoPlugin` | 远程 Provider | 用 Go 实现 `caching.distributed`，经 `Caching.Remote` 接成 .NET 侧的共享缓存、分布式锁与幂等去重 | Go 工具链 |
| `EchoWasmPlugin` | Wasm 插件 | Rust 写的 Wasm 插件：操作、回调宿主、事件、中间件，以及故意陷阱与忙等，验证崩溃重建与截止时间中断 | Rust 工具链（产物已提交，运行不需要） |

## SimpleApp

这是教程里引用最多的示例。它用 Standard 组合在零外部设施下运行，一个 `Program.cs` 里能看到框架的全部主线：装配特性、把操作契约映射到三种协议、发布 OpenAPI 与 `.proto`、接收 CloudEvents、在普通端点里读调用上下文。整个应用是一个项目、按目录分特性，正是[项目结构建议](/getting-started/project-structure#小项目-一个项目)里小项目的形状。

```bash
dotnet run --project framework/samples/SimpleApp
```

HTTP 在 5000 端口，gRPC（h2c）在 5001 端口。配置里有三个开发用的 ApiKey 主体：`alice`（编辑者，租户 acme）、`bob`（只读，租户 acme）、`relay`（只持有投递事件的权限）。几条能直接看到框架行为的请求：

```bash
curl -s localhost:5000/whoami -H "Authorization: ApiKey dev-alice-key"
curl -s -X POST localhost:5000/orders -H "Authorization: ApiKey dev-alice-key" -H "Content-Type: application/json" -d '{"name":"widget","amount":3}'
curl -s -X POST localhost:5000/orders -H "Authorization: ApiKey dev-bob-key" -H "Content-Type: application/json" -d '{"name":"x","amount":1}'
curl -s localhost:5000/missing -H "Accept-Language: zh-CN"
curl -s localhost:5000/openapi.json
curl -s -X POST localhost:5000/mcp -H "Content-Type: application/json" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
```

第三条返回 403，错误码 `SECURITY_DENIED_004`：bob 只有 `orders.read`。第四条返回按 `Accept-Language` 翻译的 Problem Details。最后一条列出 `orders_create` 与 `orders_list` 两个 MCP tool，描述取自消息目录。

读教程时打开它的时机：

| 读到 | 看 |
| --- | --- |
| [特性与清单](/startup/features) | `Orders/OrdersFeature.cs`：清单里按能力 ID 声明依赖，`Configure` 里登记仓储、领域事件、消息处理器、权限与操作 |
| [操作契约](/web/operations) | `Orders/CreateOrder.cs`、`Orders/ListOrders.cs`：一份契约三种协议 |
| [领域模型](/persistence/domain) | `Orders/Order.cs`：接口组合的聚合根，带领域事件缓冲 |
| [领域事件与发件箱](/messaging/domain-events) | `Orders/OrderPlacedHandler.cs` 与 `Program.cs` 里的 `OutboxFeature` |
| [全球化和本地化](/common/localization) | `SampleMessages.cs` 与 `Localization/*.json`：十种区域各一个文件 |
| [JSON 序列化与 Native AOT](/common/serialization) | `SampleJsonContext.cs` 与项目文件里的 `PublishAot` |

## SimpleCli

同一份契约，换一个宿主。它不用 ASP.NET Core，用命令行宿主把操作变成命令，再加上 MCP 的 stdio 传输：

```bash
dotnet run --project framework/samples/SimpleCli -- help
dotnet run --project framework/samples/SimpleCli -- operations
dotnet run --project framework/samples/SimpleCli -- greetings create --name Ada --times 2
dotnet run --project framework/samples/SimpleCli -- invoke greetings.create --json '{"name":"Ada","times":99}'
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | dotnet run --project framework/samples/SimpleCli -- mcp
```

第三条在 stdout 输出 `{"message":"Hello, Ada! Hello, Ada!",…}`，退出码 0。第四条的 `times` 超出 1 到 10 的范围，stderr 输出一行带 `code`（`SAMPLES_VALIDATION_001`）、`detail` 与 `traceId` 的错误 JSON，退出码为 2（校验类错误）。最后一条列出 `greetings_create` 这个 MCP tool。对应章节是[命令行宿主](/protocols/command-line)与 [MCP](/protocols/mcp)。

## KubernetesApp

Full 组合在 Kubernetes 上的落地。本地运行时没有 API Server 环境变量，程序不装配 `KubernetesSchedulingFeature`，退回进程内领导选举：

```bash
dotnet run --project framework/samples/KubernetesApp
curl -s localhost:5100/config
curl -s localhost:5100/leader
```

`/config` 返回来自 `appsettings.json` 的横幅与停机宽限；`/leader` 返回当前的选举实现、本节点是否为领导，以及心跳作业的计数（每 10 秒加一）。

集群里的四项验证（探针、优雅停机、热更新、Lease 领导选举）写在示例自己的 README 与 [Kubernetes](/deployment/kubernetes) 一章。`deploy/` 目录由 `xihan pack` 从 `xihan.app.json` 生成并提交，命令行工具的测试保证产物与清单不漂移，见[应用清单与 xihan pack](/deployment/pack)。

## 插件示例

五个示例覆盖三种隔离级别和三种语言：

- `SamplePlugin` 是进程内插件，宿主用可收集的 `AssemblyLoadContext` 加载它。清单申请 `capability:kernel.diagnostics` 权限，`Configure` 里再查一次是否授予，缺权限就让加载失败；它在插件私有容器里登记一个服务，启动时从私有容器取出使用，演示插件容器与宿主隔离。
- `EchoPlugin` 是 .NET 写的进程外插件子进程，不引用任何框架包，只按插件协议与宿主通信。它提供 `echoes.create`、`echoes.relay`（经宿主回调调用宿主的操作）、`echoes.publish`、`events.list`，以及一个故意崩溃的 `echoes.crash`，用来验证宿主把插件记为崩溃、按退避重启，自身不退出。
- `EchoGoPlugin` 用 [framework-sdk-go](https://github.com/XiHanFun/framework-sdk-go) 写同样的插件，证明规范不是 .NET 形状的。
- `CacheGoPlugin` 更进一步：Go 实现的分布式缓存经 `Caching.Remote` 接进 .NET 应用，并通过与其他缓存 Provider 相同的一致性套件。
- `EchoWasmPlugin` 是 Rust 写的 Wasm 插件，编译产物 `plugin/echo.wasm` 已提交，运行与测试都不需要 Rust。

Go 示例由对应的测试项目在运行时 `go build`，本机没有 Go 时这些测试跳过。读[插件](/plugins/overview)一章时打开它们。

## 从源码运行示例的准备

示例以项目引用的方式引用 `framework/src` 下的包，所以要先克隆仓库并初始化规范子模块：

```bash
git clone --branch dev https://github.com/XiHanFun/XiHan.Framework.git
cd XiHan.Framework
git submodule update --init framework/spec
dotnet restore framework/XiHan.Framework.slnx
```

想在仓库之外用 NuGet 包运行某个示例，把项目文件里的 `ProjectReference` 换成同名包的 `PackageReference`（源生成器加 `PrivateAssets="all"`），代码不用改。

## 下一步

- [概念总览](/concepts/)：框架用到的通用概念，以及它们在曦寒里的对应物
- [第一个应用](/getting-started/first-app)：从空项目写出一个可运行的操作
