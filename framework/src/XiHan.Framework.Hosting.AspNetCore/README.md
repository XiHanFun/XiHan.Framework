# XiHan.Framework.Hosting.AspNetCore

## 关于

`XiHan.Framework.Hosting.AspNetCore` 是 XiHan 的 ASP.NET Core 宿主适配：把每个 HTTP 请求翻译成调用上下文并经内核管道执行，映射健康探针，失败时按 RFC 9457 写 Problem Details。所有 Web 形态的 XiHan 应用都用它承载。

## 主要特性

* `UseXiHan()` 把请求接入内核管道，支持 `traceparent`、`baggage`、`Accept-Language` 与截止时间
* 截止时间头 `xihan-deadline` 只认一种写法：`2026-11-18T03:25:00Z` 或带偏移的 `2026-11-18T11:25:00.5+08:00`（必须有 `T`、秒与偏移，小数一到九位）；空格代替 `T`、没有偏移、只有日期、HTTP 日期等写法读不出，读不出与出现多次都当作没有这个头，请求照常处理。值不为空而读不出时记一条 Warning（类别 `XiHan.Framework.Kernel.Diagnostics.UnreadableDeadlineLog`）：带头名、原值的长度与匹配到的操作 ID，不带原值；1 分钟最多一条，下一条带上这期间被压掉的条数；`grpc-timeout` 读不出时同样。出站写这个头用 `DeadlineText.Format`
* `MapXiHanHealth()` 提供 startup / ready / live 探针，在每个节点上都映射；没有 `http` 角色的节点（`XiHan:Hosting:Roles`）上 `MapXiHanBlobs()` 与各协议的 `MapXiHan*` 不映射端点
* 端点用 `RequireXiHanPermission` 等声明授权要求，启动时核对
* 认证方案 `XiHan` 供 SignalR、SSE 等绕过管道的端点使用
* 可挂载配置目录 `XIHAN_CONFIG_PATH`
* 启动时打印启动 Banner（Logo、框架与应用版本、环境、运行时），应用版本取自入口程序集，`XiHan:Kernel:Banner:Enabled=false` 关闭

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Hosting.AspNetCore
```

### 使用

`Profiles.*` 已引用本包。在 `WebApplication` 里启用：

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddXiHan(xihan => xihan.UseStandardProfile());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanHealth();
app.Run();
```

## 主要类型

此库提供的主要类型：

* `UseXiHan`、`MapXiHanHealth`、`MapXiHanHealthDetails`：中间件、探针端点与各特性的健康详情
* `HttpInvocation`：`FindXiHanContext()` 取当前调用上下文
* `ProblemResponse`：Problem Details 响应体
* `RequireXiHanPermission`、`RequireXiHanAuthentication`、`RequireXiHanPolicy`：端点授权要求
* `AddAuthentication().AddXiHan()`、`InvocationAuthenticationOptions`、`IInvocationAuthenticationFilter`：认证方案 `XiHan` 的登记、选项与应用自己的核对
* `HostedBlobUrlFeature`、`MapXiHanBlobs`：文件系统存储的预签名地址；签名密钥 `XiHan:ObjectStorage:SignedUrls:Secret` 必填，至少 32 字节

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/hosting-aspnetcore)

## 相关包

* 命令行宿主：[XiHan.Framework.Hosting.CommandLine](https://www.nuget.org/packages/XiHan.Framework.Hosting.CommandLine)
* 最小组合：[XiHan.Framework.Profiles.Minimal](https://www.nuget.org/packages/XiHan.Framework.Profiles.Minimal)
* 标准组合：[XiHan.Framework.Profiles.Standard](https://www.nuget.org/packages/XiHan.Framework.Profiles.Standard)

## 反馈与贡献

`XiHan.Framework.Hosting.AspNetCore` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
