// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

/// <summary>
/// 用 WAT 文本现场生成的最小 Wasm 插件（宿主接受 <c>.wat</c>，只为测试）
/// </summary>
/// <remarks>
/// 一个操作 <c>wat.call</c>：调用一次宿主导入（<c>xihan.invoke</c> 或 <c>xihan.publish</c>），请求是生成时写死的 JSON。经 <c>invoke</c> 时把宿主的 <c>InvokeResponse</c> 原样作为自己的应答，经 <c>publish</c> 时丢弃宿主应答、回成功。其余导出回固定应答；清单的权限由用例决定，用来核对回调的权限与截止时间。释放时删除插件目录
/// </remarks>
internal sealed class WatPlugin : IDisposable
{
    /// <summary>
    /// 清单 ID
    /// </summary>
    public const string PluginId = "xihan.tests.wat";

    /// <summary>
    /// 唯一的操作
    /// </summary>
    public const string Operation = "wat.call";

    /// <summary>
    /// 数据段起点
    /// </summary>
    private const int DataStart = 1024;

    /// <summary>
    /// 堆的起点（第二页）：<c>xihan_alloc</c> 从这里线性分配，到线性内存末尾时回卷
    /// </summary>
    private const int HeapStart = 65536;

    /// <summary>
    /// 线性内存页数
    /// </summary>
    private const int Pages = 4;

    private WatPlugin(string directory) => Directory = directory;

    /// <summary>
    /// 插件目录（含清单与 <c>plugin.wat</c>）
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// 生成一个经 <c>xihan.invoke</c> 调用宿主操作的插件
    /// </summary>
    /// <remarks>
    /// <paramref name="operation"/> 是宿主操作 ID；请求不带元数据，即插件自己不给截止时间
    /// </remarks>
    public static WatPlugin Invoking(string operation, IReadOnlyList<string> permissions)
        => Create("invoke", new JsonObject { ["operation"] = operation, ["payload"] = Convert.ToBase64String("""{"name":"wat"}"""u8) }, permissions, null);

    /// <summary>
    /// 生成一个经 <c>xihan.invoke</c> 调用宿主操作、回调元数据带着给定 Baggage 的插件
    /// </summary>
    /// <remarks>
    /// 用来核对回调能不能自报租户（ADR-0195）
    /// </remarks>
    public static WatPlugin InvokingWithBaggage(string operation, IReadOnlyList<string> permissions, IReadOnlyDictionary<string, string> baggage)
    {
        var entries = new JsonObject();
        foreach (var (key, value) in baggage)
        {
            entries[key] = value;
        }

        return Create("invoke", new JsonObject { ["operation"] = operation, ["payload"] = Convert.ToBase64String("""{"name":"wat"}"""u8), ["metadata"] = new JsonObject { ["baggage"] = entries } }, permissions, null);
    }

