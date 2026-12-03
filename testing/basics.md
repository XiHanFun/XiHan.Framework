来源：https://framework.docs.xihanfun.com/testing/basics

# 单元与集成测试

这一页讲怎样给 XiHan 应用建测试项目，用 `Testing` 包的测试宿主在内存里装配应用、经完整管道调用中间件与操作，以及大型项目怎样分层组织测试。读完你能不起 HTTP 服务就测出特性、中间件与操作的行为。前置知识是[执行管道](/startup/pipeline)与[操作契约](/web/operations)。

## 概念

框架里的行为大多发生在管道里：认证、授权、校验、幂等、事务都在 Handle 之前，操作只是最后一步。只测操作类的 `HandleAsync` 测不到这些；起真实的 Web 服务器又慢、要占端口，还把协议层的噪音混进来。

`Testing` 包的 `TestHost` 处在两者之间：它用你的特性在内存里装配一个真实的应用，没有 HTTP，也没有协议适配器；每次调用开一个新的服务作用域、按固定阶段走完整管道，返回的就是真实宿主里会得到的 `Result`。框架自己的单元测试与一致性测试都建在它上面。

> 图：测试按层组织：越往下越快、越多，越往上越接近真实部署；每层只测这一层才看得到的行为

怎样选：

| 想验证 | 用 |
| --- | --- |
| 操作类、中间件、管道外服务的逻辑分支 | 直接调用，配 `TestInvocationContext`、`ScriptedRepository`、`ScriptedUnitOfWork`、`FaultyCache`（[Testing](/packages/testing)） |
| 中间件与操作经管道的结果：短路、错误码、截止时间、Baggage | `TestHost` + `StubFeature` |
| 特性在 Profile 上组合后的行为：权限、事务、领域事件、消息 | `TestHost` + `UseStandardProfile()` + 被测特性 |
| 自己写的 Provider 与默认实现语义一致 | `<领域>.Conformance` 套件（[一致性套件与门禁](/testing/conformance)） |
| HTTP 路由、状态码、Problem Details 的形状 | ASP.NET Core 的 `WebApplicationFactory`，与 `TestHost` 并存 |

## 快速开始

### 建测试项目

框架仓库的测试用 xUnit v3，由 Microsoft.Testing.Platform（MTP）驱动；应用照同样的方式配置。解决方案根目录的 `global.json` 选择 MTP 运行器：

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

新建类库项目，标为测试项目并装包：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
</Project>
```

```bash
dotnet add package Microsoft.NET.Test.Sdk
dotnet add package xunit.v3
dotnet add package xunit.runner.visualstudio
dotnet add package Microsoft.Testing.Extensions.CodeCoverage
dotnet add package XiHan.Framework.Testing
```

### 写第一个用例

装配一个只依赖 `kernel.hosting@1` 的特性桩，带一个配置键启动，走一次管道：

```csharp
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

