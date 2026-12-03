来源：https://framework.docs.xihanfun.com/packages/localization-database

# XiHan.Framework.Localization.Database

`localization.resources@1` 的数据库 Provider：翻译以实体 `MessageTranslation` 经仓储读写，宿主就绪后装进内存快照，写入后经 `ICache` 里的版本戳让所有实例重新加载，数据库里的翻译优先于嵌入的语言文件。需要在运行期修改译文、由运营人员维护翻译的应用使用它。读完你能装配它、写一个修改译文的操作，并让多实例部署及时看到新译文。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Localization.Database` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `localization.resources@1`（`role: provider`）；依赖 `kernel.hosting@1`、`persistence.relational@1`、`caching.local@1` |
| 特性入口 | `DatabaseLocalizationFeature`（清单 ID `xihan.localization.database`） |
| 配置节 | `XiHan:Localization`、`XiHan:Localization:Database` |
| 依赖 | `XiHan.Framework.Localization.Abstractions`、`XiHan.Framework.Persistence.Abstractions`、`XiHan.Framework.Caching.Abstractions` |
| AOT | 包本身兼容；实际取决于所选的持久化 Provider，见[包的 AOT 兼容性](/common/serialization#包的-aot-兼容性) |
| 稳定性 | Preview |

## 概念

本包是显式 Provider，装配后顶替默认的 `Localization.InMemory`：两者同时出现时内存实现被顶替，不装配。它自己注册原语层与内核的语言文件目录，读取同样的 `LocalizationOptions`，并把 `DatabaseMessageLocalizer` 登记为 `IMessageLocalizer` 与 `IMessageResolver`。

`DatabaseMessageLocalizer` 的查找规则：沿回退链的每个区域，先查数据库快照，再按注册顺序查嵌入的目录；其余语义（回退链、按命中区域的文化格式化、缺键或缺参数时退回描述）与内存实现一致。所以数据库只需要存运营改过的条目，其余照常用嵌入的语言文件。快照是不可变的整份替换，读取不加锁。

翻译的加载由 `MessageTranslationLoader` 负责：宿主进入服务状态后经完整管道首次加载（仓储要求在 Transaction 阶段内读）。之后三种情况重新加载：`ICache` 里的版本戳 `localization:translations:version`（常量 `VersionCacheKey`）变了，每个实例按 `ChangeCheckInterval` 核对；本实例写入后立即唤醒；按 `RefreshInterval` 周期刷新兜底。查找是同步的，翻译仍在进程内快照里，`ICache` 只承载跨实例的信号。写入经作用域服务 `MessageTranslationStore`，批量逐项返回结果，提交之后换版本戳。

> 图：翻译在数据库里，跨实例只传一个版本戳：写入提交后换版本戳，各实例按核对间隔发现变化就整份重新加载，周期刷新兜底

### 与内存实现怎么选

- 译文需要在运行期修改，或由管理界面维护：用本包。
- 文案随程序集发布就够了：用默认的 [Localization.InMemory](/packages/localization-inmemory)。

本包需要一个提供 `persistence.relational@1` 的持久化 Provider（EF Core、SqlSugar，开发时也可以是内存持久化），以及一个提供 `caching.local@1` 的缓存 Provider（Standard / Full 组合包已带 `InMemoryCachingFeature`，自己挑特性的宿主要加上它）。多实例部署要让写入立即传到每个实例，装 `Caching.Redis` 与 `Caching.Hybrid`：只装 Redis 时 `ICache` 仍是进程内的，其他实例只能等周期刷新。

## 快速开始

```bash
dotnet add package XiHan.Framework.Localization.Database
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。以 EF Core 加 SQLite 为例，装配只多一行 `UseFeature<DatabaseLocalizationFeature>()`：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new EntityFrameworkCorePersistenceFeature<AppDbContext>(static (binding, options) => options.UseSqlite(binding.ValueOrThrow().Value)))
    .UseFeature<DatabaseLocalizationFeature>());
