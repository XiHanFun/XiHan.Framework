来源：https://framework.docs.xihanfun.com/testing/conformance

# 一致性套件与门禁

这一页讲每个子系统的 `<领域>.Conformance` 包怎么用（继承抽象套件类、给出实现），插件协议的黑盒套件 `Plugins.Conformance` 与命令 `xihan plugin verify`，规范向量的回放，以及框架仓库的架构测试与 CI 门禁。读完你能让自己写的 Provider 或插件跑完框架同一套用例，并知道向框架仓库提交代码要过哪些关。前置知识是[单元与集成测试](/testing/basics)。

## 概念

「换 Provider 只改包引用与配置」这句承诺要有人兜底：同一个 `ICacheStore` 契约，内存实现、Redis 实现和 Go 插件实现对过期、批量、并发写入的语义必须一致，否则应用在开发机上跑得好、上线换了 Provider 就出问题。框架为每个子系统抽象配一个一致性套件：一组 xUnit 抽象测试类，Provider 的测试项目继承基类、实现工厂方法，套件里的全部用例随之执行。框架自己的每个默认实现与 Provider 都在仓库里跑同一套用例，自己写的 Provider 也应当继承它。插件协议同理，任何语言写的插件都用同一份黑盒套件验证。

> 图：四道关各守一层：规范向量守输入输出确定的规则，.NET 套件与黑盒套件守实现的行为，架构门禁守仓库的结构

四道关各管一层，按你要做的事选：

