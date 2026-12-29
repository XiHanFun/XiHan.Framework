// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions;

/// <summary>
/// 引擎选项（配置节 <c>XiHan:Workflow</c>）
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WorkflowOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Workflow";

    /// <summary>
    /// 一个波次最多执行的节点数
    /// </summary>
    /// <remarks>
    /// 超过即实例故障（防死循环）。默认 1000
    /// </remarks>
    public int MaxNodeExecutionsPerBurst
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The burst limit must be at least 1.");
    } = 1000;

    /// <summary>
    /// 子流程最大深度
    /// </summary>
    /// <remarks>
    /// 默认 16
    /// </remarks>
    public int MaxSubWorkflowDepth
    {
        get => field;
        init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The depth must not be negative.");
    } = 16;

    /// <summary>
    /// 等实例锁的上限
    /// </summary>
    /// <remarks>
    /// 默认 10 秒
    /// </remarks>
    public TimeSpan LockTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The lock timeout must be positive.");
    } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 到期书签因实例不在运行中而不能恢复时，把到期时间后推多久
    /// </summary>
    /// <remarks>
    /// 默认 5 分钟
    /// </remarks>
    public TimeSpan NotResumableBackoff
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The backoff must be positive.");
    } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 表达式缓存上限
    /// </summary>
    /// <remarks>
    /// 默认 10000
    /// </remarks>
    public int ExpressionCacheSize
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The cache size must be at least 1.");
    } = 10_000;

    /// <summary>
    /// 已结束实例的保留期
    /// </summary>
    /// <remarks>
    /// 零为不自动清理（默认）
    /// </remarks>
    public TimeSpan Retention
    {
        get => field;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The retention must not be negative.");
    }

    /// <summary>
    /// 轮询器维护（按保留期清理）的周期
    /// </summary>
    /// <remarks>
    /// 默认 1 小时
    /// </remarks>
    public TimeSpan HousekeepingInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The housekeeping interval must be positive.");
    } = TimeSpan.FromHours(1);

    /// <summary>
    /// <c>Http</c> 活动的默认超时
    /// </summary>
    /// <remarks>
    /// 默认 30 秒
    /// </remarks>
    public TimeSpan HttpTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The HTTP timeout must be positive.");
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 流程定义里 <c>Http</c> 活动的 <c>TimeoutSeconds</c> 的上限
    /// </summary>
    /// <remarks>
    /// 默认 5 分钟。流程定义由租户用户编辑：活动等响应期间占着事务、实例锁与数据库连接，时限不能由定义随意放大。定义校验与活动执行两处都核对，超过即属性错误（ADR-0181）。只限定义里写的值：<see cref="HttpTimeout"/> 是宿主自己的配置，不受它限制
    /// </remarks>
    public TimeSpan MaxHttpTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The HTTP timeout limit must be positive.");
    } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// <c>ForEach</c> 一次最多处理的项数
    /// </summary>
    /// <remarks>
    /// 默认 1000，顺序与并行模式都算。每项是一个子实例，项数由定义里的表达式给出：超过即节点故障，一个子实例也不启动（ADR-0182）
    /// </remarks>
    public int MaxForEachItems
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The item limit must be at least 1.");
    } = 1000;

    /// <summary>
    /// 一个实例的变量序列化后的字节数上限
    /// </summary>
    /// <remarks>
    /// 默认 8 MiB，按存储的写法计数。启动、改变量与跳转时超过是校验错误；节点的输出、输出映射与 <c>ForEach</c> 的结果超过时节点故障，变量保持写入之前的样子（ADR-0182）
    /// </remarks>
    public int MaxVariablesBytes
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The variable size limit must be at least 1 byte.");
    } = 8 * 1024 * 1024;

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// <c>MaxNodeExecutionsPerBurst</c>、<c>MaxSubWorkflowDepth</c>、<c>LockTimeoutSeconds</c>、<c>NotResumableBackoffSeconds</c>、<c>ExpressionCacheSize</c>、<c>RetentionDays</c>、<c>HousekeepingIntervalSeconds</c>、<c>HttpTimeoutSeconds</c>、<c>MaxHttpTimeoutSeconds</c>、<c>MaxForEachItems</c>、<c>MaxVariablesBytes</c>。值不合法抛出 <see cref="ArgumentException"/>（消息带配置键与原值），不按缺省处理
    /// </remarks>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Workflow</c> 节读取</param>
    /// <returns>工作流选项；没有配置的键取默认值</returns>
    public static WorkflowOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var options = new WorkflowOptions();
        // 逐键读取：没写的键保留默认值，写了但不合法的当场抛出
        if (ConfigurationValues.ReadInt32(section, "MaxNodeExecutionsPerBurst", 1) is { } burst)
        {
            options = options with { MaxNodeExecutionsPerBurst = burst };
        }

        if (ConfigurationValues.ReadInt32(section, "MaxSubWorkflowDepth", 0) is { } depth)
        {
            options = options with { MaxSubWorkflowDepth = depth };
        }

        // 以 Seconds 结尾的键都是秒数，可以带小数，必须大于零
        if (ConfigurationValues.ReadSeconds(section, "LockTimeoutSeconds") is { } lockTimeout)
        {
            options = options with { LockTimeout = lockTimeout };
        }

        if (ConfigurationValues.ReadSeconds(section, "NotResumableBackoffSeconds") is { } backoff)
        {
            options = options with { NotResumableBackoff = backoff };
        }

        if (ConfigurationValues.ReadInt32(section, "ExpressionCacheSize", 1) is { } cache)
        {
            options = options with { ExpressionCacheSize = cache };
        }

        // 保留期以天计，可以为零：零表示不自动清理
        if (Days(configuration, "RetentionDays") is { } retention)
        {
            options = options with { Retention = retention };
        }

        if (ConfigurationValues.ReadSeconds(section, "HousekeepingIntervalSeconds") is { } housekeeping)
        {
            options = options with { HousekeepingInterval = housekeeping };
        }

        if (ConfigurationValues.ReadSeconds(section, "HttpTimeoutSeconds") is { } http)
        {
            options = options with { HttpTimeout = http };
        }

        if (ConfigurationValues.ReadSeconds(section, "MaxHttpTimeoutSeconds") is { } maxHttp)
        {
            options = options with { MaxHttpTimeout = maxHttp };
        }

        // 下面两个是防止单个实例膨胀的上限，至少为 1
        if (ConfigurationValues.ReadInt32(section, "MaxForEachItems", 1) is { } items)
        {
            options = options with { MaxForEachItems = items };
        }

        if (ConfigurationValues.ReadInt32(section, "MaxVariablesBytes", 1) is { } variables)
        {
            options = options with { MaxVariablesBytes = variables };
        }

        return options;
    }

    /// <summary>
    /// 读取以天计的非负时长键
    /// </summary>
    /// <remarks>
    /// 缺省返回 <see langword="null"/>，不是有限的数抛出 <see cref="ArgumentException"/>，负数或超出 <see cref="TimeSpan"/> 的范围抛出 <see cref="ArgumentOutOfRangeException"/>，消息都带配置键与原值
    /// </remarks>
    /// <param name="configuration">应用配置，从根开始</param>
    /// <param name="key">配置节内的键</param>
    /// <returns>时长；键不存在为 <see langword="null"/></returns>
    private static TimeSpan? Days(IConfiguration configuration, string key)
    {
        var raw = configuration[$"{ConfigurationSection}:{key}"];
        // 没有配置这个键：由调用方保留默认值
        if (raw is null)
        {
            return null;
        }

        // 写了但不是数字
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var days) || !double.IsFinite(days))
        {
            throw new ArgumentException($"{ConfigurationSection}:{key} must be a number of days, but was '{raw}'.");
        }

        // 天数大到 TimeSpan 装不下：换算会溢出，那时的消息里没有配置键
        if (days >= TimeSpan.MaxValue.TotalDays)
        {
            throw new ArgumentOutOfRangeException($"{ConfigurationSection}:{key}", raw, $"{ConfigurationSection}:{key} must be less than {TimeSpan.MaxValue.Days} days.");
        }

        return days >= 0 ? TimeSpan.FromDays(days) : throw new ArgumentOutOfRangeException($"{ConfigurationSection}:{key}", raw, $"{ConfigurationSection}:{key} must not be negative.");
    }
}