    /// <summary>
    /// 生成一个声明 <see cref="Operation"/> 要求权限码 <paramref name="permission"/> 的插件
    /// </summary>
    /// <remarks>
    /// 用来核对宿主拒绝引用了未登记权限码的代理操作；导出与 <see cref="Invoking"/> 相同
    /// </remarks>
    public static WatPlugin Guarded(string permission)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], null, permission);

    /// <summary>
    /// 生成一个在清单里声明权限码的插件
    /// </summary>
    /// <remarks>
    /// 清单 <c>contributes.permissions</c> 是 <paramref name="declared"/>，操作要求权限码 <paramref name="permission"/>。用来核对宿主替插件登记它声明的权限码（ADR-0080）；清单 ID 与操作 ID 可换，两个插件才能同时登记。导出与 <see cref="Invoking"/> 相同
    /// </remarks>
    /// <param name="declared">清单声明的权限码</param>
    /// <param name="permission">操作要求的权限码；为空时操作没有权限要求</param>
    /// <param name="pluginId">清单 ID</param>
    /// <param name="operation">操作 ID</param>
    /// <param name="policy">操作要求的策略名；与 <paramref name="permission"/> 二选一</param>
    public static WatPlugin Declaring(IReadOnlyList<string> declared, string? permission, string pluginId = PluginId, string operation = Operation, string? policy = null)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], null, permission, declared, pluginId, operation, policy);

    /// <summary>
    /// 生成一个贡献中间件的插件
    /// </summary>
    /// <remarks>
    /// <paramref name="pipeline"/> 是清单的 <c>contributes.pipeline</c>；<c>xihan_middleware</c> 总是回 <c>CONTINUE</c>
    /// </remarks>
    public static WatPlugin WithMiddleware(JsonArray pipeline)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], pipeline);

    /// <summary>
    /// 生成一个贡献中间件、<c>CONTINUE</c> 时改写给定 Baggage 的插件
    /// </summary>
    /// <remarks>
    /// 用来核对中间件能不能改写租户（ADR-0195）
    /// </remarks>
    public static WatPlugin WithMiddleware(JsonArray pipeline, IReadOnlyDictionary<string, string> baggage)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], pipeline, middlewareBaggage: baggage);

    /// <summary>
    /// 生成一个贡献中间件、<c>xihan_middleware</c> 两个阶段都原样回给定文本的插件
    /// </summary>
    /// <remarks>
    /// <paramref name="response"/> 是 <c>MiddlewareResponse</c> 的 JSON 原文（ASCII），可以带 JSON 写出器写不出的写法（重复成员、孤立代理项的转义），用来核对宿主读钩子的应答（ADR-0345）；<c>xihan_invoke</c> 回成功
    /// </remarks>
    public static WatPlugin WithMiddlewareAnswering(JsonArray pipeline, string response)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], pipeline, customBody: "{ok}", middlewareResponse: response);

    /// <summary>
    /// 生成一个贡献中间件、<c>xihan_middleware</c> 的函数体由用例给出的插件
    /// </summary>
    /// <remarks>
    /// <paramref name="body"/> 是返回 <c>i64</c> 的 WAT 函数体（如 <c>unreachable</c>、<c>(i64.const 0)</c>），其中的 <c>{continue}</c> 换成回 <c>CONTINUE</c> 的表达式，用来核对钩子陷阱、返回 <c>0</c> 与超时时调用的结果（<c>spec/plugin/wasm.md</c> §6）；<c>xihan_invoke</c> 回成功
    /// </remarks>
    /// <param name="pipeline">清单的 <c>contributes.pipeline</c></param>
    /// <param name="body"><c>xihan_middleware</c> 的函数体</param>
    /// <param name="fields">额外的模块字段（如函数体用到的全局变量）</param>
    public static WatPlugin WithMiddlewareBody(JsonArray pipeline, string body, string fields = "")
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], pipeline, customBody: "{ok}", fields: fields, middlewareBody: body);

    /// <summary>
    /// 生成一个经 <c>xihan.publish</c> 发布一条消息的插件
    /// </summary>
    public static WatPlugin Publishing(string topic, IReadOnlyList<string> permissions)
        => Create("publish", new JsonObject
        {
            ["envelopes"] = new JsonArray(new JsonObject
            {
                ["topic"] = topic,
                ["id"] = "wat-1",
                ["source"] = "wat",
                ["type"] = "wat.created",
                ["data"] = Convert.ToBase64String("{}"u8),
            }),
        }, permissions, null);

    /// <summary>
    /// 生成一个经 <c>xihan.publish</c> 发布一条消息、元数据带着给定 Baggage 的插件
    /// </summary>
    /// <remarks>
    /// 用来核对发布按元数据建回调上下文、整批核对租户（ADR-0237）
    /// </remarks>
    public static WatPlugin PublishingWithBaggage(string topic, IReadOnlyList<string> permissions, IReadOnlyDictionary<string, string> baggage)
    {
        var entries = new JsonObject();
        foreach (var (key, value) in baggage)
        {
            entries[key] = value;
        }

        return Create("publish", new JsonObject
        {
            ["envelopes"] = new JsonArray(new JsonObject
            {
                ["topic"] = topic,
                ["id"] = "wat-1",
                ["source"] = "wat",
                ["type"] = "wat.created",
                ["data"] = Convert.ToBase64String("{}"u8),
            }),
            ["metadata"] = new JsonObject { ["baggage"] = entries },
        }, permissions, null);
    }

    /// <summary>
    /// 生成一个经 <c>xihan.publish</c> 发布一条信封自带租户扩展的消息的插件
    /// </summary>
    /// <remarks>
    /// 用来核对发布能不能自报租户（ADR-0195）
    /// </remarks>
    public static WatPlugin PublishingAs(string topic, IReadOnlyList<string> permissions, string tenant)
        => Create("publish", new JsonObject
        {
            ["envelopes"] = new JsonArray(new JsonObject
            {
                ["topic"] = topic,
                ["id"] = "wat-1",
                ["source"] = "wat",
                ["type"] = "wat.created",
                ["data"] = Convert.ToBase64String("{}"u8),
                ["extensions"] = new JsonObject { ["xihantenant"] = tenant },
            }),
        }, permissions, null);

    /// <summary>
    /// 生成一个 <c>xihan_invoke</c> 由用例给出的插件
    /// </summary>
    /// <remarks>
    /// 用来核对沙箱的资源上限与调用的时限。<paramref name="body"/> 里的 <c>{ok}</c> 换成回成功应答的表达式，<c>{callback}</c> 换成经 <c>xihan.invoke</c> 调用宿主操作 <c>pings.create</c>、得到应答的表达式；<c>60000</c> 起到第一页末尾是没有数据段的空白，可作暂存；全局变量 <c>$forged</c> 不为 0 时 <c>xihan_alloc</c> 直接返回它
    /// </remarks>
    /// <param name="imports">额外的导入（WAT 文本）</param>
    /// <param name="body"><c>xihan_invoke</c> 的函数体</param>
    /// <param name="pages">线性内存页数</param>
    /// <param name="fields">额外的模块字段（表等）</param>
    /// <param name="permissions">清单声明的权限；为空时不声明</param>
    /// <param name="pipeline">清单的 <c>contributes.pipeline</c>，钩子总是回 <c>CONTINUE</c>；为空时不贡献中间件</param>
    public static WatPlugin Custom(string imports, string body, int pages = Pages, string fields = "", IReadOnlyList<string>? permissions = null, JsonArray? pipeline = null)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, permissions ?? [], pipeline, customImports: imports, customBody: body, pages: pages, fields: fields);

    /// <summary>
    /// 生成一个首次调用 <see cref="Operation"/> 时才启动、调用回成功的插件
    /// </summary>
    /// <remarks>
    /// 清单的 <c>activation</c> 是 <c>onOperation:wat.call</c>，用来核对按需启动（<c>spec/plugin/wasm.md</c> §5）
    /// </remarks>
    public static WatPlugin Lazy()
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], null, customBody: "{ok}", activation: "onOperation:" + Operation);

    /// <summary>
    /// 生成一个声明了一个绑定、并在 <c>xihan_configure</c> 里核对它的插件
    /// </summary>
    /// <remarks>
    /// 清单的 <c>bindings</c> 是这一个绑定；<c>Configure</c> 请求的字节里找得到 <paramref name="expected"/> 才回成功，否则回失败、插件停在 Failed。用来核对宿主下发给插件的绑定（ADR-0268）；导出的其余部分与 <see cref="Invoking"/> 相同
    /// </remarks>
    /// <param name="name">绑定名</param>
    /// <param name="type">清单声明的资源类型</param>
    /// <param name="expected">请求里必须出现的文本（取绑定的主值；不含 JSON 要转义的字符）</param>
    public static WatPlugin ExpectingBinding(string name, string type, string expected)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], null, bindings: new JsonArray(new JsonObject { ["name"] = name, ["type"] = type }), configureExpects: expected);

    /// <summary>
    /// 生成一个照 <see cref="ExpectingBinding"/> 核对绑定、调用即陷阱的插件
    /// </summary>
    /// <remarks>
    /// <c>xihan_invoke</c> 是 <c>unreachable</c>：调用一次即崩溃，宿主按退避重建实例并重走握手、配置、启动（<c>spec/plugin/wasm.md</c> §5），用来核对重建时的配置这一步
    /// </remarks>
    /// <param name="name">绑定名</param>
    /// <param name="type">清单声明的资源类型</param>
    /// <param name="expected">请求里必须出现的文本（取绑定的主值；不含 JSON 要转义的字符）</param>
    public static WatPlugin ExpectingBindingAndTrapping(string name, string type, string expected)
        => Create("invoke", new JsonObject { ["operation"] = "pings.create", ["payload"] = Convert.ToBase64String("{}"u8) }, [], null, customBody: "unreachable", bindings: new JsonArray(new JsonObject { ["name"] = name, ["type"] = type }), configureExpects: expected);

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 留给系统清理临时目录
        }
    }

    /// <summary>
    /// 写清单与模块文本
    /// </summary>
    private static WatPlugin Create(
        string import,
        JsonObject request,
        IReadOnlyList<string> permissions,
        JsonArray? pipeline,
        string? operationPermission = null,
        IReadOnlyList<string>? declaredPermissions = null,
        string pluginId = PluginId,
        string operation = Operation,
        string? operationPolicy = null,
        string customImports = "",
        string? customBody = null,
        int pages = Pages,
        string fields = "",
        IReadOnlyDictionary<string, string>? middlewareBaggage = null,
        JsonArray? bindings = null,
        string? configureExpects = null,
        string? middlewareResponse = null,
        string? middlewareBody = null,
        string activation = "onStartup")
    {
        var contributes = new JsonObject { ["operations"] = new JsonArray(operation) };
        if (pipeline is not null)
        {
            contributes["pipeline"] = pipeline;
        }

        if (declaredPermissions is not null)
        {
            contributes["permissions"] = new JsonArray(declaredPermissions.Select(static p => (JsonNode)p).ToArray());
        }

        var manifestJson = new JsonObject
        {
            ["id"] = pluginId,
            ["package"] = "WatPlugin",
            ["version"] = "1.0.0",
            ["primitives"] = "1",
            ["stability"] = "experimental",
            ["kind"] = "plugin",
            ["isolation"] = "wasm",
            ["contributes"] = contributes,
            ["permissions"] = new JsonArray(permissions.Select(static p => (JsonNode)p).ToArray()),
            ["activation"] = new JsonArray(activation),
            ["entry"] = "plugin.wat",
        };
        if (bindings is not null)
        {
            manifestJson["bindings"] = bindings;
        }

        var manifest = manifestJson.ToJsonString();
        var handshake = new JsonObject
        {
            ["protocolVersion"] = 1,
            ["primitives"] = 1,
            ["manifest"] = manifest,
            ["operations"] = new JsonArray(Declaration(operation, operationPermission, operationPolicy)),
        }.ToJsonString();

        var segments = new StringBuilder();
        var offset = DataStart;
        (int Offset, int Length) Place(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            segments.Append(CultureInfo.InvariantCulture, $"  (data (i32.const {offset}) \"{Escape(bytes)}\")\n");
            var placed = (offset, bytes.Length);
            offset += (bytes.Length + 7) & ~7;
            return placed;
        }

        var handshakeData = Place(handshake);
        var okData = Place("""{"status":{"ok":true}}""");
        var healthData = Place("""{"state":"LIFECYCLE_STATE_READY"}""");
        var requestData = Place(request.ToJsonString());
        var continueJson = new JsonObject { ["action"] = "MIDDLEWARE_ACTION_CONTINUE" };
        if (middlewareBaggage is not null)
        {
            var entries = new JsonObject();
            foreach (var (key, value) in middlewareBaggage)
            {
                entries[key] = value;
            }

            continueJson["baggage"] = entries;
        }

        // 用例给了钩子的应答原文时原样写进数据段，不经 JSON 写出器
        var continueData = Place(middlewareResponse ?? continueJson.ToJsonString());
        var failedData = Place("""{"status":{"ok":false}}""");
        var expectedData = Place(configureExpects ?? string.Empty);
        if (offset >= HeapStart)
        {
            throw new InvalidOperationException("The data segments overflow into the heap.");
        }

        // invoke：宿主的 InvokeResponse 原样作为自己的应答；publish：丢弃宿主的 PublishResponse，回成功；用例给了函数体时用它
        var ok = $"(call $pack (i32.const {okData.Offset}) (i32.const {okData.Length}))";
        var callback = $"(call $callback (i32.const {requestData.Offset}) (i32.const {requestData.Length}))";
        var call = customBody is not null
            ? customBody.Replace("{ok}", ok, StringComparison.Ordinal).Replace("{callback}", callback, StringComparison.Ordinal)
            : import == "invoke" ? callback : $"(drop {callback}) {ok}";
        // 贡献了中间件才导出 xihan_middleware：用例给了函数体时用它，否则总是回 CONTINUE
        var proceed = $"(call $pack (i32.const {continueData.Offset}) (i32.const {continueData.Length}))";
        var middleware = pipeline is null
            ? string.Empty
            : $"(func (export \"xihan_middleware\") (param i32 i32) (result i64) {middlewareBody?.Replace("{continue}", proceed, StringComparison.Ordinal) ?? proceed})";
        // 核对绑定的插件：请求里找得到期望的文本才回成功
        var configure = configureExpects is null
            ? ok
            : $"(if (result i64) (call $contains (local.get 0) (local.get 1) (i32.const {expectedData.Offset}) (i32.const {expectedData.Length})) (then {ok}) (else (call $pack (i32.const {failedData.Offset}) (i32.const {failedData.Length}))))";
        var module = $$"""
            (module
              (import "xihan" "{{import}}" (func $callback (param i32 i32) (result i64)))
              {{customImports}}
              (memory (export "memory") {{pages}})
              {{fields}}
              (global $heap (mut i32) (i32.const {{HeapStart}}))
              (global $forged (mut i32) (i32.const 0))
            {{segments}}
              (func $pack (param $pointer i32) (param $length i32) (result i64)
                (i64.or (i64.shl (i64.extend_i32_u (local.get $pointer)) (i64.const 32)) (i64.extend_i32_u (local.get $length))))
              (func (export "xihan_abi_version") (result i32) (i32.const 1))
              (func (export "xihan_alloc") (param $size i32) (result i32) (local $pointer i32)
                (if (global.get $forged) (then (return (global.get $forged))))
                (if (i32.gt_u (i32.add (global.get $heap) (local.get $size)) (i32.const {{pages * 65536}}))
                  (then (global.set $heap (i32.const {{HeapStart}}))))
                (local.set $pointer (global.get $heap))
                (global.set $heap (i32.add (global.get $heap) (local.get $size)))
                (local.get $pointer))
              (func (export "xihan_free") (param i32 i32))
              (func (export "xihan_handshake") (param i32 i32) (result i64) (call $pack (i32.const {{handshakeData.Offset}}) (i32.const {{handshakeData.Length}})))
              (func $contains (param $hay i32) (param $hayLength i32) (param $needle i32) (param $needleLength i32) (result i32) (local $i i32) (local $j i32)
                (block $absent
                  (loop $next
                    (br_if $absent (i32.gt_u (i32.add (local.get $i) (local.get $needleLength)) (local.get $hayLength)))
                    (local.set $j (i32.const 0))
                    (block $differs
                      (loop $same
                        (if (i32.eq (local.get $j) (local.get $needleLength)) (then (return (i32.const 1))))
                        (br_if $differs (i32.ne
                          (i32.load8_u (i32.add (i32.add (local.get $hay) (local.get $i)) (local.get $j)))
                          (i32.load8_u (i32.add (local.get $needle) (local.get $j)))))
                        (local.set $j (i32.add (local.get $j) (i32.const 1)))
                        (br $same)))
                    (local.set $i (i32.add (local.get $i) (i32.const 1)))
                    (br $next)))
                (i32.const 0))
              (func (export "xihan_configure") (param i32 i32) (result i64) {{configure}})
              (func (export "xihan_start") (param i32 i32) (result i64) (call $pack (i32.const {{okData.Offset}}) (i32.const {{okData.Length}})))
              (func (export "xihan_stop") (param i32 i32) (result i64) (call $pack (i32.const {{okData.Offset}}) (i32.const {{okData.Length}})))
              (func (export "xihan_health") (param i32 i32) (result i64) (call $pack (i32.const {{healthData.Offset}}) (i32.const {{healthData.Length}})))
              (func (export "xihan_invoke") (param i32 i32) (result i64) {{call}})
              {{middleware}}
            )
            """;

        var directory = Path.Combine(Path.GetTempPath(), "xihan-plugin-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "xihan.manifest.json"), manifest);
        File.WriteAllText(Path.Combine(directory, "plugin.wat"), module);
        return new WatPlugin(directory);
    }

    /// <summary>
    /// 握手里的操作声明：可带权限码或策略名
    /// </summary>
    private static JsonObject Declaration(string operation, string? permission, string? policy)
    {
        var declaration = new JsonObject { ["id"] = operation, ["stability"] = "experimental" };
        if (permission is not null)
        {
            declaration["permission"] = permission;
        }

        if (policy is not null)
        {
            declaration["policy"] = policy;
        }

        return declaration;
    }

    /// <summary>
    /// 字节逐个写成 WAT 字符串的 <c>\hh</c> 转义
    /// </summary>
    private static string Escape(byte[] bytes)
    {
        var builder = new StringBuilder(bytes.Length * 3);
        foreach (var value in bytes)
        {
            builder.Append('\\').Append(value.ToString("x2", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }
}