| 你在做什么 | 要过的关 |
| --- | --- |
| 给某个抽象写 Provider（.NET） | 对应的 `<领域>.Conformance` 套件，见[快速开始](#快速开始) |
| 写插件（任何语言） | `xihan plugin verify`（不需要 .NET 测试项目）或 `Plugins.Conformance`（.NET 测试项目），见[黑盒套件](#plugins-conformance-与-xihan-plugin-verify) |
| 写另一种语言的 SDK | 规范向量（`xihan-conformance vectors` 与各语言单元测试直接读向量文件），见[规范与多语言](/appendix/spec#一致性测试) |
| 向框架仓库提交代码 | 以上全部，加上[架构测试与门禁](#架构测试与门禁) |

每个套件包只引用 xUnit 的核心与断言包，不带运行器；测试项目要自己引用 `xunit.v3`。各子系统套件的基类、要实现与可覆写的成员、用例覆盖面按子系统列在 [Conformance 包参考](/packages/conformance)。

## 快速开始

按[建测试项目](/testing/basics#建测试项目)建一个 xUnit v3 测试项目，再引用被测 Provider 与对应的 `<领域>.Conformance` 包：

```bash
dotnet add package XiHan.Framework.Caching.Conformance
dotnet add package XiHan.Framework.Caching.InMemory
```

写一个 `public sealed class` 继承基类。`Caching.InMemory` 的测试项目就这样跑完整套缓存用例：

```csharp
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.Conformance;
using XiHan.Framework.Caching.InMemory;

namespace Contoso.Caching.Tests;

public sealed class InMemoryCacheStoreConformanceTests : CacheStoreConformance
{
    protected override ICacheStore CreateStore() => new InMemoryCacheStore(new InMemoryCachingOptions(), TimeProvider.System);
}
```

运行 `dotnet test --project Contoso.Caching.Tests`，套件的每个 `[Fact]` 都作为这个类的用例出现：读写往返、键区分大小写、批量保持顺序、不存在才写只有一个赢家、滑动过期、分布式锁互斥……全部通过才算与默认实现语义一致。某条失败时，失败名就是语义差异所在，按它修 Provider，不要在派生类里跳过。

## 详细用法

### 套件的三种入口

- **直接给出被测对象**：`CacheStoreConformance.CreateStore()`、`PermissionGrantStoreConformance.CreateStoreAsync(grants)`、`MessageLocalizerConformance.CreateLocalizer(catalogs, options)` 这类工厂方法，或 `CreateFixtureAsync()` 返回带被测对象与写入入口的夹具（审计、配置）。
- **给出特性**：持久化、消息的 `CreateFeature()`，调度、工作流、AI 的 `StartAsync(...)` 返回套件的宿主句柄。这类套件自己用 `TestHost` 装配并走完整管道，验证的是 Provider 在真实管道里的行为，不只是接口方法。
- **给出插件的构建产物目录**：`Plugins.Conformance` 的 `PluginDirectory`，见下文。

以特性为入口的套件实现 `CreateFeature()`。内存代理每个宿主一个、两个宿主不共用，所以把多实例用例关掉：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Messaging.InMemory;
using XiHan.Framework.Testing;

namespace Contoso.Messaging.Tests;

public sealed class InMemoryMessageBrokerConformanceTests : MessageBrokerConformance
{
    protected override bool SupportsMultipleInstances => false;

    protected override IFeature CreateFeature() => new InMemoryMessagingFeature();

    // 读出一个主题此刻的死信，不取走：套件靠它核对哪些消息进了死信
    protected override ValueTask<IReadOnlyList<MessageEnvelope>> ReadDeadLettersAsync(TestHost host, string topic, CancellationToken cancellationToken)
    {
        var broker = host.Services.GetRequiredService<InMemoryMessageBroker>();
        return ValueTask.FromResult<IReadOnlyList<MessageEnvelope>>([.. broker.DeadLetters(topic).Select(static delivery => delivery.Envelope)]);
    }
}
```

代理的套件除了特性还要实现 `ReadDeadLettersAsync`：按自己的介质（死信列表、死信队列、死信主题或死信流）读出死信，可以反复调用，还没有死信时返回空列表。套件里有两条用例在处理器正在处理时停止消费：一条在第一次尝试上，一条在最后一次尝试上，被打断的投递都不能进死信，重新开始消费后要再处理一次。尝试号随消息走（消息头、内存里的投递对象）的代理自然通过；靠代理一侧的计数（投递次数、重投次数）得出尝试号的，要在放弃这次投递时把计数退回一次，否则最后一次尝试上被打断的消息回来时已经超过上限、直接进死信。

### 依赖真实服务的套件

依赖真实服务的 Provider 在框架仓库里只在设置了对应环境变量时运行，没有就用 `Assert.SkipWhen` 跳过：

| 环境变量 | 服务 |
| --- | --- |
| `XIHAN_TEST_REDIS` | Redis |
| `XIHAN_TEST_RABBITMQ` | RabbitMQ |
| `XIHAN_TEST_KAFKA` | Kafka |
| `XIHAN_TEST_POSTGRES`、`XIHAN_TEST_POSTGRES_REPLICA` | PostgreSQL（主库与只读副本） |
| `XIHAN_TEST_SQLSERVER`、`XIHAN_TEST_MYSQL`、`XIHAN_TEST_ORACLE` | SQL Server、MySQL、Oracle |
| `XIHAN_TEST_S3` | S3 兼容的对象存储 |
| `XIHAN_TEST_NACOS`（及 `XIHAN_TEST_NACOS_USERNAME`、`XIHAN_TEST_NACOS_PASSWORD`） | Nacos |
| `XIHAN_TEST_QDRANT` | Qdrant |

CI 以服务容器提供 Redis、RabbitMQ、Qdrant、S3（RustFS）与 PostgreSQL、SQL Server、MySQL、Oracle，镜像钉在 `.github/workflows/ci.yml` 里；CI 上没有 Kafka 与 Nacos，`XIHAN_TEST_KAFKA`、`XIHAN_TEST_NACOS` 的门控用例只在本机设了变量时跑，改到这两个 Provider 要另有不靠真实服务的用例兜住。

自己的 Provider 照这个做法：工厂方法里读环境变量，没有就跳过，这样本机没有服务也能跑其余用例，CI 再接真实服务。给不可达的存储做用例时只让被测存储的连接不可达，不要让整个宿主的库不可达：宿主里别的子系统的后台循环会如实报不可用，那是真实的故障信号而不是测试噪音。

### Plugins.Conformance 与 xihan plugin verify

核对插件有两种方式，都以宿主身份启动插件、按规范核对：

| 方式 | 适合 | 能核对 |
| --- | --- | --- |
| 命令 `xihan plugin verify` | 任何语言写的插件，不需要 .NET 测试项目 | 进程外插件 |
| 测试包 `XiHan.Framework.Plugins.Conformance` | 用 .NET 写测试的项目，用例混在自己的测试里跑 | 进程外插件与 Wasm 模块 |

两者对进程外插件用的是同一份核对逻辑。规范仓库 [framework-spec](https://github.com/XiHanFun/framework-spec) 里的 Go 运行器 `xihan-conformance` 用例相同，仍可以用。

.NET 测试项目以插件的构建产物目录继承 `PluginProtocolConformance`（进程外）或 `WasmPluginConformance`（Wasm）：

```csharp
using XiHan.Framework.Plugins.Conformance;

public sealed class EchoPluginConformanceTests : PluginProtocolConformance
{
    protected override string PluginDirectory => Path.Combine(AppContext.BaseDirectory, "plugins", "echo");

    // 故意崩溃的操作不调用
    protected override IReadOnlySet<string> ExcludedOperations => new HashSet<string>(StringComparer.Ordinal) { "echoes.crash" };

    protected override IReadOnlyDictionary<string, string> SampleRequests => new Dictionary<string, string>(StringComparer.Ordinal) { ["echoes.create"] = """{"text":"conformance"}""" };
}

public sealed class EchoWasmPluginConformanceTests : WasmPluginConformance
{
    protected override string PluginDirectory => Path.Combine(AppContext.BaseDirectory, "plugins", "echo-wasm");

    protected override IReadOnlySet<string> ExcludedOperations => new HashSet<string>(StringComparer.Ordinal) { "echoes.trap", "echoes.spin" };

    // 陷阱后重建用例用它触发陷阱
    protected override string? TrapOperation => "echoes.trap";
}
```

| 可覆写成员 | 适用 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Timeout` | 进程外 | 15 秒 | 每次协议调用的截止时间 |
| `VerifiesSessionToken` | 进程外 | `true` | 只在插件 SDK 还没有发布校验会话令牌的版本时临时关掉 |
| `ConfigurationJson` | 两者 | `{}` | `Configure` 下发的配置节 |
| `SampleRequests` | 两者 | 空 | 没有样例的操作以 `{}` 调用；样例严格编码成 UTF-8，有孤立的代理项即用例以 `InvalidOperationException` 失败 |
| `ExcludedOperations` | 两者 | 空 | 故意崩溃或依赖宿主回调的操作 |
| `EnvelopeOperation` | 进程外 | `null` | 回显交给处理器的信封的操作，以 `{}` 调用、载荷是 `{"envelopes":[{"id":…,"dataSchema":…}]}`，没有的写 `null`；不给时 `event-envelope` 那条用例跳过 |
| `TrapOperation` | Wasm | `null` | 给出时才跑陷阱后重建用例 |

跑 Wasm 套件的测试项目在 Windows 上要设 `<CETCompat>false</CETCompat>`：套件会故意触发陷阱，影子栈强制时整个测试进程 fail-fast（[Wasm 插件](/plugins/wasm)）。

非 .NET 的插件用 `xihan plugin verify`，机器上要有 .NET SDK：

```bash
dotnet tool install --global XiHan.Framework.Cli
xihan plugin verify --dir ./bin --exclude echoes.crash --sample 'echoes.create={"text":"hi"}' --envelopes events.list
xihan plugin verify --dir ./bin --json --quiet
```

全部通过（含跳过）时退出码为 0，有用例没过为 1。选项、输出与错误码见 [Cli 包](/packages/cli#plugin-verify)。

不想装 .NET 时用 Go 运行器，`<规范标签>` 换成[规范的标签](https://github.com/XiHanFun/framework-spec/tags)，不要写 `@latest`：

```bash
go install github.com/xihanfun/framework-spec/conformance/cmd/xihan-conformance@<规范标签>
xihan-conformance plugin --dir ./bin --exclude echoes.crash --sample 'echoes.create={"text":"hi"}' --envelopes events.list
xihan-conformance plugin --dir ./bin --json
xihan-conformance vectors
xihan-conformance version
```

| 子命令 | 作用 | 退出码 |
| --- | --- | --- |
| `plugin` | 以宿主身份启动插件跑黑盒用例；文本输出每条一行 `PASS` / `FAIL` / `SKIP`，末尾一行汇总 | `0` 全部通过（含跳过），`1` 有用例失败，`2` 参数或目录错误 |
| `vectors [--json]` | 自检运行器内嵌的规范向量：每个向量文件都能按其类型解析，列出向量文件名（`--json` 输出为 JSON 数组） | `0` 全部可解析，`1` 有文件解析失败，`2` 参数错误 |
| `version`（`--version`、`-v`） | 打印 `xihan-conformance <版本>` | `0` |
| `help`（`--help`、`-h`） | 打印用法与全部用例名；不带子命令时同样打印用法 | 不带子命令或子命令未知时 `2` |

`plugin` 的选项（与 `xihan plugin verify` 同名同义，只有 `--timeout` 的写法不同）：

| 选项 | 含义 |
| --- | --- |
| `--dir` | 插件目录（含 `xihan.manifest.json` 与 `entry` 指向的可执行文件），必填 |
| `--timeout` | 每一步的截止时间，缺省 `15s` |
| `--config` | `Configure` 下发的配置节 JSON，缺省 `{}` |
| `--sample op=json` | 某个操作的请求样例，可重复；没有样例的操作以 `{}` 调用 |
| `--exclude op` | 不调用的操作，可重复 |
| `--envelopes op` | 回显交给作者的信封的操作（载荷形态同上文的 `EnvelopeOperation`），用例 `event-envelope` 用它；不给时那个用例跳过 |
| `--case name` | 只跑指定用例，可重复；缺省全部 |
| `--json` | 结果输出为 JSON |
| `--quiet` | 不转发插件的 stderr |

::: details 用例
三种方式的用例相同，按执行顺序：

- `handshake`：握手行、版本协商、原语层版本、清单一致、声明在清单范围内、目录至少一种区域；`primitives` 取自清单、清单不以 BOM 开头、只声明一元操作、订阅方式总是写出。
- `refusal`：没有共同版本时以 `FailedPrecondition` 拒绝。
- `session`：不带、带错、带两个会话令牌值都以 `Unauthenticated` 拒绝。
- `lifecycle`：`Configure` / `Start` / `Health` / `WatchHealth` / `Stop`，`Start` 之后报 `Ready` 或 `Degraded`，进程在宽限内退出。
- `order`：调用次序不对以 `FailedPrecondition` 拒绝，`Start` 之前的 `Health` 报本地状态。
- `unknown-operation`：`Unimplemented`。
- `declared-operations`：每个声明的操作都返回 `status`。
- `unavailable`：`Start` 之前的调用与投递报 `plugins.process.unavailable`。
- `event`：订阅投递得到确认，没有订阅时跳过。
- `event-envelope`：`--envelopes` 指明回显信封的操作时，向第一个订阅投递三条 `data_schema` 不同的信封，再调那个操作核对交给作者的 `dataSchema` 与投递时逐字符相同、空串那条为没有；没有订阅或没有指明时跳过。
- `unsubscribed`：找不到订阅报 `plugins.event.unsubscribed`，未知方式、没有信封与读不出的信封 `time` 为 `InvalidArgument`，读不出的 `time` 排在找订阅之前。
- `stream`：`InvokeStream` 按第一帧以 `InvalidArgument` 或 `Unimplemented` 结束。
- `configuration`：配置节不是对象时进入 `Failed`，`Stop` 后以退出码 0 退出。
- `stop-early`：握手后直接 `Stop`，以退出码 0 退出。
- `stdin`：关闭 stdin 后进程自行退出。

.NET 套件的用例说明里写着它对应的运行器用例名。每个用例单独启动一次插件进程，`XIHAN_PLUGIN_HOST_ADDRESS` 与 .NET 宿主一样是两项的列表（首选端点加回环 TCP，都没人监听）。
:::

`xihan-conformance vectors` 的向量（错误码、Baggage 键、握手行、版本协商等的合法与非法样例）就是规范仓库 `conformance/vectors/` 下的文件，各语言 SDK 的单元测试也直接读这些文件。几种黑盒核对都不提供宿主回调服务，`Host.Invoke` / `Host.Publish` 的令牌与权限、崩溃重启由宿主实现的测试覆盖。

### 回放规范向量

规范仓库的数据驱动一致性向量（`spec/conformance/vectors/`，见[规范与多语言](/appendix/spec#一致性测试)）收文法、换算与判定表这类输入输出确定的规则。这一节面向向框架仓库提交代码的人：框架的 .NET 测试经仓库里不发包的 `framework/test/XiHan.Framework.Testing.Workspace` 严格回放它们，文件里有、模型里没有的成员，缺了的必需成员，同一对象里重名的成员，落到不可空成员上的 `null`，都让读取失败；向量改了写法时回放随之失败，不会漏掉字段还照样通过。

`XiHan.Framework.Testing.Workspace` 是给测试项目引用的类库：不打包、不发布，没有公开面文件，也不当测试运行；它只在框架仓库的检出里有用，框架仓库之外的测试不引用它。它的名字不以 `.Tests` 结尾、列在测试项目命名门禁的名单里，也不进 CI 分片的筛选器，由引用它的测试项目带进构建（ADR-0307）。测试项目加上 `<ProjectReference Include="../XiHan.Framework.Testing.Workspace/XiHan.Framework.Testing.Workspace.csproj" />` 与 `using XiHan.Framework.Testing.Workspace;`。

| 类型 | 说明 |
| --- | --- |
| `FrameworkWorkspace` | `Root`：从测试的输出目录逐级向上第一个含 `XiHan.Framework.slnx` 的目录（仓库里的 `framework/`），第一次读取时找、之后缓存，找不到抛 `InvalidOperationException`。读规范、示例与别的项目的构建产物都以它为起点 |
| `SpecVectors` | `Directory` 是 `<工作区>/spec/conformance/vectors`；`PathOf(area, fileName)` 只拼路径，给要按 `JsonDocument` 自己读的测试；`Read<T>(area, fileName)` 按反射严格读，`Read<T>(area, fileName, resolver)` 按源生成的上下文严格读；`FromCodeUnits(codeUnits)` 由向量里以四位十六进制写出的 UTF-16 码元组成字符串（可能含孤立的代理项，有一项不是四位十六进制抛 `FormatException`），`TextOf(name, text, codeUnits)` 取一条用例的文本：原文与码元恰好给一样，都写或都没写抛 `InvalidOperationException` |

JSON 字符串写不出孤立的代理项（System.Text.Json 读到转义出的孤立代理项即抛出），含它的用例在向量里不写原文 `text`，改以 `utf16` 列出码元（如 `["0061", "D800"]`），也不标 `utf8Bytes`（ADR-0316）。下面回放缓存键的向量（`caching/cache-keys.json`）：

```csharp
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Testing.Workspace;
using Xunit;

public sealed class CacheKeyVectorTests
{
    private static readonly CacheKeyVectors _vectors = SpecVectors.Read<CacheKeyVectors>("caching", "cache-keys.json");

    [Fact]
    public void MaxBytes_IsTheOneInTheVectors() => Assert.Equal(CacheKey.MaxBytes, _vectors.MaxBytes);

    [Fact]
    public void IsValid_AcceptsTheValidKeys()
        => Assert.All(_vectors.Keys.Valid, static key => Assert.True(CacheKey.IsValid(key.Input), key.Name));

    [Fact]
    public void IsValid_RejectsTheInvalidKeys()
        => Assert.All(_vectors.Keys.Invalid, static key => Assert.False(CacheKey.IsValid(key.Input), key.Name));

    // 文件里的每个成员都要在模型里：utf8Bytes 与 utf16Units 这里不用，也得写上；
    // 以码元写出的用例没有 text 与 utf8Bytes，这几个成员写成可空、给缺省值
    private sealed record CacheKeyVectors(int MaxBytes, CacheKeyCases Keys, CacheKeyCases Prefixes);

    private sealed record CacheKeyCases(CacheKeyCase[] Valid, CacheKeyCase[] Invalid);

    private sealed record CacheKeyCase(string Name, int Utf16Units, string? Text = null, string[]? Utf16 = null, int? Utf8Bytes = null)
    {
        public string Input => SpecVectors.TextOf(Name, Text, Utf16);
    }
}
```

读法与报错：

- 读法一律严格：成员名按 Web 缺省（camelCase、不区分大小写），文件里有、模型里没有的成员失败，同一对象里重名的成员失败，没有缺省值的构造参数与 `required` 成员缺了失败，只去掉顶层的 `$comment`（别处的 `$comment` 是向量的内容）。
- `null` 只能落到声明为可空的成员上（属性、字段与构造参数，反射与源生成两条路都按可空性注解核对），落到不可空的成员上同样失败；集合的元素与字典的值不核对（System.Text.Json 不看泛型实参的可空性）。向量里会出现 `null` 的成员在模型里写成可空。
- 同一个文件由几个测试类分别回放时，各自把别的类回放的成员写成 `JsonElement`，可以不出现的成员给缺省值。
- 报错都带文件路径：文件不存在抛 `FileNotFoundException`（多半是没有检出规范子模块，`git submodule update --init framework/spec`），内容为空、只有 `null` 或顶层不是对象抛 `InvalidOperationException`，与模型对不上抛 `JsonException`（带成员与位置）；目录名与文件名必须是单独一段，空白、`.`、`..`、含 `/` 或 `\` 抛 `ArgumentException`。按反射读的重载标了 `RequiresUnreferencedCode` / `RequiresDynamicCode`，AOT 的测试项目改用带 `resolver` 的重载。

架构测试 `SpecVectorCoverageTests` 核对认领的档里每个向量都有回放或登记为缺口。它认的回放是 `SpecVectors.Read<…>("<目录>", "<文件>")` 与 `SpecVectors.PathOf("<目录>", "<文件>")` 的调用，前两个参数都要是字符串字面量（可以跨行），按（目录, 文件）成对识别：参数是常量或变量的调用、文件名出现在注释或数组里都不算回放；调用处的 `<目录>/<文件>` 不存在即失败（`VectorCalls_NameAFileOfThatDirectory`），报错列出别的目录里的同名文件，多半是目录写错。

## 进阶与大型项目

### 架构测试与门禁

这一节面向向框架仓库提交扩展的人（[贡献指南](/appendix/contributing)）：`framework/` 下的每个正式包都要通过下列门禁，CI 全部是必过项，不放宽、不绕过、不加 `NoWarn`。

| 门禁 | 位置 | 检查什么 |
| --- | --- | --- |
| 编译 | `framework/Directory.Build.props` | `TreatWarningsAsErrors`、Nullable、`AnalysisLevel=latest-recommended`、`EnforceCodeStyleInBuild`（命名 IDE1006 与未使用 using IDE0005 在构建期即错误）、NuGet 高危 / 严重漏洞中断构建 |
| 公开面与包 | `framework/src/Directory.Build.props` | `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt` 必须与公开面一致、包验证、AOT 分析（`IsAotCompatible` 缺省为真） |
| 分析器 | `Kernel.Analyzers` | XH0001～XH0008：`[ApiLevel]`、`XiHan` 前缀、禁用词、Internal API、Ring 0/1 零反射、级别依赖、Stable 不用可选参数（[Kernel.Analyzers](/packages/kernel-analyzers)） |
| 架构测试 | `framework/test/XiHan.Framework.Architecture.Tests` | 见下表 |
| 冒烟 | CI | `dotnet pack` 触发包验证；`samples/SimpleApp` 以 Native AOT 发布 |

架构测试扫描源码目录与项目文件，按包 ID 推出环层再判定：

| 测试 | 规则 |
| --- | --- |
| `ProjectReferences_PointToLowerRingsOrSameRingAbstractions` | 依赖方向：只能引用更低环层的包；同环只能引用对方的 `.Abstractions`；工具链与组合包例外 |
| `Primitives_HasNoPackageOrProjectReferences`、`KernelAndAbstractions_ReferenceOnlyMicrosoftExtensionsAbstractions` | 原语层零依赖；Ring 0/1 与抽象包只引用 `Microsoft.Extensions.*` 抽象包或白名单里的包 |
| `InternalsSharedAcrossPackages_ArePinnedToTheExactVersion` | 向友元包公开 internal 的包，友元包按精确版本依赖它：包验证不比较 internal，按「≥」依赖时应用单独更新其中一个包，另一个会在运行时找不到成员 |
| `PrimitivesAndKernel_DoNotUseReflection` | 零反射：Ring 0/1 源码不使用反射 |
| `Sources_DoNotWriteUnsafeCode`、`AllowUnsafeBlocks_IsOnlyForLibraryImportOutsideRings0And1` | 手写源码不写 `unsafe`；只有用 `[LibraryImport]` 的包可以开 `AllowUnsafeBlocks`（给生成代码），Ring 0/1 不开 |
| `PublicSignatures_DoNotLeakThirdPartyTypes` | 公开签名只出现 BCL、`Microsoft.Extensions` 与框架自身的类型 |
| `PackageIds_FollowGrammar`、`Vocabulary_IsWellFormed` | 包 ID 文法：由术语表与规范的文法推出，见[能力包与中间件](/extending/feature#命名规则) |
| `Namespaces_MatchFolders`、`Namespaces_EqualPackageIdWithAtMostOneSegment` | 命名空间等于包 ID，子命名空间最多一层且与目录同名 |
| `PublicTypes_DoNotCarryXiHanPrefix` | 公开类型名不带 `XiHan` 前缀 |
| `TryGetMethods_ReturnBoolWithAnOutParameter`、`GetMethods_AlwaysProduceAValue`（`LookupNamingTests`） | 查找的命名：`Find…` 返回 `Maybe<T>`，`TryGet…` 返回 `bool` 加 `out`，`Get…` 必定交出值；缓存的键值读取与实现外部接口的成员除外 |
| `NoPublicType_ConvertsImplicitlyFromString`、`StringBackedIdentifiers_RejectTheirDefaultValue`（`IdentifierValueTests`） | 标识值：从字符串的转换是显式的；字符串承载的标识的 `default` 读 `Value` 抛 `InvalidOperationException`、`ToString` 返回空串 |
| `GeneratedRegexes_AnchorAtTheTrueEndOfInput`（`RegexAnchorTests`） | 文法按整串匹配：`[GeneratedRegex]` 的模式在字符类之外不出现未转义的 `$`，以 `\z` 收尾（.NET 的 `$` 在末尾的换行之前也算匹配）；按行匹配的除外 |
| `QueryTypes_RejectProvidersCompiledAgainstAnOlderRevision`、`Providers_CheckTheQueryRevisionAtEveryEntry`（`QueryRevisionTests`） | 交给 Provider 的查询都带修订号并在 `Validate` 里先核对；接收查询的每个 Provider 入口都引用修订号常量（[跟上抽象包的演进](/extending/provider#跟上抽象包的演进)） |
| `SourceFiles_DeclareOneTopLevelType_NamedLikeTheFile`、`SourceFiles_StartWithCopyrightHeader` | 一个文件一个顶层类型、文件名与类型名一致（泛型加 `OfT`）；版权头 |
| `XmlSummaries_UseTheThreeLineForm`、`XmlSummaries_AreOneConciseSentence` | `<summary>` 三行写法、一句话，细节放 `<remarks>` |
| `EverySourceProject_HasReadmeAndPublicApiFiles`、`EverySourceProject_IsReferencedByArchitectureTests` | 每个正式包都有 `README.md` 与两个 PublicAPI 文件，并加进架构测试项目的引用 |
| `EveryLocalizedPackage_HasOneFilePerLocale_WithConsistentKeys`、`LocaleFiles_AreEmbeddedWithTheConventionalLogicalName`、`MessageConstants_MatchTheEnglishLocaleFile`、`ErrorCallSites_UseMessageKeyConstants` | 本地化：内置各区域的语言文件齐全、占位符一致、按约定嵌入、消息键常量与 `en-US.json` 一一对应、错误调用点只用常量（[全球化和本地化](/common/localization)） |
| `KernelMessages_MatchConstantsAndEnglishCatalogs`（`KernelMessageVectorTests`） | 规范向量 `kernel-messages.json` 与 .NET 的内核错误码常量、消息键常量和 `en-US.json` 逐项一致，各语言 SDK 的内核错误默认模板以它为准 |
| `ErrorCodes_InSourcesAreRegistered` | 正式包里写成字面量的框架错误码必须已登记 |
| `SpecRegistryTests` | 规范的错误码与能力 ID 登记表自洽：不重复、域在术语表里、撤销的码不再登记；规范正文与向量里出现的框架错误码都已登记或已撤销 |
| `SpecProfileTests` | 规范的一致性档表：每个规范文件与向量文件至少属于一档，档名取自术语表，RFC 状态行写的档与档表一致 |
| `SpecSchemaTests` | 规范的两份 JSON Schema：清单 Schema 与清单向量的判定一致，应用清单 Schema 放行正文允许的写法、拒绝正文禁止的写法 |
| `DeclaredHealthItems_AreImplementedInTheSamePackage`、`PackagesRegisteringContributors_DeclareHealthItems` | 清单 `contributes.health` 的条目由同一个包实现，登记了 `IHealthContributor` 的包必须声明条目（插件宿主例外）；`samples/` 下的示例项目同样受检 |
| `SourceProjects_DoNotCallSingleItemMethodsInsideLoops` | 批量优先：不在循环里调用仓储、缓存存储、消息发布的单条方法，改用批量方法 |
| `DatabaseRecords_DeclareEveryStringColumnLength` | 数据库记录的字符串列都声明 `[StringLength(n)]` 或 `[LongText]` |
| `RecordsCarryingCredentials_MaskThemInToString` | 携带凭据的记录在 `ToString` 里遮蔽凭据 |
| `EveryVectorOfTheClaimedProfiles_IsReplayedOrAGap`、`VectorCalls_NameAFileOfThatDirectory`（`SpecVectorCoverageTests`） | 认领的档里每个规范向量都有回放或登记为缺口，回放的调用按（目录, 文件）成对识别、目录下要有那个文件，见上文[回放规范向量](#回放规范向量) |
| `TestSources_UseTheSharedWorkspaceAndTelemetryEntries`（`TestToolingTests`） | `framework/test` 下的源码不手写工作区查找与遥测监听：解决方案文件名 `XiHan.Framework.slnx` 只许出现在 `FrameworkWorkspace` 里，不许构造 `ActivityListener` 与 `MeterListener`（含目标类型的 `new()`），定位工作区、收 Span 与指标只用 `FrameworkWorkspace`、`SpanCapture` 与 `MetricCapture` |
| `DirectoryProps_MarksTestProjectsByTheNameSuffixAlone`、`ProjectFiles_SitInADirectoryOfTheirName`、`ProjectsUnderTest_ContainTestsExactlyWhenNamedAsTestProjects`、`ProjectFiles_LeaveTestProjectSettingsToTheDirectoryProps`（`TestProjectNamingTests`） | 测试项目只由名字决定：`framework/test` 下含测试（`[Fact]` / `[Theory]`，或从一致性套件派生的类）的项目名字以 `.Tests` 结尾，以 `.Tests` 结尾的都含测试；不以它结尾的类库只能是门禁名单里的（如 `Testing.Workspace`），新加给测试项目引用的类库要改门禁；项目文件放在 `test/<名>/<名>.csproj`，不自己设 `IsTestProject`、不引用 `test/Directory.Build.props` 给测试项目加的包。名字写错、因而不当测试运行的项目在这里失败，不会构建是绿的、用例一条也不跑（ADR-0307） |
| `Shards_ListExistingProjectsUnderUniqueNames`、`GatedProjects_RunInAShardThatProvidesWhatTheyNeed`、`Workflow_RunsEveryShardAndSetsItsVariables`、`WorkflowFilters_NameTestClassesThatExist`（`TestShardTests`） | CI 测试分片表 `framework/test/shards.json` 与测试项目、工作流对得上：用到门控变量或工具链的测试项目必须在提供它们的分片里，工作流跑每个分片并设置它的变量，筛选器里的测试类都存在 |

### CI 分片与门控用例

CI 把测试拆成几个并行作业，每个作业只起自己那一片要的服务、只设那一片的门控环境变量，分片表是 `framework/test/shards.json`：没列进任何分片的测试项目归 core，不带服务。门控用例在变量没设时跳过而不是失败，所以测试项目放错分片不会让 CI 变红，只会让用例静默跳过；`TestShardTests` 把这种情况变成失败。给框架仓库加一个依赖真实服务的 Provider 时，在 `shards.json` 里把它的测试项目放进提供那个服务的分片。

自己的仓库照同样的思路组织：把需要服务的测试项目与纯进程内的测试项目分开，CI 上分别起作业，避免门控用例在没有服务的作业里被静默跳过。

## 扩展与二次开发

- **自己的 Provider**：按[写一个 Provider](/extending/provider#通过一致性套件)继承套件；需要验证故障与多实例时覆写 `CreateUnavailable…`、`StartPeerAsync()` 这类虚成员。
- **自己的抽象**：照 [Conformance 包](/packages/conformance#扩展与二次开发)的形状写抽象基类，让默认实现与每个 Provider 都继承它。
- **自己的插件 SDK**：用 `xihan plugin verify` 验证 SDK 产出的插件，用 `xihan-conformance vectors` 与直接读向量文件的单元测试验证 SDK 的文法与判定（[规范与多语言](/appendix/spec#写另一种语言的-sdk)）。
- **让编译器执行命名规则**：启用 [Kernel.Analyzers](/packages/kernel-analyzers)；清单 ID、能力 ID、错误码与健康项的文法由内核在运行期校验。

## 常见问题

### 套件里有一条用例我的后端做不到，能跳过吗

先看基类有没有对应的虚成员：多实例、不可达存储、命名连接、直接写入入口这类差异都有开关，不覆写时相关用例自动跳过。没有开关的用例代表契约语义，做不到说明实现与契约不一致，要改实现或在应用里不声明这个能力。例如 `BlobStoreConformance` 写入中文、平面以外的字符等非 ASCII 的自定义元数据值，要求原样读回（ADR-0344）：后端的元数据只收 ASCII 时由 Provider 编码存取（S3 Provider 照 RFC 2047 编解码），不能跳过。

### 我的应用不向框架仓库提交，架构门禁与我有关吗

包 ID 文法只约束 `XiHan.Framework.*`，但清单 ID、能力 ID、错误码与健康项的文法由内核在运行期校验，照样适用；本地化与批量优先的规则是框架默认实现的约定，自己的 Provider 遵守它们才能通过一致性套件。想让编译器执行同样的类型命名规则，启用 `Kernel.Analyzers`。

### 回放向量时报 FileNotFoundException

多半是没有检出规范子模块：在仓库根执行 `git submodule update --init framework/spec`。

### xihan-conformance 退出码是 2

参数或目录有误：没给 `--dir`、`--sample` 不是 `op=json` 形式，或插件目录里找不到 `xihan.manifest.json` 与 `entry` 指向的可执行文件。错误原因写在 stderr。

## 延伸阅读

- 包参考：[Conformance](/packages/conformance)、[Testing](/packages/testing)、[Kernel.Analyzers](/packages/kernel-analyzers)、[Kernel.Generators](/packages/kernel-generators)
- 相关章节：[单元与集成测试](/testing/basics)、[写一个 Provider](/extending/provider)、[进程外插件](/plugins/out-of-process)、[Wasm 插件](/plugins/wasm)、[规范与多语言](/appendix/spec)、[贡献指南](/appendix/contributing)
- 规范：RFC-0017《进程外插件协议》、RFC-0018《Wasm 插件 ABI》；规范仓库 [framework-spec](https://github.com/XiHanFun/framework-spec)
- 外部：[使用 xUnit 测试 .NET 代码](https://learn.microsoft.com/zh-cn/dotnet/core/testing/unit-testing-csharp-with-xunit)