public sealed class HostSmokeTests
{
    [Fact]
    public async Task Pipeline_RunsTheHandler()
    {
        var feature = new StubFeature(TestManifests.Create("xihan.contoso.stub", requires: ["kernel.hosting@1"]));
        await using var host = await TestHost.StartAsync(
            b => b.UseFeature(feature),
            configuration: [new KeyValuePair<string, string?>("XiHan:Kernel:StartTimeoutSeconds", "5")]);

        var result = await host.InvokeAsync(static context =>
        {
            context.SetOutcome(Result.Success());
            return ValueTask.CompletedTask;
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(["configure", "start"], feature.Events);
    }
}
```

`SetOutcome` 是 `XiHan.Framework.Kernel.Pipeline` 里的扩展方法，漏了这个 `using` 编译不过。

### 运行

MTP 模式下 `dotnet test` 用 `--solution` 或 `--project` 指定目标：

```bash
# 整个解决方案
dotnet test --solution MyApp.slnx --configuration Release

# 单个测试项目
dotnet test --project tests/Contoso.Tests/Contoso.Tests.csproj --configuration Release

# 采集 Cobertura 覆盖率
dotnet test --solution MyApp.slnx --configuration Release -p:TestingPlatformCommandLineArguments="--coverage --coverage-output-format cobertura"
```

用例通过说明特性被配置并启动、调用经过了内核的内建阶段并到达 Handle；`feature.Events` 记录了生命周期顺序，宿主释放后再追加 `stop`。

::: warning MTP 模式不要退回 VSTest
`global.json` 选了 MTP 之后，`dotnet test` 走 VSTest 目标会被拒绝。不要删掉 `global.json` 的 `test.runner`，也不要去掉 `--solution` / `--project` 来绕过运行错误。
:::

## 详细用法

### 测试宿主

`TestHost.StartAsync(configure, configuration, services, cancellationToken)` 按下面的顺序装配并启动应用（流程图见 [Testing](/packages/testing#概念)）：

1. 用 `configuration` 的键值对建内存配置，新建服务集合。
2. 调用 `services` 回调：**它先于全部特性的 `Configure` 执行**，在这里登记的替身会让特性里的 `TryAdd` 跳过默认实现的登记。
3. 在 `AppBuilder` 上调用 `configure`（`UseFeature`、`UseStandardProfile()` 等），`Build` 求解能力图谱并执行各特性的 `Configure`。
4. 以 `ValidateScopes = true` 建容器：在根容器解析 Scoped 服务直接报错。仓储、工作单元这类 Scoped 服务在调用里从 `context.Services` 解析，或在测试里显式建作用域。
5. 启动全部特性；启动失败时先释放容器再把异常抛给测试。

| 成员 | 用途 |
| --- | --- |
| `StartAsync(configure, configuration, services, cancellationToken)` | 装配并启动，后三个参数都可省略 |
| `InvokeAsync(handler, deadline, baggage, cancellationToken)` | 以一个 `PipelineStep` 作为 Handle 阶段走完整管道，返回 `Result`；测中间件用它 |
| `InvokeOperationAsync<TRequest, TResponse>(operationId, request, baggage, cancellationToken)` | 类型化调用已登记的操作，返回 `Result<TResponse>` |
| `InvokeOperationRawAsync(request, baggage, cancellationToken)` | 以 `OperationRequest`（操作 ID 加 JSON 载荷）调用，返回 `OperationResponse`；测载荷解码与 Schema 校验用它 |
| `Services`、`Configuration`、`App` | 根容器、配置与内核的 `App` |
| `DisposeAsync()` | 停止全部特性（依赖者先停）再释放容器；重复释放是空操作，释放后再调用抛 `ObjectDisposedException` |

配套三个工具：`StubFeature` 是可注入 `OnConfigure` / `OnStart` / `OnStop` 行为、按顺序记录 `configure` / `start` / `stop` 的特性桩；`TestManifests.Create(id, provides, requires, role, kind, bindings)` 用 `id@version` 文本构造清单；`TestInvocationContext.Create(services, deadline, baggage, cancellationToken)` 给不需要宿主的单元测试一个独立的调用上下文。逐项说明见 [Testing](/packages/testing#详细用法)。

### 测一个中间件

被测的是[能力包与中间件](/extending/feature#写一个管道中间件)里的 `RequireCorrelationMiddleware`：调用方没带关联 ID（Baggage `xihan.correlation`）时以 `CONTOSO_VALIDATION_001` 短路。用特性桩把它挂进 Validate 阶段，分别验证缺少与带有 Baggage、以及截止时间已过的调用：

```csharp{12-15,45,55}
using Contoso.Correlation;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

public sealed class RequireCorrelationMiddlewareTests
{
    private static StubFeature Feature() => new(TestManifests.Create("xihan.contoso.correlation", requires: ["kernel.hosting@1"]))
    {
        OnConfigure = static context => context.AddMiddleware<RequireCorrelationMiddleware>(PipelineStage.Validate),
    };

    [Fact]
    public async Task MissingCorrelation_ShortCircuits()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature(Feature()));
        var reached = false;

        var result = await host.InvokeAsync(context =>
        {
            reached = true;
            context.SetOutcome(Result.Success());
            return ValueTask.CompletedTask;
        });

        Assert.Equal(RequireCorrelationMiddleware.ErrorCode, result.Error?.Code);
        Assert.False(reached);
    }

