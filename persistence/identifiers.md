来源：https://framework.docs.xihanfun.com/persistence/identifiers

# 标识生成

这一页讲实体主键怎样在应用侧生成：标识生成端口 `IIdGenerator<TKey>`、每个 Provider 缺省注册的 UUID v7 生成器，以及可选的雪花 `long` 标识（位布局、机器位分配、时钟回拨、错误码与解析）。读完它，你能为实体选对标识类型，在多实例部署里安全地启用雪花标识，并知道前端该怎样处理 64 位整数。前置知识是[领域模型](/persistence/domain)与[仓储读写](/persistence/repositories)。

## 概念

依赖数据库自增主键有三个麻烦：新增前拿不到标识，领域事件与批量写入都要等数据库往返；分库分表后自增也做不到全局唯一；换数据库时自增的语法与行为各不相同。框架把标识生成放到应用侧：实体在构造时拿到 `Id`，再交给仓储新增。

- 缺省是 UUID v7：按时间有序、不需要任何协调，每个持久化 Provider 都已注册。
- 需要 64 位整数主键时装配雪花标识：机器位由配置固定或由分布式锁租约分配，每一步都选择拒绝生成而不是冒重复的风险。

`IIdGenerator<TKey>` 只有一个方法 `NewId()`：

| 生成器 | 标识类型 | 怎样得到 | 说明 |
| --- | --- | --- | --- |
| `GuidV7IdGenerator` | `Guid` | 每个持久化 Provider 都注册为 `IIdGenerator<Guid>` | UUID 版本 7（RFC 9562）：前 48 位是毫秒时间戳，按时间有序；不需要任何协调 |
| `SnowflakeIdGenerator` | `long` | 应用显式装配 `SnowflakeIdFeature` 后注册为 `IIdGenerator<long>` | 41 位毫秒时间戳 + 10 位机器位 + 12 位序列；需要独占的机器位 |

Provider 与 `SnowflakeIdFeature` 都用 `TryAddSingleton` 注册生成器，应用在 `AddXiHan()` 之前自己注册的 `IIdGenerator<TKey>` 优先。

### 选 Guid 还是 long

缺省用 `Guid`：任何 Provider 都已注册，实例之间不需要协调，前端按字符串处理也没有精度问题。需要 64 位整数主键时用雪花标识，例如表的主键已经是 `bigint`、索引体积敏感，或与其他系统约定了整数标识。

| | `GuidV7IdGenerator` | `SnowflakeIdGenerator` |
| --- | --- | --- |
| 长度 | 128 位 | 64 位 |
| 顺序 | 按毫秒时间有序，同一毫秒内由随机位决定 | 按毫秒时间有序，同一毫秒内按序列递增 |
| 依赖 | 只需 `TimeProvider` | 固定机器位，或一个 `caching.distributed` Provider 提供的 `IDistributedLock` |
| 单实例数量限制 | 没有每毫秒的数量限制 | 每毫秒最多 4096 个，用尽等下一毫秒 |
| 失败 | 不涉及机器位与时钟回拨 | 时钟回拨超过容忍阈值或没有机器位时抛出异常 |
| JSON 与前端 | 字符串 | number，超过 2^53 后在 JavaScript 里丢精度 |
| 稳定性 | Stable | Preview |

两者都按时间有序：新行总落在 B 树索引的末尾，不像随机 UUID 那样把插入打散到整棵树上。

> 图：雪花标识是一个非负的 64 位整数：高位是时间，所以按生成时间有序；机器位保证多实例之间不重复

## 快速开始

### 用 Guid

