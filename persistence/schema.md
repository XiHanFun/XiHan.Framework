来源：https://framework.docs.xihanfun.com/persistence/schema

# 建表约定与索引

这一页讲实体怎样映射成表：主键、并发戳、时间列、可空列与字符串长度的约定，`[EntityIndex]` 怎样声明索引、索引名怎样推出、软删除实体的唯一索引为什么是部分唯一索引，以及各 Provider 怎样建表。读完它，你能写出一个在 EF Core 与 SqlSugar 上建出相同表结构与索引的实体。前置知识是[领域模型](/persistence/domain)，Provider 的差异见 [EF Core Provider](/persistence/entity-framework-core) 与 [SqlSugar Provider](/persistence/sqlsugar)。

## 概念

同一个实体要在两个 ORM 上建出同样的表，否则换 Provider 时索引名、列长度、时间列的存储形式都会变，迁移脚本与排障经验也跟着作废。框架把列与索引的声明放在实体上，只用与 ORM 无关的注解：DataAnnotations 的 `[StringLength]`，`Persistence.Abstractions` 的 `[LongText]` 与 `[EntityIndex]`。各 Provider 的约定把它们翻译成自己的映射：

> 图：列与索引声明在实体上，只用与 ORM 无关的注解；两个关系型 Provider 各自翻译，建出同样的列长度与同名索引

这样做的好处是实体只依赖 `Persistence.Abstractions`，不标 SqlSugar 的 `[SugarIndex]` 或 EF Core 的 `[Index]`，换 Provider 不改实体，内存实现也能跑同一套实体。代价是只能表达两个 ORM 的公共部分：列的精确类型、计算列、外键这类 ORM 专有的映射仍写在各自的配置里（EF Core 的 `OnModelCreating`、SqlSugar 的 `[SugarColumn]`），约定不动已有的配置。

## 列与建表约定

| 约定 | EF Core | SqlSugar |
| --- | --- | --- |
| 主键 | `Id` 按 EF Core 约定是主键；整数主键默认当作数据库生成，应用自己生成时配 `ValueGeneratedNever()` | 名为 `Id` 的属性是主键，缺省不自增；要自增沿用实体自己的 `[SugarColumn(IsIdentity = true)]` |
| `ConcurrencyStamp` | `ApplyPersistenceConventions(Database)` 设为并发令牌、长度 32 | 长度 32 |
| `TenantId`、`IsDeleted` | `ApplyPersistenceConventions(Database)` 建索引 | 不自动建索引，需要时用 `[EntityIndex]` 声明 |
| `[StringLength(n)]` | EF Core 原生识别为长度 n | 约定映射为长度 n |
| `[LongText]` | 没有上限的字符串本来就建长文本，不需要额外映射 | 映射为各数据库的长文本类型 |
| 没有注解的字符串 | EF Core 缺省（长文本） | SqlSugar 缺省（PostgreSQL 为 `varchar(255)`，超长写入整批失败） |
| `DateTimeOffset` | EF Core 缺省；SQLite 上 `ApplyPersistenceConventions(Database)` 存成 UTC ticks 整数（比较与排序可用，应用已配转换的不动）；库里这类列是文本时启动失败（`PERSISTENCE_VALIDATION_008`） | 经转换器按 UTC 时刻往返 |
| 可空类型（`int?`、`string?`） | EF Core 缺省 | 列可空 |
| 没有公开 setter 的属性、集合属性 | 按 EF Core 约定 | 不映射（字符串、字节数组除外） |
| 加非可空列的缺省值 | 迁移里写 `defaultValue` | PostgreSQL 上非可空的数值、枚举、布尔与 `Guid` 列由约定配 CLR 缺省值，`InitTables` 才能给已有行的表加这类列；SQLite 加成可空列；其他数据库与字符串、日期时间列新列要声明成可空，或走迁移脚本带 `DEFAULT` 子句 |

