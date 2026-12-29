// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 延迟投递经过代理时的档位
/// </summary>
/// <remarks>
/// RabbitMQ 的 TTL 队列与 Kafka 的延迟主题按档位分段（RFC-0009「延迟投递」第 6 条，ADR-0366）：剩余延迟不大于 0 时投递，否则进不超过剩余延迟的最大档位，不到最小档位时进最小档位，到期按新的剩余延迟再分档。档位是整秒，1 秒到 1 天，1 到 32 个，各不相同
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class MessageDelayTiers
{
    /// <summary>
    /// 一个档位的下限
    /// </summary>
    public static readonly TimeSpan MinTier = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 一个档位的上限
    /// </summary>
    public static readonly TimeSpan MaxTier = TimeSpan.FromDays(1);

    /// <summary>
    /// 档位个数的上限
    /// </summary>
    public const int MaxCount = 32;

    /// <summary>
    /// 缺省档位（升序）
    /// </summary>
    /// <remarks>
    /// 1、5、10、30 秒，1、5、10、30 分钟，1、2、6、12 小时，1 天
    /// </remarks>
    public static IReadOnlyList<TimeSpan> Default { get; } =
    [
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromDays(1),
    ];

    /// <summary>
    /// 按剩余延迟选档
    /// </summary>
    /// <remarks>
    /// <paramref name="tiers"/> 升序（经 <see cref="Normalize"/> 得到）。剩余延迟不大于 0 返回 <see langword="null"/>，表示直接投递
    /// </remarks>
    /// <param name="tiers">升序的档位，至少一个</param>
    /// <param name="remaining">离最早投递时刻还有多久</param>
    /// <returns>要进的档位；已经到期为 <see langword="null"/></returns>
    public static TimeSpan? Select(IReadOnlyList<TimeSpan> tiers, TimeSpan remaining)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        if (tiers.Count == 0)
        {
            throw new ArgumentException("At least one delay tier is required.", nameof(tiers));
        }

        // 已经到期：不再进档位，直接投递
        if (remaining <= TimeSpan.Zero)
        {
            return null;
        }

        // 不超过剩余延迟的最大档位：档位里的停留不会越过到期时刻；剩余不到最小档位时只能进最小档位，晚到不提前
        var selected = tiers[0];
        foreach (var tier in tiers)
        {
            // 升序遍历、满足就覆盖，留下的是满足条件里最大的一档
            if (tier <= remaining)
            {
                selected = tier;
            }
        }

        return selected;
    }

    /// <summary>
    /// 核对一组档位并排成升序
    /// </summary>
    /// <remarks>
    /// 不是整秒、越界、重复或个数不在 1 到 <see cref="MaxCount"/> 之间抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="tiers">一组档位，不要求有序</param>
    /// <returns>升序的只读档位</returns>
    public static IReadOnlyList<TimeSpan> Normalize(IReadOnlyList<TimeSpan> tiers)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        if (tiers.Count is 0 or > MaxCount)
        {
            throw new ArgumentException($"Between 1 and {MaxCount} delay tiers are required; got {tiers.Count}.", nameof(tiers));
        }

        var sorted = new List<TimeSpan>(tiers.Count);
        // 逐个核对：在 1 秒到 1 天之间、是整秒、没有重复
        foreach (var tier in tiers)
        {
            if (tier < MinTier || tier > MaxTier || tier.Ticks % TimeSpan.TicksPerSecond != 0)
            {
                throw new ArgumentException($"Delay tier '{tier}' must be a whole number of seconds between 1 second and 1 day.", nameof(tiers));
            }

            if (sorted.Contains(tier))
            {
                throw new ArgumentException($"Delay tier '{tier}' appears more than once.", nameof(tiers));
            }

            sorted.Add(tier);
        }

        sorted.Sort();
        return sorted.AsReadOnly();
    }

    /// <summary>
    /// 按配置里的各项文本读出档位（升序）
    /// </summary>
    /// <remarks>
    /// 每项只收十进制数字，表示整秒；不合法返回 <see langword="false"/>（规则同 <see cref="Normalize"/>，向量 <c>delay-tiers.json</c>）
    /// </remarks>
    /// <param name="values">配置里的各项文本</param>
    /// <param name="tiers">读出的升序档位；不合法时为空列表</param>
    /// <returns>全部合法为真</returns>
    public static bool TryParse(IReadOnlyList<string> values, out IReadOnlyList<TimeSpan> tiers)
    {
        ArgumentNullException.ThrowIfNull(values);
        tiers = [];
        // 一个档位也没有，或超过个数上限
        if (values.Count is 0 or > MaxCount)
        {
            return false;
        }

        var parsed = new List<TimeSpan>(values.Count);
        foreach (var value in values)
        {
            // 只收数字：不收符号、空白、小数点与千分位，配置里写成别的样子就是写错了
            if (string.IsNullOrEmpty(value) || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            {
                return false;
            }

            var tier = TimeSpan.FromSeconds(seconds);
            // 越界或重复：与代码里给出的档位同一套规则
            if (tier < MinTier || tier > MaxTier || parsed.Contains(tier))
            {
                return false;
            }

            parsed.Add(tier);
        }

        parsed.Sort();
        tiers = parsed.AsReadOnly();
        return true;
    }

    /// <summary>
    /// 从配置节读档位
    /// </summary>
    /// <remarks>
    /// <paramref name="key"/> 是数组（<c>DelayTiersSeconds:0</c>、<c>DelayTiersSeconds:1</c>……），没有这个键返回 <see langword="null"/>；不合法抛出 <see cref="ArgumentException"/>，消息带配置键
    /// </remarks>
    /// <param name="section">档位所在的配置节</param>
    /// <param name="key">相对 <paramref name="section"/> 的键</param>
    /// <returns>升序的档位；没有这个键为 <see langword="null"/></returns>
    public static IReadOnlyList<TimeSpan>? FromConfiguration(IConfiguration section, string key)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentException.ThrowIfNullOrEmpty(key);
        var children = section.GetSection(key).GetChildren().ToList();
        // 没有配置这个键：由调用方决定用什么档位
        if (children.Count == 0)
        {
            return null;
        }

        // 有子节却没有值（写成了对象）同样不合法：按空串交给核对
        var values = children.Select(static child => child.Value ?? string.Empty).ToList();
        return TryParse(values, out var tiers)
            ? tiers
            : throw new ArgumentException($"Configuration '{section.GetSection(key).Path}' must list 1 to {MaxCount} distinct whole numbers of seconds between 1 and 86400.", nameof(section));
    }
}
