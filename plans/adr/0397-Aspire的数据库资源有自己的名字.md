# ADR-0397 Aspire 的数据库资源有自己的名字

## 状态

已采纳。改动范围：
- `Cli`：`AspireGenerator` 给数据库资源另起名字，资源名重复时改名（提交 1de8330a1）。
- 测试：`Cli.Tests` 的 `PackagerTests` 加 `Aspire_ResourceNamesAreUnique`。
- 规范：`packaging/app-manifest.md`「映射」与 RFC-0016 写明资源名怎么取，`CHANGELOG.md` 记一条 MINOR。
- 文档：`deployment/pack.md`、更新日志。

清单的字段、错误码与命令行参数都不变。

## 日期

2026-12-19

## 背景

清单里有 `connection:relational` 绑定时，`xihan pack` 生成的 Aspire 代码放进 AppHost，一启动就抛异常。规范的类型表写的就是这种代码，照规范实现的生成器都有这个问题。

## 查明的事实

- **数据库是单独的资源**：`AddPostgres("db").AddDatabase("orders")` 添加 `db` 与 `orders` 两个资源，应用项目也叫 `orders`。
- **重名当场抛出**：Aspire 的 `AddResource` 不分大小写比对名字，重复时抛 `DistributedApplicationException`。读了 9.0.0、13.0.0 与 `main` 三处源码，行为相同；没有真的运行过 AppHost。
- **库名可以另给**：三处的 `AddDatabase` 都有第二个可选参数 `databaseName`，不给时等于资源名。
- **绑定也会与应用同名**：清单不禁止两者相同，这时不论哪种绑定类型都重名。

## 备选

1. **数据库资源叫 `<绑定名>-database`，库名仍是应用名**：采纳。连接串里的库名不变，与 Compose 一致；一个应用有几个关系库绑定时也各不相同。
2. **给应用项目改名**：否决。应用的名字是使用者在 Aspire 面板与服务发现里认的那个，绑定的资源才是附属的。
3. **数据库资源叫 `<应用名>-database`**：否决。有两个关系库绑定时仍然重名。
4. **读清单时拒绝绑定与应用同名**：否决。Compose 与 Kustomize 处理得了这种清单，拒绝会让现在能用的清单失效。

## 决策

1. 应用项目保留应用名，绑定的资源用绑定名，数据库资源用 `<绑定名>-database`，库名以第二个参数给出，仍是应用名。
2. 应用与全部绑定的名字先占住。要用的名字已被占用时加 `-2`，还重复就加 `-3`，依此类推。
3. 按绑定名的序数次序取名，同一份清单每次生成的内容相同。

## 影响

- **使用方**：重新运行 `xihan pack` 就得到能用的文件。注入应用的 `XiHan__Bindings__<绑定名>__…` 不变。手工改过生成文件、按资源名引用数据库的 AppHost，要把名字换成 `<绑定名>-database`。
- **附带的变化**：`WithReference` 注入的 `ConnectionStrings__<资源名>` 跟着资源名变，框架不读它。
- **规范**：改的是已经写明的取值，按 RFC-0024 记 MINOR：照以前的写法生成的 AppHost 启动不了，没有能用的旧形式要兼容；注入应用的绑定值不变，不影响互通（与 ADR-0393 同一判断）。
- **验证**：`PackagerTests` 有五条用例改动前失败，改动后 `Cli.Tests` 190 例全部通过。

## 没有解决的

清单允许绑定名含连续的 `--` 或以 `-` 结尾，Aspire 的资源名不允许，这样的绑定生成的 AppHost 仍会抛 `ArgumentException`。这一条另行处理。
