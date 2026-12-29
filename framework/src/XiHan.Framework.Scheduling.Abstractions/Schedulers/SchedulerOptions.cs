// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Schedulers;

/// <summary>
/// 引擎选项（配置节 <c>XiHan:Scheduling</c>）
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record SchedulerOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Scheduling";

    /// <summary>
    /// 本进程的默认节点 ID：机器名 + 进程 ID + 随机，进程内固定
    /// </summary>
    private static readonly string _defaultNodeId = Environment.MachineName + ":" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ":" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// 轮询周期
    /// </summary>
    /// <remarks>
    /// 默认 1 秒
    /// </remarks>
    public TimeSpan PollInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The poll interval must be positive.");
    } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 节点 ID
    /// </summary>
    /// <remarks>
    /// 默认机器名 + 进程 ID + 随机。不能为空白，也不能有孤立的代理项（ADR-0348）：节点行、运行记录、抢占的触发器与租约行里记的都是它，经数据库参数宽松编码之后存下的是另一段文本，抢到的触发器读回来不属于本节点，只差在孤立代理项上的两个节点也分不开
    /// </remarks>
    public string NodeId
    {
        get => field;
        init => field = string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("The node ID must not be empty.", nameof(value))
            : !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException("The node ID must not contain lone surrogates.", nameof(value));
    } = _defaultNodeId;

    /// <summary>
    /// 本节点同时运行的上限
    /// </summary>
    /// <remarks>
    /// 默认 32
    /// </remarks>
    public int MaxConcurrentRuns
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum concurrent runs must be at least 1.");
    } = 32;

    /// <summary>
    /// 一个周期最多抢占的触发器数
    /// </summary>
    /// <remarks>
    /// 默认 16
    /// </remarks>
    public int AcquireBatchSize
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The acquire batch size must be at least 1.");
    } = 16;

    /// <summary>
    /// misfire 阈值
    /// </summary>
    /// <remarks>
    /// 到期时刻落后当前时刻超过它才算 misfire；默认 60 秒
    /// </remarks>
    public TimeSpan MisfireThreshold
    {
        get => field;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The misfire threshold must not be negative.");
    } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 领导租约的资源名
    /// </summary>
    /// <remarks>
    /// 默认 <c>scheduling.jobs</c>
    /// </remarks>
    public JobName LeaseResource { get; init; } = new("scheduling.jobs");

    /// <summary>
    /// 领导租约的存活时间
    /// </summary>
    /// <remarks>
    /// 默认 30 秒
    /// </remarks>
    public TimeSpan LeaseTimeToLive
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The lease time to live must be positive.");
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 节点失联判定
    /// </summary>
    /// <remarks>
    /// 心跳超过它即失联；默认 90 秒
    /// </remarks>
    public TimeSpan NodeTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The node timeout must be positive.");
    } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// 领导者维护（失联恢复、历史清理）的周期
    /// </summary>
    /// <remarks>
    /// 默认 60 秒
    /// </remarks>
    public TimeSpan HousekeepingInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The housekeeping interval must be positive.");
    } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 运行历史保留期
    /// </summary>
    /// <remarks>
    /// 默认 7 天，零为不删
    /// </remarks>
    public TimeSpan HistoryRetention
    {
        get => field;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The history retention must not be negative.");
    } = TimeSpan.FromDays(7);

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// 值不合法抛出 <see cref="ArgumentException"/>，不按缺省处理；<c>NodeId</c> 与 <c>LeaseResource</c> 空白视为未配置，<c>NodeId</c> 有孤立的代理项经属性抛出
    /// </remarks>
    /// <param name="configuration">应用配置</param>
    /// <returns>引擎选项；没有配置的键保留默认值</returns>
    public static SchedulerOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // 这里的秒数只核对非负、整数只核对是整数，与改用统一读取之前相同：各键自己的下界（是否允许 0、至少为 1）由属性核对
        var section = configuration.GetSection(ConfigurationSection);
        var options = new SchedulerOptions();
        // 逐个键读取：配置了才覆盖默认值
        if (ConfigurationValues.ReadSeconds(section, "PollIntervalSeconds") is { } poll)
        {
            options = options with { PollInterval = poll };
        }

        // 空白视为没配置，保留默认的节点 ID
        if (configuration[$"{ConfigurationSection}:NodeId"] is { } node && !string.IsNullOrWhiteSpace(node))
        {
            options = options with { NodeId = node };
        }

        // 本节点同时进行的运行数上限，至少 1
        if (ConfigurationValues.ReadInt32(section, "MaxConcurrentRuns", 1) is { } runs)
        {
            options = options with { MaxConcurrentRuns = runs };
        }

        // 每个周期最多抢占几条触发器，至少 1
        if (ConfigurationValues.ReadInt32(section, "AcquireBatchSize", 1) is { } batch)
        {
            options = options with { AcquireBatchSize = batch };
        }

        // 阈值可以为 0：只要晚于计划时刻就算错过
        if (ConfigurationValues.ReadSeconds(section, "MisfireThresholdSeconds", allowZero: true) is { } misfire)
        {
            options = options with { MisfireThreshold = misfire };
        }

        // 空白视为没配置；写了就要合作业名文法，不合的在这里抛出
        if (configuration[$"{ConfigurationSection}:LeaseResource"] is { } resource && !string.IsNullOrWhiteSpace(resource))
        {
            options = options with { LeaseResource = new JobName(resource) };
        }

        // 领导租约的存活时间
        if (ConfigurationValues.ReadSeconds(section, "LeaseTimeToLiveSeconds") is { } ttl)
        {
            options = options with { LeaseTimeToLive = ttl };
        }

        // 多久没有心跳就视为失联
        if (ConfigurationValues.ReadSeconds(section, "NodeTimeoutSeconds") is { } timeout)
        {
            options = options with { NodeTimeout = timeout };
        }

        if (ConfigurationValues.ReadSeconds(section, "HousekeepingIntervalSeconds") is { } housekeeping)
        {
            options = options with { HousekeepingInterval = housekeeping };
        }

        // 保留天数可以带小数，0 表示不清理；写错就抛出，不退回默认值
        if (configuration[$"{ConfigurationSection}:HistoryRetentionDays"] is { } days)
        {
            options = double.TryParse(days, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
                ? options with { HistoryRetention = TimeSpan.FromDays(parsed) }
                : throw new ArgumentException($"{ConfigurationSection}:HistoryRetentionDays must be a non-negative number, but was '{days}'.");
        }

        return options;
    }
}
