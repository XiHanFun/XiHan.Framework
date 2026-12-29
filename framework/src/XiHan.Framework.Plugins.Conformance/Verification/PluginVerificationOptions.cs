// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 核对一个进程外插件的输入
/// </summary>
/// <remarks>
/// 一致性套件由派生类的成员填写，<c>xihan plugin verify</c> 由命令行选项填写（ADR-0403）
/// </remarks>
internal sealed record PluginVerificationOptions
{
    /// <summary>
    /// 每一步缺省的时限
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 插件目录：含 <c>xihan.manifest.json</c> 与清单 <c>entry</c> 指向的可执行文件
    /// </summary>
    public required string PluginDirectory { get; init; }

    /// <summary>
    /// 读握手行与每次协议调用的时限
    /// </summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>
    /// <c>Configure</c> 下发的配置节 JSON
    /// </summary>
    public string ConfigurationJson { get; init; } = "{}";

    /// <summary>
    /// 操作 ID 到示例请求 JSON 的映射
    /// </summary>
    /// <remarks>
    /// 没有示例的操作以 <c>{}</c> 调用
    /// </remarks>
    public IReadOnlyDictionary<string, string> SampleRequests { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 不调用的操作 ID
    /// </summary>
    /// <remarks>
    /// 故意崩溃或需要宿主回调的操作
    /// </remarks>
    public IReadOnlySet<string> ExcludedOperations { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// 回显交给处理器的信封的操作 ID
    /// </summary>
    /// <remarks>
    /// 用例 <c>event-envelope</c> 用它（<c>invocation.md</c> §7）；为 <see langword="null"/> 时那个用例不适用
    /// </remarks>
    public string? EnvelopeOperation { get; init; }

    /// <summary>
    /// 插件是否校验宿主调用带的会话令牌
    /// </summary>
    /// <remarks>
    /// 为假时用例 <c>session</c> 不适用；规范要求校验，只在插件 SDK 还没有发布校验令牌的版本时关掉
    /// </remarks>
    public bool VerifiesSessionToken { get; init; } = true;

    /// <summary>
    /// 接收插件 stderr 与握手行之后 stdout 的日志
    /// </summary>
    public ILogger Logger { get; init; } = NullLogger.Instance;
}
