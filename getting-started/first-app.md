来源：https://framework.docs.xihanfun.com/getting-started/first-app

# 第一个应用

这一页从一个空的 ASP.NET Core 项目开始，写一个操作契约，经 HTTP 调用它，看懂启动日志里的能力图谱与管道，最后换成 Standard 组合观察多出来的横切能力。照着做大约十五分钟，不需要数据库、Redis 或任何中间件。

::: tip 开始之前
只需要 .NET 10 SDK（`dotnet --version` 输出 `10.` 或更高的版本号），见[环境与安装](/getting-started/installation)。下面的命令在 Windows、Linux、macOS 上相同；`curl` 命令在 Windows 的 PowerShell 里请写成 `curl.exe`。
:::

## 你将写出什么

在 XiHan Framework 里，业务的最小单位是**操作**：一个类、一个请求类型、一个响应类型、一个操作 ID。框架从这一个类推出 HTTP 路由、OpenAPI 文档、gRPC 方法、MCP tool 与命令行命令。所以第一个应用只需要四个文件：

| 文件 | 作用 |
| --- | --- |
| `Greet.cs` | 操作契约：收到名字，返回问候语 |
| `AppJsonContext.cs` | 把请求与响应类型登记到源生成的序列化上下文 |
| `GreetingsFeature.cs` | 特性：把操作交给内核的最小装配单元 |
| `Program.cs` | 入口：装配特性、接入管道、映射路由 |

它们在三个时刻起作用：

> 图：第一个应用的四个文件分别在编译期、启动期与请求期起作用：生成器产出登记代码，内核装配特性，请求穿过管道到达操作

## 创建项目

```bash
dotnet new web -n HelloXiHan -f net10.0
cd HelloXiHan
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Kernel.Generators
```

三个包分别是：

| 包 | 作用 |
| --- | --- |
| `Profiles.Minimal` | 组合包：原语层、内核、ASP.NET Core 宿主与内存本地化 |
| `Protocols.Http` | HTTP 协议适配器：把操作映射成路由，发布 OpenAPI |
| `Kernel.Generators` | 源生成器：从 `[Operation]` 生成登记代码与 JSON Schema |

`-f net10.0` 让项目以 .NET 10 为目标：机器上装了更新的 SDK 时，`dotnet new` 默认用更新的目标框架。框架包以 `net10.0` 为目标，更新的目标框架同样能引用。

添加完成后，项目文件里是这样（`<版本>` 是 `dotnet add package` 取到的最新正式版）：

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="XiHan.Framework.Kernel.Generators" Version="<版本>">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
    <PackageReference Include="XiHan.Framework.Profiles.Minimal" Version="<版本>" />
    <PackageReference Include="XiHan.Framework.Protocols.Http" Version="<版本>" />
  </ItemGroup>

</Project>
```

`Kernel.Generators` 是开发期依赖，`dotnet add package` 自动给它加了 `PrivateAssets`，它只在编译期运行，不进应用的运行时依赖。项目没有写 `RootNamespace`，默认等于项目名 `HelloXiHan`：生成器把登记代码放在这个命名空间下。

## 写操作契约

新建 `Greet.cs`。操作 ID `greetings.create` 的资源是 `greetings`、动词是 `create`，HTTP 适配器据此推导出 `POST /greetings`：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace HelloXiHan;

[Operation(Id, Stability = Stability.Experimental, Expose = Expose.Http)]
public sealed class Greet : IOperation<GreetRequest, GreetResponse>
{
    public const string Id = "greetings.create";

    public ValueTask<Result<GreetResponse>> HandleAsync(GreetRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new GreetResponse($"Hello, {request.Name}!", context.TraceId)));
}

public sealed record GreetRequest(string Name);

public sealed record GreetResponse(string Message, string TraceId);
```

几处值得注意：

