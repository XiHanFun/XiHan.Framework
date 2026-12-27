来源：https://framework.docs.xihanfun.com/sdks/java

# Java SDK

用 Java 写由 .NET 宿主启动的进程外插件，或在 JVM 应用里用同一套原语、清单、管道与操作契约。读完这一页你能写出一个通过黑盒核对的 Java 插件，并知道它与宿主共用哪些规则、Java 的写法差在哪里。

## 概念

[framework-sdk-java](https://github.com/XiHanFun/framework-sdk-java) 是 [XiHan Spec](/appendix/spec) 的 Java 实现。规范以 submodule 放在 SDK 仓库的 `spec/`，SDK 回放规范的一致性向量、示例插件通过黑盒核对 `xihan plugin verify`，规范写死的行为与 .NET 参考实现（[XiHan.Framework](https://github.com/XiHanFun/XiHan.Framework)）相同；API 按 Java 的习惯写。「一份语言中立的规范、多个实现」这件事本身见[语言中立规范与多语言 SDK](/concepts/language-neutral)。

> 图：Java SDK 的模块自上而下分层，每层标出它实现的 RFC；插件运行时经 xihan.plugin.v1 与 .NET 宿主通信

| 适合 | 不适合 |
| --- | --- |
| 用 Java 写插件，给 .NET 宿主提供操作、订阅事件、回调宿主的操作与消息 | 在 JVM 里跑一个完整的宿主：能力求解、协议适配器与各子系统只在 .NET 里 |
| 把 JVM 上已有的业务代码与库包成宿主能调用的操作 | 远程 Provider 的插件侧（如 `caching.distributed@1`）：目前只有 Go SDK 提供 |
| 在 Java 服务里沿用同一套 `Result` / `Error`、错误码、消息键与线上编码 | 流式操作与 Wasm 插件 |

宿主一侧怎样发现、配置插件与处理失败见[进程外插件](/plugins/out-of-process)。

## 安装

需要 Java 21 或更高版本（`pom.xml` 的 `maven.compiler.release`），CI 在 Linux 与 Windows 上用 Temurin 21 构建。Maven 坐标 `com.xihanfun:xihan-framework`，发布在 Maven Central，版本见 [Releases](https://github.com/XiHanFun/framework-sdk-java/releases)（不带 `v`）：

```xml
<dependency>
  <groupId>com.xihanfun</groupId>
  <artifactId>xihan-framework</artifactId>
  <version><版本></version>
</dependency>
```

Gradle：

```kotlin
implementation("com.xihanfun:xihan-framework:<版本>")
```

### 插件运行时的依赖

插件运行时另用 grpc-java 与 protobuf-java。它们在本构件里是可选依赖，不传递给使用者，其余包不引用它们；写插件的应用自己加上，版本与 SDK 仓库 [`pom.xml`](https://github.com/XiHanFun/framework-sdk-java/blob/main/pom.xml) 的 `grpc.version`、`protobuf.version` 相同：

```xml
<dependency>
  <groupId>io.grpc</groupId>
  <artifactId>grpc-netty-shaded</artifactId>
  <version>${grpc.version}</version>
</dependency>
<dependency>
  <groupId>io.grpc</groupId>
  <artifactId>grpc-protobuf</artifactId>
  <version>${grpc.version}</version>
</dependency>
<dependency>
  <groupId>io.grpc</groupId>
  <artifactId>grpc-stub</artifactId>
  <version>${grpc.version}</version>
</dependency>
<dependency>
  <groupId>com.google.protobuf</groupId>
  <artifactId>protobuf-java</artifactId>
  <version>${protobuf.version}</version>
</dependency>
```

在模块路径上用插件运行时，这些自动模块（`io.grpc`、`io.grpc.stub`、`io.grpc.protobuf`、`io.grpc.netty.shaded`、`com.google.protobuf`、`com.google.common`）要进入模块图：应用自己 `requires` 它们，或用 `--add-modules`。

## 模块

整个 SDK 是一个 Maven 构件，JPMS 模块名 `com.xihanfun.framework`，导出下表的 7 个 Java 包（省略前缀 `com.xihanfun.framework.`）。必需的外部依赖只有 `jackson-databind`；插件运行时用的 grpc-java 与 protobuf-java 是可选依赖，见上一节。

| Java 包 | 内容 | 规范 |
| --- | --- | --- |
| `primitives` | `Error` / `ErrorCode`、`Result<T>`、`Maybe<T>`、`TypedId<Tag, V>`、`LifecycleState`、`PipelineStage`、`Stability`、`BaggageKeys`、消息键与模板（`MessageTemplate`、`MessageCatalog`、`MessageScope`、`KernelMessages`）、`FrameworkException` | RFC-0001、RFC-0010、`conventions/` |
| `primitives.json` | 线上 JSON 编码：Jackson 模块 `PrimitivesModule` 与读写入口 `PrimitivesJson` | RFC-0001 |
| `manifest` | `xihan.manifest.json` 的模型、按 Schema 严格读取、规范化输出与校验，能力声明与依赖文本 | RFC-0002、`manifest/manifest.schema.json` |
| `invocation` | `Context`：取消与截止时间（可登记回调）、W3C 追踪、已登记的 Baggage、对象袋 `Items`、按派生传递的值 | RFC-0003 |
| `pipeline` | 十一阶段的 `PipelineBuilder`：`use` / `useAt` / `useNamedInstance`、`before` / `after`、`describe` / `dump`、`build` | RFC-0004 |
| `operation` | `OperationContract`、`OperationSchema`、`OperationHandler<Req, Res>`、容量 10000 的 `OperationRegistry`、经完整管道执行的 `OperationInvoker`（XGI：JSON 请求与响应，另有类型化入口） | RFC-0011 |
| `plugin` | 进程外插件运行时 `PluginRuntime.serve(PluginOptions)`（协议 `xihan.plugin.v1`）、生命周期回调 `PluginHooks`、订阅 `Subscription` 与 `EventHandler`、消息目录 `PluginCatalog`、宿主回调 `Host`、stderr 的 JSON 行日志 `PluginLogger` | RFC-0017、`plugin/` |

## 快速开始

```java
record CreateOrder(int quantity) { }
record OrderCreated(String id, int quantity) { }

OperationRegistry registry = new OperationRegistry();
registry.add(OperationContract.of("orders.create").withStability(Stability.EXPERIMENTAL).withExpose(Expose.HTTP),
        CreateOrder.class, OrderCreated.class,
        (context, request) -> request.quantity() > 0
                ? Result.ok(new OrderCreated("o-" + context.correlation().orElse(""), request.quantity()))
                : Result.fail(Error.validation("ORDERS_VALIDATION_001", "orders.quantity.invalid", Map.of("quantity", request.quantity()))));

PipelineBuilder pipeline = new PipelineBuilder()
        .useAt(Middleware.of("Observe", (context, next) -> next.invoke(context)), PipelineStage.OBSERVE, Placement.END, PipelineBuilder.APP_OWNER);
OperationInvoker invoker = new OperationInvoker(registry, pipeline);

Context context = Context.builder().timeout(Duration.ofSeconds(2)).baggage(BaggageKeys.CORRELATION, "c1").build();
OperationResponse response = invoker.invoke(context, OperationRequest.of("orders.create", "{\"quantity\":2}"));
// response.payloadText() == Optional[{"id":"o-c1","quantity":2}]
```

1. 可恢复失败返回 `Result` / `Error`，不抛异常。错误码按 `<领域大写>_<KIND>_<NNN>`，文案用消息键 + 参数；`Error.message()` 先按 `MessageScope` 的进程默认目录解析，再用 SDK 自带的内核消息英文模板（`KernelMessages`），都翻译不出时是 `键 (参数)`。
2. 配置错误（清单不合法、管道成环、操作重复登记、登记表已满）抛带错误码的 `FrameworkException`；参数格式不合法这类编程错误抛 `IllegalArgumentException`，状态不允许抛 `IllegalStateException`。
3. 中间件、处理器与调用器都是同步方法，按虚拟线程设计，可以阻塞。取消与截止时间只经令牌通知，调用器不中断线程：处理器自己看 `context.isCancelled()`、`context.cancellationError()`（`KERNEL_TIMEOUT_001` 或 `KERNEL_CANCELLED_001`）、`onCancelled` 或 `awaitCancellation`。`withCancellation` / `withDeadline` / `withTimeout` 返回的 `CancellableContext` 用完要关闭（try-with-resources）。
4. 中间件用 `Operations.find(context)`、`findRequest`、`findDecodedRequest`（Validate 阶段解码好的请求）与 `findResponse`（编码之前的响应对象）看这次调用。自己报内核错误时用工厂 `OperationErrors.notFound(id)`、`OperationErrors.invalidPayload(id, reason)`。
5. 线上编码：`new ObjectMapper().registerModule(new PrimitivesModule())`；交给对方读的 `Result` 与 `Error` 用 `PrimitivesJson.write(mapper, result)` / `write(mapper, error)` 写出，写不出抛 `IllegalArgumentException`；从线上收到的文本用 `PrimitivesJson.read(mapper, bytes, type)` 读，它先过共同的 JSON 文本检查。

## 写一个插件

这一节是插件一侧用 Java 的写法；宿主怎样发现、启动与降级插件，见[进程外插件](/plugins/out-of-process)。插件是宿主启动的子进程：`main` 里登记操作与订阅，交给 `PluginRuntime.serve`，它读工作目录里的清单与宿主下发的环境变量，监听本机端点，向 stdout 写握手行，然后服务到 `Stop`、stdin 关闭或 SIGTERM。

> 图：进程外插件的一生：宿主启动进程、读握手行，按固定次序配置与启动，之后双向调用都带会话令牌，停止时插件在宽限内以退出码 0 退出

```java
public final class GreetingPlugin {
    record Greet(String name) { }
    record Greeting(String text) { }

    public static void main(String[] args) throws Exception {
        OperationRegistry registry = new OperationRegistry();
        registry.add(OperationContract.of("greetings.create").withStability(Stability.EXPERIMENTAL).withExpose(Expose.HTTP),
                Greet.class, Greeting.class,
                (context, request) -> Result.ok(new Greeting("hello, " + request.name())));

        PluginRuntime.serve(PluginOptions.builder()
                .operations(registry)
                .subscribe(Subscription.of("greetings.requested"), (context, envelope, attempt) -> Result.success())
                .catalog(PluginCatalog.load("greetings", locale -> GreetingPlugin.class.getResourceAsStream("Localization/" + locale + ".json")))
                .build());
    }
}
```

清单 `xihan.manifest.json` 放在插件目录里：

```json
{
  "$schema": "https://spec.xihanfun.com/manifest/v1.json",
  "id": "xihan.samples.greeting",
  "version": "0.1.0",
  "primitives": "1",
  "stability": "experimental",
  "kind": "plugin",
  "isolation": "out-of-process",
  "contributes": { "operations": [ "greetings.create" ], "health": [ "greeting" ] },
  "permissions": [ "capability:kernel.pipeline" ],
  "activation": [ "onStartup" ],
  "entry": "greeting"
}
```

1. 清单与启动前的核对：`kind` 是 `plugin`、`isolation` 是 `out-of-process`，有 `entry`，`primitives` 等于本 SDK 支持的原语层大版本 `1`，不写 `contributes.pipeline`（只有 Wasm 插件能贡献中间件）；登记的操作都在 `contributes.operations` 里，订阅的（主题，类型）不重复；宿主下发的会话令牌不为空、协议版本读得出。不合即拒绝启动：不监听、不写握手行，在 stderr 记一条 `error`，`serve` 抛出带错误码的 `FrameworkException`；清单文件读不出来时抛 `IOException`。健康项写进 `contributes.health`；启动时不核对，健康回调报上来的未声明的名字丢弃，只记一次 `warning`。清单 `activation` 里 `onEvent:` 的模式可以带下划线（如 `onEvent:order_events.*`）。插件清单不写 `nodeRoles`：插件在哪个节点上加载由插件宿主的配置决定，写了即以 `primitives.manifest.node_roles_not_allowed` 拒绝（ADR-0370）。
2. 启动脚本：`entry` 是相对插件目录的可执行文件，Java 插件指向启动脚本：Unix 上是带 shebang、可执行的 sh 脚本，Windows 上是 `.cmd`。宿主只继承少数环境变量，`JAVA_HOME` 不在其中，脚本里写 `java` 的绝对路径与完整的类路径，例如 `exec /opt/java/bin/java -cp '/opt/greeting/lib/*' GreetingPlugin "$@"`。JDK 23 起 Netty 的 `sun.misc.Unsafe` 访问会在 stderr 打告警，脚本里加 `--sun-misc-unsafe-memory-access=allow`；这个选项只有 JDK 23 及以上认得，JDK 21、22 上不加。
3. 订阅：至少一次投递，处理器必须幂等；`Subscription` 可以带类型与订阅方式（`SubscriptionMode`），事件处理器抛出的异常翻译为 `KERNEL_UNEXPECTED_001`。
4. 钩子与配置：`PluginHooks` 的 `configure`、`start`、`stop`、`health` 都有缺省实现，返回的失败原样交给宿主；抛出（或返回 `null`）时报成 `plugins.process.failed`，`reason` 只是异常的简单类型名（`IllegalStateException`，匿名类如 `EchoPlugin$1`），异常只写进 stderr；`health` 抛出时健康结果是 Degraded，错误的 `phase` 为 `health`。`PluginConfiguration.section()` 是配置节原文，`decode(type)` 按 Jackson 读：成员名按 ASCII 不区分大小写，字符串叶子按 JSON 数字的文法读成数字，布尔只认 `true` / `false`（按 ASCII 不区分大小写），未知成员忽略。绑定：`PluginConfiguration.bindings()` 与 `findBinding(name)` 给出 `ResolvedBinding`：`name()`、`type()`、主值 `value()` 与属性 `properties()`（只读的 `Map<String, String>`，属性名区分大小写、原样；没有属性时是空表；只挂属性的绑定 `value()` 为空串；三个参数的构造不带属性）。主值与属性值可能是凭据：`toString()` 只带绑定名、类型与属性名；`ResolvedBinding` 实现 Jackson 的 `JsonSerializable`，单个绑定、绑定的列表与映射、含绑定的记录写成 JSON 都只有 `{"name":…,"type":…,"propertyNames":[…]}`（属性名按升序），不带主值与属性值，关掉注解的映射器同样。遮过的 JSON 读不回 `ResolvedBinding`，要序列化值的自己取 `value()` 与 `properties()`。清单里的绑定缺省必需（`required` 缺省 `true`），部署里没有它时宿主不配置插件；可以没有的写 `"required": false`，这时 `findBinding(name)` 可能找不到它。
5. 回调宿主：处理器与钩子里用 `Host.of(context)` 取 `Optional<Host>`，`invoke` 经宿主的完整管道，`publish` 是批量、返回与信封一一对应的 `List<Result<Unit>>`。`Envelope.time()` 返回 `Optional<Instant>`，`Envelope.Builder.time(Instant)` 设置：发布时换算成 UTC 写成 RFC 3339，以 `Z` 结尾，秒的小数去掉末尾的 0，最多九位；不在本地核对，0001–9999 年之外的时刻照写，宿主以 `messaging.envelope.invalid_time` 拒绝那一项。收到的信封里，宿主写来的文本按 RFC-0003 规则 8 读成 `Instant`（纳秒精度，不截断）；读不出时投递以 gRPC `INVALID_ARGUMENT` 拒绝。`Envelope.dataSchema()` 与 `Builder.dataSchema(String)` 是 CloudEvents 的 `dataschema`，空串读作没有，收到与发布都原样，算进 `equals`、`hashCode` 与 `toString`。宿主写来的错误 `details` 严格编码成 UTF-8，孤立的代理项当作没有细节。清单 `permissions` 要声明 `Host.PERMISSION_INVOKE`（`capability:kernel.pipeline`）或 `Host.PERMISSION_PUBLISH`（`capability:messaging.queue`）并由宿主授予；权限、租户与截止时间在发出之前先在本地核对，不合不发请求。
6. 端点：Linux 上 grpc-netty-shaded 自带的 epoll 原生库可用时（x86_64、aarch_64）监听 Unix 域套接字，放进新建的私有目录（`0700`，套接字 `0600`）；Windows、macOS 与其余情形监听 `127.0.0.1` 的随机端口，隔离只靠会话令牌。grpc-java 不支持命名管道：本 SDK 不监听它，回调也只连回环 TCP 与 Linux 上的 Unix 域套接字；宿主总在回调端点列表的最后给出回环 TCP，Windows 上的 .NET 宿主因此也能回调。没有能连的回调端点时插件照常服务，回调以 `PLUGINS_UNAVAILABLE_001` + `plugins.host.unavailable` 失败。
7. 日志与退出：stdout 只有握手行，日志用 `PluginLogger` 写 stderr 的 JSON 行，`java.util.logging` 的根日志缺省也改写成这种行（`bridgePlatformLogging(false)` 关掉）。`Stop`、stdin 关闭与 SIGTERM 按规范的时限收尾；收到 SIGTERM 时关闭钩子收尾后以 `Runtime.halt(0)` 结束进程（否则 JVM 以 143 退出），服务期间作者自己调用 `System.exit` 也经过这个钩子，同样以退出码 0 结束。
8. 模块路径上的应用要把请求与响应类型所在的包 `opens` 给 `com.fasterxml.jackson.databind`。

用框架的命令 `xihan plugin verify` 核对（NuGet 上的 .NET 工具，要 .NET SDK；选项见 [plugin verify](/packages/cli#plugin-verify)）：

```bash
xihan plugin verify --dir <插件目录> --sample 'greetings.create={"name":"hi"}'
```

`PluginCatalog.load` 按区域读语言文件，没有 `en-US` 时抛 `IllegalArgumentException`；上面的示例插件要在类路径的 `Localization/` 下放 `en-US.json`。

完整的示例在 [`examples/echo`](https://github.com/XiHanFun/framework-sdk-java/tree/main/examples/echo)：回声、经宿主回调转发、故意崩溃（验证时排除）、列出收到的事件四个操作，一个事件订阅、一个健康项与配置节 `XiHan:Echo`；它作为测试源码随 `mvn verify` 编译。测试 `EchoConformanceTest` 把它放进临时目录、按当前平台生成启动脚本，再用 `xihan plugin verify` 以 `--config '{"greeting":"hello"}' --exclude echoes.crash --envelopes events.list` 跑全部用例。

## 与宿主共用的行为

线上编码、文法、次序与时限的唯一出处是规范，各语言与 .NET 宿主相同，这一页不复述。规范怎样组织见[规范与多语言](/appendix/spec)，插件一侧规则的摘要见[进程外插件](/plugins/out-of-process#插件一侧的规则)。

| 行为 | 规范 |
| --- | --- |
| `Result`、`Error`、`Maybe` 的线上编码，JSON 文本的共同读取检查，空白字符 | [RFC-0001](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0001-primitives.md) |
| 清单的读取顺序、错误与写出的排版 | [RFC-0002](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0002-manifest.md) |
| 追踪、Baggage、截止时间与取消的归因 | [RFC-0003](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0003-invocation-context.md) |
| 管道的阶段、排序规则与配置错误 | [RFC-0004](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0004-pipeline-stages.md) |
| 消息键、模板、格式说明符与区域 | [RFC-0010](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0010-localization.md) |
| 载荷解码、调用器的内置步骤、内核错误 | [RFC-0011](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0011-operations.md) |
| 握手行、环境变量、回调端点列表 | [`plugin/handshake.md`](https://github.com/XiHanFun/framework-spec/blob/main/plugin/handshake.md) |
| 调用次序、配置、就绪、健康、停止与收尾 | [`plugin/lifecycle.md`](https://github.com/XiHanFun/framework-spec/blob/main/plugin/lifecycle.md) |
| 调用、事件投递、错误的写出与读入、回调与映射表、日志、运行时的消息键 | [`plugin/invocation.md`](https://github.com/XiHanFun/framework-spec/blob/main/plugin/invocation.md) |

Java 的写法与差异：

- **JSON 文本**：共同检查 `JsonText.check` 是手写的逐字节检查器，不经 Jackson（它会跳过 BOM、按字节猜 UTF-16、放过孤立的代理项）。收字符串的入口（`JsonText.check(String)`、`ManifestJson.tryRead(String)`、`PrimitivesJson.read(mapper, String, …)`）先编成 UTF-8，字符串里有孤立的代理项按语法错误处理，不像 `String.getBytes` 那样换成 `?`。`OperationRequest.of(String id, String json)` 同样严格编码：文本里有孤立的代理项时请求照样建得出，`hasUnencodableText()` 为真，载荷是文本的广义 UTF-8（WTF-8，不是合法的 UTF-8），本地调用器读它报 `KERNEL_VALIDATION_001` + `kernel.operation.invalid_payload`（`reason` 为 `$`）；`Host.invoke` 在回调端点、权限、租户、截止时间与取消以及元数据的核对之后以同一个错误在本地失败、不发请求；`OperationRequest.of(String, byte[])` 的字节原样发出，由宿主核对（`plugin/invocation.md` §5，ADR-0312）。
- **发布的数据**：`Envelope.Builder.data(String)` 严格编码成 UTF-8：文本里有孤立的代理项时信封照样建得出，`hasUnencodableData()` 为真（`equals` 与 `hashCode` 也比较它），`data()` 是文本的广义 UTF-8（WTF-8，不是合法的 UTF-8）；`Host.publish` 在回调端点、权限、租户、截止时间与取消以及元数据的核对之后逐项核对，这一项不发出，结果为 `MESSAGING_VALIDATION_002` + `messaging.envelope.invalid`（`reason` 为 `the data has a lone surrogate and cannot be encoded as UTF-8`），其余各项照常组成一次请求、结果放回原位，每一项都编不成时不发请求，结果数按发出的信封数核对；`data(byte[])` 的字节原样发出，由宿主核对（`plugin/invocation.md` §5，ADR-0315）。处理器没有以字符串交回应答的接口：类型化的响应由调用器编码并过 JSON 文本检查，§1 的严格编码一条对 Java 不用改。
- **写给宿主的错误细节**：插件交回或回调里写出的 `Error.details` 有孤立的代理项、嵌套超过 64 层时，这个错误不带细节、其余字段照写，内部错误的细节各自核对（`plugin/invocation.md` §3，ADR-0320）。
- **写给宿主的错误文案**：自由文本错误的文案（含内部错误的）里每个孤立的代理项换成一个 U+FFFD、成对的照抄，长度不变，与 .NET 的 `Encoding.UTF8` 相同，不经 protobuf-java 的缺省写成 `?`（`plugin/invocation.md` §3「写出 `Error` 的文案」，ADR-0339）。这条替换由 `plugin/error-text-writing.json` 的 `utf16` 一组回放（ADR-0346）。
- **回调的元数据**：写进 `metadata.baggage` 的值（上下文里已登记的键，实际只有幂等键可能带这样的值）逐个 UTF-16 码元判定，有孤立的代理项即不发请求，结果是 `PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为操作 ID，`Host.publish` 里为 `publish`；`reason` 为 `baggage '<键>' has a lone surrogate and cannot be encoded as UTF-8`，只点名键、不带值，与宿主一侧逐字相同），`Host.publish` 的每一项都是这个错误；成对的代理项照发，几个键都是这样时点名先遇到的一个。它排在回调端点、权限、租户、截止时间与取消之后，载荷与 `data` 的编码之前，客户端已关闭时也报它（`plugin/invocation.md` §5，ADR-0347）。
- **回调客户端关闭之后**：插件停止、运行时收尾之后的 `Host.invoke` 与 `Host.publish` 不发请求、不重新连接，结果是 `PLUGINS_UNAVAILABLE_001` + `plugins.host.unavailable`（`reason` 为 `Unavailable: the host client is closed`，与 TypeScript、Python、PHP SDK 相同）。它排在本地核对与载荷、`data` 的编码之后：载荷编不成的仍是 `kernel.operation.invalid_payload`，`publish` 里编不成的那一项仍是 `messaging.envelope.invalid`、其余各项是已关闭的错误（`plugin/invocation.md` §5，ADR-0328、ADR-0340）。
- **Baggage 的值**：`BaggageKeys.isAcceptableValue` 还拒收孤立的代理项（成对的照收）：已登记键的这类值经 `Context.Builder.baggage` 进来时丢弃这个成员，`withBaggage` 抛 `IllegalArgumentException`；幂等键不按这条丢弃（ADR-0321）。
- **线上编码**：无值成功是 `Result<Unit>`，`Result<Maybe<T>>` 的无值是 `"value":null`。解码器自己核对重复成员、64 层与孤立的代理项，不看 `ObjectMapper` 的配置。`PrimitivesModule` 写出 `Result` 与 `Error` 时先写进缓冲、整段文本过共同检查（RFC-0001「写出与转交」，ADR-0320）：字符串（成员名与值，含细节、内部错误与成功值）有孤立的代理项、从结果或错误的根算起嵌套超过 64 层，或任何一层有重复的成员名（自定义序列化器、`@JsonRawValue` 原样嵌进去的文本）时写不出，外层的写出器一个字符也不写，不写成 U+FFFD 或 `\ud800` 这样的转义。经 `PrimitivesJson.write` 写出时抛 `IllegalArgumentException`，Jackson 的异常留作原因；直接用 `ObjectMapper` 写出时 Jackson 把它包成 `JsonMappingException`，原因是那个 `IllegalArgumentException`（ADR-0340）。`Error.literal` 与 `withText` 的文案、`FrameworkException` 的说明为空或只有空白时抛 `IllegalArgumentException`。
- **空白**：按 RFC-0001 写死的 25 个码位判断，不用 `Character.isWhitespace` 或 `String.isBlank`（它们不含 U+0085、U+00A0、U+2007、U+202F，却含 U+001C–U+001F）。
- **模板与区域**：`MessageTemplate.format(template, arguments, locale)` / `tryFormat(…, locale)` / `text(value, locale)` 与 `MessageCatalog.resolve(key, locale, arguments)` 按区域取小数点与分组符，不给区域按不变文化；`Error.message()` 按 `MessageScope` 的进程默认区域。
- **调用器**：内置步骤的归属是 `OperationInvoker.KERNEL_OWNER`，调用器复制使用者的 `PipelineBuilder` 再加内置步骤，不改动它。Observe 阶段翻译异常时 `java.lang.Error` 不翻译，`FrameworkException` 的错误进 `inner`，未处理的异常是 `InvocationErrors.UNHANDLED_EXCEPTION`。管道终点报操作未登记是 `KERNEL_NOTFOUND_001` + `kernel.operation.unknown`，参数 `id` 是操作 ID。响应在管道结束之后编码，编码时关掉 Jackson 的 `WRITE_NAN_AS_STRINGS`，非有限的浮点写不出、调用以未处理失败结束。响应里的字符串（值、成员名与映射的键）有孤立的代理项同样写不出，错误不带 `inner`（ADR-0318）。Jackson 把值与键里的孤立代理项写成转义，由写出之后的 JSON 文本检查拦下；`@JsonProperty` 这类预先编码的成员名由 Jackson 先抛出，原因链里没有框架异常。写出的整段文本过 JSON 文本检查：嵌套超过 64 层（`@JsonRawValue` 原样嵌进去的文本也算，从响应的根算起）或任何一层有重复的成员名（自定义 `JsonSerializer` 两次写同名成员、`@JsonRawValue`）同样写不出、不带 `inner`（ADR-0319）；Jackson 写出时不查重复成员、嵌套上限远大于 64，靠的是这道检查。
- **载荷**：调用器在反序列化之前按请求类型以文本顺序核对载荷，报错的先后不随 Jackson 的内部路径变。
- **清单**：`ManifestJson.tryRead` / `tryReadFile` 以 `Result<Manifest>` 返回读取失败（`KERNEL_CAPABILITY_006`），`read` / `readFile` 是它们的包装，失败时抛 `FrameworkException`；文件存在却读不出来时两者都照常抛 `IOException`。`tryRead(byte[])` 不跳过 BOM，`tryReadFile` 跳过。`Manifest.Builder.validate()` 以结果返回跨字段约束的失败（`PRIMITIVES_VALIDATION_001`），`build()` 把它抛出。`Manifest` 按生效的值比较，写出的清单再读一遍与写出前相等。可选的 `nodeRoles` 是 `Manifest.nodeRoles()` 与 `Builder.nodeRoles(List)`，角色名按 `NodeRoleName` 的文法核对、不重复，写出排在 `activation` 之后、空时不写；只有应用与特性的清单能写它，插件清单写了即 `KernelMessages.MANIFEST_NODE_ROLES_NOT_ALLOWED`。
- **文法与枚举**：规范的正则一律用 `Matcher.matches()` 整串匹配；操作 ID 另有长度上限 128 个字符（`OperationId.MAX_LENGTH`），超过即 `OperationId.validate` 与 `OperationContract.of` 抛 `IllegalArgumentException`，读清单为 `kernel.manifest.invalid`。按名字编码的枚举（`LifecycleState`、`PipelineStage`、`Stability`、`ManifestKind`、`ManifestRole`、`PluginIsolation`、`Expose`、`Network`、`SubscriptionMode`）都是 `parse(name)` 返回 `Optional`、`wireName()` 给出线上的名字。
- **插件运行时**：`Instant` 精确到纳秒，`deadline` 的九位小数不截断。运行时的消息键目录 `PluginMessages` 带 10 种区域，只供本地渲染，不随握手发送；另收了本地报出的 `messaging.envelope.invalid`（`PluginMessages.ENVELOPE_INVALID`，ADR-0315），`catalog()` 与 `templates()` 多这个键。

## 语言映射

规范把一部分写法交给各语言自己声明，Java 的写法如下。

- **载荷的请求类型**：用记录或带 Jackson 注解的类声明。必填成员写 `@JsonProperty(required = true)`，可选成员不加注解（缺少时取 Java 的缺省值：基本类型为 0 / `false`，引用类型为 `null`）。`String`、集合与数组、`Map`、嵌套的记录与 `JsonNode` / `Object` 接受 `null`；整数、浮点与布尔不论是基本类型还是包装类型都不接受 `null`，它们的列表项与字典值同样不接受。认不出的类型（枚举、`java.time`、`Optional`、`Maybe` / `TypedId`、自定义解码器、多态类型）在读到的位置单独交给 Jackson；`byte[]` 读 Base64 字符串。任意 JSON 的成员（`JsonNode`、`Object`）原样保留读到的值，写回时 JSON 值相等。
- **模板参数的值模型**（RFC-0010「模板」）：`null` 是空；`Boolean` 是布尔；`String`、其他 `CharSequence` 与 `Character` 是字符串；`Byte`、`Short`、`Integer`、`Long`、`AtomicInteger`、`AtomicLong` 是 64 位整数，`BigInteger` 超出 64 位时是浮点；`Double` 是浮点，`Float` 与 `BigDecimal` 先换成最接近的 `double`（`0.1f` 写 `0.10000000149011612`）；键都是 `String` 的 `Map` 是对象，`Collection` 与 Java 数组是数组。模型之外的值（枚举、`UUID`、`java.time` 的类型等）写成 `toString()` 的文本，不跨语言，插件要跨语言格式化时先转成字符串。
- **线上编码的数字**：`Error.details()` 里的数字写出时按上面的值模型；读回来时 64 位范围内的整数是 `Integer` 或 `Long`，其余是 `Double`，非有限值读回来是字符串。`Result.value` 的内容由值类型自己的 Jackson 配置写出。
- **同名的 `Error`**：`com.xihanfun.framework.primitives.Error` 与 `java.lang.Error` 同名，在用到它的文件里显式导入；它不是 `Throwable`，误用在编译期就报错。
- **可空性**：公开成员不接受也不返回 `null`：可能没有的值以 `Optional` 返回（`findBaggage`、`tenant()`），需要线上编码的数据字段用 `Maybe`，集合没有时是空集合；参数传 `null` 抛 `NullPointerException`。

## 设计取舍

- **并发：虚拟线程上的同步签名，不用 `CompletableFuture`。** 中间件、处理器与调用器都是同步方法，按 Java 21 虚拟线程设计：阻塞等待 I/O 时让出载体线程，调用栈与异常栈可读。构建出的 `Step`、`OperationInvoker`、`OperationRegistry` 不可变或线程安全；`Context` 不可变、按派生传递，每次操作调用的状态随派生的上下文传递（`Context.withValue`），嵌套与并发调用互不干扰；锁一律用 `ReentrantLock`，不在 `synchronized` 里阻塞。
- **取消与截止时间自己建模。** `Context` 有两个令牌：截止令牌由定时器在截止时间触发，外部令牌由 `CancellableContext.cancel()` 触发；父级取消连带子级，子级取消不影响父级。归因只看令牌：截止令牌已触发即 `KERNEL_TIMEOUT_001`，不论调用方是否也已取消。
- **JSON：Jackson。** Java 标准库没有 JSON，`jackson-databind` 是 JVM 上的事实标准、本身是 JPMS 模块、支持记录类型。原语核心类型不依赖 Jackson（原语层不含序列化代码），编码在 `primitives.json` 包里；清单只用树模型按 Schema 逐项核对、不做反射绑定，写出是手写的排版；操作用 `OperationJson.newMapper()`（注册原语编码、忽略未知字段、类型不符一律失败）。
- **有界。** 对象袋最多 1024 个条目、Baggage 最多 180 个、按派生的值最多 256 个键、操作登记表 10000 个操作，超出是编程或配置错误。管道的中间件与顺序约束不设上限，与 .NET 一致：它们由代码在启动时登记，不来自外部输入。
- **旧名留着可用。** 标了 `@Deprecated` 的名字照常工作，新代码用对应的新名：`Context.cancellation()` 对应 `cancellationError()`，`Host.INVOKE_PERMISSION` / `PUBLISH_PERMISSION` 对应 `PERMISSION_INVOKE` / `PERMISSION_PUBLISH`，`LifecycleState.stateName()` 与 `PipelineStage.manifestName()` 对应统一的 `wireName()`，`OperationErrors.UNEXPECTED` 对应 `InvocationErrors.UNHANDLED_EXCEPTION`。
- **插件运行时：grpc-java，生成代码提交进仓库。** 传输是 `grpc-netty-shaded`（自带改了包名的 Netty，不与应用自己的 Netty 冲突）加 `protobuf-java`，服务端以虚拟线程执行每一次调用，处理器、钩子与回调都可以阻塞。协议代码由 `spec/plugin/plugin.proto` 生成并提交进不导出的包 `plugin.v1`：构建不需要下载 protoc，各平台一致，CI 重新生成后核对没有差异。

## 一致性

- 现状：原语、清单、调用上下文、管道、操作与进程外插件运行时可用，示例插件 `examples/echo` 通过黑盒核对的全部 15 个用例（Linux 上经 Unix 域套接字，Windows 上经回环 TCP 与 `.cmd` 启动脚本）；`events.list` 回显处理器拿到的信封（`envelopes`），以 `--envelopes events.list` 跑 `event-envelope`（ADR-0327）。
- 认领的档（RFC-0024）：`core` 与 `plugin`；档的定义见规范仓库的 [`conformance/profiles.json`](https://github.com/XiHanFun/framework-spec/blob/main/conformance/profiles.json)。
- 缺口：无。
- 钉的规范版本：SDK 仓库 `spec/` 子模块指向的提交；发版时子模块必须正好在规范标签上。
- 成熟度：Stable，发布版钉在规范正式版标签上。
- 范围外：流式操作（操作契约还没有流式形态，`InvokeStream` 读第一帧后以 `InvalidArgument` 或 `Unimplemented` 结束）、Wasm 载体与远程 Provider 的插件侧（如 `caching.distributed@1`）。
- 怎样验证：测试直接读取 `spec/conformance/vectors`，期望值逐字相等；`VectorCoverageTest` 按档表核对认领的档要求的每个向量要么有测试回放、要么列为缺口；`EchoConformanceTest` 用 `xihan plugin verify` 跑示例插件的全部用例。CI 在 Linux 与 Windows 上都跑。
- 信封的 `time`：回放 `plugin/sdk-envelope-times.json` 的纳秒一列（ADR-0310）。写出的文本与 `text.nanoseconds` 逐字相同，读出的时刻与 `utc.nanoseconds` 相等，`unreadable` 的每一条投递都以 `INVALID_ARGUMENT` 拒绝。`Instant` 是纳秒精度，不截断，没有跳过的用例。`plugin/envelope-times.json` 同在 `plugin` 档。
- Baggage 的值：`primitives/baggage-keys.json` 的 `values` 另有以码元写出的 `acceptableUtf16` 与 `unacceptableUtf16`，按 UTF-16 码元直接组成字符串回放：前一组照收，后一组 `isAcceptableValue` 为假、`withBaggage` 抛出（ADR-0321）。
- 错误文案：回放 `plugin/error-text-writing.json` 的 `utf16` 一组（ADR-0346）。按码元组成的文案作为自由文本错误经运行时写出错误的内部入口写出，编码成字节再解回来，顶层与内部错误的 `text` 都等于期望值；`codePoints` 与 `bytes` 两组由以码点与字节存放字符串的实现回放。

### 在 CI 里跑一致性

SDK 仓库自己怎样验证：

- 向量测试直接读取 `spec/conformance/vectors`，期望值逐字相等；`VectorCoverageTest` 列出认领的档与回放的向量文件，按 `profiles.json` 核对：认领的档要求的每个向量要么有测试回放、要么列为缺口。
- `EchoConformanceTest` 把示例 echo 放进临时目录、按平台写出启动脚本，用 `xihan plugin verify` 跑全部用例。跑之前先 `dotnet tool restore`；机器上没有 .NET 时这条测试失败，确实要跳过时设 `XIHAN_CONFORMANCE_REQUIRED=0`。
- CI 在 Linux 与 Windows 上用 Temurin 21 跑 `mvn -B -ntp verify`，向量、插件一致性与协议生成代码的核对都在其中。

你自己的插件仓库照同样的思路接进 CI：打包产物、启动脚本与清单放进同一个目录，命令的版本记在本地工具清单里（`dotnet new tool-manifest` 后 `dotnet tool install XiHan.Framework.Cli`，把 `.config/dotnet-tools.json` 提交进仓库），退出码不为 0 即失败。

```bash
mvn -B package
mkdir -p out/lib && cp target/*.jar target/lib/*.jar out/lib/ && cp xihan.manifest.json out/
printf '#!/bin/sh\nexec "%s" -cp "%s/lib/*" GreetingPlugin\n' "$(command -v java)" "$PWD/out" > out/greeting
chmod +x out/greeting
dotnet tool restore
dotnet tool run xihan plugin verify --dir ./out --json --sample 'greetings.create={"name":"hi"}'
```

依赖拷进 `target/lib` 的做法取决于你的构建（如 `maven-dependency-plugin` 的 `copy-dependencies`）。Windows 上的启动脚本是 `.cmd`，清单的 `entry` 跟着写 `greeting.cmd`。

## 大型项目建议

- **一个插件一个目录**：启动脚本、`xihan.manifest.json` 与 jar 放在同一个目录，宿主按目录发现。运行时读工作目录里的清单，握手时原样交给宿主；消息目录打进 jar 的资源，用 `PluginCatalog.load` 读。
- **跨语言互通**：错误只带错误码、消息键与参数，由宿主按调用方的语言翻译；参数里不放枚举、`UUID`、`java.time` 这类写成 `toString()` 的值，先转成约定好的字符串（见[语言映射](#语言映射)）。需要线上编码的可选字段用 `Maybe`，不用 `null`。
- **版本对齐**：SDK 的发布版钉一个规范正式版标签，就是仓库 `spec/` 子模块所在的标签；宿主容忍同一大版本里任一 MINOR 的插件，插件不必与宿主同步换版本。清单的 `primitives` 写 `"1"`，与宿主的原语层大版本不同即握手失败。grpc-java 与 protobuf-java 跟 SDK 仓库 `pom.xml` 的 `grpc.version`、`protobuf.version` 走。换 SDK 版本之前读它的 [CHANGELOG](https://github.com/XiHanFun/framework-sdk-java/blob/main/CHANGELOG.md)。
- **线程模型**：服务端以虚拟线程执行每一次调用，处理器可以直接阻塞等待 I/O；别在 `synchronized` 里阻塞，要锁用 `ReentrantLock`。`withCancellation` / `withDeadline` / `withTimeout` 派生的上下文用 try-with-resources 关闭。
- **运维**：日志用 `PluginLogger` 写 stderr 的 JSON 行，`java.util.logging` 缺省也改写成这种行；用 SLF4J 等日志框架的，输出目标设成 stderr。健康回调在 `Start` 时、每次 `Health` 与 `WatchHealth` 开始时以及之后周期性调用，要快、不阻塞；订阅至少一次投递，处理器必须幂等。
- **安全**：绑定的主值与属性可能是凭据，`ResolvedBinding` 的 `toString()` 与 Jackson 输出都不带值，自己也不要写进日志与错误；`permissions` 只声明用得到的回调权限；Windows 与 macOS 上监听回环 TCP，隔离只靠会话令牌。

## 扩展点

| 扩展点 | 用途 |
| --- | --- |
| `PluginOptions.Builder.pipeline` | 插件内的管道，按阶段加自己的中间件（`PipelineBuilder.useAt`、`before` / `after`）；调用器的三个内置步骤总会加上 |
| `hooks(PluginHooks)` | `configure`、`start`、`stop`、`health` 四个生命周期回调，都有缺省实现 |
| `subscribe(Subscription, EventHandler)` | 事件订阅与处理器，`SubscriptionMode` 选订阅方式 |
| `catalog(PluginCatalog)` | 插件自己的消息目录，握手时发给宿主 |
| `PluginLogger`、`bridgePlatformLogging` | 插件自己写 stderr 的 JSON 行；运行时是否接管 `java.util.logging` 的根日志 |
| `Middleware`、`OperationHandler` | 自己实现中间件与处理器的接口，不用 lambda |
| `MessageScope` | `Error.message()` 解析文案用的进程默认目录与区域 |
| `OperationJson.newMapper()`、`PrimitivesModule` | 与调用器同样配置的 Jackson 映射器，自己读写载荷时用 |

宿主一侧的扩展（自己的 Provider、协议适配器）在 .NET 里写，见[写一个 Provider](/extending/provider)。

## 常见问题

### 直接 java 启动插件，进程一启动就报错退出

插件要由宿主或 `xihan plugin verify` 启动：`PluginRuntime.serve` 读宿主下发的 `XIHAN_PLUGIN_*` 环境变量，会话令牌为空或协议版本读不出即拒绝启动并在 stderr 写明原因。本地调试用 `xihan plugin verify --dir <插件目录>`，或把插件目录交给 .NET 宿主。

### 宿主报握手超时，或进程在握手之前退出

看插件写到 stderr 的 `error` 日志：清单与声明的核对没过（操作没列进 `contributes.operations`、消息目录缺 `en-US`、写了 `contributes.pipeline` 或 `nodeRoles`）时不监听、不写握手行。另两个常见原因：握手行之前往 stdout 打印了东西（`System.out.println`、把日志框架配到 stdout），或启动脚本依赖的 `JAVA_HOME`、`PATH` 不在宿主继承的环境变量里。

### 启动脚本报 Unrecognized option: --sun-misc-unsafe-memory-access

JDK 21、22 不认得这个选项，只在 JDK 23 及以上加它。

### 回调宿主得到 `plugins.callback.denied`

清单 `permissions` 没有声明，或宿主没有授予回调要的权限：`Host.invoke` 要 `Host.PERMISSION_INVOKE`（`capability:kernel.pipeline`），`Host.publish` 要 `Host.PERMISSION_PUBLISH`（`capability:messaging.queue`）。权限在发请求之前就在本地核对。

### 模块路径上运行时报 InaccessibleObjectException

Jackson 读不到请求与响应类型：把它们所在的包 `opens` 给 `com.fasterxml.jackson.databind`，插件运行时用到的 grpc 与 protobuf 自动模块也要进入模块图（见[安装](#安装)）。

## 延伸阅读

- [规范与多语言](/appendix/spec)：规范、一致性档与各 SDK 的总览
- [进程外插件](/plugins/out-of-process)：宿主一侧的加载、配置、回调与失败降级
- [一致性套件与门禁](/testing/conformance)：.NET 侧的套件与回放向量
- SDK 仓库：[README](https://github.com/XiHanFun/framework-sdk-java)、[CHANGELOG](https://github.com/XiHanFun/framework-sdk-java/blob/main/CHANGELOG.md)（各版本使用者可感知的变更）、示例 [`examples/echo`](https://github.com/XiHanFun/framework-sdk-java/tree/main/examples/echo)
- [gRPC Java](https://grpc.io/docs/languages/java/)、[JEP 444：虚拟线程](https://openjdk.org/jeps/444)
