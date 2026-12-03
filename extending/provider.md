来源：https://framework.docs.xihanfun.com/extending/provider

# 写一个 Provider

Provider 是为某个子系统能力提供另一种实现的特性：Redis 缓存、PostgreSQL 持久化、Kubernetes 领导选举都是 Provider。这一页用一个从 JSON 文件读授予的授权 Provider，走完实现抽象接口、写特性与清单、通过一致性套件、让应用使用的全过程。读完你能给任何子系统补一个与默认实现语义一致、应用一行就能装配的实现。前置知识是[能力图谱与 Provider](/startup/capabilities)与[一致性套件与门禁](/testing/conformance)。

## 概念

框架给每个抽象配一个零外部基础设施的默认实现，让应用不装任何服务就能启动；生产环境需要的却是数据库、Redis、消息队列。如果换实现要改业务代码，默认实现就只是演示品。框架的做法是：契约放在 `<领域>.Abstractions`，实现是声明 `role: provider` 的特性，内核按能力 ID 求解时让 Provider 顶替默认实现，应用只改包引用与配置；一致性套件保证两种实现对同一契约的语义一致。

> 图：写一个 Provider 的六步：契约来自抽象包，清单让内核在能力求解时选中它，一致性套件证明它与默认实现语义一致

| 要点 | 说明 |
| --- | --- |
| 依赖 | 只依赖 `<领域>.Abstractions`（必要时加 `Kernel`、`Localization.Abstractions`），不依赖其他 Provider，也不依赖宿主包 |
| 清单 | `Kind = ManifestKind.Provider`、`Role = ManifestRole.Provider`，`Provides` 只写真正实现了的能力 ID 与接口版本 |
| 选中 | 代码 `UseProvider` 与配置 `XiHan:Providers:<能力 ID>` 指定的优先，其次是唯一的非 default 实现，再次是唯一的 default 实现；所以 Provider 一装配就顶替内存默认实现 |
| 只配置被选中的 | `Configure` 里用 `context.Node.IsSelectedFor(能力 ID)` 判断，只有被选中时才登记契约服务与中间件 |
| 一致性 | 通过所属子系统的 `<领域>.Conformance` 套件 |
| 健康 | 清单 `Contributes.Health` 声明的条目由本包以 `IHealthContributor` 实现 |

**什么时候写 Provider。** 要把某个已有抽象（`ICacheStore`、`IPermissionGrantStore`、`IBlobStore`…）接到新的后端上，写 Provider。要给应用加新的操作、中间件或领域能力，写的是能力包，见[能力包与中间件](/extending/feature)。后端只有别的语言的客户端，或者想把实现放进独立进程，写[远程 Provider](#远程-provider)。只是在一个应用里换掉某个服务、不打算复用，不必写 Provider：在 `AppBuilder.Services` 上登记自己的实现即可（规则见[能力包与中间件](/extending/feature#扩展与二次开发)）。

## 快速开始

下面的例子实现 `security.authorization@1`，结构照搬框架里的 `Security.Database` 与 `Caching.Redis`。新建一个类库 `Contoso.Security.Files`，引用抽象包与内核：

```bash
dotnet add package XiHan.Framework.Security.Abstractions
dotnet add package XiHan.Framework.Kernel
```

### 实现抽象接口

授权的存储契约是 `IPermissionGrantStore`，只有一个批量方法 `GetManyAsync`。先写一个从 JSON 文件读授予的实现：

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

namespace Contoso.Security.Files;

public sealed record GrantEntry(string Kind, string Subject, string Permission, string? Tenant = null);

// 源生成的序列化上下文：不走反射，包可以标为 AOT 兼容
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<GrantEntry>))]
internal sealed partial class GrantFileJsonContext : JsonSerializerContext;

public sealed class FileGrantStore(IReadOnlyList<PermissionGrant> grants) : IPermissionGrantStore
{
    public static FileGrantStore Load(string path)
    {
        using var stream = File.OpenRead(path);
        var entries = JsonSerializer.Deserialize(stream, GrantFileJsonContext.Default.ListGrantEntry) ?? [];
        return new FileGrantStore(entries.Select(static e => new PermissionGrant { Subject = new GrantSubject(e.Kind, e.Subject), Permission = e.Permission, TenantId = e.Tenant }).ToList());
    }