    [Fact]
    public async Task Correlation_PassesThrough()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature(Feature()));

        var result = await host.InvokeAsync(
            static context =>
            {
                context.SetOutcome(Result.Success());
                return ValueTask.CompletedTask;
            },
            baggage: new Dictionary<string, string> { [BaggageKeys.Correlation] = "c-1" });

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task ExpiredDeadline_FailsBeforeTheHandler()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature(Feature()));

        var result = await host.InvokeAsync(static _ => ValueTask.CompletedTask, deadline: DateTimeOffset.UtcNow.AddMinutes(-1));

        Assert.Equal(KernelErrors.DeadlineExceeded, result.Error?.Code);
    }
}
```

断言错误码而不是文案：`Error` 只携带消息键与参数，文案由宿主按调用方的区域翻译。中间件本身的分支也可以不起宿主测：`TestInvocationContext.Create(baggage: …)` 给一个上下文，直接调用 `InvokeAsync(context, next)`，再看 `context.FindOutcome()` 与 `next` 是否被调用：

```csharp
[Fact]
public async Task Middleware_PassesThrough_WithoutAHost()
{
    var context = TestInvocationContext.Create(baggage: new Dictionary<string, string> { [BaggageKeys.Correlation] = "c-1" });
    var called = false;

    await new RequireCorrelationMiddleware().InvokeAsync(context, _ =>
    {
        called = true;
        return ValueTask.CompletedTask;
    });

    Assert.True(called);
}
```

### 测一个操作

不用生成器时手写登记（序列化元数据来自源生成的 `JsonSerializerContext`），再以类型化方式调用；用 `[Operation]` 与 `Kernel.Generators` 的项目在 `OnConfigure` 里调用生成的 `context.AddGeneratedOperations()` 即可：

```csharp
using System.Text.Json.Serialization;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

public sealed record EchoRequest(string Text);

public sealed record EchoResponse(string Text, string? Tenant);

[JsonSerializable(typeof(EchoRequest))]
[JsonSerializable(typeof(EchoResponse))]
internal sealed partial class EchoJsonContext : JsonSerializerContext;

public sealed class EchoOperation : IOperation<EchoRequest, EchoResponse>
{
    public ValueTask<Result<EchoResponse>> HandleAsync(EchoRequest request, InvocationContext context)
    {
        var tenant = context.TryGetBaggage(BaggageKeys.Tenant, out var value) ? value : null;
        Result<EchoResponse> result = new EchoResponse(request.Text, tenant);
        return ValueTask.FromResult(result);
    }
}

public sealed class EchoOperationTests
{
    [Fact]
    public async Task Echo_ReturnsTextAndTenant()
    {
        var feature = new StubFeature(TestManifests.Create("xihan.contoso.echo", requires: ["kernel.hosting@1"]))
        {
            OnConfigure = static context => context.AddOperation<EchoOperation, EchoRequest, EchoResponse>(
                new OperationContract("echoes.create"), EchoJsonContext.Default.EchoRequest, EchoJsonContext.Default.EchoResponse),
        };
        await using var host = await TestHost.StartAsync(b => b.UseFeature(feature));

        var result = await host.InvokeOperationAsync<EchoRequest, EchoResponse>(
            "echoes.create", new EchoRequest("hi"), new Dictionary<string, string> { [BaggageKeys.Tenant] = "acme" });

        var response = result.ValueOrThrow();
        Assert.Equal("hi", response.Text);
        Assert.Equal("acme", response.Tenant);
    }

