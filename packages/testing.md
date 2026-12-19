来源：https://framework.docs.xihanfun.com/packages/testing

# XiHan.Framework.Testing

测试基座：没有 HTTP 的内存测试宿主、可注入行为的特性桩、清单与调用上下文的构造工具，按脚本失败的缓存、工作单元与仓储替身，以及把日志、Span、指标收进内存的收集器和测试用的通行密钥认证器。供框架自身、Provider 与应用的测试项目引用，也是一致性套件装配宿主的基础。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Testing` |
| 环层 | 工具链 |
| 能力 | — |
| 特性入口 | —（`StubFeature` 是测试用的特性桩） |
| 配置节 | — |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Caching.Abstractions`、`XiHan.Framework.Persistence.Abstractions`、`XiHan.Framework.Security.WebAuthn`；`Microsoft.Extensions.Configuration`、`Microsoft.Extensions.DependencyInjection`、`System.Formats.Cbor` |
| AOT | 兼容 |
| 稳定性 | `TestHost`、`StubFeature`、`TestManifests`、`TestInvocationContext` 为 Stable；其余类型为 Preview |

## 概念

`TestHost` 用调用方的装配回调在内存里构建一个真实的应用：自建服务集合与内存配置，交给 `AppBuilder`，构建容器（`ValidateScopes = true`）并启动 `App`。它的调用方法都在新的服务作用域里经完整管道执行，不经过任何协议适配器，所以测的是能力图谱、管道阶段与操作契约本身，而不是 HTTP 绑定。

> 图：TestHost 的一生：启动时 services 回调先于特性登记，每次调用开一个新作用域走完整管道，释放时逆序停止特性再释放容器

其余类型按用途分四组：

| 组 | 类型 | 解决什么 |
| --- | --- | --- |
| 宿主与装配 | `TestHost`、`StubFeature`、`TestManifests`、`TestInvocationContext` | 不起 Web 服务器也能装配特性、经管道调用；不起宿主也能拿到调用上下文 |
| 故障替身 | `FaultyCache`、`ScriptedUnitOfWork`、`ScriptedRepository<TEntity, TKey>` | 让缓存后端「断线」、让数据库按脚本失败，测组件的降级与收尾 |
| 遥测收集 | `LogCapture`、`SpanCapture`、`MetricCapture` 与各自的条目类型 | 断言组件写了哪条日志、开了哪条 Span、记了哪个指标 |
| 通行密钥 | `WebAuthnTestAuthenticator`、`WebAuthnTestCeremony` | 不用真实设备生成合法或被篡改的 WebAuthn 响应 |

适用与不适用：

