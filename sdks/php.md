来源：https://framework.docs.xihanfun.com/sdks/php

# PHP SDK

用 PHP 写由 .NET 宿主启动的进程外插件，或在 PHP 应用里按同一套原语、清单、管道与操作契约执行操作。读完这一页你能写出一个通过黑盒核对的 PHP 插件，并知道它与宿主共用哪些规则、PHP 的写法差在哪里。

## 概念

[framework-sdk-php](https://github.com/XiHanFun/framework-sdk-php) 是 [XiHan Spec](/appendix/spec) 的 PHP 实现。规范以 submodule 放在 SDK 仓库的 `spec/`，SDK 回放规范的一致性向量、示例插件通过黑盒核对 `xihan plugin verify`，语义、错误码、消息键与线上编码与 .NET 参考实现（[XiHan.Framework](https://github.com/XiHanFun/XiHan.Framework)）相同；API 按 PHP 的习惯写。「一份语言中立的规范、多个实现」这件事本身见[语言中立规范与多语言 SDK](/concepts/language-neutral)。

> 图：PHP SDK 的模块自上而下分层，每层标出它实现的 RFC；插件运行时经 xihan.plugin.v1 与 .NET 宿主通信

| 适合 | 不适合 |
| --- | --- |
| 用 PHP 写插件，给 .NET 宿主提供操作、订阅事件、回调宿主的操作与消息 | 在 PHP 里跑一个完整的宿主：能力求解、协议适配器与各子系统只在 .NET 里 |
| 把已有的 PHP 业务代码包成宿主能调用的操作 | 远程 Provider 的插件侧（如 `caching.distributed@1`）：目前只有 Go SDK 提供 |
| 在 PHP 应用里沿用同一套 `Result` / `Error`、错误码、消息键与线上编码 | 流式操作、Wasm 插件，以及处理函数长时间阻塞的场景（同一进程里的调用共用一个事件循环） |

宿主一侧怎样发现、配置插件与处理失败见[进程外插件](/plugins/out-of-process)。

## 安装

```bash
composer require xihanfun/xihan-framework
```

要求 PHP 8.3 或更高版本与 `ext-json`（`composer.json` 的 `require`），CI 在 Linux 与 Windows 上用 PHP 8.3 与 8.4 跑。除此之外运行时只依赖 PHP 核心；插件运行时另需几个 Composer 包，列在 `suggest` 里（见[写一个插件](#写一个插件)）。版本列表见 [Releases](https://github.com/XiHanFun/framework-sdk-php/releases)。

## 模块

命名空间都在 `XiHan\Framework\` 之下。

| 命名空间 | 内容 | 规范 |
| --- | --- | --- |
| `Primitives` | `Error` / `ErrorCode`、`Result<T>`、`Maybe<T>`、`Unit`、`TypedId`、`LifecycleState`、`PipelineStage`、`Stability`、`BaggageKeys`、`OperationId`、`JsonPath`、消息键与模板（`MessageTemplate`、`MessageScope`、`MessageCatalog`、`LocaleName`）、内核的错误码与消息（`KernelErrors`、`KernelMessages`）、带错误码的异常（`FrameworkException`） | RFC-0001、RFC-0010、`conventions/` |
| `Manifest` | `xihan.manifest.json` 的模型、读取、按规范排版写出与跨字段校验，能力声明与依赖文本 | RFC-0002、`manifest/manifest.schema.json` |
| `Invocation` | `Context`：取消令牌与截止时间（`Cancellation`、`CancellationSource`、`Clock`）、W3C 追踪、Baggage、对象袋（`Items`） | RFC-0003 |
| `Pipeline` | 十一阶段的 `PipelineBuilder`：`use` / `useAt` / `useNamedInstance`、`before` / `after`、`describe` / `dump`、`build` | RFC-0004 |
| `Operation` | `Contract`、`Schema`、`Shape`（请求的形状）、`Codec`、`Registry`（容量 10000）、经完整管道执行的 `Invoker`（XGI：JSON 请求与响应，另有类型化入口）、`Current` | RFC-0011 |
| `Plugin` | 进程外插件运行时 `Runtime::serve()`（协议 `xihan.plugin.v1`）、`Options`、`Hooks`、`Subscription` / `Envelope`、`Health`、`Configuration`、`Catalog`、宿主回调客户端 `Host`、写 stderr 的 JSON 日志 `Logger`；协议消息 `Protocol\V1` 由 `spec/plugin/plugin.proto` 生成 | RFC-0017、`plugin/` |

## 快速开始

```php
use XiHan\Framework\Invocation\Context;
use XiHan\Framework\Operation\{Codec, Contract, Expose, Invoker, Registry, Request, Shape};
use XiHan\Framework\Pipeline\{ClosureMiddleware, PipelineBuilder, Placement};
use XiHan\Framework\Primitives\{BaggageKeys, Error, PipelineStage, Result, Stability};

final readonly class CreateOrder
{
    public function __construct(public int $quantity) {}

    /** 请求的形状：quantity 是必填的 32 位整数 */
    public static function shape(): Shape
    {
        return Shape::object(['quantity' => Shape::int32()->required()]);
    }

    /** 用核对过的值创建请求 */
    public static function create(mixed $value): self
    {
        /** @var array{quantity: int} $value */
        return new self($value['quantity']);
    }
}

final readonly class OrderCreated
{
    public function __construct(public string $id, public int $quantity) {}
}

$registry = new Registry();
$registry->add(
    new Contract('orders.create', Stability::Stable, [Expose::Http], permission: 'orders.write'),
    static function (Context $context, CreateOrder $request): Result {
        if ($request->quantity <= 0) {
            return Result::fail(Error::validation('ORDERS_VALIDATION_001', 'orders.quantity.invalid', ['min' => 1]));
        }

        return Result::ok(new OrderCreated('o-' . $context->correlation(), $request->quantity));
    },
    Codec::typed(CreateOrder::class, CreateOrder::shape(), CreateOrder::create(...), OrderCreated::class),
);

$observe = new ClosureMiddleware('App\Observe', static function (Context $context, \Closure $next): Result {
    $outcome = $next($context);
    // 在这里记日志与指标；$outcome->error() 是失败原因

    return $outcome;
});
$invoker = new Invoker($registry, (new PipelineBuilder())->useAt($observe, PipelineStage::Observe, Placement::End, 'app'));

$context = Context::create(timeout: 2.0, baggage: [BaggageKeys::CORRELATION => 'c1']);
$response = $invoker->invoke($context, new Request('orders.create', '{"quantity":2}'));
echo json_encode($response->outcome), ' ', $response->payload; // {"ok":true} {"id":"o-c1","quantity":2}
```

1. 操作用 `Registry::add` 登记：契约、处理函数，以及可选的 `Codec`、`Schema` 与归属（缺省 `app`）。PHP 没有不经反射的类型化 JSON 解码，所以 `Codec::typed` 显式给出请求类型名、请求的形状（`Shape`）、创建函数与响应类型名；不需要类型时用缺省的 `Codec::json()`，请求是按值模型读出的 `JsonObject`。`Invoker::invokeTyped($context, $id, $request, $responseType)` 不经 JSON 直接以请求对象执行。
2. 可恢复失败返回 `Result::fail(...)`，不抛异常。错误码按 `<领域大写>_<KIND>_<NNN>`，文案用消息键；`Error::message()` 经 `MessageScope::setDefault(new MessageCatalog([...]), 'zh-CN')` 设置的目录按区域解析，再找 SDK 自带的内核消息英文模板（`KernelMessages`），都没有时是「键 (参数)」。内核的错误码与工厂集中在 `KernelErrors`，消息键在 `KernelMessages`。
3. 编程错误与配置错误抛带错误码的异常（`FrameworkException` 接口）：参数非法是 `InvalidArgumentException`，清单、管道约束与操作重复登记这类装配错误是 `ConfigurationException`，强行从失败的 `Result` 取值是 `FailureException`。操作 ID 不超过 128 个字符（`OperationId::MAX_LENGTH`），`OperationId::isValid` 判定，`Contract` 收到更长的抛 `InvalidArgumentException`，读清单为 `kernel.manifest.invalid`。
4. 中间件与处理函数的签名是同步的。取消只经令牌通知，调用器不中止处理函数：处理函数看 `$context->isCancelled()`，`$context->cancellationError()` 给出 `KERNEL_TIMEOUT_001` 或 `KERNEL_CANCELLED_001`。`withCancellation($token)` 派生一个还能被另一个令牌取消的上下文，`withDeadline($deadline)` 派生截止时间更早的上下文（只能收紧）。
5. 中间件用 `Current::descriptor($context)`、`request`、`requestObject`（Validate 阶段解码好的请求）与 `responseObject`（编码之前的响应）看这次调用。
6. 清单与线上编码：

   ```php
   use XiHan\Framework\Manifest\Manifest;
   use XiHan\Framework\Primitives\{Error, Result};

   $manifest = Manifest::readFile(__DIR__ . '/xihan.manifest.json'); // 不合法抛 ConfigurationException（KERNEL_CAPABILITY_006）
   $read = Manifest::tryReadFile(__DIR__ . '/xihan.manifest.json');  // 不抛异常：Result<Manifest>，失败的原因在 $read->error()
   echo $manifest->toJson();                                         // 按 RFC-0002「写出」排版，各语言逐字相同

   echo Result::fail(Error::literal('ORDERS_CONFLICT_001', 'stale'))->toJson();
   // {"ok":false,"error":{"code":"ORDERS_CONFLICT_001","message":"stale"}}
   $result = Result::fromJson('{"ok":true,"value":{"id":"o1"}}');   // 有值结果；对象是 JsonObject，$result->valueOrThrow()['id']
   $done = Result::unitFromJson('{"ok":true}');                       // 无值结果
   $found = Result::maybeFromJson('{"ok":true,"value":null}');        // 值类型为 Maybe 的结果，null 即无值
   ```

## 写一个插件

这一节是插件一侧用 PHP 的写法；宿主怎样发现、启动与降级插件，见[进程外插件](/plugins/out-of-process)。插件是宿主启动的子进程，工作目录就是插件目录：`Runtime::serve()` 核对清单与声明，监听本机端点，向 stdout 写握手行，然后服务到 `Stop`、stdin 关闭或 SIGTERM。

> 图：进程外插件的一生：宿主启动进程、读握手行，按固定次序配置与启动，之后双向调用都带会话令牌，停止时插件在宽限内以退出码 0 退出

插件运行时的依赖是可选的，用到时再装（不需要 PHP 的 gRPC 扩展）：

```bash
composer require xihanfun/xihan-framework amphp/socket amphp/http google/protobuf
```

这三个包会带进 revolt/event-loop、amphp/amp 与 amphp/hpack，运行时同样核对它们；pcntl 扩展可选（见下面的第 8 条）。缺依赖时 `Runtime::serve()` 拒绝启动：在 stderr 记一条 `error` 日志（写明要装的包），返回非零的退出码。入口脚本：

```php
use XiHan\Framework\Invocation\Context;
use XiHan\Framework\Operation\{Contract, Registry};
use XiHan\Framework\Plugin\{Options, Runtime};
use XiHan\Framework\Primitives\{JsonObject, Result, Stability};

require __DIR__ . '/vendor/autoload.php';

$registry = new Registry();
$registry->add(
    new Contract('greetings.create', Stability::Experimental),
    static fn (Context $context, JsonObject $request): Result => Result::ok(['text' => 'Hello, ' . $request['name']]),
);

// 宿主以插件目录为工作目录启动插件：握手时原样发出这份清单，宿主逐字段与目录里的文件比对
exit(Runtime::serve(new Options(
    manifest: (string) file_get_contents(getcwd() . '/xihan.manifest.json'),
    registry: $registry,
)));
```

清单 `xihan.manifest.json` 放在插件目录里：

```json
{
  "$schema": "https://spec.xihanfun.com/manifest/v1.json",
  "id": "xihan.samples.greeting-php",
  "version": "0.1.0",
  "primitives": "1",
  "stability": "experimental",
  "kind": "plugin",
  "isolation": "out-of-process",
  "contributes": { "operations": [ "greetings.create" ] },
  "activation": [ "onStartup" ],
  "entry": "greeting"
}
```

1. 清单与启动前的核对：`kind` 为 `plugin`、`isolation` 为 `out-of-process`，`primitives` 写本 SDK 支持的原语层大版本 `1`，不写 `contributes.pipeline`（只有 Wasm 插件能贡献中间件）；插件服务的每个操作都列在 `contributes.operations`，订阅的（主题，类型）不重复。操作没有声明、订阅重复、缺 `XIHAN_PLUGIN_SESSION` 等环境变量、`XIHAN_PLUGIN_PROTOCOL_VERSIONS` 读不出或监听失败时 `serve()` 拒绝启动：不监听、不写握手行，在 stderr 记一条 `error` 日志，返回 `Runtime::EXIT_REFUSED`（1）。健康项写进 `contributes.health`；启动时不核对，健康回调报上来的未声明的名字在运行时记 `warning`。清单 `activation` 里 `onEvent:` 的模式可以带下划线（如 `onEvent:order_events.*`）。插件清单不写 `nodeRoles`：插件在哪个节点上加载由插件宿主的配置决定，写了即以 `primitives.manifest.node_roles_not_allowed` 拒绝（ADR-0370）。
2. 启动脚本：`entry` 是相对插件目录的可执行文件。宿主只继承少数环境变量，脚本要写 PHP 与入口脚本的绝对路径：Unix 上是带 shebang、可执行的 sh 脚本（`exec /usr/local/bin/php /srv/greetings/plugin.php "$@"`），Windows 上是 `.cmd`（`@"C:\php\php.exe" "C:\srv\greetings\plugin.php" %*`）。
3. 订阅、回调与目录都在 `Options` 里给出：事件订阅（`Subscription`，至少一次投递，处理器收到 `Context`、`Envelope` 与投递次数，必须幂等）、生命周期回调（`Hooks`：`configure`、`start`、`stop`、`health`）与插件自己的消息目录（`Catalog::fromDirectory($name, $directory)`，要有 `en-US`）。回调抛出时，交给宿主的 `reason` 只是异常的简单类名（匿名类写成 `父类@anonymous`），文本只写进 stderr；返回的不是 `Result` 按抛出 `TypeError` 处理，健康回调返回的不是 `Health` 时健康结果是 Degraded。
4. 配置：配置回调收到的 `Configuration` 原样带着配置节，另有两种类型化读取：按键路径逐个读（`string()`、`int()`、`float()`、`bool()`、`value()`，键按 `:` 分段，找不到为 `null`，读不成抛 `InvalidArgumentException`；`string()` 读浮点叶子的文本不随进程的 `serialize_precision` 变），或按形状整节读（`decode(Shape)`，返回与 `Codec::typed()` 交给创建函数相同的数组）。两种读法都按 ASCII 不区分大小写匹配成员名，字符串叶子按 JSON 数字的文法读成数字，布尔只认 `true` / `false`（按 ASCII 不区分大小写）。绑定：`Configuration::$bindings` 与 `binding($name)` 给出 `ResolvedBinding`：`$name`、`$type`、主值 `$value` 与属性 `$properties`（属性名 → 属性值，区分大小写、原样；没有属性时是空数组；只挂属性的绑定 `$value` 为空串）。PHP 的数组把纯数字的属性名（`0`、`8080`）存成整数键：按名字读用 `property($name)`（没有为 `null`）与 `hasProperty($name)`，要属性名用 `propertyNames()`，一律按字符串。主值与属性值可能是凭据：`var_dump()` 与 `print_r()` 只带绑定名、类型与属性名；`ResolvedBinding` 实现 `JsonSerializable`，`json_encode()` 与 SDK 的 `Logger` 写绑定（含数组里、对象属性里的绑定与含绑定的 `Configuration`）只有 `{"name":…,"type":…,"propertyNames":[…]}`，属性名一律是字符串、按字节升序，读不回绑定本身。`var_export()`、`serialize()`、`(array)` 与 `get_object_vars()` 不经钩子，仍带全部值，不要把它们的结果写进日志。清单里的绑定缺省必需（`required` 缺省 `true`），部署里没有它时宿主不配置插件；可以没有的写 `"required": false`，这时 `binding($name)` 可能找不到它。
5. 回调宿主：处理函数里用 `Host::of($context)` 取宿主回调客户端，`invoke` 经宿主的完整管道，`publish` 是批量、逐项结果。`Envelope::$time` 是 `?DateTimeImmutable`，构造参数收 `?DateTimeInterface`（复制成 `DateTimeImmutable`）：发布时换算成 UTC 写成 RFC 3339，以 `Z` 结尾，秒的小数去掉末尾的 0、整秒不写小数点，最多六位；不在本地核对，0001–9999 年之外的照写，宿主以 `messaging.envelope.invalid_time` 拒绝那一项。收到的信封里，宿主写来的文本按 RFC-0003 规则 8 读成 UTC 的 `DateTimeImmutable`，比微秒更细的小数截断；读不出时投递以 gRPC `INVALID_ARGUMENT` 拒绝。`Envelope::$dataSchema`（构造参数在最后，用 `dataSchema:` 传，空串是没有）是 CloudEvents 的 `dataschema`，收到与发布都原样。清单 `permissions` 要声明 `capability:kernel.pipeline`（`Host::invoke`）或 `capability:messaging.queue`（`Host::publish`）并由宿主授予；权限、租户与截止时间在发出之前先在本地核对，不合不发请求。回调端点按顺序取 `XIHAN_PLUGIN_HOST_ADDRESS` 里第一个本平台支持的项，之后不换：Unix 域套接字（要 PHP 提供 `unix` 传输，Windows 之外）与回环 TCP，PHP 连不了命名管道；宿主总在最后给出回环 TCP，所以 Windows 上回调经回环 TCP 进行。一个都没有时插件照常服务，回调以 `PLUGINS_UNAVAILABLE_001` + `plugins.host.unavailable` 失败，`Host::endpoint()` 为 `null`。
6. 监听端点：Linux 与 macOS 上是 Unix 域套接字，放在新建的私有目录里（`0700`，套接字 `0600`，停止后删除；临时目录的路径含空白、不是合法的 UTF-8 或太长时改用 `/tmp`）；Windows 上是回环 TCP（`127.0.0.1` 的随机端口），隔离只靠会话令牌。`Options` 的 `network` 与 `address` 可以改；PHP 不能以非阻塞方式服务命名管道，不支持 `npipe`。
7. 处理函数会阻塞事件循环：运行时每个调用一个 Fiber，处理函数仍是同步签名，阻塞的处理函数会挡住同一进程里的其他调用，耗时的 I/O 用 amphp 的非阻塞接口。
8. 日志与退出：stdout 只有握手行，日志写 stderr 的 JSON 行，`Logger` 也可以给插件自己用。`Stop`、stdin 关闭与 SIGTERM 按规范的时限收尾后以退出码 0 退出。SIGTERM 要 pcntl 扩展（只在 Unix 上有），没有时按系统缺省终止进程；Windows 上宿主以关闭 stdin 作为终止信号。

用框架的命令 `xihan plugin verify` 核对（NuGet 上的 .NET 工具，要 .NET SDK；选项见 [plugin verify](/packages/cli#plugin-verify)）：

```bash
xihan plugin verify --dir <插件目录> --sample 'greetings.create={"name":"hi"}'
```

完整的示例在 [`examples/echo`](https://github.com/XiHanFun/framework-sdk-php/tree/main/examples/echo)：五个操作（`echoes.create`、故意崩溃的 `echoes.crash`、经宿主回调转发的 `echoes.relay`、回显收到信封的 `events.list` 与经宿主发布事件的 `events.publish`）、两种订阅方式、健康项、配置节与宿主回调；入口 `bin/echo.php` 经仓库的自动加载运行，只在 SDK 仓库的检出里能用。[`tests/Plugin/ConformanceTest.php`](https://github.com/XiHanFun/framework-sdk-php/blob/main/tests/Plugin/ConformanceTest.php) 把它放进临时目录、生成启动脚本，并用 `xihan plugin verify` 跑全部用例。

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

PHP 的写法与差异：

- **`Result` 与 `Error` 的读写**：读取按结果的种类选入口（`Result::fromJson`、`unitFromJson`、`maybeFromJson`），它们先过 JSON 文本的共同检查；`fromWire` 收已解码的值，看不出重复成员。写出用 `toJson()`，数字按值模型；自己 `json_encode` 时要带 `JSON_PRESERVE_ZERO_FRACTION`，并把 `serialize_precision` 设为 `-1`。`toJson()` 写出严格（RFC-0001「写出与转交」，ADR-0320）：字符串不是合法的 UTF-8（含编成 UTF-8 的代理项）由 `json_encode` 先报，从结果或错误的根算起嵌套超过 64 层（成功值的最外层是第 2 层，`RawJson` 原样放回的原文也算），或任何一层有重复的成员名时同样写不出，都抛 `\JsonException`、不交出文本；`json_encode` 在 512 层以内照写，所以写完再过 `JsonText::check`。`Error::literal()` 与 `withText()` 的文案为空或只有空白时抛 `InvalidArgumentException`。
- **空白**：按 RFC-0001 写死的 25 个码位、以 UTF-8 码位判断，不用只认 ASCII 的 `ctype_space` 与 `trim`。
- **调用器**：传入的 `PipelineBuilder` 不变，三个内置步骤登记在它的副本上，再登记同名的中间件是重复登记。下游抛出 amphp 的 `Amp\CancelledException`（SDK 不依赖 amphp，按类名认出它）按取消归因，不当作未处理的异常。响应写不出（浮点是 NaN 或无穷；非法 UTF-8，含编码成 UTF-8 的代理项（`"\xED\xA0\x80"`）与单个 `0xFF`，值、数组的键、`JsonObject` 的成员名与对象的属性名都算；编码函数抛出）时调用以未处理失败结束，不抛给调用方；非法 UTF-8 的错误不带 `inner`，不写成 U+FFFD（ADR-0318）；`KernelErrors::unhandledException()` 的参数可以不传，不传时不带 `inner`。写出的整段文本还要过 JSON 文本的共同检查（`JsonText::check`）：嵌套超过 64 层（`RawJson` 原样嵌进去的文本也算，从响应的根算起）同样写不出、不带 `inner`（ADR-0319）；`json_encode` 在 512 层以内照写，所以写完再核对。数组、`JsonObject` 与对象写不出重复的成员名。中间件以成功短路时，可以经 `Current::setResponsePayload` 交出记录的响应。
- **上下文**：`Context::create(baggage: …)` 是外部输入，已登记键的值不合时丢弃这个成员（幂等键除外），键不合文法时抛 `InvalidArgumentException`；`withBaggage()` 给出不合的值抛 `InvalidArgumentException`。PHP 的字符串是字节，`BaggageKeys::isAcceptableValue` 拒收不是合法 UTF-8 的值，编成 UTF-8 的孤立代理项（`ED A0 80` 等）也在其中（ADR-0321）。`sampled()` 在没有上游的采样决定时是 `null`，`isSampled()` 给出布尔。没有事件循环时，截止时间在轮询令牌时核对时钟。
- **清单**：`Manifest::tryRead` / `tryReadFile` 以 `Result` 返回读取失败（`KERNEL_CAPABILITY_006`），`read` / `readFile` 是它们的包装，失败时抛 `ConfigurationException`，`toError()` 是逐字的错误。`tryRead` 不跳过 BOM，`tryReadFile` 跳过。跨字段约束在 `Manifest::validate()`（`PRIMITIVES_VALIDATION_001`），构造清单时不核对。可选的 `nodeRoles` 是 `Manifest::$nodeRoles`（构造参数 `nodeRoles` 在最后），读取核对至少一项、角色名文法与不重复，写出排在 `activation` 之后、空时不写；只有应用与特性的清单能写它。
- **模板**：`MessageTemplate::format()` / `tryFormat()` 与 `MessageCatalog` 按区域取小数点与分组符（`MessageTemplate::numberSymbols()`），`describe` 按不变文化。
- **插件运行时**：PHP 的时刻精确到微秒，`deadline` 更细的小数截断。运行时消息键的 10 种区域模板在 `PluginMessages::catalog()`，只供本地渲染，不随握手发送。
- **回调的载荷**：`Host::invoke` 的 `$payload` 与信封的 `$data` 都是字节串，原样发出，由宿主核对；PHP 没有字符串与 UTF-8 之间的转换，`plugin/invocation.md` §1、§5 的严格编码（ADR-0312、ADR-0315）对 PHP 不用改。
- **回调的元数据**：写进 `metadata.baggage` 的值（上下文里已登记的键，实际只有幂等键可能带这样的值）不是合法的 UTF-8 即不发请求：PHP 的字符串是字节串，孤立的代理项在这里就是编成 UTF-8 的代理项（如 `"\xED\xA0\x80"`），判定用 PCRE 的 UTF-8 校验（`preg_match('//u', …)`），过长编码、截断的序列与 U+10FFFF 以上的码位同样不通过。结果是 `PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为操作 ID，`Host::publish` 里为 `publish`；`reason` 为 `baggage '<键>' has a lone surrogate and cannot be encoded as UTF-8`，只点名键、不带值，与宿主一侧逐字相同），`Host::publish` 的每一项都是这个错误；平面以外的字符是合法的四字节 UTF-8，照常发出，几个键都是这样时点名先遇到的一个。它排在回调端点、权限、租户、截止时间与取消之后，客户端已关闭时也报它，不从回调里抛出 protobuf 的异常（`plugin/invocation.md` §5，ADR-0347）。
- **回调客户端关闭之后**：`Host::close()`（运行时收尾时调用，可以调用多次）之后的回调不发请求、不重新连接，结果是 `PLUGINS_UNAVAILABLE_001` + `plugins.host.unavailable`（`reason` 为 `Unavailable: the host client is closed`），排在本地核对之后，`publish` 的每一项都是这个错误；进行中的回调被切断时按映射表的 `Cancelled` 一行（`plugin/invocation.md` §5，ADR-0328）。
- **写给宿主的错误细节**：插件交回或回调里写出的 `Error.details` 不是合法的 UTF-8 或超过 64 层时，这个错误不带细节、其余字段照写，内部错误的细节各自核对（`plugin/invocation.md` §3，ADR-0320）。
- **写给宿主的错误文案**：自由文本错误的文案（含内部错误的）不是合法的 UTF-8 时，按 Unicode 的「最大子部分」换成 U+FFFD 写出：从不能解码的位置起，能成为合法 UTF-8 序列开头的最长前缀换一个、不能的一个字节换一个，如 `"\xF0\x9F\x98b"` 写成 U+FFFD 加 `b`，编成 UTF-8 的代理项 `"\xED\xA0\x80"` 换成三个，`"\xC0\xAF"` 换成两个。与设了 `mb_substitute_character(0xFFFD)` 的 `mb_scrub` 相同，SDK 自己实现、不要求 mbstring，整个错误照常写出（`plugin/invocation.md` §3「写出 `Error` 的文案」，ADR-0339）。这条替换由 `plugin/error-text-writing.json` 的 `bytes` 一组回放（ADR-0346）。

## 语言映射

规范把取决于语言的地方交给各 SDK 写明，PHP 的做法：

- **JSON 文本的共同检查**：语法、嵌套层数、孤立的代理项转义与原始控制字符交给 `json_decode`，非法 UTF-8 由 PCRE 的 UTF-8 校验拒绝，重复成员在原文上找（`json_decode` 遇到重复取最后一个）。过了检查之后按内部的读取器读成保留文本顺序与原文写法的树，不经 `stdClass`。
- **文法的匹配**：PCRE 的 `$` 在结尾的换行之前也算匹配，所以规范文法的正则都带 `D` 修饰符。操作 ID 另有长度上限 128 个字符（`OperationId::MAX_LENGTH`）。
- **值模型**（RFC-0010「模板」）：`null`、`bool`、`string`、`int`（PHP 的 `int` 就是 64 位）、`float` 原样。SDK 读出的 JSON 对象是 `JsonObject`：不可变，成员按文本顺序，`{}` 与 `[]` 不混淆，用 `$object['name']`、`get()` 取成员，`with()` 得到改了一个成员的新对象。PHP 自己的数组是列表（`array_is_list`，含空数组 `[]`）时是数组，否则是对象；`stdClass` 也是对象。模型之外的值写成 PHP 的文本：`BackedEnum` 取值的文本，`UnitEnum` 取名字，`Stringable` 取 `(string)`，`DateTimeInterface` 取 ATOM 格式，`JsonSerializable` 取 `jsonSerialize()` 再归入，其余对象写类型名。它们不跨语言，插件要跨语言格式化时先转成字符串。
- **请求的形状**（RFC-0011 规则 2）：成员用 `Shape` 声明，成员名区分大小写，未知成员忽略。
  - 必填：`Shape::string()->required()`；只要求出现，值为 `null` 也算出现。
  - 可选：不加 `required()`，缺少时交给创建函数的数组里没有这个键。
  - 接受 `null`：`string()`、`listOf()`、`mapOf()`、`object()` 与 `any()` 接受 `null`（等于没有值），`int32()`、`int64()`、`float()`、`bool()` 与它们的数组项、字典值不接受，加 `nullable()` 才接受。
  - 交给创建函数的值：对象与字典是以成员名为键的数组（PHP 会把纯数字的键转成整数）。
  - 任意 JSON：`any()` 交出 `RawJson`，`json` 是读到的原文，`decode()` 取 `json_decode` 的对象模式结果；写出时把原文原样放回，`1e400`、超出双精度的整数与 `2.0` 写回时 JSON 值不变。`RawJson::of()` 包装自己的 JSON 文本。
  - `Codec::json()` 不核对形状，请求是按值模型读出的 `JsonObject`：`1e400` 这类上溢的数字读成双精度无穷，作为响应原样返回时写不出。要原样保留原文时用 `typed()` 与 `any()`。

## 设计取舍

- **同步签名与取消**：中间件与处理函数的签名是同步的，可以运行在 Fiber 里。取消令牌可轮询、可登记回调；没有事件循环时截止时间在轮询时核对时钟，接入事件循环时宿主在截止时刻调用 `DeadlineCancellation::poll()`。
- **泛型**：以 PHPStan 的 `@template` 标注。
- **旧名留着可用**：`Context`、`PipelineBuilder`、`Manifest` 与 `OperationErrors` 上的错误码与消息键常量、`OperationErrors::deadlineBeforeStart()` 与 `unhandledException()` 标了 `@deprecated`，照常工作；新代码用 `KernelErrors` 与 `KernelMessages`。
- **插件运行时**：运行在 amphp 的事件循环（Revolt）上。PHP 的 gRPC 扩展只有客户端，所以 gRPC 的服务端与客户端（明文 HTTP/2，按先验知识）由本 SDK 实现：帧的解析与 HPACK 用 amphp/http，连接、流、流量控制与 gRPC 的消息、状态与尾部在 `Plugin\Internal\Grpc`。插件协议的连接都在本机、长期保持，不设空闲超时这类面向公网的限制；内存由流的接收窗口、每条消息 4 MiB 的上限与 100 个并发流限定。协议消息用 google/protobuf 的纯 PHP 运行时，不需要额外的 PHP 扩展。
- **Windows**：PHP 读非阻塞的管道时，管道开着却没有数据会一直等，所以 Windows 上另起一个只阻塞读 stdin 的 PHP 子进程，定时看它是否退出，插件退出时终止它。Windows 没有 pcntl，SIGTERM 不处理。

## 一致性

- 现状：原语、清单、调用上下文、管道、操作与进程外插件运行时可用，示例插件 `examples/echo` 通过黑盒核对的全部用例：`events.list` 回显处理器拿到的信封（`envelopes`），以 `--envelopes events.list` 跑 `event-envelope`（ADR-0327）。
- 认领的档（RFC-0024）：`core` 与 `plugin`；档的定义见规范仓库的 [`conformance/profiles.json`](https://github.com/XiHanFun/framework-spec/blob/main/conformance/profiles.json)。
- 缺口：无。
- 钉的规范版本：SDK 仓库 `spec/` 子模块指向的提交；发版时子模块必须正好在规范标签上。
- 成熟度：Stable，发布版钉在规范正式版标签上。
- 范围外：流式操作（操作契约还没有流式形态，`InvokeStream` 读第一帧后以 `InvalidArgument` 或 `Unimplemented` 结束）、Wasm 载体与远程 Provider 的插件侧（如 `caching.distributed@1`）；管道运行期的成组登记与按归属撤回是宿主能力，不提供。
- 怎样验证：测试直接回放 `spec/conformance/vectors`；[`tests/VectorCoverageTest.php`](https://github.com/XiHanFun/framework-sdk-php/blob/main/tests/VectorCoverageTest.php) 按档表核对认领的档要求的每个向量要么被测试回放、要么列为缺口；`tests/Plugin/ConformanceTest.php` 用 `xihan plugin verify` 对示例插件跑全部用例，要求全部通过、没有跳过。CI 在 ubuntu 与 windows 上都跑，并核对插件协议的生成代码与 `plugin.proto` 一致。
- 信封的 `time`：回放 `plugin/sdk-envelope-times.json` 的微秒一列（ADR-0310）。写出的文本与 `text.microseconds` 逐字相同，读出的时刻与 `utc.microseconds` 相等（比微秒更细的小数截断），`unreadable` 的每一条投递都以 `InvalidArgument` 拒绝。`plugin/envelope-times.json` 同在 `plugin` 档。
- Baggage 的值：`primitives/baggage-keys.json` 的 `values` 另有以码元写出的 `acceptableUtf16` 与 `unacceptableUtf16`，按 WTF-8 组成字节回放：前一组（成对的代理项合成平面以外的一个字符）照收，后一组（编成 UTF-8 的孤立代理项）`isAcceptableValue` 为假（ADR-0321）。
- 错误文案：回放 `plugin/error-text-writing.json` 的 `bytes` 一组（ADR-0346）。每例的原始字节作为自由文本错误的文案经 `Protocol::toProtoError` 写出，编码成字节再解回来，顶层与内部错误的 `text` 都等于期望值；`utf16` 与 `codePoints` 两组由以 UTF-16 与码点存放字符串的实现回放。

### 在 CI 里跑一致性

SDK 仓库自己怎样验证：

- 测试直接回放 `spec/conformance/vectors`；[`tests/VectorCoverageTest.php`](https://github.com/XiHanFun/framework-sdk-php/blob/main/tests/VectorCoverageTest.php) 列出认领的档与回放的向量文件，按 `profiles.json` 核对：认领的档要求的每个向量要么被测试回放、要么列为缺口。
- [`tests/Plugin/ConformanceTest.php`](https://github.com/XiHanFun/framework-sdk-php/blob/main/tests/Plugin/ConformanceTest.php) 把示例 echo 放进临时目录、生成启动脚本，用 `xihan plugin verify` 以 `--config '{"greeting":"hello"}' --exclude echoes.crash --envelopes events.list` 跑全部用例，要求全部通过、没有跳过。跑之前先 `dotnet tool restore`；机器上没有 .NET 时这条测试失败，确实要跳过时设 `XIHAN_CONFORMANCE_REQUIRED=0`。
- CI 用 PHP 8.3 与 8.4 跑 `composer validate --strict`、`composer lint` 与 `composer analyse`（PHPStan），在 Linux 与 Windows 上跑 `composer test -- --all`，并核对插件协议的生成代码与 `plugin.proto` 一致。

你自己的插件仓库照同样的思路接进 CI：插件目录里放清单与启动脚本，命令的版本记在本地工具清单里（`dotnet new tool-manifest` 后 `dotnet tool install XiHan.Framework.Cli`，把 `.config/dotnet-tools.json` 提交进仓库），退出码不为 0 即失败。

```bash
composer install --no-dev
mkdir -p out && cp xihan.manifest.json out/
printf '#!/bin/sh\nexec "%s" "%s"\n' "$(command -v php)" "$PWD/plugin.php" > out/greeting
chmod +x out/greeting
dotnet tool restore
dotnet tool run xihan plugin verify --dir ./out --json --sample 'greetings.create={"name":"hi"}'
```

入口脚本按 `getcwd()` 读清单时，清单要在插件目录（`--dir` 指的那个）里。Windows 上的启动脚本是 `.cmd`，清单的 `entry` 跟着写 `greeting.cmd`。

## 大型项目建议

- **一个插件一个目录**：启动脚本、`xihan.manifest.json` 与消息目录放在同一个目录，宿主按目录发现；`vendor/` 与入口脚本可以在目录外，启动脚本写出它们的绝对路径。运行时把 `Options` 的 `manifest` 原样发给宿主，宿主逐字段与目录里的文件比对，两者不一致即握手失败。
- **跨语言互通**：错误只带错误码、消息键与参数，由宿主按调用方的语言翻译；参数里不放 `DateTimeInterface`、枚举与对象这类写成 PHP 文本的值，先转成约定好的字符串（见[语言映射](#语言映射)）。自己 `json_encode` 线上文本时带 `JSON_PRESERVE_ZERO_FRACTION` 并把 `serialize_precision` 设为 `-1`，否则 `2.0` 与 `0.1` 写出来与别的语言不同。
- **版本对齐**：SDK 的发布版钉一个规范正式版标签，就是仓库 `spec/` 子模块所在的标签；宿主容忍同一大版本里任一 MINOR 的插件，插件不必与宿主同步换版本。清单的 `primitives` 写 `"1"`，与宿主的原语层大版本不同即握手失败。换 SDK 版本之前读它的 [CHANGELOG](https://github.com/XiHanFun/framework-sdk-php/blob/main/CHANGELOG.md)。
- **事件循环**：同一进程里的调用共用 amphp 的事件循环，每个调用一个 Fiber；处理函数里的数据库与 HTTP 访问用 amphp 的非阻塞客户端，阻塞的扩展（如 PDO）会挡住同一进程里的其他调用与健康回调。负载重的插件拆成几个插件，各自一个进程。
- **运维**：日志用 `Logger` 写 stderr 的 JSON 行，宿主按级别与字段转进自己的日志；Unix 上装 pcntl 扩展，SIGTERM 才能按规范收尾；订阅至少一次投递，处理器必须幂等。
- **安全**：绑定的主值与属性可能是凭据，`var_dump()`、`print_r()`、`json_encode()` 与 `Logger` 不带值，`var_export()`、`serialize()` 与 `(array)` 会带出值，别写进日志与错误；`permissions` 只声明用得到的回调权限；Windows 上监听回环 TCP，隔离只靠会话令牌。

## 扩展点

| 扩展点 | 用途 |
| --- | --- |
| `Options` 的 `pipeline` | 插件内的管道，按阶段加自己的中间件（`PipelineBuilder::useAt`、`before` / `after`）；调用器的三个内置步骤总会加上 |
| `Hooks` | `configure`、`start`、`stop`、`health` 四个生命周期回调 |
| `Options` 的 `subscriptions`（`Subscription`） | 事件订阅与处理器，可选订阅方式 |
| `Options` 的 `catalogs`、`Catalog::fromDirectory` | 插件自己的消息目录，握手时发给宿主 |
| `Options` 的 `logLevel`、`stderr`，`Logger` | 运行时日志的最低级别与去处；`Logger` 插件自己也可以用 |
| `Codec::typed`、`Shape` | 请求类型的形状与创建函数，相当于 .NET 的序列化元数据 |
| `Middleware`、`ClosureMiddleware` | 自己实现中间件，或用闭包包装 |
| `MessageScope::setDefault` | `Error::message()` 解析文案用的目录与区域 |

宿主一侧的扩展（自己的 Provider、协议适配器）在 .NET 里写，见[写一个 Provider](/extending/provider)。

## 常见问题

### 直接 php plugin.php 启动插件，进程一启动就退出

插件要由宿主或 `xihan plugin verify` 启动：`Runtime::serve()` 读宿主下发的 `XIHAN_PLUGIN_*` 环境变量，缺失即拒绝启动，在 stderr 记一条 `error` 后返回 `Runtime::EXIT_REFUSED`。本地调试用 `xihan plugin verify --dir <插件目录>`，或把插件目录交给 .NET 宿主。

### serve() 报缺依赖、拒绝启动

插件运行时的依赖不随 SDK 安装：`composer require amphp/socket amphp/http google/protobuf`。错误日志里写明了缺哪个包。

### 宿主报握手超时，或进程在握手之前退出

看插件写到 stderr 的 `error` 日志：操作没列进 `contributes.operations`、订阅重复、消息目录缺 `en-US`、写了 `contributes.pipeline` 或 `nodeRoles` 时不监听、不写握手行。另一个常见原因是握手行之前往 stdout 输出了东西（`echo`、PHP 的警告与 notice）：stdout 只留给握手行，`display_errors` 要关掉或指向 stderr。

### 回调宿主得到 `plugins.callback.denied`

清单 `permissions` 没有声明，或宿主没有授予回调要的权限：`Host::invoke` 要 `capability:kernel.pipeline`，`Host::publish` 要 `capability:messaging.queue`。权限在发请求之前就在本地核对。

### 处理函数返回了成功，调用方却拿到 `KERNEL_UNEXPECTED_001`

响应写不出：浮点是 NaN 或无穷、字符串不是合法的 UTF-8，或嵌套超过 64 层。外部来的字节先校验成合法的 UTF-8 再放进响应。

## 延伸阅读

- [规范与多语言](/appendix/spec)：规范、一致性档与各 SDK 的总览
- [进程外插件](/plugins/out-of-process)：宿主一侧的加载、配置、回调与失败降级
- [一致性套件与门禁](/testing/conformance)：.NET 侧的套件与回放向量
- SDK 仓库：[README](https://github.com/XiHanFun/framework-sdk-php)、[CHANGELOG](https://github.com/XiHanFun/framework-sdk-php/blob/main/CHANGELOG.md)（各版本使用者可感知的变更）、示例 [`examples/echo`](https://github.com/XiHanFun/framework-sdk-php/tree/main/examples/echo)
- [PHP 的 Fiber](https://www.php.net/manual/en/language.fibers.php)、[Composer 的 suggest](https://getcomposer.org/doc/04-schema.md#suggest)
