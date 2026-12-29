// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Google.Protobuf;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Wasmtime;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Plugins.Conformance.Verification;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.Mapping;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Plugins.Wasm;
using XiHan.Framework.Plugins.Wasm.Instances;
using XiHan.Framework.Plugins.Wasm.Runtime;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Xunit;
using ProtoLifecycleState = XiHan.Framework.Plugins.Protocol.V1.LifecycleState;

namespace XiHan.Framework.Plugins.Conformance;

/// <summary>
/// Wasm 载体的黑盒一致性套件（RFC-0018，<c>spec/plugin/wasm.md</c> §7）
/// </summary>
/// <remarks>
/// 以模块文件为输入，核对导出表与 ABI 版本、握手一致性、生命周期、调用、事件与中间件钩子。任何语言编译出的插件都应以其产物目录继承本类运行
/// </remarks>
[ApiLevel(Stability.Experimental, "5.0")]
public abstract class WasmPluginConformance
{
    /// <summary>
    /// 可服务的状态集合
    /// </summary>
    private static readonly ProtoLifecycleState[] _serving = [ProtoLifecycleState.Started, ProtoLifecycleState.Ready, ProtoLifecycleState.Degraded];

    /// <summary>
    /// 被测插件目录：含 <c>xihan.manifest.json</c> 与清单 <c>entry</c> 指向的模块文件
    /// </summary>
    protected abstract string PluginDirectory { get; }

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
    /// 调用用例跳过的操作（如故意陷阱、忙等或需要宿主回调的操作）
    /// </summary>
    protected virtual IReadOnlySet<string> ExcludedOperations => new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// 故意陷阱的操作 ID
    /// </summary>
    /// <remarks>
    /// 用例 8（陷阱后重建）用它触发陷阱；为空时跳过该用例。通常也应列进 <see cref="ExcludedOperations"/>
    /// </remarks>
    protected virtual string? TrapOperation => null;

    /// <summary>
    /// 用例 1：模块是 reactor、导出表与导入表符合 ABI v1、<c>xihan_abi_version</c> 返回 1
    /// </summary>
    [Fact]
    public void Module_ExportsFollowTheAbi()
    {
        using var session = Open();

        Assert.Equal(PluginProtocol.Version, session.Instance.AbiVersion);
        Assert.All(WasmModule.RequiredCalls, call => Assert.True(session.Instance.Supports(call), $"missing export '{call}'"));
    }

    /// <summary>
    /// 用例 2：握手与清单相符
    /// </summary>
    /// <remarks>
    /// 握手协商出版本 1、清单与目录里的文件一致、操作与订阅在清单声明范围内、没有流式操作
    /// </remarks>
    [Fact]
    public void Handshake_MatchesTheManifest()
    {
        using var session = Open();

        Assert.Equal(PluginProtocol.Version, session.Handshake.ProtocolVersion);
        Assert.All(session.Handshake.Operations, operation => Assert.Contains(operation.Contract.Id, session.Manifest.Contributes.Operations));
        Assert.DoesNotContain(session.Handshake.Operations, static o => o.Streaming);
        // 声明了订阅，就必须导出处理事件的入口
        if (session.Handshake.Subscriptions.Count > 0)
        {
            Assert.True(session.Module.HasEventHandler, "a plugin declaring subscriptions must export 'xihan_handle_event'");
        }

        // 贡献了中间件，就必须导出中间件入口
        if (session.Manifest.Contributes.Pipeline.Count > 0)
        {
            Assert.True(session.Module.HasMiddleware, "a plugin contributing middleware must export 'xihan_middleware'");
        }
    }

    /// <summary>
    /// 用例 3：生命周期按协议进行
    /// </summary>
    /// <remarks>
    /// Configure 与 Start 成功、Health 报可服务状态且健康项都已在清单声明、Stop 成功
    /// </remarks>
    [Fact]
    public void Lifecycle_ConfigureStartHealthStop_FollowTheProtocol()
    {
        using var session = Open();
        Start(session);

        var health = session.Call<HealthResponse>("xihan_health", new HealthRequest());
        Assert.Contains(health.State, _serving);
        Assert.All(health.Items, item => Assert.Contains(item.Name, session.Manifest.Contributes.Health));

        var stopped = session.Call<StopResponse>("xihan_stop", new StopRequest { GraceSeconds = 5, Reason = "unload" });
        Assert.True(stopped.Status?.Ok, "Stop must succeed.");
    }