- 测自己的特性、中间件与操作：用 `TestHost`，用 `StubFeature` 注入要测的那一小段装配逻辑（[单元与集成测试](/testing/basics)）。
- 测 HTTP 路由、模型绑定与 Problem Details：用 ASP.NET Core 的 `WebApplicationFactory` 测真实宿主，本包不覆盖协议层。
- 写 Provider：先继承所属子系统的一致性套件（[Conformance](/packages/conformance)），再用本包补 Provider 特有行为的测试。
- 在框架仓库里回放规范向量：不在本包，用仓库里不发包的 `XiHan.Framework.Testing.Workspace`（[回放规范向量](/testing/conformance#回放规范向量)）。

正式包不引用本包；一致性套件里以宿主装配被测特性的那些（持久化、消息、本地化）引用它。

## 快速开始

```bash
dotnet add package XiHan.Framework.Testing
```

测试项目的其余配置（xUnit v3、Microsoft.Testing.Platform）见[单元与集成测试](/testing/basics#建测试项目)。下面装配一个特性桩、读配置、走一次管道，再验证启动失败：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

public sealed class TestHostSampleTests
{
    [Fact]
    public async Task StartsFeatures_AndRunsThePipeline()
    {
        var feature = new StubFeature(TestManifests.Create("xihan.test.stub", requires: ["kernel.hosting@1"]));
        await using var host = await TestHost.StartAsync(
            b => b.UseFeature(feature),
            configuration: [new KeyValuePair<string, string?>("XiHan:Kernel:StartTimeoutSeconds", "5")],
            services: static s => s.AddSingleton(TimeProvider.System));

        Assert.Equal(["configure", "start"], feature.Events);
        Assert.Equal(TimeSpan.FromSeconds(5), host.App.Options.StartTimeout);

        var result = await host.InvokeAsync(static context =>
        {
            context.SetOutcome(Result.Success());
            return ValueTask.CompletedTask;
        });
        Assert.True(result.IsSuccess);

        // 已过期的截止时间在进入 Handle 之前就失败
        var expired = await host.InvokeAsync(static _ => ValueTask.CompletedTask, deadline: DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(KernelErrors.DeadlineExceeded, expired.Error!.Code);
    }

    [Fact]
    public async Task FailingStart_Throws()
    {
        var feature = new StubFeature(TestManifests.Create("xihan.test.broken"))
        {
            OnStart = static (_, _) => throw new InvalidOperationException("boom"),
        };

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => TestHost.StartAsync(b => b.UseFeature(feature)));
        Assert.Equal(KernelErrors.FeatureStartFailed, exception.Code);
    }
}
```

## 详细用法

### TestHost

| 成员 | 签名与说明 |
| --- | --- |
| `StartAsync` | `static Task<TestHost> StartAsync(Action<AppBuilder> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null, Action<IServiceCollection>? services = null, CancellationToken cancellationToken = default)`。`services` 回调先于全部特性的 `Configure` 执行；特性启动抛出时先释放容器，再抛出 `FrameworkException`（`KernelErrors.FeatureStartFailed`，即 `KERNEL_HOSTING_002`） |
| `InvokeAsync` | `ValueTask<Result> InvokeAsync(PipelineStep handler, DateTimeOffset? deadline = null, IReadOnlyDictionary<string, string>? baggage = null, CancellationToken cancellationToken = default)`：`handler` 作为 Handle 阶段 |
| `InvokeOperationAsync` | `ValueTask<Result<TResponse>> InvokeOperationAsync<TRequest, TResponse>(string operationId, TRequest request, IReadOnlyDictionary<string, string>? baggage = null, CancellationToken cancellationToken = default)` |
| `InvokeOperationRawAsync` | `ValueTask<OperationResponse> InvokeOperationRawAsync(OperationRequest request, IReadOnlyDictionary<string, string>? baggage = null, CancellationToken cancellationToken = default)`：以 JSON 载荷调用，经载荷解码与 Schema 校验 |
| `App` | 内核的 `App`：`Options`（生效的 `KernelOptions`）、`State`（聚合的生命周期状态）等 |
| `Services` | 根容器（`ValidateScopes = true`，Scoped 服务要在作用域里解析） |
| `Configuration` | 由 `configuration` 键值对建的内存配置 |
| `DisposeAsync` | `App.StopAsync` 按逆拓扑序停止特性（依赖者先停），再释放容器；幂等 |

- 每次调用一个独立的服务作用域，与真实宿主里一次请求一个作用域相同；释放后再调用抛 `ObjectDisposedException`。
- 配置只有传入的内存键值对，不读 `appsettings.json` 与环境变量。
- 调用不经过协议绑定：`Accept-Language` 协商、HTTP 认证头之类由宿主适配器做的事不发生，Baggage 以 `baggage` 参数直接给出。

### StubFeature

实现 `IHostedFeature` 的特性桩，构造参数是清单：`new StubFeature(Manifest manifest)`。

| 成员 | 说明 |
| --- | --- |
| `Manifest` | 构造时给出的清单 |
| `Events` | 按顺序记下的 `configure`、`start`、`stop`；事件先记录，再执行注入的行为 |
| `OnConfigure` | `Action<FeatureContext>?`，`init`：登记中间件、操作、服务 |
| `OnStart` | `Func<IServiceProvider, CancellationToken, Task>?`，`init`：模拟启动逻辑或启动失败 |
| `OnStop` | `Func<CancellationToken, Task>?`，`init`：模拟停止逻辑 |

### TestManifests

`Manifest Create(string id, IEnumerable<string>? provides = null, IEnumerable<string>? requires = null, ManifestRole role = ManifestRole.Provider, ManifestKind kind = ManifestKind.Capability, IEnumerable<Binding>? bindings = null)`。能力写成文本：提供写 `id@version`，依赖写 `id@version`、`id@^version` 或加 `?` 表示可选，经 `CapabilityDeclaration.Parse` / `CapabilityRequirement.Parse` 解析，写错即抛出。清单的版本取框架版本、原语层 `1`、稳定性 `Stable`。

### TestInvocationContext

`InvocationContext Create(IServiceProvider? services = null, DateTimeOffset? deadline = null, IReadOnlyDictionary<string, string>? baggage = null, CancellationToken cancellationToken = default)`：不依赖宿主的调用上下文，给操作类与中间件做单元测试；没给服务提供器时用一个什么都解析不到的空提供器。

```csharp
var context = TestInvocationContext.Create(baggage: new Dictionary<string, string> { [BaggageKeys.Tenant] = "acme" });
var result = await new EchoOperation().HandleAsync(new EchoRequest("hi"), context);
```

### FaultyCache

`new FaultyCache(ICache inner)` 包住一个 `ICache`：`Failing` 为真时每个操作都抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`，与 Redis 断线时一样；为假时原样转给内层缓存。`Store` 是内层的存储。下面验证一个[按范围失效的缓存区](/caching/basics#按范围失效的缓存区)在缓存故障时读取照常、失效报错（内层缓存来自 `Caching.InMemory`）：

```csharp
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

public sealed class PriceCacheOutageTests
{
    [Fact]
    public async Task CacheOutage_ReadsTheSource_AndInvalidationThrows()
    {
        var options = new InMemoryCachingOptions();
        var cache = new FaultyCache(new InMemoryObjectCache(new InMemoryCacheStore(options, TimeProvider.System), options, TimeProvider.System));
        var prices = new GenerationCache<string>(cache, "test:prices", TimeSpan.FromMinutes(5), NullLogger.Instance);
        var loads = 0;
        ValueTask<Result<IReadOnlyList<string>>> LoadAsync(IReadOnlyList<GenerationCacheKey> keys, CancellationToken cancellationToken)
        {
            loads++;
            return ValueTask.FromResult(Result.Success<IReadOnlyList<string>>([.. keys.Select(static key => key.Entry)]));
        }

        // 缓存后端不可达：读取绕过缓存直接查源，结果仍然正确
        cache.Failing = true;
        var read = await prices.GetOrLoadManyAsync([new GenerationCacheKey("acme", "books")], LoadAsync, CancellationToken.None);
        Assert.Equal(["books"], read.ValueOrThrow());
        Assert.Equal(1, loads);

        // 失效把故障抛给调用方，由它决定拒绝写入还是记日志
        var failed = await Assert.ThrowsAsync<FrameworkException>(async () => await prices.InvalidateAsync(["acme"], CancellationToken.None));
        Assert.Equal(CachingErrors.StoreUnavailable, failed.Code);
    }
}
```

- 测宿主里的组件时，在 `services` 回调里把它登记为 `ICache` 单例（`services: s => s.AddSingleton<ICache>(cache)`），特性里的 `TryAdd` 就跳过默认缓存的登记。
- 几个宿主登记同一个 `FaultyCache` 实例时共用一份缓存，可以模拟多实例共用的缓存后端：一个宿主写入，另一个宿主应当立即看到变化。
- 只模拟 `ICache` 层面的故障：直接经 `ICacheStore` 或 `ISharedCache` 的读写不受 `Failing` 影响。`Failing` 可以在任何线程随时切换。

### ScriptedUnitOfWork 与 ScriptedRepository

两个替身验证自己开工作单元的代码（[在管道外开工作单元](/persistence/unit-of-work#在管道外开工作单元)）在数据库故障时怎样收尾。

| 类型 | 成员 |
| --- | --- |
| `ScriptedUnitOfWork` | `BeginFailure`、`CommitFailure`、`RollbackFailure`、`DisposeFailure`：各步抛出的异常；`CommitResult`：提交返回的结果，缺省成功；`StaysActiveAfterFailedCommit`：模拟提交失败后没有自行回滚的实现；`Calls`：按顺序记下 `begin`、`commit`、`rollback`、`dispose`；`Tokens`：各步收到的取消令牌；`State`、`Options`、`DomainEvents`；`HasTransaction` 恒为假 |
| `ScriptedRepository<TEntity, TKey>` | `Failure`：每个操作都抛出它；`Found`：查找与查询返回的那一行，为空即查不到；`WriteResult`：每条写入返回的结果，缺省成功；实现 `IRepository<TEntity, TKey>` 的全部方法，批量写入逐项返回 `WriteResult` |

下面的被测代码在管道外开工作单元读一行，读取失败时回滚，并把读取时的异常抛给调用方：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

public sealed class Order : IEntity<Guid>
{
    public Guid Id { get; init; }
}

public sealed class OrderReader(IServiceProvider services, ILogger<OrderReader> logger)
{
    public async Task<Order?> ReadAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(UnitOfWorkOptions.Default, cancellationToken);
        try
        {
            var found = await scope.ServiceProvider.GetRequiredService<IRepository<Order, Guid>>().FindAsync(id, cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
            return found.TryGetValue(out var order) ? order : null;
        }
        catch
        {
            try
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
            }
            catch (Exception rollback)
            {
                logger.LogWarning(rollback, "Rollback failed.");
            }

            throw;
        }
    }
}

public sealed class OrderReaderTests
{
    [Fact]
    public async Task ReadFailure_IsRethrown_AndRollbackFailureIsLogged()
    {
        var unitOfWork = new ScriptedUnitOfWork { RollbackFailure = new InvalidOperationException("The connection is closed.") };
        using var logs = new LogCapture();
        await using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(logs)
            .AddLogging()
            .AddScoped<IUnitOfWork>(_ => unitOfWork)
            .AddScoped<IRepository<Order, Guid>>(_ => new ScriptedRepository<Order, Guid> { Failure = new TimeoutException() })
            .BuildServiceProvider();

        var reader = new OrderReader(services, services.GetRequiredService<ILogger<OrderReader>>());

        // 读取抛出的 TimeoutException 原样抛出，没有被回滚的异常盖掉
        await Assert.ThrowsAsync<TimeoutException>(() => reader.ReadAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(["begin", "rollback", "dispose"], unitOfWork.Calls);

        var warning = Assert.Single(logs.Entries, static e => e.Level == LogLevel.Warning);
        Assert.IsType<InvalidOperationException>(warning.Exception);
    }
}
```

- `ScriptedUnitOfWork` 不写入、不派发领域事件；抛出的步骤让状态停在原处（开始抛出仍是未开始，提交与回滚抛出仍是活动），与关系型 Provider 一致。登记成作用域服务时随作用域释放（上例的 `dispose`）。
- `ScriptedRepository<TEntity, TKey>` 每个操作先看取消令牌，再看 `Failure`，不核对工作单元是否活动。

### LogCapture

把日志收进内存的日志工厂，同时是 `ILoggerFactory` 与 `ILoggerProvider`。

| 成员 | 说明 |
| --- | --- |
| `LogCapture()`、`LogCapture(int capacity)` | 条数上限缺省 `DefaultCapacity`（10000），满了丢掉最早的 |
| `Entries` | 按写入顺序的快照，每次读取一份新副本，可以多线程同时写入与读取 |
| `CreateLogger(categoryName)` | 只测一个对象时直接从它取日志器 |
| `AddProvider` | 抛 `NotSupportedException`：日志只收在这里，不转发 |
| `Dispose()` | 释放之后写入的日志照样记下 |

`LogCaptureEntry` 是一条日志：`Level`、`Category`、`Message`（格式化后的文本）、`Exception`（没有带异常时为空）。全部级别都启用，不支持作用域（`BeginScope` 返回空）。登记为 `ILoggerFactory` 单例时宿主里的组件都写到这里；经日志构建器接入（`LoggerFactory.Create(b => b.AddProvider(logs))`）时构建器设的最低级别照常过滤。

```csharp
using var logs = new LogCapture();
await using var host = await TestHost.StartAsync(b => b.UseFeature(feature), services: s => s.AddSingleton<ILoggerFactory>(logs));
// 跑被测的调用之后：告警记在组件自己的类别下
var warning = Assert.Single(logs.Entries, e => e.Level == LogLevel.Warning && e.Category == typeof(OrderReader).FullName);
```

### SpanCapture 与 MetricCapture

| 类型 | 成员 |
| --- | --- |
| `SpanCapture` | `SpanCapture(IEnumerable<string> sourceNames)`、`SpanCapture(IEnumerable<string> sourceNames, int capacity)`：只听给定源名的 `ActivityListener`，创建时登记、释放时移除；`Started`、`Stopped`：开始与结束的 Span 的快照；`SamplingRequests`：采样器被询问的创建；`Spans(traceId)`、`Spans(traceId, name)`：一条链路上结束的 Span；`Sampler`（`init`）：换采样器，缺省同 OpenTelemetry 的 ParentBased(AlwaysOn)；`Capacity`（缺省 `DefaultCapacity`，10000） |
| `SpanSamplingRequest` | `Source`、`Name`、`Kind`、`TraceId`、`Tags`（创建时给出的标签） |
| `MetricCapture` | `MetricCapture(IEnumerable<string> meterNames)`、`MetricCapture(IEnumerable<string> meterNames, int capacity)`：只打开给定 Meter 名的仪表的 `MeterListener`，创建时启动、释放时停止；`Entries`：测量值的快照；`RestrictToCurrentFlow()`：丢掉此前收到的，之后只收当前异步流及由它派生的流里记下的；`Capacity`（缺省 `DefaultCapacity`，10000） |
| `MetricCaptureEntry` | `Meter`、`Instrument`、`Value`（换成 `double`）、`Tags`（重复的标签键取最后一个） |

下面核对一次调用在 Observe 阶段开了 `xihan.invoke`、标了 `xihan.outcome`、记了一次 `xihan.invocations`（源名与 Meter 名都是 `FrameworkDiagnostics.SourceName`）：

```csharp
using XiHan.Framework.Kernel.Diagnostics;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

[Collection("telemetry")]
public sealed class InvocationTelemetryTests
{
    [Fact]
    public async Task Invocation_RecordsTheSpan_AndCountsIt()
    {
        using var spans = new SpanCapture([FrameworkDiagnostics.SourceName]);
        using var metrics = new MetricCapture([FrameworkDiagnostics.SourceName]);
        metrics.RestrictToCurrentFlow();

        var feature = new StubFeature(TestManifests.Create("xihan.test.stub", requires: ["kernel.hosting@1"]));
        await using var host = await TestHost.StartAsync(b => b.UseFeature(feature));
        var traceId = "";
        var result = await host.InvokeAsync(context =>
        {
            traceId = context.TraceId;
            context.SetOutcome(Result.Success());
            return ValueTask.CompletedTask;
        });

        Assert.True(result.IsSuccess);
        var span = Assert.Single(spans.Spans(traceId, "xihan.invoke"));
        Assert.Equal("success", span.GetTagItem("xihan.outcome"));
        var counted = Assert.Single(metrics.Entries, static m => m.Instrument == "xihan.invocations");
        Assert.Equal(1, counted.Value);
    }
}
```

- 监听器是进程级的：同一进程里并行的测试经过同一个源或 Meter 时，它们的 Span 与测量值也收在这里。Span 用 `Spans(traceId)` 只取本用例的链路；指标用 `RestrictToCurrentFlow()` 限定：它丢掉此前收到的（含本用例自己记下的），之后只收当前异步流里记下的，所以在跑被测代码之前调用；另起的后台线程、不带执行上下文的回调记下的这时收不到。
- 源的采样结果取全部监听器里最宽的那个：靠采样结果断言的用例与别的挂监听器的用例放进同一个不并行的集合（上例的 `[Collection("telemetry")]`）。
- 每样最多留 `Capacity` 条（Span 的开始、结束与采样询问各算各的），满了丢掉最早的。释放之后停止收集，已经收到的仍可读取（与释放后照样收的 `LogCapture` 不同）。

### WebAuthnTestAuthenticator 与 WebAuthnTestCeremony

| 类型 | 成员 |
| --- | --- |
| `WebAuthnTestAuthenticator` | `WebAuthnTestAuthenticator()`（ES256）、`WebAuthnTestAuthenticator(int algorithm)`（COSE 算法号 `-7` ES256、`-37` PS256、`-257` RS256）；`Algorithm`、`CredentialId`、`PublicKey`（与注册核对得到的相同）；`SignCount`（可写，原样写进认证器数据）；`Register(ceremony)` 返回 `WebAuthnRegistrationResponse`，`Authenticate(ceremony)` 返回 `WebAuthnAuthenticationResponse`；`Dispose()` |
| `WebAuthnTestCeremony` | 必填 `Challenge`、`Origin`、`RelyingPartyId`；篡改项 `Type`（仪式类型）、`CrossOrigin`、`UserPresent` / `UserVerified` / `BackupEligible` / `BackedUp`（缺省都为真）、`AttestationFormat`（缺省 `none`）、`CorruptSignature`、`UserHandle`；缺省值产生合法的响应 |

```csharp
using System.Buffers.Text;
using System.Security.Cryptography;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.WebAuthn;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Tests;

public sealed class PasskeyTests
{
    private static readonly WebAuthnCeremonies _ceremonies = new(new WebAuthnOptions { RelyingPartyId = "example.com", Origins = ["https://example.com"] });

    private static string NewChallenge() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void Register_ThenSignIn()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        var userHandle = Base64Url.EncodeToString(Guid.NewGuid().ToByteArray());

        var challenge = NewChallenge();
        var ceremony = new WebAuthnTestCeremony { Challenge = challenge, Origin = "https://example.com", RelyingPartyId = "example.com" };
        var registered = _ceremonies.VerifyRegistration(authenticator.Register(ceremony), challenge).ValueOrThrow();

        authenticator.SignCount = 1;
        var login = NewChallenge();
        var stored = new WebAuthnStoredCredential(registered.CredentialId, registered.PublicKey, registered.SignCount, userHandle);
        Assert.True(_ceremonies.VerifyAuthentication(authenticator.Authenticate(ceremony with { Challenge = login, UserHandle = userHandle }), login, stored, null).IsSuccess);

        // 篡改项：改坏签名即核对失败
        var tampered = _ceremonies.VerifyAuthentication(authenticator.Authenticate(ceremony with { Challenge = login, UserHandle = userHandle, CorruptSignature = true }), login, stored, null);
        Assert.Equal(SecurityErrors.WebAuthnVerificationFailed, tampered.Error?.Code);
    }
}
```

通行密钥的仪式与选项见 [Security.WebAuthn](/packages/security-webauthn)。

## 进阶与大型项目

- 大型解决方案按能力包分测试项目、用目录级属性统一测试包与设置，见[单元与集成测试](/testing/basics#进阶与大型项目)。
- 共享缓存后端的多实例场景：几个 `TestHost` 在 `services` 回调里登记同一个 `ICache`（或同一个 `FaultyCache`）实例，再让它们共用同一个持久化后端（如同一个 SQLite 文件），就能在一个进程里验证跨实例的失效与可见性；框架的多租户与授权管理套件用的就是这个办法。
- 遥测断言放进单独的集合，其余用例照常并行；收集器的容量有上限，长时间运行的用例按需调大构造参数。

## 扩展与二次开发

本包的类型都是 `sealed`（`TestManifests`、`TestInvocationContext` 是静态类），组合使用而不是继承：

- 需要别的故障形态（慢响应、部分失败）时，照 `FaultyCache` 的做法在自己的测试项目里包一层被测接口。
- 一致性套件也只是派生类加工厂方法：自己的 Provider 继承套件基类，用本包装配宿主（[一致性套件与门禁](/testing/conformance)）。

## 常见问题

### 在 services 回调里登记的替身没有生效

先确认被测特性是用 `TryAdd` 登记的：`services` 回调先于特性执行，`TryAdd` 看到已有登记就跳过；特性用 `AddSingleton` 直接登记时，按 .NET 依赖注入的规则后登记的生效，这时让一个依赖被测特性所提供能力的特性桩在 `OnConfigure` 里再登记一次替身：特性按能力图谱的拓扑序配置，依赖者在被依赖者之后。

### SpanCapture 收不到 Span

源名要与组件的 `ActivitySource` 名一致（框架的是 `FrameworkDiagnostics.SourceName`）；`Spans(traceId)` 只返回已经结束的 Span，还在进行中的看 `Started`。

### LogCapture 里的条数比预期多

`LogCapture` 登记为 `ILoggerFactory` 时，宿主里全部组件的日志都写到这里；按 `Category` 与 `Level` 过滤再断言。

## 延伸阅读

- [单元与集成测试](/testing/basics)、[一致性套件与门禁](/testing/conformance)
- [Conformance](/packages/conformance)、[Kernel](/packages/kernel)、[Security.WebAuthn](/packages/security-webauthn)
- 官方文档：[.NET 中的单元测试](https://learn.microsoft.com/zh-cn/dotnet/core/testing/)、[.NET 分布式跟踪](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/distributed-tracing)
