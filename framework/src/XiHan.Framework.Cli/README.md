# XiHan.Framework.Cli

## 关于

`XiHan.Framework.Cli` 是命令行工具 `xihan`：从应用清单生成 Docker、Kubernetes、Compose 与 Aspire 部署产物，把 `graph`、`invoke` 等命令转发给应用，核对进程外插件是否符合协议，并以 MCP 服务把框架的离线知识库提供给编码助手。

## 主要特性

* `pack`：读取 `xihan.app.json` 生成部署产物
* `graph` / `pipeline` / `operations` / `invoke`：转发给应用自己的命令行宿主
* `plugin verify`：以宿主身份启动任何语言写的进程外插件，逐个用例核对插件协议
* `mcp` / `setup`：给编码助手提供框架包、配置键与文档的离线检索
* `migrate`：按来源版本的规则集改写应用代码（当前没有登记规则集）
* `pack` 读要嵌进 ConfigMap 的文件、`migrate` 读写源码都按宽松的 UTF-8：非法的字节换成 U+FFFD，不报错；`migrate --report` 的报告照写出器的缺省写出。它们读写的是应用自己的文本，不在 RFC-0001「写出与转交」之内（ADR-0320）。`mcp` 的 stdin 按行严格解码，非法的 UTF-8 答复解析错误（`protocol/mcp.md`）

## 如何使用

### 安装

```bash
dotnet tool install --global XiHan.Framework.Cli
```

### 使用

在应用项目目录下运行：

```bash
xihan pack                                   # 读 ./xihan.app.json，写到 ./deploy/
xihan pack --only dockerfile,kustomize       # 只生成部分产物
xihan graph --project src/Orders             # 转发给应用的命令行宿主
xihan orders create --name widget --amount 3 # invoke 的简写
xihan plugin verify --dir ./bin              # 核对 ./bin 里的进程外插件
xihan setup --client claude                  # 写入 mcp 服务配置与使用技能
xihan version
```

| 命令 | 说明 |
| --- | --- |
| `pack` | 生成 `Dockerfile`、`kustomize/`、`compose.yaml`、`aspire/` |
| `graph` / `pipeline` / `operations` / `invoke` | 转发给应用 |
| `plugin verify --dir <插件目录>` | 核对进程外插件，有用例没过时退出码为 1 |
| `mcp` | 以 stdio 提供离线知识库 MCP 服务 |
| `setup --client <claude\|cursor\|vscode\|codex>` | 把 `mcp` 服务与使用技能写进编码助手的项目配置；`codex` 的服务配置在家目录，只打印要加的片段 |
| `migrate <来源版本>` | 源码迁移 |
| `version` / `help` | 工具版本 / 命令列表 |

## 主要类型

此库提供的主要类型：

* `pack`、`plugin`、`mcp`、`setup`、`migrate`：命令，工具包没有需要直接引用的类型

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/cli)

## 相关包

* 命令行宿主：[XiHan.Framework.Hosting.CommandLine](https://www.nuget.org/packages/XiHan.Framework.Hosting.CommandLine)
* 在 .NET 测试里核对插件：[XiHan.Framework.Plugins.Conformance](https://www.nuget.org/packages/XiHan.Framework.Plugins.Conformance)

## 反馈与贡献

`XiHan.Framework.Cli` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