```

把实体加进应用的 `DbContext` 并应用持久化约定，`(Key, Locale)` 的唯一索引由实体上的 `[EntityIndex]` 建出：

```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MessageTranslation>();
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

连接串与建表方式见[持久化与 Provider](/persistence/overview)。启动后数据库里还没有任何行时，文案全部来自嵌入的语言文件；写入一条 `zh-CN` 的译文后，下一次中文请求就用新译文。写入的操作见下文[使用示例](#使用示例)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Localization:Database:ChangeCheckIntervalSeconds` | 非负数（秒，可带小数） | `1` | 核对翻译版本戳的间隔；`0` 不核对，其他实例只靠周期刷新看到写入 |
| `XiHan:Localization:Database:RefreshIntervalSeconds` | 非负数（秒，可带小数） | `300` | 周期刷新的间隔，兜住绕过 `MessageTranslationStore` 直接改表与版本戳丢失；`0` 关闭周期刷新 |
| `XiHan:Localization:Database:MaxTranslations` | 正整数 | `100000` | 快照的条数上限，超出的不加载并记警告 |

```json
{
  "XiHan": {
    "Localization": {
      "DefaultLocale": "en-US",
      "Database": { "ChangeCheckIntervalSeconds": 1, "RefreshIntervalSeconds": 300, "MaxTranslations": 100000 }
    }
  }
}
```

启用的区域与默认区域（`XiHan:Localization:DefaultLocale`、`Locales`）见 [Localization.Abstractions](/packages/localization-abstractions#配置)。值不合法（不是数、为负、`MaxTranslations` 不是正整数）时装配阶段抛出 `ArgumentException`。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `DatabaseLocalizationFeature` | 特性入口（`IHostedFeature`）；常量 `HealthName` = `localization.database.translations` |
| `DatabaseLocalizationOptions` | `RefreshInterval`（缺省 5 分钟，`null` 不周期刷新）、`ChangeCheckInterval`（缺省 1 秒，`null` 不核对版本戳）、`MaxTranslations`；`FromConfiguration`；常量 `ConfigurationSection` |
| `DatabaseMessageLocalizer` | 实现 `IMessageLocalizer` 与 `IMessageResolver`（`Negotiate` 按启用列表协商调用方区域，内核据此安装调用链的消息作用域）；`TranslationCount` 是当前快照的条数 |
| `Translations.MessageTranslation` | 实体：`Id`（`Guid`）、`Key`（最长 256）、`Locale`（最长 35，即 `LocaleName.MaxLength`）、`Template`（长文本）、`ModifiedAt` |
| `Translations.MessageTranslationEntry` | 要写入的一条：键、区域、模板；构造时校验 |
| `Translations.MessageTranslationKey` | 自然键：键与区域；构造时校验 |
| `Translations.MessageTranslationStore` | 作用域服务：`UpsertAsync(entries, ct)` 与 `RemoveAsync(keys, ct)` 返回与入参同序的 `IReadOnlyList<Result>`，`ListAsync(locale, skip, take, ct)` 返回 `IReadOnlyList<MessageTranslation>`，三个都是 `ValueTask`；实现 `IAsyncDisposable`，写过翻译就在作用域释放时（提交之后）调用 `PublishChangeAsync` |
| `Translations.MessageTranslationLoader` | 单例：`ReloadAsync(ct)` 返回 `Result`（只重新加载本实例）、`PublishChangeAsync(ct)`（换版本戳并唤醒本实例，让所有实例重新加载）、常量 `VersionCacheKey`、`LastLoadedAt`、`LastError`，同时是健康项的贡献者 |
| `LocalizationMessages` | 本包的消息键与目录（目录名 `localization.database`） |

## 使用示例

写入与删除放在操作里（`MessageTranslationStore` 只能在调用的 Transaction 阶段内使用），完整的操作写法见[全球化和本地化](/common/localization#数据库翻译-provider)：

```csharp
// 在操作的 HandleAsync 里：一次批量写入，逐项结果与入参同序
var written = await store.UpsertAsync(
[
    new MessageTranslationEntry("orders.order.not_found", "zh-CN", "订单 '{id}' 找不到。"),
    new MessageTranslationEntry("orders.order.not_found", "zh-TW", "訂單 '{id}' 找不到。"),
], context.CancellationToken);

var removed = await store.RemoveAsync([new MessageTranslationKey("orders.order.not_found", "ko-KR")], context.CancellationToken);
// 数据库里没有这一行：removed[0].Error?.Code == "LOCALIZATION_NOTFOUND_001"

// 管理界面分页列出某个区域的译文：按键排序，一页最多 1000 条
var page = await store.ListAsync("zh-CN", skip: 0, take: 100, context.CancellationToken);
```

经 `MessageTranslationStore` 的写入不用再手动重新加载：调用提交之后，本实例立即重新加载，其他实例在 `ChangeCheckInterval` 内重新加载。运维脚本绕过它直接改了表时，让所有实例重新加载：

```csharp
try
{
    // 换版本戳并唤醒本实例；其他实例在下一次核对时重新加载
    await loader.PublishChangeAsync(cancellationToken);
}
catch (FrameworkException exception) when (exception.Code == CachingErrors.StoreUnavailable)
{
    // 缓存后端不可达：本实例照常重新加载，其他实例等周期刷新
    logger.LogWarning(exception, "Publishing the translation change failed.");
}
```

只想重新加载本实例并拿到结果时用 `ReloadAsync`，失败时快照保持不变、健康项为 Degraded。

## 行为与限制

- **加载**：宿主进入服务状态后首次加载，之前只有嵌入目录的文案；按 ID 分页读取，每页 1000 条，读到 `MaxTranslations` 条为止（到上限时记一条警告），整份替换快照。
- **刷新**：后台循环按 `ChangeCheckInterval` 核对版本戳，变了就重读；被本实例的写入唤醒时立即重读；`RefreshInterval` 到点时不看版本戳直接重读。两者都关闭时只在被唤醒时重读。重新加载彼此串行，后开始的读到的不早于先开始的。读版本戳遇到缓存后端故障时跳过这次核对并记警告，靠周期刷新收敛。装了两级缓存时核对版本戳是本机一级缓存命中，不出进程。
- **手动重新加载**：`ReloadAsync` 立即重读本实例，只能在宿主服务期间调用；`PublishChangeAsync` 换版本戳并唤醒本实例，缓存后端故障时本实例照常重新加载，然后抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`。
- **失败**：加载失败时保留上一份快照，失败记在 `LastError` 并写一条警告日志。
- **健康**：健康项 `localization.database.translations` 由加载器按最近一次加载的结果报告，不另起探测：还没加载过为 Started，成功为 Ready，最近一次失败为 Degraded（携带那次的错误），应用仍在服务。
- **写入**：`UpsertAsync` 先按 (键, 区域) 取回已有的行（键每 1000 个一批、结果分页读完），已有的更新、没有的新增，再用仓储的批量方法写入；同一批里重复的键与区域后者覆盖前者，各项结果指向同一行。同一键与区域再写一次是更新，不会写出第二行。表上 `(Key, Locale)` 的唯一索引兜住并发：两个调用同时新增同一个键与区域，后插入的那一批返回 `PERSISTENCE_CONFLICT_003`、调用回滚，重试按更新处理；内存持久化不建索引、不校验唯一性。
- **删除与列举**：`RemoveAsync` 按顺序逐项删除，同一批里同一个键第二次出现时报告不存在。`ListAsync(locale, skip, take)` 按键、再按区域排序分页，`locale` 为 `null` 时列全部；`take` 超过 1000 时构造查询即抛出携带 `PERSISTENCE_VALIDATION_005` 的异常，调用里转为同码的校验失败。
- **提交与版本戳**：写入在调用的事务提交后才落库，所以 `MessageTranslationStore` 在作用域释放时（调用已提交）才换版本戳：本实例立即重新加载，其他实例在 `ChangeCheckInterval` 内重新加载。回滚之后换版本戳只多一次无害的重新加载。换版本戳遇到缓存后端故障只记错误日志、不让调用失败：写入已经提交，本实例照常重新加载，其他实例等周期刷新。在同一个操作里紧接着 `ReloadAsync` 读不到未提交的行。
- **校验**：`MessageTranslationEntry` 要求键符合消息键文法、模板非空白，区域规范化大小写，不合法抛出 `ArgumentException`。`Locale` 列最长 35 个字符，与区域名文法的上限 `LocaleName.MaxLength` 一致，合法的区域名都能写入。
- 通过 `Localization.Conformance` 的 `MessageLocalizerConformance`。

| 错误码 | 含义 |
| --- | --- |
| `LOCALIZATION_NOTFOUND_001` | 删除时数据库里没有这条翻译 |
| `PERSISTENCE_CONFLICT_003` | 并发新增同一个键与区域，唯一索引冲突，调用回滚 |
| `CACHING_UNAVAILABLE_001` | `PublishChangeAsync` 换版本戳时缓存后端不可达（本实例已重新加载） |

## 进阶与大型项目

- **数据库只存改过的条目**：嵌入的语言文件仍是默认译文、随版本发布；运营在管理界面里只覆盖要改的键。删除数据库里的一行就回到嵌入的译文。
- **多实例**：装 `Caching.Redis` 加 `Caching.Hybrid`，写入后各实例在 `ChangeCheckIntervalSeconds` 内生效；`RefreshIntervalSeconds` 保留一个较长的值兜底。实例很多时可以把核对间隔调大（如 5 秒），核对是一级缓存命中，本身很便宜。
- **批量导入**：一次 `UpsertAsync` 写入整批，结果与入参同序逐项给出；一个作用域里不论写了几批，提交后只换一次版本戳。数量很大时分批调用操作，每批一个事务。
- **容量**：翻译常驻内存，`MaxTranslations` 是快照的上限；到上限时只加载前面的条目并记警告，调大上限前评估实例内存。
- **监控**：把健康项 `localization.database.translations` 接进就绪检查与告警；Degraded 说明最近一次加载失败，应用仍在用上一份快照。
- **权限**：修改译文的操作要声明权限（如 `translations.write`），模板会原样出现在 Problem Details 与界面上，只开放给可信的运营人员。

## 扩展

- 换数据库：本包只经仓储访问数据，换成任何提供 `persistence.relational@1` 的持久化 Provider 都不用改本包。
- 换存储形态（例如从配置中心读译文）：写一个新的 `localization.resources@1` Provider，见 [Localization.Abstractions 的扩展点](/packages/localization-abstractions#扩展点)。
- 自己维护翻译表的工具：直接改表后调用 `MessageTranslationLoader.PublishChangeAsync`，让各实例重新加载。

## 常见问题

### 写入后别的实例过了好几分钟才生效

各实例没有共享 `ICache`：只装了内存缓存或只装 Redis 时版本戳不跨进程，别的实例只能等 `RefreshIntervalSeconds` 的周期刷新。装 `Caching.Redis` 与 `Caching.Hybrid`。

### 写入成功了，同一个操作里读到的还是旧译文

写入要等调用提交后才落库、才换版本戳，同一个操作里 `ReloadAsync` 读不到未提交的行。下一次调用就是新译文。

### 健康检查报 Degraded

最近一次加载失败，上一份快照仍在生效。看 `MessageTranslationLoader.LastError` 与警告日志，通常是数据库不可达；恢复后下一次核对或周期刷新会自动重新加载。

### 能只覆盖某一种语言吗

可以。数据库只需要有要改的那个区域的行，其他区域照常走嵌入的语言文件与回退链。

## 延伸阅读

- [全球化和本地化](/common/localization)
- [Localization.Abstractions](/packages/localization-abstractions)、[Localization.InMemory](/packages/localization-inmemory)
- [持久化与 Provider](/persistence/overview)
- [两级缓存与键管理](/caching/hybrid)