- 操作 ID 的形式是 `<资源复数>.<动词>`，动词决定 HTTP 方法与状态码：`create` 是 `POST`，成功返回 201。
- `HandleAsync` 返回 `Result<GreetResponse>`。可恢复的失败返回 `Error`，不抛异常，见[结果与错误处理](/web/errors)。
- `InvocationContext` 是这次调用的上下文：取消令牌、截止时间、Trace、租户与主体都从这里取，见[调用上下文](/startup/invocation-context)。
- `Expose = Expose.Http` 声明只经 HTTP 暴露；不写时取程序集级的 `[assembly: OperationDefaults]`，程序集也没声明就暴露给全部协议。加上 `Expose.Grpc`、`Expose.Mcp`，同一个类就同时是 gRPC 方法与 MCP tool，见[操作契约](/web/operations)。
- `Stability` 是这个操作对调用方的稳定性承诺，不写时是 `Stable`；`Internal` 的操作不发布到 HTTP。

## 登记序列化类型

内核不经反射序列化。新建 `AppJsonContext.cs`，把请求与响应类型登记到源生成的序列化上下文。`Kernel.Generators` 从这里取类型元数据，类型没有登记时编译报 `XHG002`：

```csharp
using System.Text.Json.Serialization;

namespace HelloXiHan;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GreetRequest))]
[JsonSerializable(typeof(GreetResponse))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
```

`CamelCase` 让线上的属性名是 `name`、`message`、`traceId`；`PropertyNameCaseInsensitive` 让请求里写 `Name` 也能读到。

## 写特性

新建 `GreetingsFeature.cs`。特性是内核装配的最小单元：清单声明它依赖内核的宿主能力，`Configure` 调用源生成器产出的 `AddGeneratedOperations` 登记操作与它的 JSON Schema：

```csharp
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace HelloXiHan;

public sealed class GreetingsFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.hello.greetings",
        Package = "HelloXiHan",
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

清单 ID 的文法是 `xihan.<领域>.<名称>`，三段、小写。`Requires` 按能力 ID 声明依赖，而不是按包名：这里要的是 `kernel.hosting@1`，由内核自己提供。清单的全部字段见[特性与清单](/startup/features)。

## 改写 Program.cs

把模板生成的 `Program.cs` 整个换成：

```csharp
using HelloXiHan;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.OpenApi;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

// 把特性交给内核：求解能力图谱，按拓扑顺序调用各特性的 Configure
builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<GreetingsFeature>());

var app = builder.Build();

app.UseXiHan();            // HTTP 请求进入内核管道
app.MapXiHanHealth();      // /health/startup、/health/ready、/health/live
app.MapXiHanOperations();  // 按操作登记表映射路由
app.MapXiHanOpenApi();     // /openapi.json

app.Run();
```

| 调用 | 作用 |
| --- | --- |
| `AddXiHan` | 收集 `UseFeature` 加入的特性，构建期求解能力图谱并调用各特性的 `Configure` |
| `UseMinimalProfile()` | 一次加入 Minimal 组合里的特性（内存本地化） |
| `UseXiHan()` | 让每个 HTTP 请求进入内核管道 |
| `MapXiHanHealth()` | 映射三个探针端点，探针不经过管道 |
| `MapXiHanOperations()` | 把登记表里暴露给 HTTP 的操作映射为路由 |
| `MapXiHanOpenApi()` | 从同一份登记表与 Schema 发布 OpenAPI 3.1 文档 |

## 运行

```bash
dotnet run --urls http://localhost:5000
```

控制台先打印启动横幅（字符画 Logo、框架版本、应用、环境、运行时与操作系统），然后是已解析的能力图谱与管道顺序：

```text
XiHan Framework v<版本>
Application: HelloXiHan v1.0.0
Environment: Development
Runtime: .NET 10.0.x (X64)
…
Capability graph:
xihan.kernel.core <版本>
  provides kernel.hosting@1
  provides kernel.capabilities@1
  provides kernel.pipeline@1
  provides kernel.diagnostics@1
  provides kernel.security@1
  provides kernel.plugins@1
xihan.localization.inmemory <版本> (default)
  provides localization.resources@1
  requires kernel.hosting@1 -> xihan.kernel.core
xihan.protocols.http <版本>
  provides protocols.http@1
  requires kernel.hosting@1 -> xihan.kernel.core
xihan.hello.greetings 1.0.0
  requires kernel.hosting@1 -> xihan.kernel.core

