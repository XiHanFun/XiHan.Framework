来源：https://framework.docs.xihanfun.com/packages/persistence-inmemory

# XiHan.Framework.Persistence.InMemory

`persistence.relational@1` 的内存默认实现：每种实体一张有界的表，工作单元用覆盖层实现读己之写，提交时整体校验后一次应用。它让整条管道零外部依赖地跑起来，用于开发、原型与测试；没有显式 Provider 时被选中。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Persistence.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `persistence.relational@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryPersistenceFeature` |
| 配置节 | `XiHan:Persistence:InMemory` |
| 依赖 | `XiHan.Framework.Persistence.Abstractions` |
| AOT | 兼容（实体复制经 `UnsafeAccessor` 调用 `MemberwiseClone`，不用反射） |
| 稳定性 | 清单 Preview；公开类型 `InMemoryPersistenceFeature`、`InMemoryPersistenceOptions`、`InMemoryStore` 为 Stable |

## 概念

存储 `InMemoryStore` 是进程内单例，按实体类型各有一张有界的表。工作单元 `InMemoryUnitOfWork` 是作用域服务，仓储的新增、更新、删除先写进它的覆盖层：

- **读己之写**：同一工作单元里的查找与查询先看覆盖层，再看已提交的表，所以能读到自己的写入。
- **隔离**：表与覆盖层只存副本，读取只交出副本，调用方改读出的实例碰不到存储。
- **提交**：给涉及的表按固定顺序加锁，在全部锁内先逐表校验、再逐表应用；任一项校验不过，一张表都不改。
- **回滚**：丢弃覆盖层，存储里不留痕迹。

> 图：内存实现的工作单元在已提交的表之上叠一层覆盖层：读己之写，提交时按顺序锁表、先全部校验再一次应用，回滚只是丢弃覆盖层

创建时间、修改时间、租户、并发戳与软删除按 `PersistenceConventions` 执行，语义与 EF Core、SqlSugar Provider 一致，三者通过同一套一致性用例。特性同时注册 `IIdGenerator<Guid>`（`GuidV7IdGenerator`）、Transaction 阶段的 `UnitOfWorkMiddleware` 与持久化消息目录。

### 与关系型 Provider 怎么选

| | 内存实现 | EF Core / SqlSugar |
| --- | --- | --- |
| 外部依赖 | 无 | 数据库 |
| 数据寿命 | 进程退出即丢失，多实例之间互不可见 | 持久，多实例共享 |
| 容量 | 每种实体一张有界的表（缺省 100000 条） | 数据库决定 |
| 查询 | 规约编译成委托、逐行判定，没有索引 | 翻译成 SQL，走索引 |
| 唯一约束 | 只有标识唯一；`[EntityIndex]` 不建、不校验 | 按 `[EntityIndex]` 建索引，唯一键冲突返回 `PERSISTENCE_CONFLICT_003` |
| 命名连接、运行时数据源、库结构读取 | 不支持（`PERSISTENCE_UNAVAILABLE_008`） | 见各 Provider |
| 适用 | 本地开发、原型、演示、单元与集成测试 | 生产 |

