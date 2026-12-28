来源：https://framework.docs.xihanfun.com/persistence/repositories

# 仓储读写

这一页讲 `IRepository<TEntity, TKey>` 的每个方法：怎样查找与查询、怎样分页、新增更新删除各写哪些字段、批量方法的逐项结果与部分失败语义，以及软删除、租户过滤与实体过滤器是怎样施加的。读完它，你能在操作契约里完成一个实体的全部读写，并正确处理并发冲突与批量失败。前置知识是[持久化与 Provider](/persistence/overview)，操作契约的写法见[操作契约](/web/operations)。

## 概念

仓储要解决的不只是「把对象存进去再取出来」。真实业务里每一次读写都伴随一组容易漏掉的规则：查询要排除已删除与其他租户的行，更新要比对并发戳，删除要改成打标，批量导入要知道哪几条失败了，分页不能一次拉回全表。框架把这些规则做进仓储的每个方法：同一套语义在三个 Provider 上一致，可恢复的失败以 `Result` 返回，操作里只写业务判断。

一次读取的条件由四类条件相与而成，调用方只写其中的业务规约：

> 图：一次读取的条件是四类条件的与：只有业务规约由调用方写，其余三类由仓储按实体协议与登记自动施加

仓储的十个方法一览：

| 方法 | 返回 | 语义 |
| --- | --- | --- |
| `FindAsync(id, ct)` | `Maybe<TEntity>` | 按标识查找；已软删除、不属于当前租户或被实体过滤器挡住的视为不存在 |
| `FindManyAsync(ids, ct)` | `IReadOnlyList<TEntity>` | 按标识集合一次查找；顺序按入参，缺失省略，重复标识只返回一次 |
| `ListAsync(query, ct)` | `IReadOnlyList<TEntity>` | 按 `EntityQuery<TEntity>` 过滤、排序、分页 |
| `CountAsync(query, ct)` | `long` | 计数，忽略查询的排序与分页 |
| `AddAsync(entity, ct)` | `Result` | 新增；标识重复、缺租户返回失败 |
| `AddRangeAsync(entities, ct)` | `IReadOnlyList<Result>` | 批量新增，逐项结果 |
| `UpdateAsync(entity, ct)` | `Result` | 更新；不存在、并发冲突返回失败 |
| `UpdateRangeAsync(entities, ct)` | `IReadOnlyList<Result>` | 批量更新，逐项结果 |
| `RemoveAsync(entity, ct)` | `Result` | 删除；软删除实体只打标；不存在返回失败 |
| `RemoveRangeAsync(entities, ct)` | `IReadOnlyList<Result>` | 批量删除，逐项结果 |