不用额外装配：任何持久化 Provider 都已注册 `IIdGenerator<Guid>`。[持久化与 Provider 的最小示例](/persistence/overview#最小示例)里的 `CreateOrder` 注入它，在创建实体时分配标识：

```csharp
// 标识在应用侧生成，领域事件里就能带上它
var order = new Order { Id = ids.NewId(), Name = request.Name, Amount = request.Amount };
order.Place(clock.GetUtcNow());
```

每次下单的响应里 `id` 是一个按时间递增的 UUID，领域事件 `OrderPlaced` 在写入前就带着它。

### 用雪花 long

以 `long` 作主键的实体：

```csharp
using System.ComponentModel.DataAnnotations;
using XiHan.Framework.Domain.Entities;

namespace SimpleApp.Billing;

public sealed class Invoice : IEntity<long>, IHasCreationTime
{
    public long Id { get; init; }

    [StringLength(64)]
    public string Number { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
```

注入 `IIdGenerator<long>` 分配标识：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Billing;

public sealed record IssueInvoiceRequest(string Number);

// 雪花标识在 JSON 里是 number；前端按大整数处理，见下文「前端精度」
public sealed record InvoiceResponse(long Id, string Number);

[Operation("invoices.create", Permission = "orders.write")]
public sealed class IssueInvoice(IRepository<Invoice, long> invoices, IIdGenerator<long> ids) : IOperation<IssueInvoiceRequest, InvoiceResponse>
{
    public async ValueTask<Result<InvoiceResponse>> HandleAsync(IssueInvoiceRequest request, InvocationContext context)
    {
        // 没有机器位或时钟回拨超过阈值时 NewId 抛出，由雪花特性的中间件转为 503
        var invoice = new Invoice { Id = ids.NewId(), Number = request.Number };
        var added = await invoices.AddAsync(invoice, context.CancellationToken);
        return added.IsFailure ? added.Error! : new InvoiceResponse(invoice.Id, invoice.Number);
    }
}
```

Profile 不装配雪花标识，应用显式选用。决定机器位的来源，再 `UseFeature<SnowflakeIdFeature>()`：

::: code-group

```csharp [Program.cs：Redis 租约分配]
using XiHan.Framework.Caching.Redis;
using XiHan.Framework.Persistence.Abstractions.Identifiers;

builder.AddXiHan(x => x
    .UseStandardProfile()
    // Redis 锁跨实例协调机器位；它先于雪花特性启动、后于它停止，与这里的先后无关
    .UseFeature<RedisCachingFeature>()
    .UseFeature<SnowflakeIdFeature>());
```

```json [appsettings.json：Redis 连接]
{
  "XiHan": {
    "Bindings": {
      "cache": "localhost:6379"
    }
  }
}
```

```json [appsettings.json：固定机器位]
{
  "XiHan": {
    "Persistence": {
      "Snowflake": {
        "WorkerId": 7
      }
    }
  }
}
```

:::

- 雪花特性的清单声明可选依赖 `caching.distributed@1`：装配了缓存 Provider 时，能力图谱把它排在雪花特性之前，先启动、后停止，租约在锁存储可用时取得、停止时先释放，与两者 `UseFeature` 的先后无关。
- 固定机器位时不需要缓存 Provider，只配置 `WorkerId`。没有装配任何 `caching.distributed` Provider 时，可选依赖缺失，雪花特性的状态是 Degraded（应用从 Ready 压成 Degraded，探针不受影响），生成照常。
- EF Core 按约定把整数主键当作数据库生成的值，应用自己生成整数标识时在模型里配 `ValueGeneratedNever()`：

  ```csharp
  using Microsoft.EntityFrameworkCore;

  public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options)
  {
      protected override void OnModelCreating(ModelBuilder modelBuilder)
      {
          modelBuilder.Entity<Invoice>(static e => e.Property(static i => i.Id).ValueGeneratedNever());
      }
  }
  ```

  SqlSugar 约定把 `Id` 设为主键、是否自增沿用实体自己的声明，不需要额外配置。

::: danger 多实例部署不能用进程内的锁分配机器位
`Profiles.Standard` 里的 `InMemoryCachingFeature` 也提供 `caching.distributed`，但它的锁只在一个进程内有效。只装配它时，每个实例都会租到机器位 0，不同实例生成的标识会重复。多实例部署时装配跨进程的缓存 Provider（如 `Caching.Redis`），或为每个实例配置互不相同的 `WorkerId`（如 Kubernetes StatefulSet 的序号）。
:::

## 详细用法

### 位布局

| 位 | 含义 | 范围 |
| --- | --- | --- |
| 63 | 符号位，恒为 0 | — |
| 62–22（41 位） | 自 epoch 起的毫秒数 | 约 69.7 年 |
| 21–12（10 位） | 机器位 | 0–1023 |
| 11–0（12 位） | 同一毫秒内的序列 | 0–4095 |

`SnowflakeId` 是只读的值类型（`Value`、`Timestamp`、`WorkerId`、`Sequence`），只能经 `SnowflakeId.Parse(value, epoch)` 从值分解得到，值与时刻、节点、序号总是一致。位宽与上限是它上面的常量：`TimestampBits`、`WorkerIdBits`、`SequenceBits`、`MaxWorkerId`、`MaxSequence`、`MaxTimestamp`、`WorkerIdShift`、`TimestampShift`。缺省 epoch 是 `2026-01-01T00:00:00Z`，41 位毫秒可用到 2095 年前后；用尽时 `NewId()` 抛出 `InvalidOperationException`。

### 配置

配置节 `XiHan:Persistence:Snowflake`：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Epoch` | ISO 8601 时间 | `2026-01-01T00:00:00Z` | 时间戳起点；同一套数据一经写入不得再改。当前时钟早于它是配置错误，构造生成器时抛出 `ArgumentException` |
| `WorkerId` | `int` | 无（租约分配） | 固定机器位，0–1023 |
| `ClockDriftToleranceMilliseconds` | `int` | 100 | 时钟回拨的容忍阈值，不能为负 |
| `LeaseTimeToLiveSeconds` | `int` | 30 | 机器位租约的存活时间，至少 1；续约间隔是它的三分之一 |

