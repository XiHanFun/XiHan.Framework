// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Plugins.Conformance.Verification;
using XiHan.Framework.Primitives;
using Xunit;
using Xunit.Sdk;

namespace XiHan.Framework.Plugins.Conformance;

/// <summary>
/// 进程外插件协议 <c>xihan.plugin.v1</c> 的黑盒一致性套件
/// </summary>
/// <remarks>
/// RFC-0017，<c>spec/plugin/invocation.md</c> §7。以宿主身份启动插件目录里的进程，核对握手行、版本协商、清单一致性、生命周期、调用次序、调用、事件（含读不出的信封 <c>time</c> 被拒、<c>dataschema</c> 交给处理器）与退出约定。任何语言的插件实现都应以其构建产物目录继承本类运行。用例与规范 <c>conformance/README.md</c>「黑盒核对」的用例表一一对应，每个用例的说明里写着它在表里的名字；插件都以两项的 <c>XIHAN_PLUGIN_HOST_ADDRESS</c> 启动（<c>handshake.md</c> §4），套件不提供 <c>Host</c> 服务，两项都没人监听。核对逻辑在不依赖 xUnit 的 <c>PluginVerifier</c>，<c>xihan plugin verify</c> 用的是同一份（ADR-0403）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class PluginProtocolConformance
{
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
    /// 缺省 <see langword="null"/>，那个用例跳过；<c>xihan plugin verify</c> 里对应 <c>--envelopes</c>
    /// </remarks>
    protected virtual string? EnvelopeOperation => null;

    /// <summary>
    /// 用例 handshake：握手与清单相符
    /// </summary>
    /// <remarks>
    /// 进程写出合法握手行、协商出宿主支持的版本、原语层版本相同、清单与目录里的文件一致、操作与订阅都在清单声明范围内；清单不写 <c>contributes.pipeline</c>（进程外插件不能贡献中间件，RFC-0017「范围」）。插件一侧的写法（<c>handshake.md</c> §3，ADR-0237）：<c>primitives</c> 取自清单，清单原文不以 BOM 开头，只声明一元操作，订阅的方式总是 <c>competing</c> 或 <c>broadcast</c>
    /// </remarks>
    [Fact]
    public Task Handshake_PublishesAnEndpoint_NegotiatesTheVersion_AndMatchesTheManifest() => VerifyAsync(static verifier => verifier.HandshakeAsync());

    /// <summary>
    /// 用例 refusal：宿主没有共同版本时握手必须以 <c>FailedPrecondition</c> 拒绝
    /// </summary>
    /// <remarks>
    /// 而不是返回宿主不支持的版本
    /// </remarks>
    [Fact]
    public Task Handshake_WithoutACommonVersion_IsRefused() => VerifyAsync(static verifier => verifier.RefusalAsync());

    /// <summary>
    /// 用例 lifecycle：Configure 与 Start 成功
    /// </summary>
    /// <remarks>
    /// Start 之后的 Health 与 WatchHealth 的第一次推送报 Ready 或 Degraded（<c>lifecycle.md</c> §7.3，ADR-0237）；Stop 成功后进程在宽限内退出
    /// </remarks>
    [Fact]
    public Task Lifecycle_ConfigureStartHealthStop_FollowTheProtocol() => VerifyAsync(static verifier => verifier.LifecycleAsync());

    /// <summary>
    /// 用例 order：调用次序不对的生命周期调用以 <c>FailedPrecondition</c> 拒绝、状态不变
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §7.1、§7.3、§7.4（ADR-0237）：握手前的 Configure 与 Stop、第二次 Handshake、没 Configure 就 Start、第二次 Configure、第二次 Start 都被拒；Start 之前的 Health 报本地状态（Resolved、Configured）且没有健康项；Start 应答时已经求过一次健康，之后是 Ready 或 Degraded
    /// </remarks>
    [Fact]
    public Task Order_CallsOutOfSequence_AreFailedPrecondition() => VerifyAsync(static verifier => verifier.OrderAsync());

    /// <summary>
    /// 用例 unknown-operation：未声明的操作以 gRPC <c>Unimplemented</c> 结束，而不是业务失败
    /// </summary>
    [Fact]
    public Task Invoke_UnknownOperation_IsUnimplemented() => VerifyAsync(static verifier => verifier.UnknownOperationAsync());

    /// <summary>
    /// 用例 declared-operations：每个声明的一元操作都返回带 <c>status</c> 的应答
    /// </summary>
    /// <remarks>
    /// 成功时载荷是 JSON，失败时错误码合法；gRPC 状态保持 OK
    /// </remarks>
    [Fact]
    public Task Invoke_DeclaredOperations_ReturnAStatus() => VerifyAsync(static verifier => verifier.DeclaredOperationsAsync());

    /// <summary>
    /// 用例 unavailable：Start 之前的调用与投递
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §1、§4，<c>lifecycle.md</c> §7.3（ADR-0237）：Configure 之后、Start 之前，未声明的操作仍先报 gRPC <c>Unimplemented</c>；声明的操作与第一个订阅的投递都以 <c>PLUGINS_UNAVAILABLE_001</c> + <c>plugins.process.unavailable</c> 失败，<c>state</c> 为 <c>Configured</c>
    /// </remarks>
    [Fact]
    public Task Unavailable_BeforeStart_CallsAndDeliveriesAreRefused() => VerifyAsync(static verifier => verifier.UnavailableAsync());

    /// <summary>
    /// 用例 event：向声明的订阅投递一条消息必须得到确认（没有订阅时跳过）
    /// </summary>
    [Fact]
    public Task HandleEvent_ForADeclaredSubscription_IsAcknowledged() => VerifyAsync(static verifier => verifier.EventAsync());

    /// <summary>
    /// 用例 event-envelope：处理器拿到宿主写来的 <c>dataschema</c>
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §4、§7（ADR-0327）：Start 之后向第一个订阅按它声明的方式与类型投递三条信封，<c>time</c> 是宿主的写法，<c>data_schema</c> 依次是会被 URI 库改写的写法、带非 ASCII 字符的 URN 与空串，都必须得到确认；
    /// 再以 <c>{}</c> 调用 <see cref="EnvelopeOperation"/>，三条都要列在 <c>envelopes</c> 里，同一个 <c>id</c> 的每一项 <c>dataSchema</c> 都与投递时逐字符相同，空串那一条是没有。没有指明回显的操作或插件没有订阅时跳过
    /// </remarks>
    [Fact]
    public Task HandleEvent_HandsTheDataSchemaToTheHandler() => VerifyAsync(static verifier => verifier.EventEnvelopeAsync());

    /// <summary>
    /// 用例 unsubscribed：投递找不到订阅，或方式与信封不合法
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §4（ADR-0237）：Start 之后向没人订阅的主题投递，以 <c>KERNEL_NOTFOUND_001</c> + <c>plugins.event.unsubscribed</c> 失败，方式为空时按 <c>competing</c>；未知的投递方式与没有信封的投递以 gRPC <c>InvalidArgument</c> 拒绝。
    /// 信封的 <c>time</c> 逐条取规范向量 <c>envelope-times.json</c> 的 <c>invalid</c> 与 <c>sdk-envelope-times.json</c> 的 <c>unreadable</c> 时同样以 <c>InvalidArgument</c> 拒绝：它排在找订阅之前，所以投给没人订阅的主题也是（§7，ADR-0327）
    /// </remarks>
    [Fact]
    public Task Unsubscribed_DeliveryWithoutASubscription_IsNotFound() => VerifyAsync(static verifier => verifier.UnsubscribedAsync());

    /// <summary>
    /// 用例 stream：<c>InvokeStream</c> 按第一帧结束
    /// </summary>
    /// <remarks>
    /// <c>invocation.md</c> §1（ADR-0237）：流式契约之前插件不实现流式调用。第一帧之前结束或第一帧不是 <c>start</c> 时以 gRPC <c>InvalidArgument</c> 结束流，第一帧是 <c>start</c> 时以 gRPC <c>Unimplemented</c> 结束流，不论操作是否声明
    /// </remarks>
    [Fact]
    public Task InvokeStream_EndsOnTheFirstFrame() => VerifyAsync(static verifier => verifier.StreamAsync());

    /// <summary>
    /// 用例 configuration：配置节不是 JSON 对象时插件进入 Failed
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §7.2、§7.5（ADR-0237）：数组与语法错误的配置节各开一个进程，Configure 以 <c>PLUGINS_UNEXPECTED_001</c> + <c>plugins.process.failed</c>（<c>phase</c> 为 <c>configure</c>）失败，之后 Health 报 Failed，Stop 应答 ok、进程在 5 秒内以退出码 0 退出
    /// </remarks>
    [Fact]
    public Task Configuration_NotAJsonObject_FailsThePlugin() => VerifyAsync(static verifier => verifier.ConfigurationAsync());

    /// <summary>
    /// 用例 stop-early：握手之后直接 Stop
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §7.5（ADR-0237）：启动回调没有成功过时不调停止回调，<c>grace_seconds</c> 为 0 的 Stop 应答 ok，进程在 5 秒内以退出码 0 退出
    /// </remarks>
    [Fact]
    public Task Stop_BeforeStart_AnswersAndExits() => VerifyAsync(static verifier => verifier.StopEarlyAsync());

    /// <summary>
    /// 用例 session：不带会话令牌、令牌不对或带了多个值的调用以 Unauthenticated 拒绝
    /// </summary>
    /// <remarks>
    /// 本机别的进程连上插件端点也冒充不了宿主；元数据里必须恰好一个值，两个值即使有一个对（不论先后）、两个都对也拒绝；带对了照常握手（<c>spec/plugin/handshake.md</c> §4，ADR-0202、ADR-0237）
    /// </remarks>
    [Fact]
    public Task Calls_WithoutTheSessionToken_AreUnauthenticated() => VerifyAsync(static verifier => verifier.SessionAsync());

    /// <summary>
    /// 用例 stdin：宿主关闭 stdin 后插件必须自行退出（不留孤儿进程）
    /// </summary>
    [Fact]
    public Task Process_ExitsWhenStdinCloses() => VerifyAsync(static verifier => verifier.StdinAsync());

    /// <summary>
    /// 以派生类给的输入执行一个用例
    /// </summary>
    /// <remarks>
    /// 核对逻辑不依赖 xUnit：不符换成断言失败，不适用换成跳过，其余异常（如示例请求有误）原样抛出
    /// </remarks>
    /// <param name="run">在核对器上执行的用例</param>
    private async Task VerifyAsync(Func<PluginVerifier, Task> run)
    {
        var options = new PluginVerificationOptions
        {
            PluginDirectory = PluginDirectory,
            Timeout = Timeout,
            ConfigurationJson = ConfigurationJson,
            SampleRequests = SampleRequests,
            ExcludedOperations = ExcludedOperations,
            EnvelopeOperation = EnvelopeOperation,
            VerifiesSessionToken = VerifiesSessionToken,
        };
        try
        {
            await run(new PluginVerifier(options, TestContext.Current.CancellationToken)).ConfigureAwait(false);
        }
        catch (PluginCheckException exception)
        {
            // 插件不符合协议：原异常留在里面，堆栈指得到是哪一处核对
            throw new XunitException(exception.Message, exception);
        }
        catch (PluginCheckSkippedException exception)
        {
            // 用例不适用于这个插件
            Assert.Skip(exception.Message);
        }
    }
}