字符串列的长度用 DataAnnotations 的 `[StringLength(n)]` 声明，不限长度的文本列用 `Persistence.Abstractions` 的 `[LongText]`。SqlSugar 约定也认 DataAnnotations 的 `[MaxLength(n)]` 与无参 `[MaxLength]`，但它们的构造函数带 `RequiresUnreferencedCode`，Native AOT 项目的分析器拒绝，这类项目只用 `[StringLength(n)]` 与 `[LongText]`。框架自己的数据库记录全部显式声明字符串长度，架构测试检查这一点，应用实体建议同样声明。

时间列一律用 `DateTimeOffset`，Provider 按 UTC 时刻写入与读回；只有 SqlSugar 分表实体的 `[SplitField]` 列是 `DateTime`（SqlSugar 按它推表名）。各数据库上的精度与字符串类型（MySQL `datetime(6)`、SQL Server `nvarchar(n)` 等）见 [Persistence.SqlSugar](/packages/persistence-sqlsugar#协议约定)。

## 最小示例

一个带长度声明、长文本列、并发戳与两个索引的实体：

```csharp
using System.ComponentModel.DataAnnotations;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace SimpleApp.Orders;

[EntityIndex(nameof(TenantId), nameof(Title), IsUnique = true)]   // UX_OrderNote_TeId_Ti
[EntityIndex(nameof(CreatedAt))]                                   // IX_OrderNote_CrAt
public sealed class OrderNote : IEntity<Guid>, IMultiTenant, IHasCreationTime, IHasConcurrencyStamp
{
    public Guid Id { get; init; }

    [StringLength(128)]
    public string TenantId { get; set; } = string.Empty;

    [StringLength(256)]
    public string Title { get; set; } = string.Empty;

    // JSON 文档、模板这类没有上限的内容用长文本列
    [LongText]
    public string Body { get; set; } = string.Empty;

    public string? Remark { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string ConcurrencyStamp { get; set; } = string.Empty;
}
```

登记它（`AddRepository<OrderNote, Guid>()` 或生成器）并开启建表（EF Core 的 `EnsureCreated`、SqlSugar 的 `InitTables`）后，两个 Provider 建出的表都有：`Id` 主键，`TenantId` 长度 128，`Title` 长度 256，`Body` 长文本，`Remark` 可空，`ConcurrencyStamp` 长度 32，以及两个同名索引 `UX_OrderNote_TeId_Ti`（唯一）与 `IX_OrderNote_CrAt`。EF Core 还会给 `TenantId` 单独建索引并把 `ConcurrencyStamp` 设为并发令牌。同一租户下 `Title` 重复的写入返回 `PERSISTENCE_CONFLICT_003`。

## 索引

索引声明在实体上，用 `Persistence.Abstractions` 的 `[EntityIndex]`，换 Provider 不改实体。

| 规则 | 内容 |
| --- | --- |
| 列 | 按声明顺序、全部升序；列必须是实体的公开属性；一个实体可以声明多个索引 |
| 唯一 | `IsUnique = true` 是唯一索引，业务上唯一的键（租户 + 名字之类）这样声明 |
| 多租户 | 实体实现 `IMultiTenant` 时，唯一索引的列必须含 `TenantId`：同一业务键在每个租户各有一行，撞键只发生在同一租户里，写入失败不会告诉调用方别的租户用过这个键。确实要跨租户唯一的（全局唯一的登录名之类）写 `AcrossTenants = true`，接受这一点；不含 `TenantId` 又没写，启动时抛 `InvalidOperationException`。`AcrossTenants` 只用于多租户实体上不含 `TenantId` 的唯一索引，写在别处同样抛出 |
| 名字 | 缺省由规则推出：`IX_`（唯一 `UX_`）+ 表名 + 每列一段缩写，缩写用下划线连接；属性名每个词取前两个字符（`TenantId → TeId`、`NextFireAt → NeFiAt`）；表名里字母、数字、下划线以外的字符换成下划线。也可以用 `Name` 显式给出，原样使用（PostgreSQL 上折成小写）：字母开头，只含 ASCII 字母、数字与下划线。全名不超过 63 个字符（`EntityIndexes.MaxNameLength`），超过即报错、不截断 |
| 建出 | EF Core 由 `ApplyPersistenceConventions(Database)` 映射为 `HasIndex(列).IsUnique(…).HasDatabaseName(名字)`；SqlSugar 经表服务回调转成 `SugarIndexAttribute`，`InitTables` 按名字查不到才建，已有的不改不删。两个 Provider 建出同名的索引 |
| 声明错误 | 没有列、列名重复、不是公开属性、显式的名字不合法、名字超长、同名或同列：建模 / 建表时抛出 `InvalidOperationException`，启动失败。SqlSugar 的 `InitTables` 还核对一起建表的实体之间不重名（显式的名字可能撞上，PostgreSQL、SQLite 与 Oracle 的索引名按架构唯一，按名字查到已有的会跳过） |
| 内存实现 | 不建索引、不校验唯一性 |

全局唯一的键这样声明：

```csharp
// 全局唯一：有意不含 TenantId
[EntityIndex(nameof(LoginName), IsUnique = true, AcrossTenants = true, Name = "ux_account_login_name")]
public sealed class Account : IEntity<Guid>, IMultiTenant
{
    public Guid Id { get; init; }

    [StringLength(128)]
    public string TenantId { get; set; } = string.Empty;

    [StringLength(64)]
    public string LoginName { get; set; } = string.Empty;
}
```

`EntityIndexes.Resolve(type, table)` 是两个 Provider 共用的解析入口，返回每个索引的 `Name`、`Properties`、`IsUnique` 与 `ExcludesDeleted`；应用自己的建表工具也可以用它：

```csharp
foreach (var index in EntityIndexes.Resolve(typeof(OrderNote), "OrderNote"))
{
    Console.WriteLine($"{index.Name}: {string.Join(", ", index.Properties)} unique={index.IsUnique} excludesDeleted={index.ExcludesDeleted}");
}
```

### 软删除实体的唯一索引

实现 `ISoftDeletable` 的实体上的唯一索引只约束未删除的行：它是部分唯一索引，列就是声明的列，条件 `IsDeleted = false`。同一业务键删除、重建、再删除任意多次都不冲突，未删除的行之间唯一。

```csharp
// 同一租户里未删除的优惠码唯一；删掉后可以再建同码的
[EntityIndex(nameof(TenantId), nameof(Code), IsUnique = true)]
public sealed class Coupon : IEntity<Guid>, IMultiTenant, ISoftDeletable
{
    public Guid Id { get; init; }

    [StringLength(128)]
    public string TenantId { get; set; } = string.Empty;

    [StringLength(64)]
    public string Code { get; set; } = string.Empty;

    public bool IsDeleted { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}
```

各数据库的建法不同：

> 图：软删除实体上的唯一索引只约束未删除的行；不同数据库的建法不同，不支持的组合在启动时失败，不退化成普通唯一索引

- PostgreSQL、SQLite：EF Core 加 `HasFilter`；SqlSugar 的 `InitTables` 建表后补建 `CREATE UNIQUE INDEX IF NOT EXISTS … WHERE IsDeleted = false / 0`。
- SQL Server：EF Core 加 `HasFilter`；SqlSugar 建筛选索引 `WHERE [IsDeleted] = 0`（键含可空列另加 `IS NOT NULL`）。
- MySQL（函数索引要求 8.0.13 及以上）、Oracle：SqlSugar 建函数索引，每列一个 `CASE WHEN IsDeleted = 0 THEN 列 END`（键含可空列时条件另加 `IS NOT NULL`），已删除的行整键为空、不参与唯一；EF Core 写不出函数索引，建模即失败。
- MySQL 与 Oracle 的兼容库（TiDB、OceanBase、达梦等）、没有验证过的 PostgreSQL 衍生库（人大金仓、openGauss 等）：SqlSugar 有这样的声明即启动失败（`PERSISTENCE_UNAVAILABLE_008`），不退化成普通唯一索引。MariaDB 与 8.0.13 之前的 MySQL 没有函数索引（`DbType` 同样是 MySQL），建索引的语句失败、`InitTables` 报错。

在不支持的数据库上要唯一约束，就把 `IsDeleted` 显式写进列（普通唯一索引，同一业务键最多一行已删除），或不声明唯一、在操作里先查再写。SqlSugar 的部分唯一索引不交给 SqlSugar（它写不出条件），由 `SqlSugarConventions.InitTables` 建表之后补建，应用自己给租户库建表时也要经它；库里已有同名的带 `IsDeleted` 列的唯一索引时 `IF NOT EXISTS` 会跳过，要先手动删掉那个索引。

### 唯一键冲突

写入撞上唯一索引（并发写入同一业务键、同一批两项同键、把键改成已有的值）返回 `PERSISTENCE_CONFLICT_003`（参数 `index` 是索引名），这次写入的项统一报告，调用随后回滚；重试时先查到已有的行，按更新处理。关系型 Provider 在写入失败后核对：这次写入里两项同键，或已提交的另一行同键；软删除实体的部分唯一索引只比较未删除的行。核对不到的（大小写不敏感排序规则下只差大小写、SqlSugar 上与本工作单元先前未提交的行冲突、键含空值）异常原样抛出。

唯一索引里有可空列时，PostgreSQL、SQLite、MySQL 不约束含 NULL 的行（SQL Server 把 NULL 当相等，EF Core 在 SQL Server 上给这种唯一索引自动加 `IS NOT NULL` 过滤）。要让「全局」这类空值参与唯一性，存成非空的哨兵值（如授予表的空字符串租户）。

### 分表实体

SqlSugar `[SplitTable]` 的实体不用 `[EntityIndex]`：SqlSugar 按分表改写索引名时就地改动缓存的特性，名字随建表次数变化。分表实体直接用 `[SugarIndex]` 与 `{split_table}` 占位符，声明 `[EntityIndex]` 抛 `NotSupportedException`。

## 表结构的创建

| Provider | 配置键 | 行为 |
| --- | --- | --- |
| 内存 | — | 不需要 |
| EF Core | `XiHan:Persistence:EntityFrameworkCore:EnsureCreated` | 为 `true` 时启动即 `EnsureCreated`，作用于默认连接与登记了实体的每个命名连接；只用于开发与测试，生产用 EF Core 迁移 |
| SqlSugar | `XiHan:Persistence:SqlSugar:InitTables` | 为 `true` 时启动按已登记的实体建缺表、加缺列（经 `SqlSugarConventions.InitTables`，软删除实体的部分唯一索引随之建出）；删列、改名、改类型不在范围内；只宜在开发与测试开启 |

EF Core 的迁移会把 `ApplyPersistenceConventions` 加进模型的索引、并发令牌与 SQLite 的 UTC ticks 列类型一起生成，所以迁移脚本与 `EnsureCreated` 建出的结构一致。SqlSugar 的生产库结构演进走应用自己的迁移脚本；表里已有重复数据时唯一索引建不出来，`InitTables` 失败、启动失败，先去重。

两个 Provider 建模或建表时都会校验索引声明，不论是否开着建表开关：EF Core 启动时在独立作用域里取一次模型，SqlSugar 对已登记实体检查部分唯一索引是否受当前数据库支持。

## 实体目录

已登记的实体在运行时能经 `IEntityCatalog.ListAsync` 列出：每个实体一条 `EntityMapping`，含表名（映射声明的写法，分表是逻辑名）、列映射、`Protocols`（聚合根、创建 / 修改时间、并发戳、软删除、多租户）与 `[EntityIndex]` 推出的索引。代码生成用它认出哪些表由已登记的实体建出。SqlSugar 取 `EntityMaintenance.GetEntityInfo`；EF Core 取 `DbContext` 模型（影子属性不列）；内存实现的表名取类型名、列取有公开 setter 的非集合属性。配合库结构读取的用法见[连接与运行时数据源](/persistence/connections#库结构读取与实体目录)。

## 错误与失败

| 出错的情况 | 结果 |
| --- | --- |
| 索引声明不合法（没有列、列重复、不是公开属性、名字不合法或超长、同名或同列、多租户唯一索引缺 `TenantId`） | 启动时 `InvalidOperationException` |
| 分表实体声明 `[EntityIndex]` | `NotSupportedException` |
| 软删除实体的唯一索引落在不支持部分唯一索引的数据库上 | EF Core 建模失败、SqlSugar 启动失败，都是 `PERSISTENCE_UNAVAILABLE_008` |
| SQLite 上时间列的存储形式与约定不符（EF Core） | 启动失败，`PERSISTENCE_VALIDATION_008` |
| 写入撞上唯一索引 | `PERSISTENCE_CONFLICT_003`，参数 `index` 是索引名 |
| 表里已有重复数据，唯一索引建不出来（SqlSugar `InitTables`） | 启动失败，先去重 |

## 进阶与大型项目

- **生产库的结构**：不在生产开建表开关。EF Core 用迁移，SqlSugar 用迁移脚本；新建的租户分片库由部署脚本建表，SqlSugar 上经 `SqlSugarConventions.InitTables(client, entityTypes)`，部分唯一索引才建得出来。
- **已有的库**：库里的索引已经按自己的规则命名时，用 `Name` 显式给出同样的名字，模型里的索引名就与库里一致；SqlSugar 的 `InitTables` 按名字查到已有的索引就跳过，不重复建。
- **大小写与排序规则**：唯一索引按数据库的排序规则比较。MySQL 与 SQL Server 的缺省排序规则不区分大小写，只差大小写的两个键会撞上，而冲突核对认不出这种情况、异常原样抛出；需要区分大小写的键在库上用区分大小写的排序规则。
- **租户数量多的表**：把 `TenantId` 写成唯一索引的第一列，按租户的查询都能用上它；常按时间范围查的表给时间列单独声明索引（如上例的 `CreatedAt`）。
- **日志类大表**：用 SqlSugar 的分表，按月或按日落表，查询用 `Within` 只扫需要的表，见[分表](/persistence/sqlsugar#分表)。

## 扩展与二次开发

- 应用自己的建表或迁移工具用 `EntityIndexes.Resolve(type, table)` 取索引定义，与两个 Provider 建出的同名。
- SqlSugar 上 `SqlSugarConventions.Configure(property, column)` 与 `ConfigureIndexes(type, entityInfo)` 可以单独施加列约定与索引约定，接进应用自己的实体服务回调。
- 写自己的持久化 Provider 时，建表与库结构的行为由 Persistence.Conformance 的 `SchemaConformance` 守护，见[一致性套件](/packages/conformance#persistence)。

## 常见问题

### 什么时候显式给索引名

库里已经按自己的规则建好了索引时，写 `[EntityIndex(…, Name = "ux_order_tenant_id_code")]`：声明的名字与库里一致，库里的索引原样沿用，不用改名。名字的限制与重名的处理见上面[索引](#索引)一节的表。

### 值对象与 JSON 列怎样建

框架不自动展开值对象。要存成 JSON 的属性用 `string` 类型加 `[LongText]`，序列化在应用层做；EF Core 也可以用 `OwnsOne` 或 `ToJson()`，在 `OnModelCreating` 里配置，`ApplyPersistenceConventions` 不动已有配置。

### 为什么多租户实体的唯一索引一定要含 TenantId

不含 `TenantId` 的唯一索引让撞键跨了租户：A 租户建不出某个编码，就等于知道 B 租户已经用了它。所以缺省要求含 `TenantId`；确实要全局唯一的（如登录名）显式写 `AcrossTenants = true`，表明接受这一点。

### 没有注解的字符串在 PostgreSQL 上写入失败

SqlSugar 对没有注解的字符串用它的缺省长度（PostgreSQL 为 `varchar(255)`），超长的写入整批失败。给这类属性加 `[StringLength(n)]`，不限长度的加 `[LongText]`。

## 延伸阅读

- [领域模型](/persistence/domain)、[仓储读写](/persistence/repositories)
- [EF Core Provider](/persistence/entity-framework-core)、[SqlSugar Provider](/persistence/sqlsugar)、[连接与运行时数据源](/persistence/connections)
- 包页：[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.Generators](/packages/persistence-generators)
- 规范：RFC-0005《领域协议与持久化》
- 维基百科：[数据库索引](https://zh.wikipedia.org/wiki/数据库索引)