读全、取第一行、按条件更新与删除、锁行读取是这些之外的扩展方法，见[常用方法与按条件写入](#常用方法与按条件写入)。

所有方法都返回 `ValueTask`，直接 `await` 即可：同步完成的路径（内存实现、只读工作单元拒绝写入、空集合的批量）不分配任务对象。一个返回值只能消费一次：要交给 `Task.WhenAll`、`Func<Task>` 形参，或存起来稍后再等时，在调用点先 `.AsTask()`。仓储只在活动的工作单元里工作，在 Transaction 阶段之外调用任何方法都抛出携带 `PERSISTENCE_UNAVAILABLE_001` 的 `FrameworkException`。

## 最小示例

下面的操作按金额过滤、按创建时间倒序分页，并返回总数。新的请求与响应类型要登记进应用的 `JsonSerializerContext`，否则 `Kernel.Generators` 报 `XHG002`；`OrderResponse` 来自[持久化与 Provider 的最小示例](/persistence/overview#最小示例)。

```csharp
using System.ComponentModel.DataAnnotations;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

public sealed record SearchOrdersRequest(int MinAmount, [Range(0, int.MaxValue)] int Skip, [Range(1, EntityQuery.DefaultMaxTake)] int Take);

public sealed record OrderPage(IReadOnlyList<OrderResponse> Items, long Total);

[Operation("orders.search", Permission = "orders.read")]
public sealed class SearchOrders(IRepository<Order, Guid> orders) : IOperation<SearchOrdersRequest, OrderPage>
{
    public async ValueTask<Result<OrderPage>> HandleAsync(SearchOrdersRequest request, InvocationContext context)
    {
        // 租户与软删除过滤由仓储施加，这里只写业务条件
        var query = EntityQuery.All<Order>()
            .Where(Specification.Of<Order>(o => o.Amount >= request.MinAmount))
            .OrderBy(static o => o.CreatedAt, descending: true)
            .Page(request.Skip, request.Take);

        var items = await orders.ListAsync(query, context.CancellationToken);
        var total = await orders.CountAsync(query, context.CancellationToken);
        return new OrderPage(items.Select(static o => new OrderResponse(o.Id, o.Name, o.Amount, o.CreatedAt)).ToList(), total);
    }
}
```

接在上一页的最小示例上（登记 `SearchOrdersRequest` 与 `OrderPage` 两个类型）运行：

```bash
curl -X POST http://localhost:5000/orders:search -H "Authorization: ApiKey dev-alice-key" \
     -H "Content-Type: application/json" -d '{"minAmount":100,"skip":0,"take":10}'
# 200 {"items":[{"id":"01a23b0a-…","name":"VIP","amount":120,"createdAt":"…"}],"total":1}

curl -X POST http://localhost:5000/orders:search -H "Authorization: ApiKey dev-alice-key" \
     -H "Content-Type: application/json" -d '{"minAmount":100,"skip":0,"take":5000}'
# 400 KERNEL_VALIDATION_003：$.take: value must be <= 1000
```

- `orders.search` 在 HTTP 上是 `POST /orders:search`：自定义动词 `search` 不是 `get` / `list`，所以开可写工作单元。在 `[Operation]` 上加 `ReadOnly = true` 就开只读工作单元，请求只有标量字段时路由也随之变成 `GET /orders:search`，见[只读操作与只读工作单元](/persistence/unit-of-work#只读操作与只读工作单元)与 [HTTP 路由与载荷](/web/routing)。
- 响应里的 `total` 是当前租户、未删除、金额达标的订单总数，`items` 是其中一页。
- 分页参数用 `[Range]` 约束，超出范围由 Validate 阶段返回 `KERNEL_VALIDATION_003` 并指出字段，进不到处理器。没有约束时，超过上限的 `take` 在构造查询时被拒绝，调用以 `PERSISTENCE_VALIDATION_005`（HTTP 400，参数 `take`、`max`）结束、已做的写入回滚；负的 `skip` 与小于 1 的 `take` 则是 `ArgumentOutOfRangeException`，调用以 `KERNEL_UNEXPECTED_001` 结束。所以两头都要约束。

## 读取

| 方法 | 语义 |
| --- | --- |
| `FindAsync(id, ct)` | 返回 `ValueTask<Maybe<TEntity>>`；已软删除或不属于当前租户的实体视为不存在 |
| `FindManyAsync(ids, ct)` | 一次往返（SqlSugar 在标识很多时按数据库的 `IN` 列表上限分几次查询）；只返回存在且可见的实体，顺序按入参，缺失的省略，重复的标识只返回一次 |
| `ListAsync(query, ct)` | 按 `EntityQuery<TEntity>` 过滤、排序、分页 |
| `CountAsync(query, ct)` | 计数，忽略查询的排序与分页 |

`EntityQuery<T>` 是不可变的 `record`，用链式方法或 `with` 派生：

| 成员 | 缺省 | 说明 |
| --- | --- | --- |
| `EntityQuery.All<T>()` | — | 无条件、缺省分页，按类型缓存同一实例 |
| `Where(spec)` | 不过滤 | 过滤规约；多次调用按 And 组合 |
| `OrderBy(key, descending)` | 不排序 | 追加一级排序，多次调用按声明顺序叠加 |
| `Page(skip, take)` | `Skip` 0、`Take` 1000 | `take` 大于 `EntityQuery.DefaultMaxTake`（1000）抛出携带 `PERSISTENCE_VALIDATION_005` 的 `FrameworkException`，调用里由 Transaction 阶段转为同码的校验结果（HTTP 400）；`skip` 小于 0、`take` 小于 1 是编程错误，抛出 `ArgumentOutOfRangeException`。不截断；缺省 `Take` 就是这个上限，要更多行就分页，要全部就用 [`ListAllAsync`](#常用方法与按条件写入) |
| `IncludeDeleted` | `false` | 为 `true` 时包含已软删除的实体 |
| `Within(from, to)` | 不限定 | 时间范围提示，两端都含，`from` 晚于 `to` 抛出 `ArgumentOutOfRangeException`；只影响按时间分表的 Provider 扫描哪些表，不过滤行 |

要看到已软删除的实体，或给分表实体限定扫描范围：

```csharp
var withDeleted = EntityQuery.All<Order>() with { IncludeDeleted = true };
var lastMonth = EntityQuery.All<Order>().Within(DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow);
```

`Within` 不是过滤条件：不分表的实体与不支持范围的 Provider 忽略它，范围之外的行照常返回，要按时间过滤另写规约。目前只有 SqlSugar Provider 的分表实体使用它，见 [SqlSugar Provider](/persistence/sqlsugar)。

没有排序的分页，每页的行与顺序由数据库决定，翻页时可能重复或漏行；分页总要带一个能唯一确定顺序的排序（时间相同时再按 `Id`）。

## 写入

| 方法 | 写入的字段 | 可恢复失败 |
| --- | --- | --- |
| `AddAsync(entity, ct)` | 创建时间、当前租户、新的并发戳 | `PERSISTENCE_CONFLICT_002` 标识已存在（含已软删除与其他租户的行）；`PERSISTENCE_VALIDATION_001` 多租户实体没有当前租户 |
| `UpdateAsync(entity, ct)` | 修改时间、新的并发戳；创建时间、租户与删除标记沿用存储值 | `PERSISTENCE_NOTFOUND_001` 不存在或不可见；`PERSISTENCE_CONFLICT_001` 游离实例的并发戳与当前值不同 |
| `RemoveAsync(entity, ct)` | 软删除实体在存储的当前行上写删除标记与删除时间；其余物理删除 | `PERSISTENCE_NOTFOUND_001` |

写入成功后，调用方传入的实例上就是协议字段的值：新增后的创建时间与并发戳、更新后的修改时间与并发戳（以及存储里的创建时间与租户）、软删除后的删除标记与删除时间。同一工作单元里，写入对随后的查找与查询可见（读己之写），提交前对其他工作单元不可见，回滚后存储里不留痕迹。

更新时**修改查找得到的实例再写回**。也可以传一个自己构造的游离实例：三个 Provider 都按它写入业务字段；实现 `IHasConcurrencyStamp` 的实体会先比对并发戳，戳不同即冲突。协议字段只由 Provider 写：创建时间、租户与删除标记沿用存储里当前行的值，调用方实例上的这些值一律不生效，更新不能把实体改到别的租户或改掉创建时间。已软删除的实体对仓储不可见，再更新或删除都返回 `PERSISTENCE_NOTFOUND_001`。

下例的错误码与消息键 `SampleMessages.ResourceMissing` 是 SimpleApp 自己定义的，文案怎样走消息键见[全球化和本地化](/common/localization)。

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

public sealed record RenameOrderRequest(Guid Id, string Name);

[Operation("orders.rename", Permission = "orders.write")]
public sealed class RenameOrder(IRepository<Order, Guid> orders) : IOperation<RenameOrderRequest, OrderResponse>
{
    public async ValueTask<Result<OrderResponse>> HandleAsync(RenameOrderRequest request, InvocationContext context)
    {
        // 不存在、已软删除、属于其他租户都是同一种结果
        var found = await orders.FindAsync(request.Id, context.CancellationToken);
        if (!found.TryGetValue(out var order))
        {
            return Error.NotFound("SAMPLES_NOTFOUND_001", SampleMessages.ResourceMissing);
        }

        order.Name = request.Name;
        var updated = await orders.UpdateAsync(order, context.CancellationToken);
        // 失败直接作为操作结果返回，Transaction 阶段据此回滚
        return updated.IsFailure ? updated.Error! : new OrderResponse(order.Id, order.Name, order.Amount, order.CreatedAt);
    }
}
```

操作不调用提交：处理器返回成功，Transaction 阶段提交；返回失败或抛出异常，整个工作单元回滚。

### 并发戳

实现 `IHasConcurrencyStamp` 的实体在新增与更新时拿到新的 32 位十六进制戳。更新游离实例（没有先 `FindAsync`，直接 `new` 一个带 `Id` 的实例）时，仓储先比对实例上的戳与存储里的戳，不同即返回 `PERSISTENCE_CONFLICT_001`。

典型用法是把戳随表单带到前端、提交时带回来：两个人同时编辑同一条记录，后提交的那个得到冲突，而不是悄悄覆盖先提交的改动。遇到冲突就把它返给调用方，让对方重新加载再提交，不要在循环里重试覆盖；读出后立即改再写回的实例戳是最新的，正常情况下不会冲突。乐观并发的一般原理见 EF Core 文档的[处理并发冲突](https://learn.microsoft.com/zh-cn/ef/core/saving/concurrency)。

### 并发新增同一标识

两个调用同时新增同一标识，检查时对方都还没提交，各自的重复判定都会通过。先提交的保留，后到的以 `PERSISTENCE_CONFLICT_002` 失败，不会静默覆盖：

| Provider | 后到者在哪里失败 |
| --- | --- |
| 内存 | 提交时：提交按每个写过的标识首次读到的状态校验，发现标识已被提交 |
| EF Core | 写入时：插入撞上主键约束（PostgreSQL 等要等对方提交后才报错），仓储在同一事务里核对标识确已存在，返回标识重复 |
| SqlSugar | 写入时：同上；PostgreSQL 语句失败后事务已中止，仓储另开连接核对 |

数据库报错后核对不到这个标识，再核对实体的唯一索引（见[建表约定与索引](/persistence/schema)），撞上返回 `PERSISTENCE_CONFLICT_003`；两者都不是（外键冲突等），异常照常抛出，调用以 `KERNEL_UNEXPECTED_001` 结束。关系型 Provider 返回标识重复或唯一键重复之后，这个工作单元只能回滚：处理器忽略这次失败、返回成功，提交也会回滚并返回同一错误。

## 批量方法

对多个实体的读写用批量方法，不在循环里调用单条方法。单条是批量的特例，两者语义相同：

> 图：批量方法逐项校验、通过的项一次写入，结果与入参等长且顺序一一对应；整批成败由处理器的返回决定

- `AddRangeAsync`、`UpdateRangeAsync`、`RemoveRangeAsync` 返回与入参等长、顺序一一对应的 `IReadOnlyList<Result>`。标识重复、缺租户、不存在、并发冲突按项报告。
- 通过校验的项一次写入：内存实现一次进覆盖层；EF Core 用一次 `IN` 查询取回目标行、逐项校验后一次 `SaveChanges`；SqlSugar 用主键 `IN` 查询取回目标行，再多行插入、更新或删除，行多时按数据库的参数个数与 `IN` 列表上限分成几条命令依次执行，仍在同一事务里（见 [SqlSugar Provider](/persistence/sqlsugar)）。写入阶段的失败对本次写入的全部项统一报告，包括写入时才撞上的标识重复，这时 `id` 是第一个撞上的标识。
- 批内重复项按入参顺序逐项施加：同一标识新增两次，第二次返回 `PERSISTENCE_CONFLICT_002`；同一实体删除两次，第二次返回 `PERSISTENCE_NOTFOUND_001`；实现 `IHasConcurrencyStamp` 的实体，同一标识的游离实例更新两次，第二次因并发戳已刷新返回 `PERSISTENCE_CONFLICT_001`。
- 空集合不访问数据库、返回空列表，但仍要求活动的工作单元。
- 进入数据库之前检查取消；写入是一步，不在中途取消留下半批。

逐项失败不会让调用自动失败：通过校验的项已经写进本次事务，处理器返回成功就会提交。要求全有或全无时，遇到失败项就把它作为操作结果返回，整批随之回滚：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

public sealed record ArchiveOrdersRequest(IReadOnlyList<Guid> Ids);

public sealed record ArchiveOrdersResponse(int Archived);

[Operation("orders.archive", Permission = "orders.write")]
public sealed class ArchiveOrders(IRepository<Order, Guid> orders) : IOperation<ArchiveOrdersRequest, ArchiveOrdersResponse>
{
    public async ValueTask<Result<ArchiveOrdersResponse>> HandleAsync(ArchiveOrdersRequest request, InvocationContext context)
    {
        // 一次往返取回可见的订单；Order 实现 ISoftDeletable，删除改为打标
        var found = await orders.FindManyAsync(request.Ids, context.CancellationToken);
        var results = await orders.RemoveRangeAsync(found, context.CancellationToken);
        foreach (var result in results)
        {
            if (result.IsFailure)
            {
                // 返回失败让整批回滚，已通过校验的项也不落库
                return result.Error!;
            }
        }

        return new ArchiveOrdersResponse(found.Count);
    }
}
```

接受部分成功的场景（如导入）遍历结果、按下标收集失败项返回给调用方，通过校验的项随调用提交：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

public sealed record ImportOrdersRequest(IReadOnlyList<PlaceOrderRequest> Orders);

public sealed record ImportOrdersResponse(int Imported, IReadOnlyList<int> Rejected);

[Operation("orders.import", Permission = "orders.write")]
public sealed class ImportOrders(IRepository<Order, Guid> orders, IIdGenerator<Guid> ids) : IOperation<ImportOrdersRequest, ImportOrdersResponse>
{
    public async ValueTask<Result<ImportOrdersResponse>> HandleAsync(ImportOrdersRequest request, InvocationContext context)
    {
        var batch = request.Orders.Select(o => new Order { Id = ids.NewId(), Name = o.Name, Amount = o.Amount }).ToList();
        var results = await orders.AddRangeAsync(batch, context.CancellationToken);

        // 接受部分成功：失败项按入参下标报告，其余随调用提交
        var rejected = new List<int>();
        for (var index = 0; index < results.Count; index++)
        {
            if (results[index].IsFailure)
            {
                rejected.Add(index);
            }
        }

        return new ImportOrdersResponse(batch.Count - rejected.Count, rejected);
    }
}
```

按条件一次改一批行用 `UpdateWhereAsync` 与 `PurgeWhereAsync`，不必先读出来，见下一节。

## 常用方法与按条件写入

这些是 `IRepository<TEntity, TKey>` 上的扩展方法，引入 `XiHan.Framework.Persistence.Abstractions.Repositories` 就能用。

| 方法 | 返回 | 语义 |
| --- | --- | --- |
| `ListAllAsync(条件或查询, ct)` | `IReadOnlyList<TEntity>` | 一次查询取回全部匹配的行，没有 1000 行的上限；末尾总按标识排，次序稳定 |
| `FirstAsync(条件或查询, ct)` | `Maybe<TEntity>` | 按排序取第一行，没有写排序时按标识 |
| `AnyAsync(条件或查询, ct)` | `bool` | 有没有匹配的行 |
| `CountAsync(条件, ct)` | `long` | 直接用条件计数 |
| `FindMapAsync(ids, ct)` | `IReadOnlyDictionary<TKey, TEntity>` | 按标识集合查找，结果按标识索引 |
| `UpdateWhereAsync(条件或查询, set, [options], ct)` | `Result<long>` | 改满足条件的行，返回行数 |
| `PurgeWhereAsync(条件或查询, ct)` | `Result<long>` | 物理删除满足条件的行，返回行数 |
| `FindForUpdateAsync(id, ct)`、`FindManyForUpdateAsync(ids, ct)` | 同 `FindAsync`、`FindManyAsync` | 读取并锁住这些行，到事务结束才放开 |

```csharp
// 一次读全：条件要足够窄，结果都会放进内存
var codes = await banks.ListAllAsync(b => b.Country == country, ct);

// 三个月前的草稿全部作废：一条 UPDATE，不逐行读写
var voided = await orders.UpdateWhereAsync(
    o => o.State == OrderState.Draft && o.CreatedAt < before,
    set => set.Set(o => o.State, OrderState.Void).Set(o => o.Attempts, o => o.Attempts + 1),
    ct);

// 过期的记录物理删除
var purged = await logs.PurgeWhereAsync(l => l.CreatedAt < before, ct);

// 先锁住再改：别的事务要改这一行就等着
var stock = await stocks.FindForUpdateAsync(id, ct);
```

按条件写入与逐个写入的区别：

- **条件**：租户与实体过滤器照常加上，查得到的行才改得到。更新只改未删除的行；删除不看软删除，已打标的行也一起删，而且总是物理删除，软删除实体要打标就用 `RemoveRangeAsync`。
- **一行没有改到是成功**，返回 0。要「恰好改到一行」就判断行数，条件里带上旧状态便是一次抢占。
- **维护的字段**：更新写入修改时间与新的并发戳，手里还拿着旧实例的调用方再更新会得到 `PERSISTENCE_CONFLICT_001`。同一条语句改到的行共用一个新戳。只改计数、心跳这类不算修改的列，传 `new UpdateWhereOptions { AsModification = false }`，两者都不动，也不记差异日志。
- **不能设置的列**：标识、租户、创建与修改时间、并发戳、删除标记由仓储维护，设置它们抛出 `ArgumentException`；一列只能设置一次。
- **表达式读到的是改之前的值**：`Set(o => o.Attempts, o => o.Attempts + 1)` 在一条语句里加一，不会丢失并发的更新。
- **没有领域事件**：没有取出实体，也就没有聚合可以发事件。
- **唯一键**：撞上唯一索引时数据库的异常原样抛出，不翻译成 `PERSISTENCE_CONFLICT_003`，工作单元随后只能回滚。
- **已取出的实例不更新**：手里的实例还是旧值，要新值就重新读。
- **查询**：能带时间范围提示与 `IncludeDeleted`（只对删除有意义），带排序、分页或对更新带 `IncludeDeleted` 抛出 `ArgumentException`。条件必须写，要改全部就明写恒真的条件。

锁行读取只在写事务里有意义：调用即开事务，只读操作里以 `PERSISTENCE_UNEXPECTED_001` 失败。一次锁多行按标识的次序加锁，避免两个事务互相等待；数据库自己选了别的执行计划时次序可能不同。内存实现与 SQLite 没有行锁：内存实现提交时发现行被改过就以冲突失败，SQLite 靠数据库级的写锁。

按条件写入与锁行读取是可选能力（`IConditionalRepository<TEntity>`、`ILockingRepository<TEntity, TKey>`），框架的三个 Provider 都支持；第三方 Provider 没有实现时，按条件写入返回 `PERSISTENCE_UNAVAILABLE_008`，锁行读取抛出携带它的 `FrameworkException`，不会退回成逐行读写。

## 软删除与租户过滤

两项过滤都由仓储显式施加在每个查询上，不依赖 ORM 的全局查询过滤器，`FindAsync`、`FindManyAsync`、`ListAsync` 与 `CountAsync` 的行为一致。

- 实现 `ISoftDeletable` 的实体：删除只打标；查询默认排除，`IncludeDeleted = true` 时包含。已软删除的实体不能经仓储恢复，需要恢复时用 Provider 的客户端。
- 实现 `IMultiTenant` 的实体：当前租户是工作单元的 `Options.TenantId`，管道里取自 Tenant 阶段写入的安全上下文。新增时写入当前租户；查询只返回同一租户的行，租户按序数比较；没有当前租户的调用看不到任何多租户实体，新增返回 `PERSISTENCE_VALIDATION_001`。要跨租户看数据，用 Provider 的客户端直接查。
- 新增时的重复判定不看可见性：已软删除或属于其他租户的同键行同样与新标识冲突。
- 租户只在新增时写入：更新与删除沿用存储的租户，不能借更新把实体搬到别的租户。

直接用 Provider 客户端查询时，仓储的这两项过滤不会自动带上：

| 入口 | 租户 | 软删除 | 实体过滤器 |
| --- | --- | --- | --- |
| 仓储 | 自动 | 自动 | 自动 |
| EF Core 的 `DbContext`（工作单元里） | 自动（模型上的租户查询过滤器） | 自己加 | 自己加 |
| SqlSugar 的 `unitOfWork.VisibleAsync<TEntity>(filters, ct)` | 自动 | 自动 | 自动 |
| 直接用 `ISqlSugarClient` | 自己加 | 自己加 | 自己加 |

两个关系型 Provider 的直查细节见 [EF Core Provider](/persistence/entity-framework-core) 与 [SqlSugar Provider](/persistence/sqlsugar)。`Persistence.Generators` 生成的 `<实体>Filters` 规约让你用同一条件补上，也能在内存里筛一批已取出的实体：

```csharp
// 内存里筛一批已经取出的订单
var active = loaded.Where(OrderFilters.ActiveFor("acme").IsSatisfiedBy).ToList();

// 直接查 DbContext 时没有仓储的过滤，用同一条规约补上
var count = await db.Set<Order>().Where(OrderFilters.ActiveFor("acme").Criteria).CountAsync(cancellationToken);
```

生成物的全部成员见 [Persistence.Generators 的使用示例](/packages/persistence-generators#使用示例)。租户如何解析见[租户解析与隔离](/multi-tenancy/resolution)，按租户分库时连接怎么选见[租户分片与分库](/multi-tenancy/sharding)。

## 实体过滤器

数据范围、归属、可见性这类行级限制按实体登记成过滤器，仓储与租户过滤一样自动施加，不用在每个查询里手写。下例让普通用户只看自己提交的工单，客服看全部：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Primitives;

namespace SimpleApp.Support;

public sealed class Ticket : IEntity<Guid>, IMultiTenant, ISoftDeletable
{
    public Guid Id { get; init; }

    public string TenantId { get; set; } = string.Empty;

    public string OwnerId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public bool IsDeleted { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

// 普通用户只看自己提交的工单，客服看全部
public sealed class OwnTicketsFilter : IEntityFilter<Ticket>
{
    public string Name => "ticket-owner";

    public ValueTask<Result<EntityFilterCriteria<Ticket>>> ResolveAsync(EntityFilterContext context, CancellationToken cancellationToken)
    {
        // 管道外（后台任务）没有调用：由过滤器决定给什么条件，这里不限制
        if (!context.Invocation.TryGetValue(out var invocation))
        {
            return ValueTask.FromResult(Result.Success(EntityFilterCriteria.Unrestricted<Ticket>()));
        }

        var principal = invocation.GetSecurity().Principal;
        var criteria = principal.HasClaim("role", "support")
            ? EntityFilterCriteria.Unrestricted<Ticket>()
            : principal.Id is { } userId
                ? EntityFilterCriteria.Where<Ticket>(t => t.OwnerId == userId)
                : EntityFilterCriteria.Nothing<Ticket>();
        return ValueTask.FromResult(Result.Success(criteria));
    }
}
```

在特性的 `Configure` 里（或 `AddXiHan()` 之前）登记：

```csharp
services.AddEntityFilter<Ticket, OwnTicketsFilter>();
```

| 类型 | 说明 |
| --- | --- |
| `IEntityFilter<TEntity>` | `Name`（不能为空白，同名可用在多个实体上，暂停按名）与 `ResolveAsync(EntityFilterContext, ct)` |
| `EntityFilterContext` | `Services`（作用域的服务）与 `Invocation`（`Maybe<InvocationContext>`，管道外为空） |
| `EntityFilterCriteria` | `Unrestricted<T>()` 不限制、`Nothing<T>()` 一行都不匹配、`Where<T>(规约或表达式)` |
| `EntityFilters` | 作用域服务：`CriteriaAsync<T>(ct)` 取合并后的条件（不限制时为 `null`）、`Suspend(name, reason)`、`IsSuspended(name)` |
| `IEntityFilterBypassObserver` | `OnSuspended(EntityFilterBypass)`，`EntityFilterBypass` 带 `Filter`、`Reason`、`Invocation` |
| `AddEntityFilter<TEntity, TFilter>()`、`AddEntityFilterBypassObserver<T>()` | 登记过滤器与观察者（都是作用域服务） |

行为：

- 一个作用域（一次调用）对每个实体的每个过滤器只解析一次；一个实体有多个过滤器时取与。
- 仓储的 `FindAsync`、`FindManyAsync`、`ListAsync`、`CountAsync` 与更新、删除（含批量）取行时都施加。范围外的行读不到，更新与删除返回 `PERSISTENCE_NOTFOUND_001`，不透露这一行存在。`AddAsync` 不核对新实体；`IncludeDeleted` 不放开过滤器。
- 规约既要能翻译成 SQL，也要能在内存里判定（内存实现与 EF Core 对已跟踪实体在内存里判定），只用相等、比较、`Contains`、与或非这类两边都认的写法。
- 过滤器返回失败时，调用以它的错误结束、写入回滚，不当作不受限，也不当作空结果。

确实要越过过滤器时按名暂停，必须写原因。注入 `EntityFilters`，在 `using` 块里调用：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Support;

public sealed record CountAllTicketsRequest(string Reason);

public sealed record CountAllTicketsResponse(long Total);

[Operation("tickets.count-all", Permission = "orders.read")]
public sealed class CountAllTickets(IRepository<Ticket, Guid> tickets, EntityFilters filters) : IOperation<CountAllTicketsRequest, CountAllTicketsResponse>
{
    public async ValueTask<Result<CountAllTicketsResponse>> HandleAsync(CountAllTicketsRequest request, InvocationContext context)
    {
        // 按名暂停 ticket-owner，必须写原因；释放即恢复。租户与软删除过滤不受影响
        using (filters.Suspend("ticket-owner", request.Reason))
        {
            var total = await tickets.CountAsync(EntityQuery.All<Ticket>(), context.CancellationToken);
            return new CountAllTicketsResponse(total);
        }
    }
}
```

暂停可以嵌套，层数归零才恢复；名字或原因为空白抛出 `ArgumentException`。每次暂停记一条 Information 日志，并同步通知 `AddEntityFilterBypassObserver<T>()` 登记的观察者，应用在那里写审计：

```csharp
public sealed class TicketAuditObserver : IEntityFilterBypassObserver
{
    public void OnSuspended(EntityFilterBypass bypass)
    {
        // 写审计：bypass.Filter、bypass.Reason、bypass.Invocation
    }
}
```

绕开仓储直接查库时用 Provider 的直查入口：SqlSugar 是 `unitOfWork.VisibleAsync<TEntity>(filters, ct)`；EF Core 用 `EntityFilters.CriteriaAsync<TEntity>(ct)` 取合并后的规约自己 `Where`。

## 规约里的字符串匹配

规约里字符串的 `Contains`、`StartsWith`、`EndsWith` 按字面匹配，与 .NET 的语义一致：关键字里的 `%`、`_`、`[`、反斜杠不是通配符或转义符，`o.Name.Contains("t_2")` 不会命中 `budgetx2026`。大小写一个库一套规则，不统一成区分或不区分：

| 存储 | 大小写 |
| --- | --- |
| 内存实现 | 区分；按 .NET 自身的语义，相等与 `Contains` 按序数，不带比较方式的 `StartsWith`、`EndsWith` 按当前区域性 |
| SQLite（两个关系型 Provider） | 译成带转义的 `LIKE`，只对 ASCII 字母不区分 |
| PostgreSQL、Oracle | 区分 |
| MySQL、SQL Server | 按列的排序规则 |

要跨库一致地不区分大小写，存一列折叠后的值（如 `ToLowerInvariant()`）并对它匹配。要通配时不用这三个方法：SqlSugar 用 `SqlFunc.Like`，EF Core 用 `EF.Functions.Like`，模式由调用方给出、不转义。

按字面匹配只在验证过的 SQLite、PostgreSQL、MySQL、SQL Server、Oracle 上。SqlSugar 的其他兼容库（TiDB、OceanBase、openGauss、人大金仓、达梦等）与运行时数据源沿用 SqlSugar 自身的翻译，关键字里的 `%`、`_` 仍是通配符。

## 进阶与大型项目

- **深分页用键集分页**：`Skip` 很大时数据库仍要数过前面的行。按已排序的键往后翻页更便宜，条件也能走索引：

  ```csharp
  // 按已排序键往后翻页：比大 Skip 便宜，条件走索引
  DateTimeOffset lastSeen = DateTimeOffset.UtcNow;
  var next = EntityQuery.All<Order>()
      .Where(Specification.Of<Order>(o => o.CreatedAt < lastSeen))
      .OrderBy(static o => o.CreatedAt, descending: true)
      .Page(0, 200);
  ```

  `lastSeen` 取上一页最后一行的排序键；排序键可能重复时再叠加 `Id` 作第二排序键并一起比较。
- **总数按需算**：`CountAsync` 在大表上与查询本身一样贵。列表页能接受「有下一页」时，多取一行判断，不必每次计数。
- **避免 N+1**：一批标识的读取用 `FindManyAsync` 一次取回，不在循环里 `FindAsync`；写入同理用批量方法。架构测试守护框架自身的这一条，应用也照做。
- **批量写入分批提交**：批量方法没有条数上限，但一次调用就是一个事务。几万行以上的导入拆成多次调用（或后台任务里多次 `UnitOfWorkScope.RunAsync`），每批几百到几千行，事务短、锁少、失败重来的代价小。
- **热点聚合的并发**：同一行被频繁更新（库存、计数器）时，带并发戳的聚合会频繁冲突。把热点拆成独立的小聚合，或改用追加记录再汇总，比加重试更稳。
- **按条件批量改**：「把三个月前的草稿全部作废」这类操作用 `UpdateWhereAsync` 一条语句做完，不要先读出再逐行更新上万行，见[常用方法与按条件写入](#常用方法与按条件写入)。行数很多时按时间或标识切成几段，每段一个事务，锁少、失败重来的代价小。

## 扩展与二次开发

- **行级数据范围**：实现 `IEntityFilter<TEntity>` 并登记，见上文[实体过滤器](#实体过滤器)；越过过滤器的审计实现 `IEntityFilterBypassObserver`。
- **常用查询起名**：写注入仓储的服务类或起名的规约类，见[持久化与 Provider 的扩展与二次开发](/persistence/overview#扩展与二次开发)。
- **写自己的 Provider 的仓储**：查找、查询、计数施加软删除、租户与 `EntityFilters.CriteriaAsync<TEntity>` 的条件；写入用 `PersistenceConventions` 维护协议字段；批量方法逐项返回结果；`ListAsync` 开头调用 `query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure()` 拒绝不认识的查询版本，`query.Unbounded` 为真时不分页。按条件写入与锁行读取另外实现 `IConditionalRepository<TEntity>` 与 `ILockingRepository<TEntity, TKey>`。完整清单见 [Persistence.Abstractions 的扩展点](/packages/persistence-abstractions#扩展点)，用 `RepositoryConformance` 验证，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 为什么分页的 `take` 最多 1000

这是对无界查询的保护：超过上限不是截断而是拒绝，防止一个漏写分页的查询拉回整张表。确实要全部、行数又有限时用 `ListAllAsync`，它是明写的「读全」；几十万行的导出用 Provider 的客户端流式读取。

### `FindAsync` 找不到刚刚新增的实体

同一工作单元里的写入对随后的读取可见；找不到通常是可见性条件不同：实体属于别的租户（新增时租户被覆盖成当前租户）、已被软删除，或被实体过滤器挡住。在另一个调用里找不到，检查新增的那个调用是否成功提交。

### 更新时报 `PERSISTENCE_CONFLICT_001`，但没有别人改过

更新的是游离实例，实例上的 `ConcurrencyStamp` 不是最新的：前端没有把戳带回来，或同一批里同一标识出现了两次（第一次更新已刷新了戳）。先 `FindAsync` 再修改，或把最新的戳带回来。

### 批量删除返回了 `PERSISTENCE_NOTFOUND_001`

传入的实体里有已软删除、不可见或在同一批里重复的项。用 `FindManyAsync` 取回的实体去删，就只包含可见且不重复的项。

## 延伸阅读

- 下一页：[工作单元与事务](/persistence/unit-of-work)，讲事务怎样开启、提交与回滚，以及在管道外怎样自己开工作单元
- 相关页：[领域模型](/persistence/domain)、[标识生成](/persistence/identifiers)、[建表约定与索引](/persistence/schema)、[租户解析与隔离](/multi-tenancy/resolution)
- 相关包：[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.InMemory](/packages/persistence-inmemory)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.Generators](/packages/persistence-generators)
- 错误码：[Persistence.Abstractions 的错误码表](/packages/persistence-abstractions#错误码)
- 规范：RFC-0005《领域协议与持久化》、`conventions/batch-first.md`《批量优先》
- 外部：[处理并发冲突（EF Core）](https://learn.microsoft.com/zh-cn/ef/core/saving/concurrency)、[乐观并发控制（维基百科）](https://zh.wikipedia.org/wiki/乐观并发控制)
