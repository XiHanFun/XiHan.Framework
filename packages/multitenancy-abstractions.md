来源：https://framework.docs.xihanfun.com/packages/multitenancy-abstractions

# XiHan.Framework.MultiTenancy.Abstractions

多租户的抽象包：定义租户信息、租户存储、租户解析器、Tenant 阶段中间件与租户分片契约，能力 `multitenancy.context@1` 与 `multitenancy.sharding@1` 由多租户 Provider 提供。实现自己的租户存储或分片解析器时引用它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.MultiTenancy.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `multitenancy.context@1`、`multitenancy.sharding@1`（`MultiTenancyCapabilities`），本包不提供 |
| 特性入口 | — |
| 配置节 | `XiHan:MultiTenancy`（`MultiTenancyOptions`，由 Provider 读取） |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable；分片相关类型（`Sharding` 命名空间）与 `ITenantAdministration` 为 Preview |

## 概述

租户是调用上下文的一部分。`TenantResolutionMiddleware` 在 Tenant 阶段按注册顺序调用 `ITenantResolver`，取第一个结果（没有时用默认租户），校验文法，按选项核对 `ITenantStore`（存在且启用），然后写进安全上下文 `SecurityContext.Tenant`；容器里有 `ITenantShardResolver` 时再解析分片写进调用上下文。失败以结果返回，不抛异常。没有环境态的租户访问器，读租户用 `context.GetSecurity().Tenant`。

本包还带两个解析器（主体声明、Baggage）与从租户属性推出分片的缺省解析器 `TenantStoreShardResolver`，多租户 Provider 直接注册它们，只实现存储。持久化 Provider 经 `TenantShardBinding.Resolve` 读分片选连接，管道外的作用域经 `TenantShardScope` 显式绑定分片（ADR-0057）。

> 图：抽象包放契约、中间件与两个缺省解析器；Provider 只实现存储与管理，持久化 Provider 经 TenantShardBinding 读分片，一致性套件守住替换

隔离模型的取舍见[多租户](/concepts/multi-tenancy)，怎样启用与使用见[租户解析与隔离](/multi-tenancy/resolution)。

## 何时使用

- 写自己的租户存储（`ITenantStore`）或分片解析器（`ITenantShardResolver`）时引用本包，并用 `MultiTenancy.Conformance` 验证。
- 业务代码要读分片、在管道外绑定分片、校验租户 ID 时引用本包。
- 只是启用多租户时直接装 [MultiTenancy.InMemory](./multitenancy-inmemory) 或 [MultiTenancy.Database](./multitenancy-database)，它们会带上本包。

## 安装与启用