    [Fact]
    public async Task HandleAsync_WithoutAHost()
    {
        var context = TestInvocationContext.Create(baggage: new Dictionary<string, string> { [BaggageKeys.Tenant] = "acme" });

        var result = await new EchoOperation().HandleAsync(new EchoRequest("hi"), context);

        Assert.Equal("acme", result.ValueOrThrow().Tenant);
    }
}
```

要测完整的子系统组合，在 `StartAsync` 里 `UseStandardProfile()` 再加被测特性，配置以键值对传入；要测契约上的权限与策略，装配授权能力并在 Baggage 里给出主体（[授权与权限](/security/authorization)）。

### 用特性桩替代依赖的能力

被测特性依赖某个能力、又不想装真实实现时，让特性桩在清单里声明提供它，内核照常求解：

```csharp
using XiHan.Framework.Primitives.Manifests;

var provider = new StubFeature(TestManifests.Create(
    "xihan.test.cache", provides: ["caching.distributed@1"], requires: ["kernel.hosting@1"], kind: ManifestKind.Provider));
var consumer = new StubFeature(TestManifests.Create("xihan.test.consumer", requires: ["kernel.hosting@1", "caching.distributed@1"]));

await using var host = await TestHost.StartAsync(b => b.UseFeature(consumer).UseFeature(provider));
```

桩的 `OnConfigure` 里登记替身服务（如包一层 `FaultyCache` 的缓存），就能在管道里测依赖不可用时的行为。

### SQLite 文件库

用例用临时的 SQLite 文件库时，宿主停止后先清这个库的连接池再删文件：

```csharp
using var connection = new SqliteConnection(connectionString);
SqliteConnection.ClearPool(connection);
File.Delete(path);
```

- 连接池按连接串分组：用例自己在连接串后追加了参数（如 `Default Timeout`）的，那个连接串也清一次。
- 不要在用例里调 `SqliteConnection.ClearAllPools()`：它清的是整个进程的连接池，xUnit 并行跑的别的用例正在打开的连接会被关掉，那个用例随即以 `ObjectDisposedException` 失败。给连接串加 `Pooling=False` 也能避开，但每次开连接都重新打开文件，并行负载下明显变慢。
- 用 SqlSugar 的宿主停止后，清池之前先 `GC.Collect(); GC.WaitForPendingFinalizers();`：它在 SQLite 上读数据后不释放命令，预编译语句要等终结器释放，在此之前库仍占着文件，删除会偶发「文件被另一进程使用」。

框架自己的数据库测试项目都按这几条做。测试里 `Http` 活动、CloudEvents Webhook 或 S3 命名实例要连本机的服务时，配置 `XiHan:Security:Outbound:AllowLoopback=true`（[出站地址策略](/security/outbound)）；用 `ConfigurePrimaryHttpMessageHandler` 换主处理器的替身不经过这项策略。

## 进阶与大型项目

**按层分项目。** 一个能力包配一个 `<能力包>.Tests` 测试项目，单元与管道集成的用例放在一起；跨能力包的组合测试单独一个项目，装 Profile 与多个特性；Provider 的一致性测试各自一个项目，因为它们要连外部服务、在 CI 上单独调度。

**用目录级属性统一配置。** 框架仓库在 `framework/test/Directory.Build.props` 里按项目名后缀 `.Tests` 统一标记测试项目、加测试包，测试项目文件本身不写这些；应用仓库照做，新加测试项目时不会漏包，名字写错的项目也不会被当成测试悄悄跳过：

```xml
<Project>
  <PropertyGroup Condition="$(MSBuildProjectName.EndsWith('.Tests'))">
    <IsTestProject>true</IsTestProject>
    <TestingPlatformShowTestsFailure>true</TestingPlatformShowTestsFailure>
  </PropertyGroup>

  <ItemGroup Condition="$(MSBuildProjectName.EndsWith('.Tests'))">
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="Microsoft.Testing.Extensions.CodeCoverage" />
    <PackageReference Include="xunit.v3" />
    <PackageReference Include="xunit.runner.visualstudio" PrivateAssets="all" />
    <Using Include="Xunit" />
  </ItemGroup>
