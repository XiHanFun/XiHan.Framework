// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Database;

/// <summary>
/// 数据库调度 Provider 自己的选项（配置节 <c>XiHan:Scheduling:Database</c>）
/// </summary>
/// <remarks>
/// 引擎与选举的选项仍在 <c>XiHan:Scheduling</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record DatabaseSchedulingOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Scheduling:Database";

    /// <summary>
    /// 健康项 <c>scheduling.database.leader</c> 的重探间隔（也是单次探测的超时）
    /// </summary>
    /// <remarks>
    /// 默认 15 秒
    /// </remarks>
    public TimeSpan HealthProbeInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The health probe interval must be positive.");
    } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 从配置读取：<c>HealthProbeIntervalSeconds</c>
    /// </summary>
    /// <param name="configuration">应用配置</param>
    /// <returns>选项；没有配置的键保留默认值</returns>
    public static DatabaseSchedulingOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new DatabaseSchedulingOptions();
        // 配置了才覆盖默认值
        if (ConfigurationValues.ReadSeconds(configuration.GetSection(ConfigurationSection), "HealthProbeIntervalSeconds") is { } probe)
        {
            options = options with { HealthProbeInterval = probe };
        }

        return options;
    }
}