```bash
dotnet add package XiHan.Framework.MultiTenancy.Abstractions
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包没有特性入口，`Profiles.Standard` 与 `Profiles.Full` 已经引用它。

## 配置

`MultiTenancyOptions.FromConfiguration` 读取 `XiHan:MultiTenancy` 下的四个键：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `DefaultTenant` | `string` | 无 | 解析器都没给出值时使用，同样经过存储校验；空字符串表示清除，不合文法时启动抛出 `ArgumentException`。它让匿名与平台账号的调用也落进这个租户，只用于开发与单租户部署 |
| `RequireTenant` | `bool` | `false` | 没有租户的调用返回 `MULTITENANCY_VALIDATION_002` |
| `ValidateAgainstStore` | `bool` | `true` | 租户必须在存储中存在且启用；关闭后只校验文法 |
| `TenantClaim` | `string` | `tenant` | `ClaimTenantResolver` 读取的声明类型，不能为空 |

布尔值只接受 `true` / `false`，其他写法在启动时抛出 `ArgumentException`。

```json
{
  "XiHan": {
    "MultiTenancy": {
      "DefaultTenant": "acme",
      "RequireTenant": false,
      "ValidateAgainstStore": true,
      "TenantClaim": "tenant"
    }
  }
}
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `Tenants.TenantInfo` | 租户：`Id`、`DisplayName`、`IsEnabled`（缺省 `true`）、`Properties`（键区分大小写） |
| `Tenants.TenantIdentifier` | 租户 ID 文法 `^[a-z0-9][a-z0-9._-]{0,63}$`（只用小写、整串匹配，ADR-0196）：`IsValid`、`Validate`、`MaxLength`（64） |
| `Tenants.ITenantStore`、`TenantQuery`、`TenantPage` | 租户存储：`FindAsync` → `Result<Maybe<TenantInfo>>`、`ListAsync(TenantQuery)` → `Result<TenantPage>`（`PageSize` 1～1000、续页令牌、`EnabledOnly`）；ID 区分大小写，存储不可达返回 `MULTITENANCY_UNAVAILABLE_003` |
| `Resolution.ITenantResolver` | 从调用上下文解析租户 ID 候选：`ResolveAsync(context)` 返回 `Result<Maybe<string>>`，无值交给下一个解析器，失败即拒绝调用；取消看 `context.CancellationToken`，不另收令牌；格式、存在与启用由中间件核对 |
| `Resolution.ClaimTenantResolver` | 读已认证主体类型为 `TenantClaim` 的声明：多个值相同按一个算，值不同返回 `MULTITENANCY_VALIDATION_004`、不取其中任何一个；未认证主体跳过 |
| `Resolution.BaggageTenantResolver` | 读 Baggage `xihan.tenant`，由进程内建上下文的地方放进去；HTTP、gRPC、MCP 入站不收这个键（ADR-0121） |
| `Resolution.TenantResolutionMiddleware` | Tenant 阶段的中间件 |
| `MultiTenancyOptions` | 选项，见上表 |
| `Sharding.ITenantShardResolver` | 分片解析器：`ResolveAsync` → `Result<Maybe<TenantShard>>`、`Invalidate(tenantIds)`、`InvalidateAll()`（自己缓存的实现靠它们失效） |
| `Tenants.ITenantAdministration` | 可选的租户管理：`UpsertAsync(tenants)`（整份覆盖）、`RemoveAsync(tenantIds)`（不存在为 `MULTITENANCY_NOTFOUND_001`），逐项结果与入参同序，写入后失效目录缓存并通知分片解析器；内存与数据库实现都提供 |
| `Sharding.TenantShard` | 分片：`TenantId`、`ConnectionString`、`Provider`（转小写，可空）、`Properties` |
| `Sharding.TenantStoreShardResolver` | 从租户属性推出分片的缺省解析器，构造参数 `(ITenantStore, ILoggerFactory)`；自己不缓存，每次读租户存储，`Invalidate` / `InvalidateAll` 什么也不做（只校验入参）；`FromProperties(tenant)` 推出单个租户的分片 |
| `Sharding.TenantShardKeys` | 租户属性键 `ConnectionString`、`DatabaseProvider`、前缀 `Shard.`，绑定属性键 `tenant`、`provider` |
| `Sharding.TenantShardInvocationExtensions` | `FindTenantShard()` / `SetTenantShard(shard)`：调用上下文里的分片 |
| `Sharding.TenantShardBinding` | `Resolve(scopedServices, bindingName, bindingType, fallback)`：持久化 Provider 创建客户端时取分片连接绑定 |
| `Sharding.TenantShardScope` | 作用域服务，管道外显式绑定分片：`BindTenantAsync`、`Bind`、`Shard`、`IsConnected` |
| `MultiTenancyCapabilities` | 能力 ID 常量 `Context`、`Sharding` 与 `Version`（1） |
| `MultiTenancyErrors` / `MultiTenancyMessages` | 错误码与消息键常量，消息目录 `MultiTenancyMessages.Catalog` |

## 使用示例

自定义租户存储，例如从应用已有的组织服务读租户：