Pipeline:
observe      XiHan.Framework.Kernel.Diagnostics.ObserveMiddleware
resilience   XiHan.Framework.Kernel.Pipeline.DeadlineMiddleware
resilience   XiHan.Framework.Kernel.Resilience.ResilienceMiddleware
validate     XiHan.Framework.Kernel.Validation.ValidationMiddleware

Feature 'xihan.localization.inmemory' entered state 'Ready'.
Feature 'xihan.protocols.http' entered state 'Ready'.
Feature 'xihan.hello.greetings' entered state 'Ready'.
Application state is 'Ready'.
Now listening on: http://localhost:5000
```

怎样读这段日志：

- 能力图谱每个节点一行清单 ID，下面是它提供（`provides`）与依赖（`requires … -> 提供者`）的能力。`(default)` 表示这是默认实现，有显式 Provider 时会让位。
- 管道每行一个中间件，左边是所在阶段。Minimal 组合只有内核自带的四个：可观测性、截止时间、弹性策略与契约校验。
- 每个特性依次进入 `Ready`，应用进入 `Ready` 后才开始接收调用。

## 调用操作

另开一个终端：

```bash
curl -i -X POST http://localhost:5000/greetings -H "Content-Type: application/json" -d '{"name":"Ada"}'
```

```text
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8

{"message":"Hello, Ada!","traceId":"e2a7d56db55eca5f52ac657a0f76c492"}
```

`traceId` 是这次调用的 W3C Trace ID，每次都不同，日志、追踪与错误响应里都是它。

请求不满足契约时，Validate 阶段按生成的 JSON Schema 拒绝，操作不会执行；宿主按 `Accept-Language` 把错误翻译成 [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) Problem Details：

```bash
curl -i -X POST http://localhost:5000/greetings -H "Content-Type: application/json" -H "Accept-Language: zh-CN" -d '{}'
```

```text
HTTP/1.1 400 Bad Request
Content-Type: application/problem+json
Content-Language: zh-CN

{"type":"urn:xihan:error:KERNEL_VALIDATION_003","title":"VALIDATION","status":400,
 "detail":"操作 'greetings.create' 的请求不符合契约：$.name: required property 'name' is missing",
 "instance":"/greetings","code":"KERNEL_VALIDATION_003","traceId":"…",
 "errors":{"name":["缺少必填属性 'name'"]},
 "details":{"id":"greetings.create","reason":"$.name: required property 'name' is missing"}}
```

curl 原样显示时，正文里的中文是 `操作` 这样的转义，这是 JSON 的合法写法，任何 JSON 解析器读出来都是上面的文字。`code` 是给程序判断的错误码，`errors` 按字段给出可以直接显示在表单上的文案。

再试几个端点：

| 请求 | 结果 |
| --- | --- |
| `curl -i http://localhost:5000/greetings` | `405 Method Not Allowed`，`Allow: POST`：这个操作只映射了 `POST` |
| `curl http://localhost:5000/health/ready` | `{"status":"pass","state":"Ready"}`，可以直接作为就绪探针 |
| `curl http://localhost:5000/openapi.json` | OpenAPI 3.1 文档，`paths` 里有 `/greetings` 的 `post`，`operationId` 是 `greetings.create`，请求体的 Schema 要求 `name` |

试完回到运行应用的终端按 `Ctrl+C` 停止。

## 刚才发生了什么

- **编译期**：`Kernel.Generators` 找到标了 `[Operation]` 的 `Greet`，从 `AppJsonContext` 取类型元数据，生成 `AddGeneratedOperations` 与请求、响应的 JSON Schema。没有反射，Native AOT 发布也能工作。
- **启动期**：`AddXiHan` 收集三个特性的清单，按能力 ID 求解依赖、排出顺序，再依次调用 `Configure`。缺依赖、循环、同一能力多个候选在这一步就报错，不会拖到第一次请求。
- **请求期**：`UseXiHan` 把 HTTP 请求翻译成调用上下文，依次经过管道的各阶段，Handle 阶段执行 `Greet.HandleAsync`，Egress 把结果写回 HTTP：成功是 201 与 JSON，失败是 Problem Details。

