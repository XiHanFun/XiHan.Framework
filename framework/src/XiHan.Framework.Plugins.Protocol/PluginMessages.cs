// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Plugins.Protocol;

/// <summary>
/// 插件协议各载体共用的消息键
/// </summary>
/// <remarks>
/// 文案在 <c>Localization/&lt;区域&gt;.json</c>（RFC-0010）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class PluginMessages
{
    /// <summary>
    /// 消息目录名
    /// </summary>
    public const string CatalogName = "plugins.protocol";

    /// <summary>
    /// 插件目录里的清单不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>directory</c>、<c>reason</c>
    /// </remarks>
    public const string ManifestInvalid = "plugins.process.manifest_invalid";

    /// <summary>
    /// 清单描述的不是进程外插件
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>kind</c>、<c>isolation</c>
    /// </remarks>
    public const string NotOutOfProcess = "plugins.process.not_out_of_process";

    /// <summary>
    /// 清单没有声明入口可执行文件
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string EntryRequired = "plugins.process.entry_required";

    /// <summary>
    /// 进程外插件的清单写了 <c>contributes.pipeline</c>
    /// </summary>
    /// <remarks>
    /// 只有 Wasm 插件能贡献中间件（RFC-0017「范围」）。参数：<c>id</c>、<c>middleware</c>（声明的中间件名，逗号分隔）
    /// </remarks>
    public const string PipelineUnsupported = "plugins.process.pipeline_unsupported";

    /// <summary>
    /// 入口可执行文件不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>path</c>
    /// </remarks>
    public const string ExecutableMissing = "plugins.process.executable_missing";

    /// <summary>
    /// 插件声明的权限未被授予
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>permissions</c>
    /// </remarks>
    public const string PermissionsNotGranted = "plugins.process.permissions_not_granted";

    /// <summary>
    /// 插件已加载
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string AlreadyLoaded = "plugins.process.already_loaded";

    /// <summary>
    /// 插件未加载
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string NotLoaded = "plugins.process.not_loaded";

    /// <summary>
    /// 握手行不合法或协议版本没有交集
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>reason</c>
    /// </remarks>
    public const string HandshakeInvalid = "plugins.handshake.invalid";

    /// <summary>
    /// 握手响应与清单不一致
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>reason</c>
    /// </remarks>
    public const string HandshakeMismatch = "plugins.handshake.mismatch";

    /// <summary>
    /// 某阶段超时
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>phase</c>
    /// </remarks>
    public const string ProcessTimeout = "plugins.process.timeout";

    /// <summary>
    /// 插件进程不可用
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>state</c>
    /// </remarks>
    public const string ProcessUnavailable = "plugins.process.unavailable";

    /// <summary>
    /// 插件进程异常退出
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>exitCode</c>
    /// </remarks>
    public const string ProcessCrashed = "plugins.process.crashed";

    /// <summary>
    /// 某阶段失败
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>phase</c>、<c>reason</c>
    /// </remarks>
    public const string ProcessFailed = "plugins.process.failed";

    /// <summary>
    /// 插件回调需要的权限未在清单声明或未被授予
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>permission</c>
    /// </remarks>
    public const string CallbackDenied = "plugins.callback.denied";

    /// <summary>
    /// 插件回调或发布带的租户不是宿主交给插件处理的调用的租户
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>tenant</c>（ADR-0195）
    /// </remarks>
    public const string CallbackTenantDenied = "plugins.callback.tenant_denied";

    /// <summary>
    /// 插件回调的会话令牌无效
    /// </summary>
    public const string SessionInvalid = "plugins.callback.session_invalid";

    /// <summary>
    /// 宿主没有消息发布器，无法代插件发布
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string MessagingUnavailable = "plugins.callback.messaging_unavailable";

    /// <summary>
    /// 投递找不到（主题，方式，类型）匹配的订阅
    /// </summary>
    /// <remarks>
    /// 插件一侧报给宿主，错误码 <c>KERNEL_NOTFOUND_001</c>（<c>invocation.md</c> §4、§8，ADR-0237）。参数：<c>id</c>、<c>topic</c>、<c>type</c>、<c>mode</c>（空写 <c>competing</c>）
    /// </remarks>
    public const string EventUnsubscribed = "plugins.event.unsubscribed";

    /// <summary>
    /// 插件回调连不上宿主或没有可用的回调端点
    /// </summary>
    /// <remarks>
    /// 插件一侧的回调失败，错误码 <see cref="PluginErrors.Unavailable"/>（<c>handshake.md</c> §4、<c>invocation.md</c> §5、§8，ADR-0237）；宿主要有它的目录才翻译得出插件转来的错误。参数：<c>id</c>、<c>reason</c>
    /// </remarks>
    public const string HostUnavailable = "plugins.host.unavailable";

    /// <summary>
    /// Wasm 模块不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>reason</c>
    /// </remarks>
    public const string ModuleInvalid = "plugins.module.invalid";

    /// <summary>
    /// 清单描述的不是 Wasm 插件
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>kind</c>、<c>isolation</c>
    /// </remarks>
    public const string NotWasm = "plugins.module.not_wasm";

    /// <summary>
    /// Wasm 实例陷阱
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>trap</c>
    /// </remarks>
    public const string ModuleTrapped = "plugins.module.trapped";

    /// <summary>
    /// 沙箱资源不足
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>reason</c>
    /// </remarks>
    public const string SandboxExhausted = "plugins.sandbox.exhausted";

    /// <summary>
    /// 延迟装载的目录
    /// </summary>
    /// <remarks>
    /// 首次访问时读嵌入的语言文件，之后复用同一实例
    /// </remarks>
    private static readonly Lazy<MessageCatalog> _catalog = new(static () => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(PluginMessages)));

    /// <summary>
    /// 本包的消息目录
    /// </summary>
    public static MessageCatalog Catalog => _catalog.Value;
}