```csharp
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;

public sealed class FixedTenantStore : ITenantStore
{
    private readonly Dictionary<string, TenantInfo> _tenants = new(StringComparer.Ordinal)
    {
        ["acme"] = new TenantInfo { Id = "acme", DisplayName = "Acme Corp" },
        ["globex"] = new TenantInfo { Id = "globex", DisplayName = "Globex", IsEnabled = false },
    };

    public ValueTask<Result<Maybe<TenantInfo>>> FindAsync(string tenantId, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(_tenants.TryGetValue(tenantId, out var tenant) ? Maybe.Some(tenant) : Maybe.None<TenantInfo>()));

    // 租户很少：一页返回全部，令牌为空即读完。租户多的存储按 query.PageSize 分页，越界返回 MULTITENANCY_VALIDATION_003
    public ValueTask<Result<TenantPage>> ListAsync(TenantQuery query, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(new TenantPage
        {
            Items = [.. _tenants.Values.Where(t => !query.EnabledOnly || t.IsEnabled).OrderBy(static t => t.Id, StringComparer.Ordinal)],
        }));
}
```

多租户 Provider 以 `TryAddSingleton<ITenantStore>` 注册自己的存储，应用在装配前登记 `services.AddSingleton<ITenantStore, FixedTenantStore>()` 即可顶替；解析器、中间件与分片解析器沿用 Provider 注册的。

在处理器里读分片，例如按租户库决定是否执行某项迁移：

```csharp
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.Primitives;

public static class ShardInfo
{
    // 共库租户与无租户的调用没有分片
    public static string Describe(InvocationContext context)
        => context.FindTenantShard().TryGetValue(out var shard)
            ? $"{shard.TenantId} -> {shard.Provider ?? "default"}"
            : "shared";
}
```