缺省的键沿用缺省值，非法值在启动时抛出 `ArgumentException`。代码里对应 `SnowflakeOptions` 的 `Epoch`、`WorkerId`、`ClockDriftTolerance`、`LeaseTimeToLive`，见 [Persistence.Abstractions](/packages/persistence-abstractions#配置)。

### 机器位分配

雪花标识的唯一性完全依赖机器位独占，分配的每一步都选择拒绝生成而不是冒重复的风险。

> 图：每个实例从 0 起逐个尝试锁资源，拿到的第一个空位就是它的机器位；租约自动续期，失锁即重新分配，期间拒绝生成

- 固定机器位（`FixedWorkerIdSource`）：取配置的 `WorkerId`，不登记健康项。
- 租约分配：启动时从 0 起逐个尝试锁资源 `persistence:snowflake:worker:<n>`，取第一个空位；1024 个都被占用时启动失败。租约是一把自动续期的锁（`LockOptions.RenewInterval` 为存活时间的三分之一，缺省 10 秒），句柄经 `LockHandle.TryExtendAsync` 原子续约，锁条目一直在、别的实例拿不到这个机器位（ADR-0215、ADR-0369）。
- 续约时空位被别的实例拿走、锁存储不可达，或到了本地到期还没续上，句柄都触发失锁通知 `Lost`，随即重新分配，新机器位可能与之前的不同；分不到时隔一个续约间隔再试。
- 本地按句柄的 `ExpiresAt`（最近一次成功获取或续约发出请求之前的时刻加存活时间）判定租约有效，不晚于存储侧到期；失锁或到期还没续上，生成器就没有机器位，`NewId()` 抛出 `PERSISTENCE_UNAVAILABLE_005`。
- 应用停止时释放租约。
- 租约状态以健康项 `persistence.snowflake.worker` 上报：持有为 Ready，没有为 Degraded。

容器里没有 `IDistributedLock`、又没有配置 `WorkerId` 时，启动以 `PERSISTENCE_UNAVAILABLE_005` 中断，异常消息提示配置 `WorkerId` 或装配 `caching.distributed` 的 Provider。框架不做随机机器位。分布式锁本身见[分布式锁与幂等](/caching/locks)。

### 序列与时钟回拨

生成器线程安全，内部用一把锁保护上一个时间戳与序列：

- 同一毫秒内序列从 0 递增到 4095；用尽时等待下一毫秒。
- 时钟回拨不超过 `ClockDriftToleranceMilliseconds`（缺省 100 毫秒）时，在锁内等待时钟追上上一个时间戳再生成；其余线程排队。
- 回拨超过阈值（或等待期间再次回拨超过阈值）时抛出 `PERSISTENCE_UNAVAILABLE_004`，不发出可能重复的标识；时钟追上之后自动恢复。

缺省 100 毫秒的依据是 NTP 对小偏差做渐变调整，只有步进校正才让时钟倒走，通常超过 128 毫秒；100 毫秒以内的回拨视为抖动。

### 失败与错误码

`NewId()` 返回 `long`，没有 `Result` 可走，失败以携带错误码的 `FrameworkException` 抛出：

| 错误码 | 原因 | 消息键 |
| --- | --- | --- |
| `PERSISTENCE_UNAVAILABLE_004` | 时钟回拨超过阈值 | `persistence.snowflake.clock_moved_backwards` |
| `PERSISTENCE_UNAVAILABLE_005` | 没有机器位 | `persistence.snowflake.worker_unavailable` |

调用里抛出时，`SnowflakeIdFeature` 登记在 Resilience 阶段末尾的中间件把这两个错误码转成同码的 UNAVAILABLE 结果：HTTP 上是 503，gRPC 是 `Unavailable`，调用方可以重试。

- 中间件在幂等与工作单元之外：异常经过内层时，工作单元已回滚，幂等标记已清除，带同一幂等键重试会重新执行。
- 截止时间与熔断在它外层，照常计数。
- 别的异常不受影响，仍由 Observe 阶段转成 `KERNEL_UNEXPECTED_001`。
- 管道之外（后台任务直接调用生成器）仍是异常，调用方自己处理。

恢复方式：时钟回拨在时钟追上上一个时间戳后自动恢复；启动时没有机器位（未配置 `WorkerId` 且没有分布式锁，或 1024 个机器位都被占用）要修正装配后重启；生成时租约尚未取得或已丢失，由重新分配的循环在失锁后重新分配。

### 解析标识

排障时把标识还原成生成时刻、机器位与序列。进程内用生成器自己的 epoch，离线用配置里的 epoch：

```csharp
using XiHan.Framework.Persistence.Abstractions.Identifiers;

// 生成器按自己的 epoch 解析
var parsed = generator.Parse(id);
Console.WriteLine($"{parsed.Timestamp:O} worker={parsed.WorkerId} sequence={parsed.Sequence}");

// 没有生成器实例时显式给出 epoch，必须与生成时一致
var offline = SnowflakeId.Parse(id, SnowflakeOptions.DefaultEpoch);
```

`generator` 是注入的 `SnowflakeIdGenerator`，`id` 是一个已有的雪花标识；负数不是雪花标识，`Parse` 抛出 `ArgumentOutOfRangeException`。`SnowflakeId.Compose(timestamp, workerId, sequence)` 按同一布局拼出标识，任一段越界抛出 `ArgumentOutOfRangeException`。

### 前端精度

标识在 JSON 里保持 number，框架不加字符串转换器。超过 2^53（约 9.007 × 10^15，即 JavaScript 的 [`Number.MAX_SAFE_INTEGER`](https://developer.mozilla.org/zh-CN/docs/Web/JavaScript/Reference/Global_Objects/Number/MAX_SAFE_INTEGER)）的整数在 `number` 里会丢精度，而雪花标识从 epoch 之后约 25 天起就全部超过 2^53：缺省 epoch 下，现在生成的每一个标识都超过。

::: warning 前端必须按大整数处理雪花标识
前端用能保留大整数的方式解析响应（`JSON.parse` 的 reviver 配合 [`BigInt`](https://developer.mozilla.org/zh-CN/docs/Web/JavaScript/Reference/Global_Objects/BigInt)，或按字符串读取原文），以字符串或 `BigInt` 保存与回传，不能用 `Number()` 换算。
:::

## 进阶与大型项目

- **机器位规划**：1024 个机器位是全部实例共享的。容器平台上实例数会弹性变化时用租约分配；实例数固定、又不想依赖 Redis 时用 StatefulSet 序号之类的稳定编号配 `WorkerId`。同一套数据的所有写入方（含离线导入工具）都要在同一个机器位空间里，或者改用 `Guid`。
- **Epoch 一经写入不改**：改了 epoch，已写入的标识解析出的时间就错了，新标识还可能与旧标识重叠。要换 epoch 只能换一套表。
- **时钟**：生产节点开启 NTP 并让它以渐变方式校时；虚拟机暂停恢复、手工改时间都会触发回拨。回拨超过阈值时生成器宁可拒绝，监控 503 与 `PERSISTENCE_UNAVAILABLE_004` 比事后排查重复主键容易得多。
- **吞吐**：单实例每毫秒 4096 个，一般够用；批量导入时生成器在锁内排队，不必自己做缓存或预取。
- **健康与告警**：租约分配时盯住健康项 `persistence.snowflake.worker`：Degraded 说明这个实例当前没有机器位，所有新增都会失败。
- **跨系统**：对外暴露的标识若会被 JavaScript 消费，接口层就按字符串约定；内部系统之间用 64 位整数没有问题。

## 扩展与二次开发

- **自己的生成器**：实现 `IIdGenerator<TKey>` 并在 `AddXiHan()` 之前注册（Provider 用 `TryAddSingleton`，先注册的优先）。应通过一致性套件 `IdGeneratorConformance<TKey>`（`TKey : IComparable<TKey>`）：顺序生成 10000 个与 8 线程各 2000 个并发生成不重复、时钟前进后生成的标识更大。框架的两个生成器都通过同一套用例：

  ```csharp
  using XiHan.Framework.Persistence.Abstractions.Identifiers;
  using XiHan.Framework.Persistence.Conformance;

  namespace SimpleApp.Tests;

  public sealed class SnowflakeConformanceTests : IdGeneratorConformance<long>
  {
      // 套件注入自己的时钟，用来验证时钟前进后标识更大
      protected override IIdGenerator<long> CreateGenerator(TimeProvider clock) =>
          new SnowflakeIdGenerator(new SnowflakeOptions(), new FixedWorkerIdSource(3), clock);
  }
  ```

  一致性套件的引用方式见[一致性套件与门禁](/testing/conformance)。
- **自己的机器位来源**：实现 `IWorkerIdSource`（`Current` 返回 `Maybe<int>`，没有机器位时为空），不装配 `SnowflakeIdFeature`、直接构造生成器并注册成 `IIdGenerator<long>`。这样就没有把错误转成 503 的中间件，也没有健康项，调用里抛出的 `FrameworkException` 成为 `KERNEL_UNEXPECTED_001`：

  ```csharp
  // 不装配 SnowflakeIdFeature、自己构造：机器位来源由应用决定
  IIdGenerator<long> generator = new SnowflakeIdGenerator(new SnowflakeOptions { WorkerId = 7 }, new FixedWorkerIdSource(7), TimeProvider.System);
  ```

## 常见问题

### 确实要用数据库自增的表怎么办

SqlSugar 上在实体标 `[SugarColumn(IsIdentity = true)]`，EF Core 上保持整数主键的缺省约定，并且不要在新增前读 `Id`。这类实体在写入前没有标识，领域事件里也就带不上它。

### 单实例部署可以不配 `WorkerId` 吗

可以，Standard 组合里的进程内锁会分配机器位 0。但扩成多实例时每个实例都租到 0，所以建议从一开始就固定 `WorkerId` 或装配跨进程的缓存 Provider，避免扩容时遗漏。

### 调用返回 503 `PERSISTENCE_UNAVAILABLE_005`

这个实例此刻没有机器位：租约丢失后还在重新分配，或锁存储不可达。看健康项 `persistence.snowflake.worker` 与日志里的失锁记录，锁存储恢复后会自动重新分配；调用方可以重试。

### 前端拿到的标识末几位变成了 0

JavaScript 把超过 2^53 的整数解析成了 `number`。按上文[前端精度](#前端精度)用大整数处理。

## 延伸阅读

- 下一章：[租户解析与隔离](/multi-tenancy/resolution)，讲 `IMultiTenant` 实体的当前租户从哪里来
- 相关页：[领域模型](/persistence/domain)、[分布式锁与幂等](/caching/locks)、[一致性套件与门禁](/testing/conformance)
- 相关包：[Persistence.Abstractions](/packages/persistence-abstractions)、[Caching.Abstractions](/packages/caching-abstractions)、[Caching.Redis](/packages/caching-redis)、[Conformance](/packages/conformance)
- 规范：RFC-0005《领域协议与持久化》的「标识生成」一节
- 外部：[RFC 9562：UUID](https://www.rfc-editor.org/rfc/rfc9562)、[BigInt（MDN）](https://developer.mozilla.org/zh-CN/docs/Web/JavaScript/Reference/Global_Objects/BigInt)、[雪花 ID（维基百科）](https://en.wikipedia.org/wiki/Snowflake_ID)
