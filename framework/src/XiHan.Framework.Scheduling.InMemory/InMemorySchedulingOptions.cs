// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.InMemory;

/// <summary>
/// 内存存储的选项（配置节 <c>XiHan:Scheduling:InMemory</c>）
/// </summary>
/// <remarks>
/// 引擎选项在 <c>XiHan:Scheduling</c>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record InMemorySchedulingOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Scheduling:InMemory";

    /// <summary>
    /// 运行历史上限
    /// </summary>
    /// <remarks>
    /// 超出时丢弃最旧的已结束记录。默认 1000
    /// </remarks>
    public int MaxRuns
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum number of runs must be at least 1.");
    } = 1000;

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Scheduling:InMemory</c> 节读取</param>
    /// <returns>读出的选项；没配置的项保持默认值</returns>
    public static InMemorySchedulingOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new InMemorySchedulingOptions();
        // 配了才覆盖默认值；值不合法时读取方法直接抛配置错误
        if (ConfigurationValues.ReadInt32(configuration.GetSection(ConfigurationSection), "MaxRuns", 1) is { } max)
        {
            options = options with { MaxRuns = max };
        }

        return options;
    }
}
