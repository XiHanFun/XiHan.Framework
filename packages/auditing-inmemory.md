来源：https://framework.docs.xihanfun.com/packages/auditing-inmemory

# XiHan.Framework.Auditing.InMemory

审计的默认实现：一个有界环形缓冲同时充当接收器与查询端，每条事件还可以写一行日志。这页讲它怎样保留与淘汰事件、续页令牌为什么在淘汰后仍然有效，以及什么时候该换成数据库实现。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Auditing.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `auditing.trail@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryAuditingFeature`（清单 `xihan.auditing.inmemory`） |
| 配置节 | `XiHan:Auditing`（中间件选项）、`XiHan:Auditing:InMemory` |
| 依赖 | `XiHan.Framework.Auditing.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概述

`InMemoryAuditTrail` 同时实现 `IAuditSink` 与 `IAuditTrail`：

- **写入**：在锁内把事件追加到一个先进先出的队列，并分配一个递增的序号；队列已有 `Capacity` 条时先丢掉最旧的一条。写入不等待任何外部资源，也不抛出。
- **查询**：在锁内从旧到新遍历队列，跳过序号不大于续页令牌的记录，按 `AuditQuery.Matches` 过滤，凑满一页且后面还有匹配的记录时，把本页最后一条的序号作为续页令牌。
- **日志**：`LogEvents` 开启时，每条事件以 Information 级写一行日志。

> 图：内存实现以递增序号作续页令牌：满了淘汰最旧的，序号不回退，已发出的令牌仍指向正确的位置

序号只增不减，所以最旧的记录被淘汰后，已经发出的续页令牌仍然指向正确的位置：下一页从令牌之后的序号继续，不会重复返回，也不会跳过还在缓冲里的记录。翻页期间被淘汰的记录不会再出现。

特性被能力图谱选中时，把同一个 `InMemoryAuditTrail` 单例绑定为 `IAuditSink` 与 `IAuditTrail`，再调用 `AddAuditing()` 挂上审计中间件。应用装配了显式 Provider（如 [Auditing.Database](/packages/auditing-database)）时，本包不被选中，只注册 `InMemoryAuditTrail` 自身，既不绑定接收器也不挂中间件。

## 何时使用

| | 内存实现 | 数据库实现 |
| --- | --- | --- |
| 外部依赖 | 无 | 关系型持久化 Provider |
| 重启后 | 丢失 | 保留 |
| 多实例 | 各自一份，互不可见 | 共享同一张表 |
| 写入 | 锁内入队，立即可查 | 进队列，按批或按周期落库，落库后可查 |
| 容量满了 | 丢最旧的 | 丢新到的并告警 |

适合开发环境、集成测试、只需近期留痕的单实例服务，以及把审计当成「带结构的操作日志」、由日志平台长期保存的场景（开着 `LogEvents`，日志采集负责持久化）。要按租户、主体、时间长期查询，或多实例共享时，用 [Auditing.Database](/packages/auditing-database)。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Auditing.InMemory
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Full` 已包含本包；用其他组合时：

```csharp
using XiHan.Framework.Auditing.InMemory;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<InMemoryAuditingFeature>());
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Auditing:InMemory:Capacity` | int，大于 0 | 10000 | 保留的事件数上限，满了丢最旧的 |
| `XiHan:Auditing:InMemory:LogEvents` | bool | `true` | 每条事件以 Information 级写一行日志 |