同一个 `Greet` 加上 `Expose.Grpc` 与 gRPC 适配器，就能以 `Greetings/Create` 方法调用，走的是同一条管道、同一份 Schema、同一套错误码。这一点在[核心概念](/getting-started/concepts)里展开。

## 换成 Standard 组合

把包 `Profiles.Minimal` 换成 `Profiles.Standard`：

```bash
dotnet remove package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Profiles.Standard
```

`Program.cs` 只改两行，其余不动：

```csharp
using XiHan.Framework.Profiles.Standard;   // 替换 using XiHan.Framework.Profiles.Minimal;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()                  // 替换 UseMinimalProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<GreetingsFeature>());
```

再运行，能力图谱里多了持久化、缓存、多租户、安全与消息这些子系统的内存默认实现，管道从四行变成九行：

```text
Pipeline:
observe      XiHan.Framework.Kernel.Diagnostics.ObserveMiddleware
resilience   XiHan.Framework.Kernel.Pipeline.DeadlineMiddleware
resilience   XiHan.Framework.Kernel.Resilience.ResilienceMiddleware
authenticate XiHan.Framework.Security.Abstractions.Authentication.AuthenticationMiddleware
tenant       XiHan.Framework.MultiTenancy.Abstractions.Resolution.TenantResolutionMiddleware
authorize    XiHan.Framework.Security.Abstractions.Authorization.AuthorizationMiddleware
validate     XiHan.Framework.Kernel.Validation.ValidationMiddleware
idempotency  XiHan.Framework.Caching.Abstractions.Idempotency.IdempotencyMiddleware
transaction  XiHan.Framework.Persistence.Abstractions.UnitOfWork.UnitOfWorkMiddleware
```

中间件的位置由阶段决定，与 `UseFeature` 的书写顺序无关。各阶段的职责见[执行管道](/startup/pipeline)。

`Greet` 没有声明权限，Authorize 阶段直接放行，调用结果与前面相同。要求权限时在契约上写 `Permission = "greetings.write"`，在特性的 `Configure` 里用 `context.AddPermission(...)` 登记这个权限码，再在 `XiHan:Security:InMemory` 下配置主体与授予，做法见[授权与权限](/security/authorization)。

## 常见问题

### 访问 `/greetings` 返回 404

逐项检查：特性的 `Configure` 调用了 `AddGeneratedOperations()`；项目引用了 `Kernel.Generators`；操作的 `Expose` 含 `Http`、`Stability` 不是 `Internal`；`Program.cs` 里加入了 `HttpProtocolFeature`，并且在 `UseXiHan()` 之后调用了 `MapXiHanOperations()`。

### 编译报 `XHG002`

请求或响应类型没有登记到项目里的任何 `JsonSerializerContext`。在序列化上下文上补一行 `[JsonSerializable(typeof(...))]`。

### 加了 `Permission` 之后启动失败

启动时抛出 `FrameworkException`，看消息分两种情况：

- 消息说 Authorize 阶段没有中间件（`KERNEL_VALIDATION_006`）：Minimal 组合没有授权能力，声明了权限也不会被检查，内核拒绝启动。换成 Standard，或加入其他提供 `security.authorization@1` 的特性。
- 消息说权限码没有登记（`KERNEL_VALIDATION_005`）：在特性的 `Configure` 里用 `context.AddPermission(new PermissionDefinition("greetings.write", "Write greetings"))` 登记。

### 不想看启动横幅

在 `appsettings.json` 里把 `XiHan:Kernel:Banner:Enabled` 设为 `false`。能力图谱与管道照常打印在 Information 级别的日志里。

### 想看能力图谱与管道，但不想翻日志

在代码里调用 `App.DescribeGraph()` 与 `App.DescribePipeline()`；接上命令行宿主后可以直接运行 `graph` 与 `pipeline` 命令，见[命令行宿主](/protocols/command-line)。

## 下一步

- [核心概念](/getting-started/concepts)：把刚才用到的特性、清单、能力图谱、管道与操作讲透
- [组合包与选包](/getting-started/profiles)：Minimal、Standard、Full 各含什么，生产环境加哪些 Provider
- [示例说明](/appendix/samples)：仓库里同一份订单契约同时经 HTTP、gRPC 与 MCP 服务的完整示例