管道外的作用域绑定分片的完整示例见[租户分片与分库](/multi-tenancy/sharding#管道外绑定分片)。

## 行为与限制

- 解析顺序就是 `ITenantResolver` 的注册顺序。Provider 先注册 `ClaimTenantResolver` 再注册 `BaggageTenantResolver`，已认证主体所属的租户优先于调用方自报的租户；主体没有租户声明时 Baggage 生效，中间件只核对文法与存储，不判断主体是否属于该租户。
- 默认租户同样经过文法与存储校验；关闭存储核对后安全上下文里没有显示名。
- 分片解析失败（租户存储不可达）返回 `MULTITENANCY_UNAVAILABLE_002`，调用失败，不降级为共库。
- `TenantStoreShardResolver` 不缓存：每次解析读租户存储，从属性推出分片的开销是一次字典遍历。缓存与失效只在租户存储一处（数据库租户存储走 `ICache`，写入时所有实例一起失效），租户迁库、改连接串、删除经租户管理写入后，下一次解析就用上新结果（ADR-0229）。自己实现的解析器仍可以缓存，要多实例一致就把缓存放进 `ICache`。
- Baggage 里的租户只来自进程内建上下文的地方（消息派发、作业、工作流、命令行宿主）；HTTP、gRPC、MCP 的网络入站不收这个键（ADR-0121），这些调用方的租户只来自认证。CloudEvents 入站的 `xihantenant` 经消息派发进来，由宿主给端点加的权限把关。当前租户经 `context.GetSecurity().Tenant` 读取，没有环境态访问器。
- 分库的表结构由应用管理；租户属性 `ConnectionString` 有值即分库，`Shard.<key>` 透传。
- `TenantShardScope` 必须在作用域首次创建持久化客户端之前绑定；之后再绑定或改绑另一分片抛出 `InvalidOperationException`，同一分片重复绑定无副作用。`BindTenantAsync` 不看租户是否启用、不受应用状态影响；没有分片解析器时成功且不绑定。

## 扩展点

| 扩展点 | 怎样接入 | 验证 |
| --- | --- | --- |
| `ITenantStore` | 实现查找与分页列出，存储故障返回 `MULTITENANCY_UNAVAILABLE_003`；在装配多租户 Provider 之前按单例注册，Provider 的 `TryAdd` 随之跳过自己的存储 | `TenantStoreConformance` |
| `ITenantAdministration` | 需要运行时增删时实现：批量、逐项结果与入参同序，写入后让目录缓存与分片解析器失效；作用域或单例注册，同样在装配之前 | `TenantAdministrationConformance` |
| `ITenantResolver` | 在自己特性的 `Configure` 里 `AddSingleton<ITenantResolver, 你的解析器>()`，排在两个内置解析器之后；网络入站的租户要与认证主体核对 | 应用自己的测试 |
| `ITenantShardResolver` | 实现解析与失效；存储不可达返回失败，不返回无值；在装配之前按单例注册 | `TenantShardResolverConformance` |

一致性套件在 `XiHan.Framework.MultiTenancy.Conformance` 包里，继承套件类、实现它的抽象方法（`CreateStoreAsync`、`CreateResolverAsync`，租户管理套件是 `StartAsync` 与 `AdministerAsync`）即可执行全部用例，见[一致性套件](./conformance#multitenancy)与[写一个 Provider](/extending/provider)。写法示例见[租户解析与隔离](/multi-tenancy/resolution#自定义解析器)与[租户分片与分库](/multi-tenancy/sharding#扩展与二次开发)。

## 错误码

常量在 `MultiTenancyErrors`：

| 错误码 | 含义 | HTTP |
| --- | --- | --- |
| `MULTITENANCY_VALIDATION_001` | 租户 ID 不合法 | 400 |
| `MULTITENANCY_VALIDATION_002` | 调用必须带租户但没有解析到 | 400 |
| `MULTITENANCY_VALIDATION_003` | 租户列表查询不合法：每页条数越界或续页令牌无效 | 400 |
| `MULTITENANCY_VALIDATION_004` | 已认证主体带多个值不同的租户声明（ADR-0218） | 400 |
| `MULTITENANCY_NOTFOUND_001` | 租户不存在；`ITenantAdministration.RemoveAsync` 删除不存在的租户也逐项返回它 | 404 |
| `MULTITENANCY_DENIED_001` | 租户已禁用 | 403 |
| `MULTITENANCY_CONFLICT_001` | 租户管理新建的租户 ID 属于已删除的租户（墓碑），不能再新建（ADR-0225） | 409 |
| `MULTITENANCY_UNAVAILABLE_001` | 内存租户存储容量已满：`ITenantAdministration.UpsertAsync` 新增的那一项与健康项 `multitenancy.inmemory.capacity` | 503 |
| `MULTITENANCY_UNAVAILABLE_002` | 租户分片无法解析（租户存储不可达），`reason` 是存储的错误码，存储的错误作为内部错误保留（ADR-0115） | 503 |
| `MULTITENANCY_UNAVAILABLE_003` | 租户存储不可达（连接、超时、事务失败），不当作租户不存在 | 503 |

HTTP 一列是该码成为调用结果时的状态，按错误码的种类段映射，与其他子系统一致，见[结果与错误处理](/web/errors)。多租户实体在没有租户的调用里新增时返回的 `PERSISTENCE_VALIDATION_001` 属于持久化，见 [Persistence.Abstractions](/packages/persistence-abstractions#错误码)。

消息键（`multitenancy.tenant.*`、`multitenancy.store.*`、`multitenancy.shard.unavailable`）在本包的 `Localization/<区域>.json` 里有 10 种区域的文案，Provider 装配时注册 `MultiTenancyMessages.Catalog`。

## 相关

- [多租户](/concepts/multi-tenancy)：隔离模型与取舍
- [租户解析与隔离](/multi-tenancy/resolution)、[租户分片与分库](/multi-tenancy/sharding)、[数据库租户目录](/multi-tenancy/database)
- [MultiTenancy.InMemory](./multitenancy-inmemory)
- [MultiTenancy.Database](./multitenancy-database)
- [Conformance](./conformance)
- 规范：RFC-0007《多租户》；ADR-0018、ADR-0057、ADR-0229