中间件的 `Selection`、`IncludeSuccesses` 与 `Exclude` 在 `XiHan:Auditing`，见 [Auditing.Abstractions](/packages/auditing-abstractions#配置)。

```json
{
  "XiHan": {
    "Auditing": {
      "Selection": "Protected",
      "IncludeSuccesses": true,
      "InMemory": { "Capacity": 10000, "LogEvents": true }
    }
  }
}
```

`Capacity` 不是正整数、`LogEvents` 不是 `true` / `false` 时，`InMemoryAuditingOptions.FromConfiguration` 抛出 `ArgumentException`，应用在装配阶段失败。在代码里构造 `InMemoryAuditingOptions { Capacity = 0 }` 抛出 `ArgumentOutOfRangeException`。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryAuditingFeature` | 能力包入口 |
| `InMemoryAuditTrail` | 接收器与查询端；`Capacity` 是容量，`Count` 是当前保留的事件数；构造参数 `(InMemoryAuditingOptions, ILoggerFactory)`，测试里可以直接 `new` |
| `InMemoryAuditingOptions` | `Capacity`、`LogEvents`；`ConfigurationSection` 为 `XiHan:Auditing:InMemory`；`FromConfiguration(IConfiguration)` |

## 使用示例

在测试里用 `XiHan.Framework.Testing` 的 `TestHost` 写入并读回：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Auditing.Abstractions.Pipeline;
using XiHan.Framework.Auditing.Abstractions.Trail;
using XiHan.Framework.Auditing.InMemory;
using XiHan.Framework.Testing;
using Xunit;

namespace MyApp.Tests;

public sealed class AuditTrailTests
{
    [Fact]
    public async Task ExplicitAction_IsRecorded()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryAuditingFeature>());

        // 非操作调用没有动作就不记录；显式声明后一定记录
        await host.InvokeAsync(static context =>
        {
            context.SetAuditAction("reports.rebuild");
            return ValueTask.CompletedTask;
        });

        var trail = host.Services.GetRequiredService<IAuditTrail>();
        var page = (await trail.QueryAsync(new AuditQuery { Action = "reports.rebuild" }, CancellationToken.None)).ValueOrThrow();
        Assert.Single(page.Items);
    }
}
```

写入后立即可查，测试里不需要等待。`IAuditTrail` 是单例，可以在任何地方解析，不需要活动的工作单元。

`LogEvents` 开启时，一条因缺少权限被拒绝的调用在控制台是这样的（失败时 `Outcome` 位置是错误码，这里是缺少权限码的 `SECURITY_DENIED_004`）：

```text
info: XiHan.Framework.Auditing.InMemory.InMemoryAuditTrail[0]
      Audit orders.cancel SECURITY_DENIED_004 by alice in tenant acme on (null) (0af7651916cd43dd8448eb211c80319c).
```

## 行为与限制

- 有界：最多保留 `Capacity` 条；写入与查询共用一把锁，写入是常数时间，查询从旧到新遍历整个缓冲。
- 续页令牌是十进制序号；不能解析或为负数时返回 `AUDITING_VALIDATION_001`，页大小越界、起止颠倒同样返回该错误码。
- `LogEvents` 的日志模板是 `Audit {Action} {Outcome} by {PrincipalId} in tenant {TenantId} on {Resource} ({TraceId}).`，类别是 `XiHan.Framework.Auditing.InMemory.InMemoryAuditTrail`；成功时 `Outcome` 为 `success`，失败时为错误码；日志里没有细节。
- 单进程、重启即失，多实例之间不共享。
- 记录不按租户分区，查询要显式传 `Tenant = AuditTenantFilter.Of(…)`；只要平台级事件用 `AuditTenantFilter.Global`。

## 进阶与大型项目

- **容量按内存估算**：每条事件连同细节都留在托管堆上，细节越多占得越多。`Capacity` 是条数上限，不是字节上限；细节里放大对象时把容量调小。
- **查询会短暂挡住写入**：查询在锁内遍历整个缓冲，容量调到几十万条时，一次带过滤的查询会让同一时刻的写入等待。内存实现的定位是近期留痕，大容量、频繁查询的场景用数据库实现。
- **长期保存交给日志平台**：生产上仍用内存实现时，保持 `LogEvents` 开启，让日志采集（经 [OpenTelemetry 导出](/packages/observability-opentelemetry)或文件采集）负责持久化；按类别 `XiHan.Framework.Auditing.InMemory.InMemoryAuditTrail` 单独路由到审计索引，保留期与普通日志分开。
- **关闭日志**：已经装配了数据库实现、或日志量太大时，`LogEvents = false` 只关日志，不影响缓冲。

## 扩展与二次开发

内存实现没有扩展点。要换存储，写一个提供 `auditing.trail@1` 的 Provider，步骤见 [Auditing.Abstractions](/packages/auditing-abstractions#扩展与二次开发)；`InMemoryAuditTrail` 本身可以直接 `new` 出来充当一致性套件的参照实现，或在单元测试里替代真实存储。

## 常见问题

### 重启后审计没了

这是内存实现的设计：数据只在当前进程里。要留存就装配 [Auditing.Database](/packages/auditing-database)，或者保持 `LogEvents` 开启，让日志平台保存。

### 多个实例查到的审计不一样

每个实例各有一份缓冲，查询只看本实例。多实例部署时用数据库实现，所有实例写同一张表。

### 翻页时为什么少了几条

两次翻页之间写入很多事件、把还没读到的记录挤出缓冲，这些记录就不在了。续页令牌本身不会失效，也不会重复返回；需要完整导出时把 `Capacity` 调大，或改用数据库实现。

## 相关

- [审计](/common/auditing)
- [Auditing.Abstractions](/packages/auditing-abstractions)
- [Auditing.Database](/packages/auditing-database)
- [Profiles.Full](/packages/profiles-full)
- 规范：RFC-0015《审计》