    public ValueTask<Result<IReadOnlyList<IReadOnlyCollection<string>>>> GetManyAsync(IReadOnlyList<GrantSubject> subjects, string? tenantId, CancellationToken cancellationToken)
    {
        // 结果与 subjects 等长、顺序一致；按 PermissionGrant.VisibleScopes(tenantId) 取范围：平台授予只对不带租户的调用生效，每个租户的授予（*）与该租户的授予只对带租户的调用生效。
        // 文件在启动时已读进内存，这里不会失败。读外部存储的实现一次查完整批，故障时整批返回 SECURITY_UNAVAILABLE_001，不能返回空集合
        var scopes = PermissionGrant.VisibleScopes(tenantId);
        IReadOnlyList<IReadOnlyCollection<string>> permissions = subjects
            .Select(subject => (IReadOnlyCollection<string>)grants
                .Where(g => g.Subject == subject && scopes.Contains(g.TenantId))
                .Select(static g => g.Permission)
                .ToHashSet(StringComparer.Ordinal))
            .ToList();
        return ValueTask.FromResult(Result.Success(permissions));
    }
}
```

语义以对应的一致性套件为准：主体与权限区分大小写、平台与租户两边的授予互不渗透、通配授予 `*` 原样返回、没有授予是成功的空集合、存储故障是失败而不是空集合。

### 写特性与清单

特性把实现接进能力图谱。它实现 `IHostedFeature`（有启停）而不是只实现 `IFeature`，因为要启动健康探测：

```csharp{37-55,66-75}
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authorization;
using XiHan.Framework.Security.Abstractions.Permissions;

namespace Contoso.Security.Files;

public sealed record FileSecurityOptions(string Path, TimeSpan HealthProbeInterval)
{
    public static FileSecurityOptions FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SecurityOptions.ConfigurationSection + ":Files");
        // 配置错误是编程错误：抛 FrameworkException，英文消息，不本地化
        var path = section["Path"] ?? throw new FrameworkException("CONTOSO_VALIDATION_001", "XiHan:Security:Files:Path is required.");
        var seconds = double.TryParse(section["HealthProbeIntervalSeconds"], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : 15;
        return new FileSecurityOptions(path, TimeSpan.FromSeconds(seconds));
    }
}

public sealed class FileSecurityFeature : IHostedFeature
{
    public const string HealthName = "security.files.grants";

    private PeriodicHealthContributor? _health;

    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.security.files",
        Package = "Contoso.Security.Files",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(SecurityCapabilities.Authorization, SecurityCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions
        {
            Pipeline = [new PipelineContribution(typeof(AuthorizationMiddleware).FullName!, PipelineStage.Authorize)],
            Config = new ConfigContribution(SecurityOptions.ConfigurationSection),
            Health = [HealthName],
        },
        Entry = typeof(FileSecurityFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 子系统错误码的消息目录；同名目录只注册一次
        context.Services.AddMessageCatalog(SecurityMessages.Catalog);
        context.Services.TryAddSingleton(SecurityOptions.FromConfiguration(context.Configuration));
        var options = FileSecurityOptions.FromConfiguration(context.Configuration);
        context.Services.AddSingleton(options);

        // 只为能力求解选中本特性的能力注册服务与中间件
        if (context.Node.IsSelectedFor(SecurityCapabilities.Authorization))
        {
            context.Services.TryAddSingleton<IPermissionGrantStore>(static sp => FileGrantStore.Load(sp.GetRequiredService<FileSecurityOptions>().Path));
            context.Services.TryAddSingleton<IPermissionChecker, PermissionChecker>();
            context.Services.AddSingleton<IPolicy, AuthenticatedPolicy>();
            context.Services.TryAddSingleton<PolicyCatalog>();
            context.AddMiddleware<AuthorizationMiddleware>(PipelineStage.Authorize);
            // 契约按名引用的策略在容器建好后核对：引用了不存在的策略就拒绝启动
            context.AddStartupCheck(static services => services.GetRequiredService<PolicyCatalog>().EnforceOn(services.GetRequiredService<OperationRegistry>()));
        }

        // 清单 Contributes.Health 里的条目由本包实现：周期探测文件是否可读
        context.Services.AddKeyedSingleton(HealthName, (sp, _) => new PeriodicHealthContributor(
            HealthName, ct => Probe(sp, ct), options.HealthProbeInterval, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>(), "Grants file is readable"));
        context.Services.AddSingleton<IHealthContributor>(static sp => sp.GetRequiredKeyedService<PeriodicHealthContributor>(HealthName));
    }

    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _health = services.GetRequiredKeyedService<PeriodicHealthContributor>(HealthName);
        await _health.StartAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_health is not null)
        {
            await _health.StopAsync(cancellationToken);
            _health = null;
        }
    }

    private static ValueTask<Result> Probe(IServiceProvider services, CancellationToken cancellationToken)
    {
        // 打不开就抛出，PeriodicHealthContributor 把条目记为 Degraded，reason 只写异常类型，完整异常进日志
        using var stream = File.OpenRead(services.GetRequiredService<FileSecurityOptions>().Path);
        return ValueTask.FromResult(Result.Success());
    }
}
```

高亮的两段是关键：清单让内核在能力求解时把它当作授权的候选（各字段见下文的[清单要点](#清单要点)），`IsSelectedFor` 那一段保证它被选中时才登记服务、中间件与启动检查。

### 通过一致性套件

为 Provider 建一个测试项目（引用 `XiHan.Framework.Security.Conformance` 与 `XiHan.Framework.Testing`），继承对应的套件基类，全部用例通过才算语义与默认实现一致：

```csharp
using Contoso.Security.Files;
using XiHan.Framework.Security.Abstractions.Permissions;
using XiHan.Framework.Security.Conformance;