    /// <summary>
    /// 用例 4：未声明的操作以 <c>KERNEL_NOTFOUND_001</c> 的失败状态应答，而不是陷阱
    /// </summary>
    [Fact]
    public void Invoke_UnknownOperation_IsNotFound()
    {
        using var session = Open();
        Start(session);

        var response = session.Call<InvokeResponse>("xihan_invoke", new InvokeRequest { Operation = "conformance.missing", Payload = ByteString.CopyFromUtf8("{}") });

        Assert.False(response.Status?.Ok);
        Assert.Equal(KernelErrors.UnknownOperation, response.Status?.Error?.Code);
    }

    /// <summary>
    /// 用例 5：每个声明的操作都返回带 <c>status</c> 的应答
    /// </summary>
    /// <remarks>
    /// 成功时载荷是 JSON，失败时错误码合法
    /// </remarks>
    [Fact]
    public void Invoke_DeclaredOperations_ReturnAStatus()
    {
        using var session = Open();
        Start(session);

        // 逐个调用声明的操作，跳过继承者排除的；没有示例请求时用空对象
        foreach (var operation in session.Handshake.Operations.Where(o => !ExcludedOperations.Contains(o.Contract.Id)))
        {
            var payload = SampleRequests.TryGetValue(operation.Contract.Id, out var sample) ? sample : "{}";
            var metadata = new InvocationMetadata { TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", Baggage = { ["xihan.correlation"] = "conformance" } };
            var response = session.Call<InvokeResponse>("xihan_invoke", new InvokeRequest { Operation = operation.Contract.Id, Payload = SamplePayloads.Encode(operation.Contract.Id, payload), Metadata = metadata });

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
    /// 用例 6：向声明的订阅投递一条消息必须得到确认（没有订阅时跳过）
    /// </summary>
    [Fact]
    public void HandleEvent_ForADeclaredSubscription_IsAcknowledged()
    {
        using var session = Open();
        var subscription = session.Handshake.Subscriptions.Count > 0 ? session.Handshake.Subscriptions[0] : null;
        Assert.SkipWhen(subscription is null, "The plugin declares no subscriptions.");
        Start(session);

        var request = new HandleEventRequest
        {
            Envelope = new Envelope
            {
                Topic = subscription!.Topic,
                Id = Guid.NewGuid().ToString("N"),
                Source = "urn:xihan:conformance",
                Type = subscription.MessageType ?? "conformance.event",
                SpecVersion = "1.0",
                DataContentType = "application/json",
                Data = ByteString.CopyFromUtf8("{}"),
            },
            Metadata = new InvocationMetadata { TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01" },
            Attempt = 1,
            // 与宿主一样按订阅声明的方式投递（ADR-0226）
            Mode = PluginSubscriptionModes.ToProto(subscription.Mode),
        };

        var response = session.Call<HandleEventResponse>("xihan_handle_event", request);

        Assert.True(response.Status?.Ok, "The plugin must acknowledge a message on a declared subscription.");
    }

    /// <summary>
    /// 用例 7：每个贡献的中间件在 before 阶段返回合法动作（短路时带失败结果）
    /// </summary>
    /// <remarks>
    /// 在 after 阶段也应答（没有中间件贡献时跳过）
    /// </remarks>
    [Fact]
    public void Middleware_BeforeAndAfter_ReturnValidDecisions()
    {
        using var session = Open();
        Assert.SkipWhen(session.Manifest.Contributes.Pipeline.Count == 0, "The plugin contributes no middleware.");
        Start(session);

        // 每个贡献的中间件各走一次 before 与 after
        foreach (var contribution in session.Manifest.Contributes.Pipeline)
        {
            var metadata = new InvocationMetadata { TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01" };
            var before = session.Call<MiddlewareResponse>("xihan_middleware", new MiddlewareRequest { Middleware = contribution.Middleware, Stage = contribution.Stage.ToManifestName(), Phase = "before", Metadata = metadata, Operation = "conformance.probe" });
            Assert.True(before.Action is MiddlewareAction.Continue or MiddlewareAction.ShortCircuit, $"Middleware '{contribution.Middleware}' must return CONTINUE or SHORT_CIRCUIT.");
            // 短路必须带失败结果，否则宿主不知道拿什么答调用方
            if (before.Action == MiddlewareAction.ShortCircuit)
            {
                Assert.True(before.Outcome is { Ok: false, Error: not null }, $"Middleware '{contribution.Middleware}' short-circuits without a failure outcome.");
            }

            // 不论 before 是否短路，after 阶段都要能应答
            var after = session.Call<MiddlewareResponse>("xihan_middleware", new MiddlewareRequest { Middleware = contribution.Middleware, Stage = contribution.Stage.ToManifestName(), Phase = "after", Metadata = metadata, Operation = "conformance.probe", Outcome = new Status { Ok = true } });
            Assert.NotNull(after);
        }
    }

    /// <summary>
    /// 用例 8：陷阱之后可以从同一个模块重建实例
    /// </summary>
    /// <remarks>
    /// 新实例重走握手、配置、启动，声明与首次相同并恢复服务（<c>wasm.md</c> §5）。以 <see cref="TrapOperation"/> 触发陷阱；没有给出时跳过
    /// </remarks>
    [Fact]
    public void Trap_ThenANewInstance_HandshakesTheSameAndServes()
    {
        var trap = TrapOperation;
        Assert.SkipWhen(trap is null, "No trapping operation is named; override TrapOperation to cover rebuilds after a trap.");
        using var session = Open();
        Assert.Contains(trap, session.Manifest.Contributes.Operations);
        Start(session);

        var trapped = session.Instance.Call("xihan_invoke", PluginJsonCodec.Encode(new InvokeRequest { Operation = trap, Payload = ByteString.CopyFromUtf8("{}") }), TimeSpan.FromSeconds(30));
        Assert.True(trapped.Status == WasmCallStatus.Trapped, $"Operation '{trap}' must trap, but the call ended with {trapped.Status} {trapped.Detail}.");

        // 宿主丢弃陷阱后的实例、从同一个模块重建：握手声明必须与首次一致，配置与启动之后照常服务
        using var rebuilt = Rebuild(session);
        Assert.True(rebuilt.Handshake.IsSameAs(session.Handshake), "The handshake of the rebuilt instance must declare the same operations, subscriptions and catalogs as the first one.");
        Start(rebuilt);
        Assert.Contains(rebuilt.Call<HealthResponse>("xihan_health", new HealthRequest()).State, _serving);
        var response = rebuilt.Call<InvokeResponse>("xihan_invoke", new InvokeRequest { Operation = "conformance.missing", Payload = ByteString.CopyFromUtf8("{}") });
        Assert.Equal(KernelErrors.UnknownOperation, response.Status?.Error?.Code);
    }

    /// <summary>
    /// 编译、校验、实例化并握手
    /// </summary>
    /// <returns>已握手的会话，由调用方释放</returns>
    private WasmSession Open()
    {
        // 套件会故意触发陷阱：影子栈强制的测试进程先以配置错误失败，而不是整个进程 fail-fast
        ShadowStackGuard.EnsureTrapsAreSafe();
        var manifest = ManifestReader.ReadFile(Path.Combine(PluginDirectory, ManifestReader.FileName)).ValueOrThrow();
        var modulePath = Path.GetFullPath(Path.Combine(PluginDirectory, manifest.Entry ?? string.Empty));
        // 与宿主一样开启 epoch 中断：实例设置调用时限要靠它
        var engine = new Engine(new Config().WithEpochInterruption(true));
        var module = WasmModule.Load(engine, modulePath, manifest.Id);
        Assert.Null(module.Error);
        var workDirectory = Path.Combine(Path.GetTempPath(), "xihan-plugins-conformance", manifest.Id);
        Directory.CreateDirectory(workDirectory);
        return Handshake(new WasmSession(engine, module.ValueOrThrow(), Instantiate(engine, module.ValueOrThrow(), manifest, workDirectory), manifest, workDirectory, ownsModule: true));
    }

    /// <summary>
    /// 从会话的模块再建一个实例并握手（宿主陷阱后的重建）
    /// </summary>
    /// <remarks>
    /// 新会话不拥有引擎与模块，先于原会话释放
    /// </remarks>
    /// <param name="session">原会话，提供引擎、模块与清单</param>
    /// <returns>用同一模块新建并已握手的会话</returns>
    private static WasmSession Rebuild(WasmSession session)
        => Handshake(new WasmSession(session.Engine, session.Module, Instantiate(session.Engine, session.Module, session.Manifest, session.WorkDirectory), session.Manifest, session.WorkDirectory, ownsModule: false));

    /// <summary>
    /// 实例化模块
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="module">已校验的模块</param>
    /// <param name="manifest">插件清单</param>
    /// <param name="workDirectory">插件的工作目录</param>
    /// <returns>新建的实例，由会话释放</returns>
    private static WasmInstance Instantiate(Engine engine, WasmModule module, Manifest manifest, string workDirectory)
    {
        var context = new WasmHostContext(engine, new WasmPluginOptions(), new ConfigurationBuilder().Build(), null, TimeProvider.System, 1, "en-US", "conformance", workDirectory);
        var functions = new WasmHostFunctions(manifest, new PluginPermissions(manifest.Permissions), context, static () => NullLogger.Instance);
        // 与宿主一致：stdout / stderr 不落盘，表元素与睡眠都有上限（ADR-0186）
        return new WasmInstance(engine, module, functions, new WasiConfiguration(), 64L * 1024 * 1024, context.Options.MaxTableElements, new WasiClockShims(functions, context), TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// 握手并核对，失败时释放会话
    /// </summary>
    /// <param name="session">还没握手的会话</param>
    /// <returns>传入的会话，已写好握手结果</returns>
    private static WasmSession Handshake(WasmSession session)
    {
        try
        {
            var request = new HandshakeRequest { Primitives = 1, InstanceId = "conformance", Host = new HostInfo { FrameworkVersion = FrameworkInfo.Version, Sdk = "dotnet", SdkVersion = Environment.Version.ToString(), Application = "conformance" }, DefaultLocale = "en-US" };
            request.ProtocolVersions.AddRange(PluginProtocol.SupportedVersions);
            var response = session.Call<HandshakeResponse>("xihan_handshake", request);
            var validated = HandshakeValidator.Validate(session.Manifest, response, 1, PluginIsolation.Wasm);
            Assert.Null(validated.Error);
            session.Handshake = validated.ValueOrThrow();
            return session;
        }
        catch
        {
            // 握手或核对没通过：先释放会话，再把断言失败抛出
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Configure 与 Start，都必须成功
    /// </summary>
    /// <param name="session">已握手的会话</param>
    private void Start(WasmSession session)
    {
        var configure = new ConfigureRequest { Configuration = ConfigurationJson, WorkDirectory = session.WorkDirectory };
        configure.GrantedPermissions.AddRange(session.Manifest.Permissions);
        Assert.True(session.Call<ConfigureResponse>("xihan_configure", configure).Status?.Ok, "Configure must succeed.");
        Assert.True(session.Call<StartResponse>("xihan_start", new StartRequest()).Status?.Ok, "Start must succeed.");
    }

    /// <summary>
    /// 一个已握手的被测实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="module">已校验的模块</param>
    /// <param name="instance">模块的实例</param>
    /// <param name="manifest">目录里的清单</param>
    /// <param name="workDirectory">插件的工作目录</param>
    /// <param name="ownsModule">释放时是否连同引擎与模块一起释放</param>
    private sealed class WasmSession(Engine engine, WasmModule module, WasmInstance instance, Manifest manifest, string workDirectory, bool ownsModule) : IDisposable
    {
        /// <summary>
        /// 引擎
        /// </summary>
        public Engine Engine { get; } = engine;

        /// <summary>
        /// 模块
        /// </summary>
        public WasmModule Module { get; } = module;

        /// <summary>
        /// 实例
        /// </summary>
        public WasmInstance Instance { get; } = instance;

        /// <summary>
        /// 目录里的清单
        /// </summary>
        public Manifest Manifest { get; } = manifest;

        /// <summary>
        /// 工作目录
        /// </summary>
        public string WorkDirectory { get; } = workDirectory;

        /// <summary>
        /// 核对后的握手结果
        /// </summary>
        public HandshakeInfo Handshake { get; set; } = null!;

        /// <summary>
        /// 一次调用
        /// </summary>
        /// <remarks>
        /// 编码请求、调用导出、解码响应；陷阱或无响应即失败
        /// </remarks>
        /// <typeparam name="TResponse">响应的消息类型</typeparam>
        /// <param name="export">要调用的导出函数名</param>
        /// <param name="request">请求消息</param>
        /// <returns>解码后的响应</returns>
        public TResponse Call<TResponse>(string export, IMessage request)
            where TResponse : IMessage<TResponse>, new()
        {
            var outcome = Instance.Call(export, PluginJsonCodec.Encode(request), TimeSpan.FromSeconds(30));
            Assert.True(outcome.Status == WasmCallStatus.Success, $"'{export}' failed: {outcome.Status} {outcome.Detail}");
            var response = PluginJsonCodec.Decode<TResponse>(outcome.Response);
            Assert.True(response is not null, $"'{export}' returned a response that is not a valid JSON message.");
            return response!;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Instance.Dispose();
            // 重建出的会话与原会话共用引擎和模块，只由原会话释放
            if (ownsModule)
            {
                Module.Dispose();
                Engine.Dispose();
            }
        }
    }
}
