// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Plugins.Wasm;

/// <summary>
/// Wasm 插件宿主选项（配置节 <c>XiHan:Plugins:Wasm</c>）
/// </summary>
[ApiLevel(Stability.Experimental, "5.0")]
public sealed record WasmPluginOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Plugins:Wasm";

    /// <summary>
    /// 启动时装载的插件目录（每个目录一个插件，含 <c>xihan.manifest.json</c> 与模块文件）
    /// </summary>
    /// <remarks>
    /// 相对路径相对当前目录
    /// </remarks>
    public IReadOnlyList<string> Directories { get; init; } = [];

    /// <summary>
    /// 按清单 ID 授予的 <c>capability:</c> 权限（配置 <c>Grants:&lt;清单 ID&gt;</c>）
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Grants { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>
    /// 按清单 ID 的文件系统映射
    /// </summary>
    /// <remarks>
    /// 客体路径 → 宿主目录（配置 <c>Mounts:&lt;清单 ID&gt;:&lt;客体路径&gt;</c>）；清单的 <c>fs.read:</c> / <c>fs.write:</c> 权限只在映射了才算授予
    /// </remarks>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Mounts { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);

    /// <summary>
    /// 线性内存上限
    /// </summary>
    /// <remarks>
    /// 默认 64 MiB
    /// </remarks>
    public long MemoryLimitBytes
    {
        get => field;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The memory limit must be positive.");
    } = 64L * 1024 * 1024;

    /// <summary>
    /// 每个表的元素数上限
    /// </summary>
    /// <remarks>
    /// 默认 100000。<see cref="MemoryLimitBytes"/> 只管线性内存，<c>table.grow</c> 另由它约束，超过时增长失败（返回 -1），不占宿主内存（ADR-0186）
    /// </remarks>
    public int MaxTableElements
    {
        get => field;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The table element limit must be positive.");
    } = 100_000;

    /// <summary>
    /// Wasm 栈上限
    /// </summary>
    /// <remarks>
    /// 默认 1 MiB
    /// </remarks>
    public int StackLimitBytes
    {
        get => field;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The stack limit must be positive.");
    } = 1024 * 1024;

    /// <summary>
    /// epoch 递增间隔（CPU 截止时间的粒度）
    /// </summary>
    /// <remarks>
    /// 默认 10 毫秒
    /// </remarks>
    public TimeSpan EpochInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The epoch interval must be positive.");
    } = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// 生命周期调用（握手、配置、启动、停止、健康）与没有截止时间的调用的时限
    /// </summary>
    /// <remarks>
    /// 默认 30 秒。排队等实例的时间计入
    /// </remarks>
    public TimeSpan CallTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The call timeout must be positive.");
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 中间件钩子每次调用的时限
    /// </summary>
    /// <remarks>
    /// 默认 100 毫秒。排队等实例的时间计入：排队超过它的钩子不再执行，调用以超时失败，并发高时要调大
    /// </remarks>
    public TimeSpan MiddlewareTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The middleware timeout must be positive.");
    } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// 健康轮询间隔
    /// </summary>
    /// <remarks>
    /// 默认 10 秒
    /// </remarks>
    public TimeSpan HealthInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The health interval must be positive.");
    } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 连续多少次健康探测失败视为实例失效
    /// </summary>
    /// <remarks>
    /// 默认 3
    /// </remarks>
    public int HealthFailures
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The health failure threshold must be at least 1.");
    } = 3;

    /// <summary>
    /// <see cref="RestartWindow"/> 内最多自动重建多少次，之后保持 Failed 直到卸载再加载
    /// </summary>
    /// <remarks>
    /// 默认 5
    /// </remarks>
    public int RestartLimit
    {
        get => field;
        init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The restart limit must not be negative.");
    } = 5;

    /// <summary>
    /// 统计重建次数的时间窗
    /// </summary>
    /// <remarks>
    /// 默认 10 分钟
    /// </remarks>
    public TimeSpan RestartWindow
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The restart window must be positive.");
    } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// 插件工作目录的根（每个插件一个子目录）
    /// </summary>
    /// <remarks>
    /// 为空时取临时目录下按用户分开的 <c>xihan-plugins-wasm-&lt;用户名&gt;</c>，Unix 上它必须是私有目录（权限 0700、不是链接，ADR-0207）
    /// </remarks>
    public string? WorkDirectory { get; init; }

    /// <summary>
    /// 清单 ID 对应的授予
    /// </summary>
    /// <remarks>
    /// 未配置为空授予
    /// </remarks>
    /// <param name="manifestId">插件的清单 ID</param>
    /// <returns>授予的权限；没配置时为空</returns>
    public PluginPermissions GrantsFor(string manifestId)
    {
        ArgumentNullException.ThrowIfNull(manifestId);
        return Grants.TryGetValue(manifestId, out var granted) ? new PluginPermissions(granted) : PluginPermissions.Empty;
    }

    /// <summary>
    /// 清单 ID 对应的文件系统映射
    /// </summary>
    /// <remarks>
    /// 未配置为空
    /// </remarks>
    /// <param name="manifestId">插件的清单 ID</param>
    /// <returns>客体路径到宿主目录的映射；没配置时为空</returns>
    public IReadOnlyDictionary<string, string> MountsFor(string manifestId)
    {
        ArgumentNullException.ThrowIfNull(manifestId);
        return Mounts.TryGetValue(manifestId, out var mounts) ? mounts : new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// 工作目录根的绝对路径
    /// </summary>
    /// <returns>配置的目录；没配置时为临时目录下的缺省根</returns>
    public string ResolveWorkDirectory()
        => WorkDirectory is { } configured ? Path.GetFullPath(configured) : PluginWorkDirectories.DefaultRoot("xihan-plugins-wasm");

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// 时长以秒为单位（<c>CallTimeoutSeconds</c>、<c>HealthIntervalSeconds</c>、<c>RestartWindowSeconds</c>）或毫秒为单位（<c>EpochIntervalMilliseconds</c>、<c>MiddlewareTimeoutMilliseconds</c>）。取值范围与属性一致：时长是正数，<c>MemoryLimitBytes</c>、<c>StackLimitBytes</c>、<c>MaxTableElements</c>、<c>HealthFailures</c> 是正整数，<c>RestartLimit</c> 是非负整数；不合规的值以带配置键的 <see cref="ArgumentException"/> 拒绝
    /// </remarks>
    /// <param name="configuration">宿主配置</param>
    /// <returns>读出的选项；没写的键用缺省值</returns>
    public static WasmPluginOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var options = new WasmPluginOptions
        {
            Directories = section.GetSection("Directories").GetChildren().Select(static c => c.Value).OfType<string>().Where(static d => !string.IsNullOrWhiteSpace(d)).ToList(),
            Grants = section.GetSection("Grants").GetChildren().ToDictionary(
                static g => g.Key,
                static g => (IReadOnlyList<string>)g.GetChildren().Select(static c => c.Value).OfType<string>().ToList(),
                StringComparer.Ordinal),
            Mounts = section.GetSection("Mounts").GetChildren().ToDictionary(
                static m => m.Key,
                static m => (IReadOnlyDictionary<string, string>)m.GetChildren().Where(static c => c.Value is not null).ToDictionary(static c => c.Key, static c => c.Value!, StringComparer.Ordinal),
                StringComparer.Ordinal),
            WorkDirectory = section["WorkDirectory"],
        };

        // 以下各键写了才覆盖缺省值
        if (ConfigurationValues.ReadInt64(section, "MemoryLimitBytes", 1) is { } memory)
        {
            options = options with { MemoryLimitBytes = memory };
        }

        if (ConfigurationValues.ReadInt32(section, "StackLimitBytes", 1) is { } stack)
        {
            options = options with { StackLimitBytes = stack };
        }

        if (ConfigurationValues.ReadInt32(section, "MaxTableElements", 1) is { } table)
        {
            options = options with { MaxTableElements = table };
        }

        // 以毫秒为单位的键由 Positive 读，其余时长以秒为单位
        if (Positive(section, "EpochIntervalMilliseconds") is { } epoch)
        {
            options = options with { EpochInterval = TimeSpan.FromMilliseconds(epoch) };
        }

        if (ConfigurationValues.ReadSeconds(section, "CallTimeoutSeconds") is { } call)
        {
            options = options with { CallTimeout = call };
        }

        if (Positive(section, "MiddlewareTimeoutMilliseconds") is { } middleware)
        {
            options = options with { MiddlewareTimeout = TimeSpan.FromMilliseconds(middleware) };
        }

        if (ConfigurationValues.ReadSeconds(section, "HealthIntervalSeconds") is { } health)
        {
            options = options with { HealthInterval = health };
        }

        if (ConfigurationValues.ReadSeconds(section, "RestartWindowSeconds") is { } window)
        {
            options = options with { RestartWindow = window };
        }

        if (ConfigurationValues.ReadInt32(section, "HealthFailures", 1) is { } failures)
        {
            options = options with { HealthFailures = failures };
        }

        // 可以写 0：失败之后不自动重建
        if (ConfigurationValues.ReadInt32(section, "RestartLimit", 0) is { } limit)
        {
            options = options with { RestartLimit = limit };
        }

        return options;
    }

    /// <summary>
    /// 读取一个正数（毫秒时长）
    /// </summary>
    /// <remarks>
    /// 未配置为空，不是正数则以带配置键的 <see cref="ArgumentException"/> 拒绝，范围与属性的校验一致。秒数的键走 <see cref="ConfigurationValues"/>，它没有毫秒的读法
    /// </remarks>
    /// <param name="section">选项所在的配置节</param>
    /// <param name="name">键名</param>
    /// <returns>读出的正数；没写这个键时为 <see langword="null"/></returns>
    private static double? Positive(IConfiguration section, string name)
    {
        var text = section[name];
        // 没写这个键：由调用方保留缺省值
        if (text is null)
        {
            return null;
        }

        // 写了就必须是有限的正数，不合规的当场拒绝，不悄悄换成缺省值
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0 && double.IsFinite(value)
            ? value
            : throw new ArgumentException($"{ConfigurationSection}:{name} must be a positive number, but was '{text}'.");
    }
}