namespace Contoso.Security.Files.Tests;

public sealed class FileGrantStoreConformanceTests : PermissionGrantStoreConformance
{
    protected override ValueTask<IPermissionGrantStore> CreateStoreAsync(IReadOnlyList<PermissionGrant> grants)
        => ValueTask.FromResult<IPermissionGrantStore>(new FileGrantStore(grants));
}
```

文件存储在进程内、读取不会失败，所以不覆写 `CreateUnavailableStoreAsync`（缺省返回 `null`），不可达用例跳过；访问外部存储的 Provider 要覆写它，证明故障返回 `SECURITY_UNAVAILABLE_001` 而不是空集合。再用测试宿主验证能力求解确实选中了它：

```csharp
using Contoso.Security.Files;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Security.Abstractions.Permissions;
using XiHan.Framework.Testing;
using Xunit;

namespace Contoso.Security.Files.Tests;

public sealed class FileSecurityFeatureTests
{
    [Fact]
    public async Task Provider_SupersedesTheInMemoryDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), $"grants-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """[{"kind":"role","subject":"editor","permission":"orders.write"}]""");

        await using var host = await TestHost.StartAsync(
            static b => b.UseStandardProfile().UseFeature<FileSecurityFeature>(),
            [new KeyValuePair<string, string?>("XiHan:Security:Files:Path", path)]);

        Assert.IsType<FileGrantStore>(host.Services.GetRequiredService<IPermissionGrantStore>());
    }
}
```

各子系统的套件基类与要覆写的成员见 [Conformance 包](/packages/conformance)。

### 让应用使用

应用的 `Program.cs`（骨架见[第一个应用](/getting-started/first-app)）只多一行 `UseFeature`：

```csharp
// 认证仍由 Standard 的内存默认实现提供，授权由文件 Provider 顶替
builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<FileSecurityFeature>());
```

```json
{
  "XiHan": {
    "Security": {
      "Files": { "Path": "grants.json", "HealthProbeIntervalSeconds": 15 }
    }
  }
}
```

启动日志的能力图谱（`Capability graph:`）里能看到 `security.authorization@1` 由 `xihan.security.files` 提供。再映射 `app.MapXiHanHealthDetails()`，`/health/details` 的 `contributions` 里多出条目 `security.files.grants`（探针 `/health/ready` 只给状态）；把 `grants.json` 改成不可读，下一次探测后条目变 Degraded，应用仍在服务。

## 详细用法

### 清单要点

清单字段的全集见[能力包与中间件](/extending/feature#清单字段)，Provider 要特别注意这几项：

| 字段 | 写法 | 原因 |
| --- | --- | --- |
| `Kind` / `Role` | `ManifestKind.Provider` / `ManifestRole.Provider` | `Role` 缺省就是 `Provider`；内置的内存实现写 `ManifestRole.Default`，只在没有任何非 default 候选时才被选中 |
| `Provides` | 能力 ID 加接口版本，取抽象包的常量 | 依赖按能力 ID 声明，不按包名；只提供真正实现了的能力，`Security.Database` 就只提供授权、不提供认证 |
| `Requires` | 用到的能力 | 缺失报 `KERNEL_CAPABILITY_001`，版本不匹配报 `KERNEL_CAPABILITY_003`，循环报 `KERNEL_CAPABILITY_002`；可选依赖写 `new CapabilityRequirement(id, version) { Optional = true }` |
| `Contributes.Pipeline` | 中间件类型全名与阶段 | 与 `AddMiddleware` 的阶段一致，供读清单的工具核对；启动日志打印的管道取自实际登记，不读它 |
| `Contributes.Config` | `XiHan:<领域>` 或其子节 | 写特性在本领域里读取的配置的最近公共节：只读自己子节写子节（如 `XiHan:Caching:Hybrid`），同时读领域公共选项写领域节（本例还读 `SecurityOptions`，所以写 `XiHan:Security`） |
| `Contributes.Health` | 条目名 `<领域>.<机制>.<对象>` | 声明的条目必须由同一个包以 `IHealthContributor` 实现，反之亦然 |
| `Bindings` | 绑定名与类型 | 外部资源的连接串经绑定取得，见下文 |

包名、清单 ID、错误码与健康项的命名规则见[能力包与中间件](/extending/feature#命名规则)。

### 能力怎么选中

内核按能力 ID 收集所有提供它、且接口版本匹配的节点，再按顺序选一个：

| 顺序 | 规则 | 没选出时 |
| --- | --- | --- |
| 代码指定 | `AppBuilder.UseProvider(capabilityId, manifestId)`，覆盖配置 | 指定的清单不存在或不提供该能力，报 `KERNEL_CAPABILITY_001` |
| 配置指定 | `XiHan:Providers:<能力 ID>` 写清单 ID | 同上 |
| 唯一的非 default 实现 | 候选里只有一个 `Role` 不是 `Default` 的节点 | 有两个以上时报 `KERNEL_CAPABILITY_004`（AmbiguousProvider），消息里列出候选，并提示用 `XiHan:Providers:<能力 ID>` 指定 |
| 唯一的 default 实现 | 没有任何非 default 候选时，在 default 里选唯一的一个 | 同上 |

```json
{
  "XiHan": {
    "Providers": { "security.authorization": "xihan.security.files" }
  }
}
```

声明的能力全部被别的 Provider 顶替的节点在图里标为 shadowed，不装配、不启动。一个包提供多个能力时（如 `Caching.InMemory` 同时提供本地与分布式缓存、`Messaging.Kafka` 同时提供队列、流与延迟投递），每个能力可能分别被选中或被顶替，所以 `Configure` 里每个能力各自用 `context.Node.IsSelectedFor(能力 ID)` 判断，只登记被选中的那部分。`IsRequestedFor(能力 ID)` 进一步区分这项选择是有人依赖或指定的，还是没人依赖时兜底选出的；特性只为被要求的能力承担跨能力的一致性约束。

### 消息目录、健康与 AOT

- **消息目录**：文案不写在代码里（RFC-0010《本地化》），错误只携带消息键常量与参数。Provider 用的是子系统已有的错误码时，注册子系统的目录（如 `SecurityMessages.Catalog`）；有自己的错误码时，定义 `<领域>Messages` 常量类，在包里放各区域的 `Localization/<区域>.json`（`en-US` 必须有，区域与框架各包一致），以 `<EmbeddedResource Include="Localization/*.json" LogicalName="Localization/%(Filename)%(Extension)" />` 嵌入，用 `MessageCatalog.FromEmbeddedResources(name, typeof(...))` 建目录并 `AddMessageCatalog`。配置错误与编程错误（如上面缺少 `Path`）抛 `FrameworkException`，消息用英文、不本地化（[全球化和本地化](/common/localization)）。
- **健康**：连接类 Provider（数据库、缓存、消息代理、对象存储）用 `PeriodicHealthContributor(name, probe, interval, clock, loggerFactory, description)`：`StartAsync` 先同步探一次（超时取间隔）再起循环，`Check` 只返回缓存的最近结果、不抛出；探针返回的失败结果原样作为条目错误，抛出或超时记 `KERNEL_UNAVAILABLE_005`，两种情况都报 Degraded，恢复后报 Ready，应用只从 Ready 压成 Degraded 而不退出。容量类实现（内存存储、队列）同步上报，达到容量即 Degraded。间隔的配置键按惯例叫 `HealthProbeIntervalSeconds`，缺省 15（[生命周期与健康](/startup/lifecycle)）。
- **资源绑定**：清单 `Bindings` 声明绑定名与类型，`Configure` 里用 `context.GetBinding(name)` / `FindBinding(name)` 读值，同一个 Provider 在 Compose 里读环境变量、在 Kubernetes 里读 Secret（[资源绑定](/configuration/bindings)）。
- **AOT**：框架的包缺省按 AOT 兼容写（`<IsAotCompatible>true</IsAotCompatible>`，序列化走源生成）。依赖的第三方库不兼容时设为 `false` 并在 README 写明（如 `Caching.Redis`）；必须用反射的入口标 `RequiresDynamicCode` / `RequiresUnreferencedCode`，把警告交给调用方。
- **批量优先**：契约里有批量方法的（如 `ICacheStore.SetManyAsync`、`IPermissionGrantStore.GetManyAsync`），Provider 要给出明确的逐项结果、空集合与重复项语义，能用后端原生批量接口时覆写成一次请求。
- **资源有界**：缓存、队列、注册表不能无界增长，容量、过期、清理与并发语义都要有测试；不加静默兜底与无限重试。

### 跟上抽象包的演进

Provider 要实现的接口一经发布就被各家实现锁住。RFC-0001《原语层》的「Provider 契约的演进」规定新能力与新条件怎么加，保证旧 Provider 不会在不知情时给出错误或放宽了的结果，Provider 这边要做两件事。

**接收查询时先核对修订号。** 交给 Provider 的查询各有一个修订号常量 `Revision`：`AuditQuery`、`EntityQuery<T>`、`CacheKeyQuery`、`TenantQuery`、`BlobQuery`、`TableListQuery`、`JobRunQuery`、`PermissionGrantQuery`、`WorkflowDefinitionQuery`、`WorkflowInstanceQuery`、`UserTaskQuery`、`KnowledgeSearch`。以后加了过滤项或排序键，常量就加 1；查询按这次实际用到的条件得出所需修订号。Provider 在入口把编译时取到的常量传给 `Validate`，查询用到了 Provider 编译之后才加的条件时返回 `KERNEL_VALIDATION_007`，不会静默忽略新条件：

```csharp
public async ValueTask<Result<AuditPage>> QueryAsync(AuditQuery query, CancellationToken cancellationToken)
{
    ArgumentNullException.ThrowIfNull(query);
    if (query.Validate(AuditQuery.Revision).Error is { } invalid)
    {
        return invalid;
    }

    // 按查询的过滤项读取…
}
```

仓储的 `ListAsync`、`CountAsync` 不返回 `Result`，写成 `query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure()`。应用遇到这个错误码时更新 Provider 包即可。远程 Provider 在请求里带上所需修订号，由插件按自己实现到的修订号核对。

**新能力看可选接口。** 抽象包不在已有的 Provider 接口上加成员，也不用带默认实现的接口成员补能力；新能力是单独的可选接口，如 `ICacheStoreInspector`、`IBlobMultipartStore`、`IPermissionGrantAdministration`、`ITenantAdministration`。能做就实现，调用方按类型判断（`is`）；不实现，调用方走降级路径或返回「不支持」。选项记录（如 `BlobPutOptions`）里 Provider 不认识的字段被忽略时只是增强没生效，不会放宽访问或丢数据。

## 进阶与大型项目

- **一个包多个能力**：按能力拆分判断（见[能力怎么选中](#能力怎么选中)），清单 `Provides` 列全；一致性套件按契约各继承一个基类，如 `Caching.Redis` 的测试项目同时继承缓存存储与限流存储两个套件。
- **命名实例**：同一能力在一个应用里要有几个实例（如对象存储的多个桶）时，主实例走能力求解，其余实例实现 `IShadowAwareFeature`：被顶替时内核改调 `ConfigureShadowed`，只登记与能力选择无关的服务，不注册能力契约、不贡献中间件、操作与权限码，也不启动。
- **节点角色**：后台消费、调度、长连接这类只该在部分节点上运行的工作，在清单 `NodeRoles` 里声明角色（如 `NodeRoles.Worker`），其余节点照常装配、不启动（[按节点角色启动的特性](/startup/features#按节点角色启动的特性)）。
- **多环境**：连接串一律经绑定，Compose、Kubernetes 与本地开发用同一份清单；不在代码里读环境变量名。
- **发布与稳定性**：公开类型标 `[ApiLevel]`，`Stable` 成员不得引用 `Preview` 类型（分析器 XH0006、XH0007，见 [Kernel.Analyzers](/packages/kernel-analyzers)）。新包从 `Preview` 起步，套件稳定通过后再提高级别。

### 远程 Provider

用其他语言实现 Provider 的做法是远程 Provider（RFC-0019《远程 Provider》）：宿主侧写一个 `<领域>.Remote` 适配器声明能力，插件只实现规范规定的操作集。[Caching.Remote](/packages/caching-remote) 加 Go 写的 `samples/CacheGoPlugin` 是现成的例子：适配器把 `cache-entries.*` 操作集（`cache-entries.get`、`cache-entries.set`、`cache-entries.try-add`、`cache-entries.remove` 等）接成 `ICacheStore`，整体通过 `CacheStoreConformance`，见[进程外插件](/plugins/out-of-process)。

## 扩展与二次开发

| 想做的事 | 做法 |
| --- | --- |
| 在应用里固定用某个 Provider | `AppBuilder.UseProvider(能力 ID, 清单 ID)`，或配置 `XiHan:Providers:<能力 ID>` |
| 让两个 Provider 共存、按场景分工 | 一个走能力求解，另一个实现 `IShadowAwareFeature` 以命名实例登记 |
| 在 Provider 外加一层（缓存、重试、计量） | 写一个同样提供该能力的 Provider，内部组合另一个实现；或在管道里加中间件（[能力包与中间件](/extending/feature)） |
| 给自己的抽象配套件 | 套件写成抽象基类，用工厂方法创建被测实现，故障场景用可覆写的 `CreateUnavailable…` 方法缺省跳过，照 [Conformance 包](/packages/conformance)的写法 |

## 常见问题

### Provider 装配了，解析出来的还是内存实现

三个检查点：清单 `Provides` 的能力 ID 与版本是否与抽象包的常量一致（`SecurityCapabilities.Authorization`、`SecurityCapabilities.Version`）；`Configure` 里是否只在 `IsSelectedFor` 为真时登记，且条件里的能力 ID 与清单一致；有没有在 `UseProvider` 或 `XiHan:Providers:<能力 ID>` 里把别的实现钉死。启动日志的 `Capability graph:` 会写出每个能力最终由哪个清单提供。

### 启动报 KERNEL_CAPABILITY_004

同一能力有两个以上非 default 的候选，例如同时引用了 `Caching.Redis` 与 `Caching.Hybrid` 又都提供分布式缓存。用 `XiHan:Providers:<能力 ID>` 或 `UseProvider` 指定一个。

### 应用报 KERNEL_VALIDATION_007

应用用的抽象包比 Provider 编译时引用的新，查询里用到了 Provider 不认识的条件。更新 Provider 包，或让 Provider 作者按新修订号实现后重发。

### 一致性套件里的不可达用例显示跳过

没有覆写 `CreateUnavailableStoreAsync`（或对应套件的同类方法）。进程内实现可以不覆写；访问外部服务的 Provider 必须覆写，返回指向不可达地址的实例。

## 延伸阅读

- 包参考：[Kernel](/packages/kernel)、[Conformance](/packages/conformance)、[Testing](/packages/testing)、[Caching.Remote](/packages/caching-remote)
- 相关章节：[能力图谱与 Provider](/startup/capabilities)、[特性与清单](/startup/features)、[生命周期与健康](/startup/lifecycle)、[全球化和本地化](/common/localization)、[一致性套件与门禁](/testing/conformance)、[资源绑定](/configuration/bindings)、[能力包与中间件](/extending/feature)
- 规范：RFC-0001《原语层》、RFC-0002《清单》、RFC-0010《本地化》、RFC-0019《远程 Provider》
- 外部：[.NET 本机 AOT 部署](https://learn.microsoft.com/zh-cn/dotnet/core/deploying/native-aot/)、[System.Text.Json 源生成](https://learn.microsoft.com/zh-cn/dotnet/standard/serialization/system-text-json/source-generation)
