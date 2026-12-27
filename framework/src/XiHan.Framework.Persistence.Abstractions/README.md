# XiHan.Framework.Persistence.Abstractions

## 关于

`XiHan.Framework.Persistence.Abstractions` 定义持久化的契约：仓储 `IRepository<TEntity, TKey>`、查询 `EntityQuery<T>`、工作单元 `IUnitOfWork`、实体登记与标识生成。一般由 Provider 包带入，业务代码只依赖本包，换 Provider 不改代码；写自定义 Provider 时直接引用。

## 主要特性

* 仓储是聚合的集合视图，可恢复的失败以 `Result` 返回，批量方法逐项返回结果
* 工作单元由框架在 Transaction 阶段自动开启、提交或回滚，数据库事务延迟到第一次写入才开
* 用 `[EntityIndex]` 在实体类上声明索引，各 Provider 建出同名索引
* 实体过滤器：按实体登记行级过滤（数据范围、归属），仓储读与改删时自动施加，按名暂停要带原因
* 标识生成：GUID v7，可选雪花 `long` 标识

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Persistence.Abstractions
```

### 使用

先登记实体并装配一个 Provider（Standard 自带内存实现），再注入仓储读写。仓储只在调用的工作单元里工作。

```csharp
builder.Services.AddRepository<Order, Guid>();
builder.AddXiHan(x => x.UseStandardProfile());

public sealed class OrderCatalog(IRepository<Order, Guid> orders)
{
    public ValueTask<IReadOnlyList<Order>> LargestAsync(int minAmount, CancellationToken ct)
        => orders.ListAsync(
            EntityQuery.All<Order>()
                .Where(Specification.Of<Order>(o => o.Amount >= minAmount))
                .OrderBy(static o => o.Amount, descending: true)
                .Page(0, 20),
            ct);
}
```

仓储与工作单元的异步方法都返回 `ValueTask`，直接 `await` 即可。一个返回值只能消费一次：要交给只收 `Task` 的接口（`Task.WhenAll`、`Func<Task>` 参数）、存起来稍后再等或等待多次时，在调用点先 `.AsTask()`。

后台循环、单例存储与健康探针不在调用里，没有 Transaction 阶段替它们开工作单元，用 `UnitOfWorkScope` 在新作用域里开：返回成功即提交，返回失败或抛出即回滚。

```csharp
var count = await UnitOfWorkScope.RunAsync(
    services,
    new UnitOfWorkOptions { IsReadOnly = true },
    async (scoped, ct) => Result.Success(
        await scoped.GetRequiredService<IRepository<Order, Guid>>().CountAsync(EntityQuery.All<Order>(), ct)),
    logger,
    cancellationToken);
```

需要 `long` 标识时显式装配雪花特性；多实例部署要给每个实例配置互不相同的 `XiHan:Persistence:Snowflake:WorkerId`，或装配跨进程的分布式缓存：

```csharp
builder.AddXiHan(x => x.UseStandardProfile().UseFeature<SnowflakeIdFeature>());
```

## 主要类型

此库提供的主要类型：

* `IRepository<TEntity, TKey>`：查找、查询、计数、新增、更新、删除及批量版本
* `EntityQuery<T>`：过滤、排序、分页
* `IUnitOfWork`：事务边界与当前租户
* `UnitOfWorkScope`：管道之外（单例存储、后台循环、健康探针）在新作用域里开工作单元执行，成功提交、失败或抛出回滚；取工作单元之前要绑定租户分片时用带 `prepare` 的重载
* `EntityIndexAttribute`、`LongTextAttribute`：声明索引与长文本列
* `IEntityFilter<TEntity>`、`EntityFilters`：登记行级过滤，按名暂停
* `DataSourceRegistry`、`ISchemaReader`：运行时数据源与库结构读取，由 SqlSugar 实现支持
* `IEntityCatalog`：已登记实体的目录
* `IIdGenerator<TKey>`、`SnowflakeIdFeature`：标识生成与雪花标识

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/persistence-abstractions)

## 相关包

* 内存实现：[XiHan.Framework.Persistence.InMemory](https://www.nuget.org/packages/XiHan.Framework.Persistence.InMemory)
* EF Core 实现：[XiHan.Framework.Persistence.EntityFrameworkCore](https://www.nuget.org/packages/XiHan.Framework.Persistence.EntityFrameworkCore)
* SqlSugar 实现：[XiHan.Framework.Persistence.SqlSugar](https://www.nuget.org/packages/XiHan.Framework.Persistence.SqlSugar)
* 一致性套件：[XiHan.Framework.Persistence.Conformance](https://www.nuget.org/packages/XiHan.Framework.Persistence.Conformance)

## 反馈与贡献

`XiHan.Framework.Persistence.Abstractions` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
