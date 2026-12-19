// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Plugins.OutOfProcess;
using XiHan.Framework.Plugins.OutOfProcess.Processes;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Xunit;
using ProtoLifecycleState = XiHan.Framework.Plugins.Protocol.V1.LifecycleState;
using ProtoStatus = XiHan.Framework.Plugins.Protocol.V1.Status;

namespace XiHan.Framework.Plugins.Conformance;

/// <summary>
/// 进程外插件协议 <c>xihan.plugin.v1</c> 的黑盒一致性套件
/// </summary>
/// <remarks>
/// RFC-0017，<c>spec/plugin/invocation.md</c> §7。以宿主身份启动插件目录里的进程，核对握手行、版本协商、清单一致性、生命周期、调用次序、调用、事件（含读不出的信封 <c>time</c> 被拒、<c>dataschema</c> 交给处理器）与退出约定。任何语言的插件实现都应以其构建产物目录继承本类运行。用例与 framework-spec 的运行器 <c>xihan-conformance plugin</c> 一一对应，每个用例的说明里写着它在运行器里的名字；插件都以两项的 <c>XIHAN_PLUGIN_HOST_ADDRESS</c> 启动（<c>handshake.md</c> §4），套件不提供 <c>Host</c> 服务，两项都没人监听
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class PluginProtocolConformance
{
    /// <summary>
    /// Start 之后健康应答里可接受的状态
    /// </summary>
    /// <remarks>
    /// Start 应答之前插件已经按一次健康的结果进入 Ready、Degraded 或 Failed（<c>lifecycle.md</c> §7.3），Started 只是应答之前的过渡，Failed 不可服务
    /// </remarks>
    private static readonly ProtoLifecycleState[] _serving = [ProtoLifecycleState.Ready, ProtoLifecycleState.Degraded];

    /// <summary>
    /// 用例调用携带的 W3C traceparent
    /// </summary>
    private const string TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

    /// <summary>
    /// 用例里调用的未声明操作
    /// </summary>
    private const string MissingOperation = "conformance.missing";

    /// <summary>
    /// 用例里带的错误会话令牌
    /// </summary>
    private const string WrongToken = "not-the-session-token";

    /// <summary>
    /// UTF-8 BOM 解码后的字符
    /// </summary>
    private const char ByteOrderMark = (char)0xFEFF;

    /// <summary>
    /// 投递给没有限定类型的订阅时用的消息类型
    /// </summary>
    private const string EventType = "conformance.event";

    /// <summary>
    /// 配置节不是 JSON 对象时的 <c>reason</c>
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §7.2、<c>plugin/plugin-messages.json</c>
    /// </remarks>
    private const string ConfigurationReason = "the configuration is not a JSON object";

    /// <summary>
    /// 用例 event-envelope 依次投递的 <c>data_schema</c>
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §7（ADR-0327）：一个 URI 库会改写的写法（大小写、点段）、一个带非 ASCII 字符的 URN 与空串（没有 <c>dataschema</c>）；处理器拿到的必须与投递时逐字符相同，与运行器的 <c>envelopeDataSchemas</c> 相同
    /// </remarks>
    private static readonly string[] _envelopeDataSchemas = ["HTTPS://Schemas.Example.COM/conformance/./v1/../order.json?v=1#Frag", "urn:xihan:conformance:数据模式", ""];

    /// <summary>
    /// 本实例的会话令牌
    /// </summary>
    /// <remarks>
    /// 32 字节随机数（base64url），每个用例一个实例
    /// </remarks>
    private readonly string _token = Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// 本实例交给插件的回调端点列表
    /// </summary>
    private readonly Lazy<IReadOnlyList<PluginEndpoint>> _hostEndpoints = new(CreateHostEndpoints);

    /// <summary>
    /// 被测插件目录：含 <c>xihan.manifest.json</c> 与清单 <c>entry</c> 指向的可执行文件
    /// </summary>
    protected abstract string PluginDirectory { get; }

    /// <summary>
    /// 每次协议调用的时限
    /// </summary>
    /// <remarks>
    /// 默认 15 秒
    /// </remarks>
    protected virtual TimeSpan Timeout => TimeSpan.FromSeconds(15);

    /// <summary>
    /// <c>Configure</c> 下发的配置节 JSON
    /// </summary>
    /// <remarks>
    /// 默认空对象
    /// </remarks>
    protected virtual string ConfigurationJson => "{}";

    /// <summary>
    /// 调用用例使用的示例请求（操作 ID → JSON）
    /// </summary>
    /// <remarks>
    /// 没有示例的操作以 <c>{}</c> 调用。示例严格编码成 UTF-8：有孤立的代理项即用例以 <see cref="InvalidOperationException"/> 失败（配置错误），不换成 U+FFFD 发出（ADR-0327）
    /// </remarks>
    protected virtual IReadOnlyDictionary<string, string> SampleRequests => new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 调用用例跳过的操作（如故意崩溃或需要宿主回调的操作）
    /// </summary>
    protected virtual IReadOnlySet<string> ExcludedOperations => new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// 插件是否校验宿主调用带的会话令牌
    /// </summary>
    /// <remarks>
    /// 缺省 <see langword="true"/>，规范要求校验（<c>spec/plugin/handshake.md</c> §4，ADR-0202）；只在插件 SDK 还没有发布校验令牌的版本时临时覆写为 <see langword="false"/>，用例随之跳过
    /// </remarks>
    protected virtual bool VerifiesSessionToken => true;

    /// <summary>
    /// 回显交给处理器的信封的操作 ID
    /// </summary>
    /// <remarks>
    /// 用例 event-envelope 用它（<c>spec/plugin/invocation.md</c> §7，ADR-0327）：插件声明的一个操作，以 <c>{}</c> 调用时答 <c>ok</c>，载荷是 JSON 对象，成员 <c>envelopes</c> 是数组，
    /// 每一项是处理器在一次投递里拿到的信封，<c>id</c> 是信封的 <c>id</c>，<c>dataSchema</c> 是拿到的 <c>dataschema</c>（没有时为 <c>null</c>、空串或不写）。
    /// 缺省 <see langword="null"/>，那个用例跳过；运行器里对应 <c>--envelopes</c>
    /// </remarks>
    protected virtual string? EnvelopeOperation => null;

    /// <summary>
    /// 用例 handshake：握手与清单相符
    /// </summary>
    /// <remarks>
    /// 进程写出合法握手行、协商出宿主支持的版本、原语层版本相同、清单与目录里的文件一致、操作与订阅都在清单声明范围内；清单不写 <c>contributes.pipeline</c>（进程外插件不能贡献中间件，RFC-0017「范围」）。插件一侧的写法（<c>handshake.md</c> §3，ADR-0237）：<c>primitives</c> 取自清单，清单原文不以 BOM 开头，只声明一元操作，订阅的方式总是 <c>competing</c> 或 <c>broadcast</c>
    /// </remarks>
    [Fact]
    public async Task Handshake_PublishesAnEndpoint_NegotiatesTheVersion_AndMatchesTheManifest()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);

        Assert.True(session.Manifest.Contributes.Pipeline.Count == 0, "An out-of-process plugin cannot contribute middleware; the host rejects a manifest with 'contributes.pipeline' at discovery.");
        Assert.Equal(PluginProtocol.Version, session.Handshake.ProtocolVersion);
        Assert.NotNull(session.Process.Endpoint);
        Assert.All(session.Handshake.Operations, operation => Assert.Contains(operation.Contract.Id, session.Manifest.Contributes.Operations));
        Assert.All(session.Handshake.Catalogs, catalog => Assert.NotEmpty(catalog.Locales));

        Assert.True(session.Response.Primitives == session.Manifest.Primitives, $"The handshake reports primitives {session.Response.Primitives}, want the manifest's {session.Manifest.Primitives}.");
        Assert.False(session.Response.Manifest.StartsWith(ByteOrderMark), "The manifest in the handshake must not start with a byte order mark.");
        foreach (var operation in session.Response.Operations)
        {
            Assert.False(operation.Streaming, $"Operation '{operation.Id}' is declared with streaming: true; plugins declare only unary operations.");
        }

        foreach (var subscription in session.Response.Subscriptions)
        {
            Assert.True(subscription.Mode is PluginSubscriptionModes.Competing or PluginSubscriptionModes.Broadcast, $"The subscription to '{subscription.Topic}' (type '{subscription.MessageType}') has mode '{subscription.Mode}'; want competing or broadcast.");
        }
    }

    /// <summary>
    /// 用例 refusal：宿主没有共同版本时握手必须以 <c>FailedPrecondition</c> 拒绝
    /// </summary>
    /// <remarks>
    /// 而不是返回宿主不支持的版本
    /// </remarks>
    [Fact]
    public async Task Handshake_WithoutACommonVersion_IsRefused()
    {
        await using var process = await StartProcessAsync().ConfigureAwait(false);
        var request = HandshakeRequest([uint.MaxValue]);

        await ExpectCodeAsync(async () => await process.Client.HandshakeAsync(request, deadline: Deadline()).ConfigureAwait(false), StatusCode.FailedPrecondition, "A handshake without a common version").ConfigureAwait(false);
    }

    /// <summary>
    /// 用例 lifecycle：Configure 与 Start 成功
    /// </summary>
    /// <remarks>
    /// Start 之后的 Health 与 WatchHealth 的第一次推送报 Ready 或 Degraded（<c>lifecycle.md</c> §7.3，ADR-0237）；Stop 成功后进程在宽限内退出
    /// </remarks>
    [Fact]
    public async Task Lifecycle_ConfigureStartHealthStop_FollowTheProtocol()
    {
        // 启动插件进程并握手，用例结束时连同进程一起释放
        await using var session = await LaunchAsync().ConfigureAwait(false);
        await StartAsync(session).ConfigureAwait(false);

        // Start 应答之后立即可服务，报出的健康项都在清单里声明过
        var health = await session.Client.HealthAsync(new HealthRequest(), deadline: Deadline()).ConfigureAwait(false);
        Assert.True(_serving.Contains(health.State), $"Health after Start reported {health.State}, want Ready or Degraded.");
        Assert.All(health.Items, item => Assert.Contains(item.Name, session.Manifest.Contributes.Health));

        // 健康流的第一条推送就是当前状态
        using var watch = session.Client.WatchHealth(new HealthRequest(), deadline: Deadline());
        Assert.True(await watch.ResponseStream.MoveNext(CancellationToken.None).ConfigureAwait(false), "WatchHealth must push the current state first.");
        Assert.True(_serving.Contains(watch.ResponseStream.Current.State), $"WatchHealth after Start first pushed {watch.ResponseStream.Current.State}, want Ready or Degraded.");

        // 停止要答成功，进程在宽限内自己退出
        var stopped = await session.Client.StopAsync(new StopRequest { GraceSeconds = 5, Reason = "unload" }, deadline: Deadline()).ConfigureAwait(false);
        Assert.True(stopped.Status?.Ok, "Stop must succeed.");
        Assert.True(await session.Process.WaitForExitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None).ConfigureAwait(false), "The plugin must exit within the grace period after Stop.");
    }

    /// <summary>
    /// 用例 order：调用次序不对的生命周期调用以 <c>FailedPrecondition</c> 拒绝、状态不变
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §7.1、§7.3、§7.4（ADR-0237）：握手前的 Configure 与 Stop、第二次 Handshake、没 Configure 就 Start、第二次 Configure、第二次 Start 都被拒；Start 之前的 Health 报本地状态（Resolved、Configured）且没有健康项；Start 应答时已经求过一次健康，之后是 Ready 或 Degraded
    /// </remarks>
    [Fact]
    public async Task Order_CallsOutOfSequence_AreFailedPrecondition()
    {
        await using var process = await StartProcessAsync().ConfigureAwait(false);
        var client = process.Client;
        var manifest = ReadManifest();

        await ExpectCodeAsync(async () => await client.ConfigureAsync(ConfigureRequest(manifest, ConfigurationJson), deadline: Deadline()).ConfigureAwait(false), StatusCode.FailedPrecondition, "Configure before Handshake").ConfigureAwait(false);
        await ExpectCodeAsync(async () => await client.StopAsync(new StopRequest { GraceSeconds = 5, Reason = "unload" }, deadline: Deadline()).ConfigureAwait(false), StatusCode.FailedPrecondition, "Stop before Handshake").ConfigureAwait(false);

        var response = await client.HandshakeAsync(HandshakeRequest(PluginProtocol.SupportedVersions), deadline: Deadline()).ConfigureAwait(false);
        var validated = HandshakeValidator.Validate(manifest, response, 1, PluginIsolation.OutOfProcess);
        Assert.Null(validated.Error);
        await ExpectCodeAsync(async () => await client.HandshakeAsync(HandshakeRequest(PluginProtocol.SupportedVersions), deadline: Deadline()).ConfigureAwait(false), StatusCode.FailedPrecondition, "A second Handshake").ConfigureAwait(false);
        await ExpectCodeAsync(async () => await client.StartAsync(new StartRequest(), deadline: Deadline()).ConfigureAwait(false), StatusCode.FailedPrecondition, "Start without Configure").ConfigureAwait(false);
        await ExpectHealthAsync(client, "after Handshake", noItems: true, ProtoLifecycleState.Resolved).ConfigureAwait(false);

        await ConfigureAsync(client, manifest).ConfigureAwait(false);
        await ExpectHealthAsync(client, "after Configure", noItems: true, ProtoLifecycleState.Configured).ConfigureAwait(false);
        await ExpectCodeAsync(async () => await client.ConfigureAsync(ConfigureRequest(manifest, ConfigurationJson), deadline: Deadline()).ConfigureAwait(false), StatusCode.FailedPrecondition, "A second Configure").ConfigureAwait(false);

        var started = await client.StartAsync(new StartRequest(), deadline: Deadline()).ConfigureAwait(false);
        Assert.True(started.Status?.Ok, $"Start must succeed, got {Describe(started.Status)}.");
        await ExpectCodeAsync(async () => await client.StartAsync(new StartRequest(), deadline: Deadline()).ConfigureAwait(false), StatusCode.FailedPrecondition, "A second Start").ConfigureAwait(false);
        // Start 应答之前插件已经按健康的结果进入 Ready、Degraded 或 Failed；Failed 不可服务，不算通过
        await ExpectHealthAsync(client, "after Start", noItems: false, ProtoLifecycleState.Ready, ProtoLifecycleState.Degraded).ConfigureAwait(false);
    }

    /// <summary>
    /// 用例 unknown-operation：未声明的操作以 gRPC <c>Unimplemented</c> 结束，而不是业务失败
    /// </summary>
    [Fact]
    public async Task Invoke_UnknownOperation_IsUnimplemented()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);
        await StartAsync(session).ConfigureAwait(false);

        await ExpectCodeAsync(async () => await session.Client.InvokeAsync(new InvokeRequest { Operation = MissingOperation, Payload = ByteString.CopyFromUtf8("{}") }, deadline: Deadline()).ConfigureAwait(false), StatusCode.Unimplemented, "Invoking an undeclared operation").ConfigureAwait(false);
    }

    /// <summary>
    /// 用例 declared-operations：每个声明的一元操作都返回带 <c>status</c> 的应答
    /// </summary>
    /// <remarks>
    /// 成功时载荷是 JSON，失败时错误码合法；gRPC 状态保持 OK
    /// </remarks>
    [Fact]
    public async Task Invoke_DeclaredOperations_ReturnAStatus()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);
        await StartAsync(session).ConfigureAwait(false);

        // 逐个调用声明的一元操作，跳过继承者排除的
        foreach (var operation in session.Handshake.Operations.Where(o => !o.Streaming && !ExcludedOperations.Contains(o.Contract.Id)))
        {
            var response = await session.Client.InvokeAsync(InvokeRequest(operation.Contract.Id), deadline: Deadline()).ConfigureAwait(false);

            Assert.True(response.Status is not null, $"Operation '{operation.Contract.Id}' must return a status.");
            // 答成功时，有载荷就必须是合法 JSON
            if (response.Status.Ok)
            {
                if (response.Payload.Length > 0)
                {
                    using var document = JsonDocument.Parse(response.Payload.Memory);
                    Assert.NotEqual(JsonValueKind.Undefined, document.RootElement.ValueKind);
                }
            }
            else
            {
                // 答失败时，错误码必须符合错误码的写法
                Assert.NotNull(response.Status.Error);
                Assert.True(ErrorCode.IsValid(response.Status.Error.Code), $"Operation '{operation.Contract.Id}' returned an invalid error code '{response.Status.Error.Code}'.");
            }
        }
    }

    /// <summary>
    /// 用例 unavailable：Start 之前的调用与投递
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §1、§4，<c>lifecycle.md</c> §7.3（ADR-0237）：Configure 之后、Start 之前，未声明的操作仍先报 gRPC <c>Unimplemented</c>；声明的操作与第一个订阅的投递都以 <c>PLUGINS_UNAVAILABLE_001</c> + <c>plugins.process.unavailable</c> 失败，<c>state</c> 为 <c>Configured</c>
    /// </remarks>
    [Fact]
    public async Task Unavailable_BeforeStart_CallsAndDeliveriesAreRefused()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);
        // 只配置不启动：插件停在 Configured，还不可服务
        await ConfigureAsync(session.Client, session.Manifest).ConfigureAwait(false);

        // 操作是否声明先于就绪核对
        await ExpectCodeAsync(async () => await session.Client.InvokeAsync(new InvokeRequest { Operation = MissingOperation, Payload = ByteString.CopyFromUtf8("{}") }, deadline: Deadline()).ConfigureAwait(false), StatusCode.Unimplemented, "Invoking an undeclared operation before Start").ConfigureAwait(false);

        var details = Details(("id", session.Manifest.Id), ("state", "Configured"));
        // 已声明的操作都以不可用拒绝，并带出当前状态
        foreach (var operation in session.Response.Operations.Where(o => !ExcludedOperations.Contains(o.Id)))
        {
            var response = await session.Client.InvokeAsync(InvokeRequest(operation.Id), deadline: Deadline()).ConfigureAwait(false);
            ExpectFailure(response.Status, PluginErrors.Unavailable, PluginMessages.ProcessUnavailable, details, $"Operation '{operation.Id}' invoked before Start");
        }

        // 有订阅时，对第一个订阅的投递同样要被拒绝
        if (session.Response.Subscriptions.Count > 0)
        {
            var subscription = session.Response.Subscriptions[0];
            var response = await session.Client.HandleEventAsync(EventRequest(subscription.Topic, TypeOf(subscription), DeliveryMode(subscription.Mode)), deadline: Deadline()).ConfigureAwait(false);
            ExpectFailure(response.Status, PluginErrors.Unavailable, PluginMessages.ProcessUnavailable, details, $"A delivery to the subscription '{subscription.Topic}' before Start");
        }
    }

    /// <summary>
    /// 用例 event：向声明的订阅投递一条消息必须得到确认（没有订阅时跳过）
    /// </summary>
    [Fact]
    public async Task HandleEvent_ForADeclaredSubscription_IsAcknowledged()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);
        var subscription = session.Response.Subscriptions.Count > 0 ? session.Response.Subscriptions[0] : null;
        Assert.SkipWhen(subscription is null, "The plugin declares no subscriptions.");
        await StartAsync(session).ConfigureAwait(false);

        // 与宿主一样按订阅声明的方式投递（ADR-0226）
        var response = await session.Client.HandleEventAsync(EventRequest(subscription!.Topic, TypeOf(subscription), DeliveryMode(subscription.Mode)), deadline: Deadline()).ConfigureAwait(false);

        Assert.True(response.Status?.Ok, $"The plugin must acknowledge a message on a declared subscription, got {Describe(response.Status)}.");
    }

    /// <summary>
    /// 用例 event-envelope：处理器拿到宿主写来的 <c>dataschema</c>
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §4、§7（ADR-0327）：Start 之后向第一个订阅按它声明的方式与类型投递三条信封，<c>time</c> 是宿主的写法，<c>data_schema</c> 依次是会被 URI 库改写的写法、带非 ASCII 字符的 URN 与空串，都必须得到确认；
    /// 再以 <c>{}</c> 调用 <see cref="EnvelopeOperation"/>，三条都要列在 <c>envelopes</c> 里，同一个 <c>id</c> 的每一项 <c>dataSchema</c> 都与投递时逐字符相同，空串那一条是没有。没有指明回显的操作或插件没有订阅时跳过
    /// </remarks>
    [Fact]
    public async Task HandleEvent_HandsTheDataSchemaToTheHandler()
    {
        var echo = EnvelopeOperation;
        Assert.SkipWhen(echo is null, "No operation that echoes the delivered envelopes is given (EnvelopeOperation).");
        await using var session = await LaunchAsync().ConfigureAwait(false);
        var subscription = session.Response.Subscriptions.Count > 0 ? session.Response.Subscriptions[0] : null;
        Assert.SkipWhen(subscription is null, "The plugin declares no subscriptions.");
        Assert.True(session.Response.Operations.Any(o => o.Id == echo), $"The operation '{echo}' that echoes the delivered envelopes is not declared in the handshake.");
        await StartAsync(session).ConfigureAwait(false);

        var delivered = new List<(string Id, string DataSchema)>();
        // 依次投递几种写法的 dataschema，每一条都要得到确认
        foreach (var dataSchema in _envelopeDataSchemas)
        {
            var request = EventRequest(subscription!.Topic, TypeOf(subscription), DeliveryMode(subscription.Mode));
            request.Envelope.DataSchema = dataSchema;
            request.Envelope.Time = EnvelopeTimeSamples.HostWritten;

            var response = await session.Client.HandleEventAsync(request, deadline: Deadline()).ConfigureAwait(false);

            Assert.True(response.Status?.Ok, $"A delivery to the subscription '{subscription.Topic}' with the data schema '{dataSchema}' and the time '{request.Envelope.Time}' must be acknowledged, got {Describe(response.Status)}.");
            delivered.Add((request.Envelope.Id, dataSchema));
        }

        // 再调用回显操作，取回处理器实际拿到的信封
        var echoed = await session.Client.InvokeAsync(new InvokeRequest { Operation = echo, Payload = ByteString.CopyFromUtf8("{}"), Metadata = new InvocationMetadata { TraceParent = TraceParent } }, deadline: Deadline()).ConfigureAwait(false);
        Assert.True(echoed.Status?.Ok, $"Operation '{echo}' that echoes the delivered envelopes must succeed, got {Describe(echoed.Status)}.");
        var received = EchoedEnvelopes.Read(echoed.Payload.Span, out var problem);
        Assert.True(received is not null, $"Operation '{echo}' that echoes the delivered envelopes: {problem}.");
        // 每条投递过的信封都要能找到，且 dataschema 没有被改写
        foreach (var (id, dataSchema) in delivered)
        {
            Assert.True(received.TryGetValue(id, out var schemas), $"Operation '{echo}' does not list the envelope '{id}' delivered with the data schema '{dataSchema}'.");

            // 同一条信封交给了几个处理器就可能列几项，每一项都要对
            foreach (var schema in schemas)
            {
                Assert.True(schema == dataSchema, $"The handler got the data schema '{schema}' for the envelope '{id}', want '{dataSchema}' exactly (an empty one is none).");
            }
        }
    }

    /// <summary>
    /// 用例 unsubscribed：投递找不到订阅，或方式与信封不合法
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §4（ADR-0237）：Start 之后向没人订阅的主题投递，以 <c>KERNEL_NOTFOUND_001</c> + <c>plugins.event.unsubscribed</c> 失败，方式为空时按 <c>competing</c>；未知的投递方式与没有信封的投递以 gRPC <c>InvalidArgument</c> 拒绝。
    /// 信封的 <c>time</c> 逐条取规范向量 <c>envelope-times.json</c> 的 <c>invalid</c> 与 <c>sdk-envelope-times.json</c> 的 <c>unreadable</c> 时同样以 <c>InvalidArgument</c> 拒绝：它排在找订阅之前，所以投给没人订阅的主题也是（§7，ADR-0327）
    /// </remarks>
    [Fact]
    public async Task Unsubscribed_DeliveryWithoutASubscription_IsNotFound()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);
        await StartAsync(session).ConfigureAwait(false);

        // 随机主题不会碰上插件的订阅
        var topic = "conformance.unsubscribed-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var details = Details(("id", session.Manifest.Id), ("topic", topic), ("type", EventType), ("mode", PluginSubscriptionModes.Competing));
        // 方式为空按 competing 处理，两次的失败应当相同
        foreach (var mode in new[] { PluginSubscriptionModes.Competing, string.Empty })
        {
            var response = await session.Client.HandleEventAsync(EventRequest(topic, EventType, mode), deadline: Deadline()).ConfigureAwait(false);
            ExpectFailure(response.Status, KernelNotFound, PluginMessages.EventUnsubscribed, details, $"A delivery to the unsubscribed topic '{topic}' with mode '{mode}'");
        }

        // 方式不认识或没有信封：请求本身不合法，以 gRPC 状态拒绝
        await ExpectCodeAsync(async () => await session.Client.HandleEventAsync(EventRequest(topic, EventType, "bogus"), deadline: Deadline()).ConfigureAwait(false), StatusCode.InvalidArgument, "A delivery with mode 'bogus'").ConfigureAwait(false);
        var withoutEnvelope = EventRequest(topic, EventType, PluginSubscriptionModes.Competing);
        withoutEnvelope.Envelope = null;
        await ExpectCodeAsync(async () => await session.Client.HandleEventAsync(withoutEnvelope, deadline: Deadline()).ConfigureAwait(false), StatusCode.InvalidArgument, "A delivery without an envelope").ConfigureAwait(false);

        // 读不出的时间逐条投递：这里的主题没人订阅，也必须先报时间不合法
        foreach (var time in EnvelopeTimeSamples.Unreadable)
        {
            var unreadable = EventRequest(topic, EventType, PluginSubscriptionModes.Competing);
            unreadable.Envelope.Time = time;
            await ExpectCodeAsync(async () => await session.Client.HandleEventAsync(unreadable, deadline: Deadline()).ConfigureAwait(false), StatusCode.InvalidArgument, $"A delivery whose envelope time '{time}' cannot be read").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 用例 stream：<c>InvokeStream</c> 按第一帧结束
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §1（ADR-0237）：流式契约之前插件不实现流式调用。第一帧之前结束或第一帧不是 <c>start</c> 时以 gRPC <c>InvalidArgument</c> 结束流，第一帧是 <c>start</c> 时以 gRPC <c>Unimplemented</c> 结束流，不论操作是否声明
    /// </remarks>
    [Fact]
    public async Task InvokeStream_EndsOnTheFirstFrame()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);
        await StartAsync(session).ConfigureAwait(false);

        // 第一帧不是 start，或一帧没发就关闭：都按参数不合法结束
        await ExpectStreamAsync(session.Client, new StreamFrame { Chunk = ByteString.CopyFromUtf8("{}") }, StatusCode.InvalidArgument, "An InvokeStream whose first frame is a chunk").ConfigureAwait(false);
        await ExpectStreamAsync(session.Client, null, StatusCode.InvalidArgument, "An InvokeStream closed before its first frame").ConfigureAwait(false);
        var operations = new List<string> { MissingOperation };
        // 插件声明过操作时再加上一个已声明的，结论应与未声明的相同
        if (session.Response.Operations.FirstOrDefault(o => !ExcludedOperations.Contains(o.Id)) is { } declared)
        {
            operations.Add(declared.Id);
        }

        // 第一帧是 start：一律答流式调用没有实现
        foreach (var operation in operations)
        {
            await ExpectStreamAsync(session.Client, new StreamFrame { Start = InvokeRequest(operation) }, StatusCode.Unimplemented, $"An InvokeStream that starts operation '{operation}'").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 用例 configuration：配置节不是 JSON 对象时插件进入 Failed
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §7.2、§7.5（ADR-0237）：数组与语法错误的配置节各开一个进程，Configure 以 <c>PLUGINS_UNEXPECTED_001</c> + <c>plugins.process.failed</c>（<c>phase</c> 为 <c>configure</c>）失败，之后 Health 报 Failed，Stop 应答 ok、进程在 5 秒内以退出码 0 退出
    /// </remarks>
    [Fact]
    public async Task Configuration_NotAJsonObject_FailsThePlugin()
    {
        // 一份根不是对象、一份语法不完整，各用一个新进程
        foreach (var configuration in new[] { "[]", """{"a":""" })
        {
            await using var session = await LaunchAsync().ConfigureAwait(false);
            var what = $"Configure with the configuration {configuration}";

            var response = await session.Client.ConfigureAsync(ConfigureRequest(session.Manifest, configuration), deadline: Deadline()).ConfigureAwait(false);

            ExpectFailure(response.Status, PluginErrors.Unexpected, PluginMessages.ProcessFailed, Details(("id", session.Manifest.Id), ("phase", "configure"), ("reason", ConfigurationReason)), what);
            await ExpectHealthAsync(session.Client, "after " + what, noItems: false, ProtoLifecycleState.Failed).ConfigureAwait(false);
            await StopAndExitAsync(session, 5, "after " + what).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 用例 stop-early：握手之后直接 Stop
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §7.5（ADR-0237）：启动回调没有成功过时不调停止回调，<c>grace_seconds</c> 为 0 的 Stop 应答 ok，进程在 5 秒内以退出码 0 退出
    /// </remarks>
    [Fact]
    public async Task Stop_BeforeStart_AnswersAndExits()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);

        await StopAndExitAsync(session, 0, "right after the handshake").ConfigureAwait(false);
    }

    /// <summary>
    /// 用例 session：不带会话令牌、令牌不对或带了多个值的调用以 Unauthenticated 拒绝
    /// </summary>
    /// <remarks>
    /// 本机别的进程连上插件端点也冒充不了宿主；元数据里必须恰好一个值，两个值即使有一个对（不论先后）、两个都对也拒绝；带对了照常握手（<c>spec/plugin/handshake.md</c> §4，ADR-0202、ADR-0237）
    /// </remarks>
    [Fact]
    public async Task Calls_WithoutTheSessionToken_AreUnauthenticated()
    {
        Assert.SkipWhen(!VerifiesSessionToken, "The plugin SDK does not verify the session token yet (ADR-0202).");
        await using var process = await StartProcessAsync().ConfigureAwait(false);
        using var channel = PluginChannelFactory.Create(process.Endpoint!);
        var anonymous = new Plugin.PluginClient(channel);
        (string[] Tokens, string What)[] attempts =
        [
            ([], "A handshake without the session token"),
            ([WrongToken], "A handshake with a wrong session token"),
            ([_token, WrongToken], "A handshake with two session token values (the right one, then a wrong one)"),
            ([WrongToken, _token], "A handshake with two session token values (a wrong one, then the right one)"),
            ([_token, _token], "A handshake with the right session token twice"),
        ];

        foreach (var (tokens, what) in attempts)
        {
            var headers = new Metadata();
            foreach (var token in tokens)
            {
                headers.Add(PluginProtocol.SessionMetadataKey, token);
            }

            await ExpectCodeAsync(async () => await anonymous.HandshakeAsync(HandshakeRequest(PluginProtocol.SupportedVersions), headers, Deadline()).ConfigureAwait(false), StatusCode.Unauthenticated, what).ConfigureAwait(false);
        }

        Assert.NotNull(await process.Client.HandshakeAsync(HandshakeRequest(PluginProtocol.SupportedVersions), deadline: Deadline()).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 stdin：宿主关闭 stdin 后插件必须自行退出（不留孤儿进程）
    /// </summary>
    [Fact]
    public async Task Process_ExitsWhenStdinCloses()
    {
        await using var session = await LaunchAsync().ConfigureAwait(false);

        session.Process.CloseInput();

        Assert.True(await session.Process.WaitForExitAsync(Timeout, TimeProvider.System, CancellationToken.None).ConfigureAwait(false), "The plugin must exit after its stdin is closed.");
    }

    /// <summary>
    /// 投递找不到订阅的错误码
    /// </summary>
    /// <remarks>
    /// 内核的 <c>KERNEL_NOTFOUND_001</c>（<c>invocation.md</c> §8）
    /// </remarks>
    private const string KernelNotFound = "KERNEL_NOTFOUND_001";

    /// <summary>
    /// 启动进程并读握手行
    /// </summary>
    /// <returns>已读到握手行的插件进程，由调用方释放</returns>
    private async Task<PluginProcess> StartProcessAsync()
    {
        var manifest = ReadManifest();
        // 清单的 entry 要能在插件目录里找到可执行文件
        var executable = OutOfProcessPluginHost.ResolveExecutable(PluginDirectory, manifest.Entry ?? string.Empty)
            ?? throw new InvalidOperationException($"The plugin executable '{manifest.Entry}' was not found in '{PluginDirectory}'.");
        var launch = new PluginLaunch(manifest.Id, executable, Path.GetFullPath(PluginDirectory), _token, _hostEndpoints.Value, manifest.Id + "#conformance", 1, "en-US", Timeout);
        var launched = await PluginProcess.LaunchAsync(launch, TimeProvider.System, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);
        return launched.ValueOrThrow();
    }

    /// <summary>
    /// 启动、握手并核对清单
    /// </summary>
    /// <returns>已握手的会话，由调用方释放</returns>
    private async Task<PluginSession> LaunchAsync()
    {
        var manifest = ReadManifest();
        var process = await StartProcessAsync().ConfigureAwait(false);
        try
        {
            var response = await process.Client.HandshakeAsync(HandshakeRequest(PluginProtocol.SupportedVersions), deadline: Deadline()).ConfigureAwait(false);
            var validated = HandshakeValidator.Validate(manifest, response, 1, PluginIsolation.OutOfProcess);
            Assert.Null(validated.Error);
            return new PluginSession(process, manifest, response, validated.ValueOrThrow());
        }
        catch
        {
            // 握手或核对没通过：先停掉进程，再把断言失败抛出
            await process.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Configure 与 Start，都必须成功
    /// </summary>
    /// <param name="session">已握手的会话</param>
    private async Task StartAsync(PluginSession session)
    {
        await ConfigureAsync(session.Client, session.Manifest).ConfigureAwait(false);
        var started = await session.Client.StartAsync(new StartRequest(), deadline: Deadline()).ConfigureAwait(false);
        Assert.True(started.Status?.Ok, $"Start must succeed, got {Describe(started.Status)}.");
    }

    /// <summary>
    /// 以 <see cref="ConfigurationJson"/> 执行 Configure，必须成功
    /// </summary>
    /// <param name="client">插件服务客户端</param>
    /// <param name="manifest">插件清单</param>
    private async Task ConfigureAsync(Plugin.PluginClient client, Manifest manifest)
    {
        var configured = await client.ConfigureAsync(ConfigureRequest(manifest, ConfigurationJson), deadline: Deadline()).ConfigureAwait(false);
        Assert.True(configured.Status?.Ok, $"Configure must succeed, got {Describe(configured.Status)}.");
    }

    /// <summary>
    /// 组装 Configure 请求：配置节、清单声明的权限与可写的工作目录
    /// </summary>
    /// <param name="manifest">插件清单，授予的权限与工作目录由它而来</param>
    /// <param name="configuration">下发的配置节文本，可以故意不合法</param>
    /// <returns>要发给插件的请求</returns>
    private static ConfigureRequest ConfigureRequest(Manifest manifest, string configuration)
    {
        var workDirectory = Path.Combine(Path.GetTempPath(), "xihan-plugins-conformance", manifest.Id);
        Directory.CreateDirectory(workDirectory);
        var request = new ConfigureRequest { Configuration = configuration, WorkDirectory = workDirectory };
        request.GrantedPermissions.AddRange(manifest.Permissions);
        return request;
    }

    /// <summary>
    /// 求一次 Health，核对状态是 <paramref name="states"/> 之一
    /// </summary>
    /// <remarks>
    /// <paramref name="noItems"/> 为真时另核对没有健康项：Start 之前报本地状态（<c>lifecycle.md</c> §7.4）
    /// </remarks>
    /// <param name="client">插件服务客户端</param>
    /// <param name="when">求健康的时机，写进断言消息</param>
    /// <param name="noItems">是否要求没有健康项</param>
    /// <param name="states">可接受的状态</param>
    private async Task ExpectHealthAsync(Plugin.PluginClient client, string when, bool noItems, params ProtoLifecycleState[] states)
    {
        var health = await client.HealthAsync(new HealthRequest(), deadline: Deadline()).ConfigureAwait(false);
        Assert.True(states.Contains(health.State), $"Health {when} reported {health.State}, want {string.Join(" or ", states)}.");
        Assert.True(!noItems || health.Items.Count == 0, $"Health {when} must report no health items, got {health.Items.Count}.");
    }

    /// <summary>
    /// 以 <paramref name="grace"/> 秒的宽限调 Stop，核对应答 ok、进程在 5 秒内以退出码 0 退出
    /// </summary>
    /// <param name="session">已握手的会话</param>
    /// <param name="grace">宽限秒数</param>
    /// <param name="when">停止的时机，写进断言消息</param>
    private async Task StopAndExitAsync(PluginSession session, uint grace, string when)
    {
        var stopped = await session.Client.StopAsync(new StopRequest { GraceSeconds = grace, Reason = "unload" }, deadline: Deadline()).ConfigureAwait(false);
        Assert.True(stopped.Status?.Ok, $"Stop {when} must succeed, got {Describe(stopped.Status)}.");
        Assert.True(await session.Process.WaitForExitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None).ConfigureAwait(false), $"The plugin must exit within 5 seconds after Stop {when}.");
        var code = await session.Process.Exited.ConfigureAwait(false);
        Assert.True(code == 0, $"The plugin must exit with code 0 after Stop {when}, got {code}.");
    }

    /// <summary>
    /// 打开一个 InvokeStream、发出 <paramref name="first"/>，核对流以 <paramref name="want"/> 结束
    /// </summary>
    /// <remarks>
    /// <paramref name="first"/> 为 <see langword="null"/> 表示不发帧就关闭发送方向；发出第一帧后不关闭发送方向，插件读到第一帧就要作出判定
    /// </remarks>
    /// <param name="client">插件服务客户端</param>
    /// <param name="first">要发出的第一帧</param>
    /// <param name="want">期望的 gRPC 状态码</param>
    /// <param name="what">正在核对的步骤，写进断言消息</param>
    private async Task ExpectStreamAsync(Plugin.PluginClient client, StreamFrame? first, StatusCode want, string what)
    {
        using var call = client.InvokeStream(deadline: Deadline());
        try
        {
            // 不发帧就关闭发送方向
            if (first is null)
            {
                await call.RequestStream.CompleteAsync().ConfigureAwait(false);
            }
            else
            {
                // 只发第一帧，不关闭发送方向
                await call.RequestStream.WriteAsync(first).ConfigureAwait(false);
            }
        }
        catch (RpcException)
        {
            // 服务端已经结束了流：结果在读取方向
        }
        catch (InvalidOperationException)
        {
            // 同上：写入方向随调用结束而关闭
        }

        // 到读取方向核对结果：流必须以期望的状态码结束
        await ExpectCodeAsync(async () =>
        {
            // 读到了帧：插件没有按约定结束流
            if (await call.ResponseStream.MoveNext(CancellationToken.None).ConfigureAwait(false))
            {
                Assert.Fail($"{what} must end with {want}, got a frame {call.ResponseStream.Current}.");
            }
        }, want, what).ConfigureAwait(false);
    }

    /// <summary>
    /// 读目录里的清单
    /// </summary>
    /// <returns>插件清单；读不出时直接抛出</returns>
    private Manifest ReadManifest()
        => ManifestReader.ReadFile(Path.Combine(PluginDirectory, ManifestReader.FileName)).ValueOrThrow();

    /// <summary>
    /// 以给定版本列表组装握手请求
    /// </summary>
    /// <remarks>
    /// <c>host_endpoint</c> 是端点列表的第一项，只供诊断（<c>handshake.md</c> §3）
    /// </remarks>
    /// <param name="versions">宿主声明支持的协议版本</param>
    /// <returns>要发给插件的握手请求</returns>
    private HandshakeRequest HandshakeRequest(IEnumerable<uint> versions)
    {
        var first = _hostEndpoints.Value[0];
        var request = new HandshakeRequest
        {
            Primitives = 1,
            InstanceId = "conformance",
            Host = new HostInfo { FrameworkVersion = FrameworkInfo.Version, Sdk = "dotnet", SdkVersion = Environment.Version.ToString(), Application = "conformance" },
            HostEndpoint = new Endpoint { Network = first.Network, Address = first.Address },
            DefaultLocale = "en-US",
        };
        request.ProtocolVersions.AddRange(versions);
        return request;
    }

    /// <summary>
    /// 组装一次调用
    /// </summary>
    /// <remarks>
    /// 载荷取 <see cref="SampleRequests"/>（没有时为 <c>{}</c>）并严格编码，带 traceparent 与已登记的 Baggage
    /// </remarks>
    /// <param name="operation">操作 ID</param>
    /// <returns>要发给插件的调用请求</returns>
    private InvokeRequest InvokeRequest(string operation)
    {
        var payload = SampleRequests.TryGetValue(operation, out var sample) ? sample : "{}";
        return new InvokeRequest
        {
            Operation = operation,
            Payload = SamplePayloads.Encode(operation, payload),
            Metadata = new InvocationMetadata { TraceParent = TraceParent, Baggage = { [BaggageKeys.Correlation] = "conformance" } },
        };
    }

    /// <summary>
    /// 组装一次投递
    /// </summary>
    /// <remarks>
    /// 信封带随机 ID 与空对象的数据，<paramref name="mode"/> 是这次投递的方式
    /// </remarks>
    /// <param name="topic">主题</param>
    /// <param name="messageType">消息类型</param>
    /// <param name="mode">投递方式，可以是空串或不认识的值</param>
    /// <returns>要发给插件的投递请求</returns>
    private static HandleEventRequest EventRequest(string topic, string messageType, string mode) => new()
    {
        Envelope = new Envelope
        {
            Topic = topic,
            Id = Guid.NewGuid().ToString("N"),
            Source = "urn:xihan:conformance",
            Type = messageType,
            SpecVersion = "1.0",
            DataContentType = "application/json",
            Data = ByteString.CopyFromUtf8("{}"),
        },
        Metadata = new InvocationMetadata { TraceParent = TraceParent },
        Attempt = 1,
        Mode = mode,
    };

    /// <summary>
    /// 投递给订阅的消息类型
    /// </summary>
    /// <remarks>
    /// 订阅没有限定类型时用一个任意的类型
    /// </remarks>
    /// <param name="subscription">插件声明的订阅</param>
    /// <returns>投递时用的消息类型</returns>
    private static string TypeOf(Subscription subscription) => string.IsNullOrEmpty(subscription.MessageType) ? EventType : subscription.MessageType;

    /// <summary>
    /// 订阅声明的方式换成投递时的方式
    /// </summary>
    /// <remarks>
    /// 宿主总是填写，声明为空即竞争消费
    /// </remarks>
    /// <param name="declared">订阅里声明的方式</param>
    /// <returns>投递时用的方式</returns>
    private static string DeliveryMode(string declared) => string.IsNullOrEmpty(declared) ? PluginSubscriptionModes.Competing : declared;

    /// <summary>
    /// 核对一次调用以 gRPC 状态 <paramref name="want"/> 结束
    /// </summary>
    /// <param name="call">要核对的调用</param>
    /// <param name="want">期望的 gRPC 状态码</param>
    /// <param name="what">正在核对的步骤，写进断言消息</param>
    private static async Task ExpectCodeAsync(Func<Task> call, StatusCode want, string what)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            // 调用被拒：状态码相符就通过
            Assert.True(exception.StatusCode == want, $"{what} must be refused with {want}, got {exception.StatusCode}: {exception.Status.Detail}");
            return;
        }

        // 走到这里说明调用成功了，没有按约定拒绝
        Assert.Fail($"{what} must be refused with {want}, got gRPC status OK.");
    }

    /// <summary>
    /// 核对 Status 是带消息键的业务失败
    /// </summary>
    /// <remarks>
    /// 码与键相等、<c>text</c> 为空（由宿主按目录翻译，<c>invocation.md</c> §3）、<c>details</c> 按 JSON 值等于 <paramref name="details"/>
    /// </remarks>
    /// <param name="status">插件应答里的状态</param>
    /// <param name="code">期望的错误码</param>
    /// <param name="key">期望的消息键</param>
    /// <param name="details">期望的细节</param>
    /// <param name="what">正在核对的步骤，写进断言消息</param>
    private static void ExpectFailure(ProtoStatus? status, string code, string key, JsonObject details, string what)
    {
        Assert.True(status is { Ok: false, Error: not null }, $"{what} must fail with {code} and message key '{key}', got {Describe(status)}.");
        var failure = status!.Error!;
        Assert.True(failure.Code == code && failure.MessageKey == key, $"{what} must fail with {code} and message key '{key}', got {failure.Code} and '{failure.MessageKey}'.");
        Assert.True(failure.Text.Length == 0, $"{what}: an error with a message key must leave text empty, got '{failure.Text}'.");
        Assert.True(SameDetails(failure.Details, details), $"{what}: details must equal {details.ToJsonString()} as a JSON value, got '{failure.Details}'.");
    }

    /// <summary>
    /// 按 JSON 值比较 <c>details</c> 文本与期望的对象
    /// </summary>
    /// <remarks>
    /// 成员顺序与空白可以不同，重复成员与多余成员都不相等
    /// </remarks>
    /// <param name="text">插件给的 <c>details</c> 文本</param>
    /// <param name="expected">期望的对象</param>
    /// <returns>两边的 JSON 值相等为真</returns>
    private static bool SameDetails(string text, JsonObject expected)
    {
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return JsonNode.DeepEquals(JsonNode.Parse(document.RootElement.GetRawText()), expected);
        }
        catch (JsonException)
        {
            // 不是合法 JSON 或有重复成员：判为不相等
            return false;
        }
    }

    /// <summary>
    /// 期望的 <c>details</c>：成员都是字符串
    /// </summary>
    /// <param name="members">成员名与字符串值</param>
    /// <returns>由这些成员组成的对象</returns>
    private static JsonObject Details(params (string Name, string Value)[] members)
    {
        var details = new JsonObject();
        foreach (var (name, value) in members)
        {
            details[name] = value;
        }

        return details;
    }

    /// <summary>
    /// 把一个 Status 描述成可读文本：错误码、消息键、文案与细节
    /// </summary>
    /// <param name="status">要描述的状态；插件没写时为 <see langword="null"/></param>
    /// <returns>写进断言消息的英文文本</returns>
    private static string Describe(ProtoStatus? status) => status switch
    {
        null => "no status",
        { Ok: true } => "ok",
        { Error: null } => "failure without error",
        { Error: { } error } => $"{error.Code} (key '{error.MessageKey}', text '{error.Text}', details '{error.Details}')",
    };

    /// <summary>
    /// 交给插件的回调端点列表
    /// </summary>
    /// <remarks>
    /// 与 .NET 宿主一样两项、回环 TCP 在最后：Windows 上是命名管道加回环 TCP，其他系统是 Unix 域套接字加回环 TCP（临时目录的路径写不进列表时换成第二个回环 TCP）。套件不提供 Host 服务，两项都没人监听，只用来让每个用例都考到插件解析列表
    /// </remarks>
    /// <returns>两项端点，按宿主偏好排序</returns>
    private static IReadOnlyList<PluginEndpoint> CreateHostEndpoints()
    {
        var ports = UnusedPorts(2);
        var suffix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var loopback = new PluginEndpoint(PluginEndpoint.Tcp, $"127.0.0.1:{ports[0]}");
        // Windows：命名管道在前，回环 TCP 在后
        if (OperatingSystem.IsWindows())
        {
            return [new PluginEndpoint(PluginEndpoint.NamedPipe, @"\\.\pipe\xihan-conformance-" + suffix), loopback];
        }

        // 其他系统：套接字路径能写进列表才用它，否则换成第二个回环 TCP
        var socket = Path.Combine(Path.GetTempPath(), "xihan-conformance-" + suffix, "host.sock");
        return PluginEndpoint.TryParseList($"{PluginEndpoint.Unix} {socket}", out var unix)
            ? [unix[0], loopback]
            : [new PluginEndpoint(PluginEndpoint.Tcp, $"127.0.0.1:{ports[1]}"), loopback];
    }

    /// <summary>
    /// 取 <paramref name="count"/> 个此刻没人监听的回环端口
    /// </summary>
    /// <remarks>
    /// 同时监听端口 0 让系统分配互不相同的端口，再全部关掉
    /// </remarks>
    /// <param name="count">要几个端口</param>
    /// <returns>互不相同的端口号</returns>
    private static int[] UnusedPorts(int count)
    {
        var listeners = Enumerable.Range(0, count).Select(static _ => new TcpListener(IPAddress.Loopback, 0)).ToList();
        try
        {
            foreach (var listener in listeners)
            {
                listener.Start();
            }

            return [.. listeners.Select(static l => ((IPEndPoint)l.LocalEndpoint).Port)];
        }
        finally
        {
            // 取到号码后全部关掉，端口随之没人监听
            foreach (var listener in listeners)
            {
                listener.Dispose();
            }
        }
    }

    /// <summary>
    /// base64url，不带填充
    /// </summary>
    /// <param name="bytes">要编码的字节</param>
    /// <returns>编码后的文本</returns>
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// 本次调用的截止时间
    /// </summary>
    /// <returns>从现在起算的 UTC 截止时间</returns>
    private DateTime Deadline() => DateTime.UtcNow + Timeout;
}