需要验证唯一索引、SQL 翻译或真实事务行为的测试，改用 SQLite 文件库跑关系型 Provider，见[单元与集成测试的 SQLite 文件库](/testing/basics#sqlite-文件库)。

## 何时使用

- 本地开发、原型、演示，以及单元测试与集成测试（如 `Testing` 包的 `TestHost`）。
- 需要零外部依赖地跑通整条管道时；`Profiles.Standard` 缺省装配它。

生产环境改用 [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore) 或 [Persistence.SqlSugar](/packages/persistence-sqlsugar)：再 `UseFeature` 一个显式 Provider，内存实现即被顶替，不装配、不启动。

::: warning 不要在生产环境用内存实现
数据只在进程里，重启即丢失；多实例部署时每个实例各有一份互不可见的数据；表满后所有新增都在提交时失败。
:::

## 安装与启用

```bash
dotnet add package XiHan.Framework.Persistence.InMemory
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Standard` 已包含本包，`UseStandardProfile()` 即装配；单独使用时：

```csharp
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.InMemory;

builder.Services.AddRepository<Order, Guid>();
builder.AddXiHan(x => x.UseFeature<InMemoryPersistenceFeature>());
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Persistence:InMemory:MaxEntitiesPerType` | 整数，至少 1 | `100000` | 每种实体的容量上限（含已软删除的行）；不是整数或小于 1 时启动抛出 `ArgumentException` |

```json
{
  "XiHan": {
    "Persistence": {
      "InMemory": {
        "MaxEntitiesPerType": 10000
      }
    }
  }
}
```

代码里对应 `InMemoryPersistenceOptions.MaxEntitiesPerType`，配置节常量是 `InMemoryPersistenceOptions.ConfigurationSection`。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryPersistenceFeature` | 特性入口，同时是 `IRepositoryRegistrar`；常量 `HealthName` 为 `persistence.inmemory.capacity` |
| `InMemoryPersistenceOptions` | 选项：`MaxEntitiesPerType`；`FromConfiguration(configuration)` |
| `InMemoryStore` | 单例存储；`Clear()` 清空全部表，`Options` 是生效的选项，同时是健康项贡献者 |

表、工作单元与仓储的实现类型不公开，经 `IRepository<TEntity, TKey>` 与 `IUnitOfWork` 使用。

## 使用示例

测试里用 `TestHost` 装配内存实现，在管道外开工作单元读写。下面把容量设为 2，演示表满时提交失败、一条都不写入：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Persistence.InMemory;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace SimpleApp.Tests;

public sealed class Note : IEntity<Guid>
{
    public Guid Id { get; init; }

    public string Text { get; set; } = string.Empty;
}

public sealed class InMemoryCapacityTests
{
    [Fact]
    public async Task Commit_fails_when_the_table_is_full()
    {
        await using var host = await TestHost.StartAsync(
            static app => app.UseFeature<InMemoryPersistenceFeature>(),
            [new("XiHan:Persistence:InMemory:MaxEntitiesPerType", "2")],
            static services => services.AddRepository<Note, Guid>());

        var notes = Enumerable.Range(0, 3).Select(static i => new Note { Id = Guid.CreateVersion7(), Text = $"note {i}" }).ToList();
        var result = await UnitOfWorkScope.RunAsync(
            host.Services,
            UnitOfWorkOptions.Default,
            async (scope, ct) =>
            {
                // 三条都通过逐项校验、进了覆盖层；容量在提交时才核对
                var added = await scope.GetRequiredService<IRepository<Note, Guid>>().AddRangeAsync(notes, ct);
                Assert.All(added, static r => Assert.True(r.IsSuccess));
                return Result.Success();
            },
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        Assert.Equal(PersistenceErrors.CapacityExceeded, result.Error?.Code);
    }
}
```

每个 `TestHost` 有自己的容器，也就有自己的 `InMemoryStore`：并行运行的测试类各用各的宿主时数据互不可见。同一个宿主跨用例复用时，用例之间清空存储：

```csharp
// 存储是单例：清空后所有作用域都看到空表
host.Services.GetRequiredService<InMemoryStore>().Clear();
```

仓储的读写与其他 Provider 完全相同，见[仓储读写](/persistence/repositories)。

## 行为与限制

### 容量与健康

- 新增使某张表超过 `MaxEntitiesPerType` 时，提交返回 `PERSISTENCE_UNAVAILABLE_002`（参数 `entity`、`capacity`），整个工作单元的变更都不写入；覆盖已有行不占容量，删除的行先扣除再计算。
- 健康项 `persistence.inmemory.capacity`：任一张表达到容量即 Degraded（错误 `PERSISTENCE_UNAVAILABLE_002`，报告按实体名序数排序的第一个满表），否则 Ready。

### 副本与隔离

- 读写都复制：查找、`FindManyAsync`、查询交出的是副本，新增、更新存的是调用方实例的副本。在读出的实例上的修改，不经 `UpdateAsync` 写回就不会落库，其他调用看不到，回滚后也不留痕迹。仓储写入的修改时间、并发戳与删除标记同样只进覆盖层。
- 副本是字段逐一的浅复制（`MemberwiseClone`）：标量与协议字段互不影响；集合、嵌套对象等引用类型字段（含聚合的领域事件缓冲）仍与表里的版本共享，不在隔离范围内，不要在读出的实体上原地改集合来期待它不影响别处。

### 提交时校验

覆盖层记下每个写过的标识首次读到的已提交状态（是否存在、并发戳）。提交时按建表先后给涉及的表依次加锁（各工作单元同一次序，不会互相等死），在全部锁内逐表校验，任一失败所有表都不改，工作单元记为回滚：

- 两个工作单元并发新增同一标识，后提交的返回 `PERSISTENCE_CONFLICT_002`。
- 更新或删除期间，别的工作单元已删掉那一行，或改过带并发戳的那一行，后提交的返回 `PERSISTENCE_CONFLICT_001`，不会把先提交的更新盖掉或把删掉的行写回来。
- 不带并发戳的实体只校验行还在。

### 写入语义

- 更新沿用当前行的创建时间、租户与删除标记；软删除在当前行的副本上打标（调用方实例上的其他改动不写入），删除标记再同步回调用方实例。
- 新增的重复判定看表与覆盖层，含已软删除与其他租户的行。
- 没有数据库事务，`HasTransaction` 与关系型 Provider 同义（ADR-0109）：可写工作单元里仓储第一次接受写入调用（单条，或集合非空的批量，不论结果）起为真，覆盖层从此可能有未提交、随回滚丢弃的变更；提交（含提交时校验失败）与回滚后为假，只读工作单元恒为假。
- 只读工作单元（只读操作或 `UnitOfWorkOptions { IsReadOnly = true }`）：写入在进覆盖层之前就返回 `PERSISTENCE_UNEXPECTED_001`（批量逐项都是它，空集合仍返回空列表），并把工作单元记为失败，提交回滚并返回同一错误。

### 查询

- 规约编译成委托在内存里逐行判定，字符串按 .NET 自身的语义比较、区分大小写：相等与 `Contains` 按序数，不带比较方式的 `StartsWith`、`EndsWith` 按当前区域性。每次查询扫描整张表，没有索引。
- 排序用 .NET 的缺省比较器，字符串按当前区域性比较，可能与数据库的排序规则不同；不指定排序时结果顺序不作保证，分页要给出排序。
- `Within` 的时间范围提示被忽略（没有分表），范围之外的行照常返回。

### 不支持的能力

- 命名连接（ADR-0084）：内存实现没有连接。实体登记到命名连接在装配时抛出携带 `PERSISTENCE_UNAVAILABLE_008` 的 `FrameworkException`，`UnitOfWorkOptions { Connection = … }` 在 `BeginAsync` 抛出同码异常，不静默落在唯一的存储上。
- 索引：`[EntityIndex]` 不建索引、不校验唯一性。
- 实体目录（ADR-0078）：表名取实体类型名，列取有公开 setter 的非集合属性、列名即属性名；库结构读取不支持，返回 `PERSISTENCE_UNAVAILABLE_008`。
- 运行时数据源（ADR-0078）：内存实现没有数据库。注册表 `DataSourceRegistry` 照样登记，取用与测试连接返回 `PERSISTENCE_UNAVAILABLE_008`。
- 持久化与共享：进程退出数据即丢失；多个进程之间不共享。

其余失败（不存在、缺租户、工作单元状态）与其他 Provider 相同，全部错误码见 [Persistence.Abstractions 的错误码](/packages/persistence-abstractions#错误码)。

## 进阶与大型项目

- **测试的组织**：每个测试类一个宿主，类之间数据天然隔离；类内共用宿主时在用例开始前 `Clear()`。需要固定种子数据的，写一个在管道外用 `UnitOfWorkScope.RunAsync` 批量新增的帮助方法，不要在测试里绕过仓储直接塞数据。
- **容量**：缺省 100000 条对开发与测试足够；演示环境数据多时调大 `MaxEntitiesPerType`，同时注意每次查询都是全表扫描、全部数据常驻内存。
- **演示与原型**：盯住健康项 `persistence.inmemory.capacity`，Degraded 表示有表已满、新增都会失败。
- **与生产的差异**：唯一约束、SQL 翻译、字符串比较的大小写与排序、事务隔离都与数据库不同。只在内存实现上通过的测试，不能代替对目标数据库的验证，关键路径再在 SQLite 或目标数据库上跑一遍。

## 扩展点

内存实现本身没有可替换的部件，可调的只有容量。它是写自己的 Provider 时最短的参照：特性怎样登记服务、怎样回放实体登记、仓储怎样施加协议约定与过滤器，清单见 [Persistence.Abstractions 的扩展点](/packages/persistence-abstractions#扩展点)。内存实现跑的一致性用例：

```csharp
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Persistence.Conformance;
using XiHan.Framework.Persistence.InMemory;

namespace SimpleApp.Tests;

public sealed class InMemoryRepositoryConformanceTests : RepositoryConformance
{
    protected override IFeature CreateFeature() => new InMemoryPersistenceFeature();
}
```

## 常见问题

### 改了读出来的实体，再查一次为什么还是旧值

读取交出的是副本。改完要经 `UpdateAsync` 写回，同一工作单元里再查才看得到；不写回的修改不会落库。

### 测试之间数据互相串

多个用例共用了同一个宿主，`InMemoryStore` 是宿主里的单例。每个用例新建宿主，或在用例开始前 `Clear()`。

### 唯一索引在内存实现上没有生效

内存实现不建索引、不校验 `[EntityIndex]` 的唯一性，只保证标识唯一。依赖唯一约束的逻辑用 SQLite 或目标数据库测试。

### 提交返回 `PERSISTENCE_UNAVAILABLE_002`

某张表达到了 `MaxEntitiesPerType`。调大配置，或在测试里清空存储；生产环境应换用关系型 Provider。

## 相关

- [持久化与 Provider](/persistence/overview)、[工作单元与事务](/persistence/unit-of-work)、[单元与集成测试](/testing/basics)、[一致性套件与门禁](/testing/conformance)
- 相关包：[Persistence.Abstractions](/packages/persistence-abstractions)、[Profiles.Standard](/packages/profiles-standard)、[Testing](/packages/testing)
- 规范：RFC-0005《领域协议与持久化》