</Project>
```

版本写在中央包管理（`Directory.Packages.props`）里。

**每个用例一个宿主。** 用 `await using` 起自己的 `TestHost`，不在类级别共享：框架的默认实现都是容器内实例，宿主互不串，xUnit 可以放心并行。共享的只有进程级的东西：`ActivityListener` 与 `MeterListener` 会收到并行用例的 Span 与测量值，用 `SpanCapture` 按本用例的 trace-id 取 Span、用 `MetricCapture.RestrictToCurrentFlow()` 只收本用例异步流里的测量值；靠采样结果断言的用例放进同一个不并行的集合。

**外部服务按环境变量门控。** 依赖数据库、Redis、消息代理的用例在工厂方法里读环境变量，没有就 `Assert.SkipWhen` 跳过；本机不装服务也能跑其余用例，CI 再以服务容器提供（框架仓库的做法见[一致性套件与门禁](/testing/conformance#依赖真实服务的套件)）。

**时间由用例推进。** 过期、重试、调度这类与时间有关的行为，在 `services` 回调里登记一个手动推进的 `TimeProvider`（如 `Microsoft.Extensions.Time.Testing` 的 `FakeTimeProvider`），用例推进时钟再断言，不按墙钟等待；框架的调度、工作流与延迟投递套件都这样做，结果与机器快慢无关。

## 扩展与二次开发

- 写了自己的 Provider：继承所属子系统的一致性套件，而不是自己从头写语义测试（[写一个 Provider](/extending/provider#通过一致性套件)）。
- 要替换某个服务做故障注入：在 `services` 回调里先登记替身，特性里的 `TryAdd` 就跳过登记；特性用 `AddSingleton` 直接登记的服务，按 .NET 依赖注入的规则后登记的生效，这时用特性桩的 `OnConfigure` 在被测特性之后再登记一次。
- 测试工具不够用时，在自己的测试项目里写辅助类型；框架 `Testing` 包的类型都是 `sealed`，组合使用而不是继承。

## 常见问题

### 测试宿主和 WebApplicationFactory 怎么选

要测的是管道、特性、操作的行为时用 `TestHost`：快、没有端口、断言的是 `Result`。要测 HTTP 路由、状态码、Problem Details 的形状时用 `WebApplicationFactory` 起真实宿主，两者可以在同一个测试项目里并存。

### 在测试里解析仓储报「Cannot resolve scoped service」

`TestHost` 的容器开了 `ValidateScopes`，仓储、工作单元是 Scoped 服务，不能从根容器 `host.Services` 直接解析。在 `InvokeAsync` 的处理器里从 `context.Services` 取，或 `await using var scope = host.Services.CreateAsyncScope()` 后从作用域取。

### 怎样给操作传截止时间或租户

租户、主体、关联 ID 都经 `baggage` 传入，键用 `BaggageKeys` 常量。截止时间只有 `InvokeAsync` 带 `deadline` 参数，测的是管道对截止时间的处理；`InvokeOperationAsync` 与 `InvokeOperationRawAsync` 不带截止时间，接受 `cancellationToken`。操作自己对超时的处理，直接对 `HandleAsync` 做单元测试。

### 要不要测框架自己的中间件

不要重复测认证、校验、幂等这些内建阶段，一致性套件与框架仓库已经覆盖。测你的特性在它们之上的行为：契约的权限码、你的校验规则、你的事件处理器。

## 延伸阅读

- 包参考：[Testing](/packages/testing)、[Kernel](/packages/kernel)、[Kernel.Generators](/packages/kernel-generators)
- 相关章节：[执行管道](/startup/pipeline)、[操作契约](/web/operations)、[结果与错误处理](/web/errors)、[出站地址策略](/security/outbound)
- 下一步：[一致性套件与门禁](/testing/conformance)讲怎样让 Provider 与插件跑同一套用例
- 官方文档：[.NET 中的单元测试](https://learn.microsoft.com/zh-cn/dotnet/core/testing/)、[Microsoft.Testing.Platform 概述](https://learn.microsoft.com/zh-cn/dotnet/core/testing/microsoft-testing-platform-intro)
