// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Messaging.Abstractions.Tests;

/// <summary>
/// 回放 <c>delay-tiers.json</c>：延迟投递的档位
/// </summary>
/// <remarks>
/// <c>messaging/delay-tiers.json</c>（RFC-0009「延迟投递」第 6 条，ADR-0366）。缺省档位与上下限经 <see cref="MessageDelayTiers"/> 核对；档位配置经 <see cref="MessageDelayTiers.TryParse"/> 与从配置节读取各走一遍；选档经 <see cref="MessageDelayTiers.Select"/>
/// </remarks>
public sealed class DelayTierVectorTests
{
    /// <summary>
    /// 向量文件的内容
    /// </summary>
    private static readonly TierVectors _vectors = SpecVectors.Read<TierVectors>("messaging", "delay-tiers.json");

    [Fact]
    public void Defaults_AndLimits_AreTheOnesInTheVectors()
    {
        Assert.Equal(Seconds(_vectors.DefaultSeconds), MessageDelayTiers.Default);
        Assert.Equal(TimeSpan.FromSeconds(_vectors.MinSeconds), MessageDelayTiers.MinTier);
        Assert.Equal(TimeSpan.FromSeconds(_vectors.MaxSeconds), MessageDelayTiers.MaxTier);
        Assert.Equal(MessageDelayTiers.MaxCount, _vectors.MaxCount);
        Assert.Equal(MessageDelayTiers.Default, MessageDelayTiers.Normalize(MessageDelayTiers.Default));
    }

    [Fact]
    public void ValidConfigurations_ReadTheTiersInAscendingOrder()
    {
        Assert.NotEmpty(_vectors.Configurations.Valid);
        foreach (var vector in _vectors.Configurations.Valid)
        {
            Assert.True(MessageDelayTiers.TryParse(vector.Values, out var parsed), vector.Name);
            Assert.Equal(Seconds(vector.TiersSeconds!), parsed);
            Assert.Equal(Seconds(vector.TiersSeconds!), MessageDelayTiers.FromConfiguration(Section(vector.Values), "DelayTiersSeconds"));
        }
    }

    [Fact]
    public void InvalidConfigurations_AreRejected()
    {
        Assert.NotEmpty(_vectors.Configurations.Invalid);
        foreach (var vector in _vectors.Configurations.Invalid)
        {
            Assert.False(MessageDelayTiers.TryParse(vector.Values, out _), vector.Name);
            var exception = Assert.Throws<ArgumentException>(() => MessageDelayTiers.FromConfiguration(Section(vector.Values), "DelayTiersSeconds"));
            Assert.Contains("DelayTiersSeconds", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Select_PicksTheTierOfEveryCase()
    {
        Assert.NotEmpty(_vectors.Selections);
        var failures = new List<string>();
        foreach (var vector in _vectors.Selections)
        {
            var tiers = vector.TiersSeconds is null ? MessageDelayTiers.Default : MessageDelayTiers.Normalize(Seconds(vector.TiersSeconds));
            var tier = MessageDelayTiers.Select(tiers, TimeSpan.FromMilliseconds(vector.RemainingMs));
            var expected = vector.TierMs is { } ms ? TimeSpan.FromMilliseconds(ms) : (TimeSpan?)null;
            if (tier != expected)
            {
                failures.Add($"{vector.Name}: {tier?.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "deliver"}, the vector has {vector.TierMs?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "deliver"}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void MissingConfiguration_MeansTheDefaults_AndNormalizeRejectsWhatTheVectorsReject()
    {
        Assert.Null(MessageDelayTiers.FromConfiguration(new ConfigurationBuilder().Build(), "DelayTiersSeconds"));
        Assert.Throws<ArgumentException>(static () => MessageDelayTiers.Normalize([]));
        Assert.Throws<ArgumentException>(static () => MessageDelayTiers.Normalize([TimeSpan.FromMilliseconds(1500)]));
        Assert.Throws<ArgumentException>(static () => MessageDelayTiers.Normalize([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)]));
        Assert.Throws<ArgumentException>(static () => MessageDelayTiers.Normalize([TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1)]));
        Assert.Throws<ArgumentException>(static () => MessageDelayTiers.Select([], TimeSpan.FromSeconds(1)));
    }

    /// <summary>
    /// 整秒数换成时长
    /// </summary>
    private static TimeSpan[] Seconds(IEnumerable<long> seconds) => [.. seconds.Select(TimeSpan.FromSeconds)];

    /// <summary>
    /// 把各项文本写成数组配置 <c>DelayTiersSeconds:0</c>、<c>DelayTiersSeconds:1</c>……
    /// </summary>
    private static IConfiguration Section(IReadOnlyList<string> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values.Select(static (value, index) => new KeyValuePair<string, string?>($"DelayTiersSeconds:{index}", value))).Build();

    /// <summary>
    /// 向量文件的对象模型
    /// </summary>
    /// <param name="DefaultSeconds">缺省档位（整秒，升序）</param>
    /// <param name="MinSeconds">一个档位的下限（秒）</param>
    /// <param name="MaxSeconds">一个档位的上限（秒）</param>
    /// <param name="MaxCount">档位个数的上限</param>
    /// <param name="Configurations">档位配置的样例</param>
    /// <param name="Selections">选档的用例</param>
    private sealed record TierVectors(long[] DefaultSeconds, long MinSeconds, long MaxSeconds, int MaxCount, TierConfigurations Configurations, TierSelection[] Selections);

    /// <summary>
    /// 档位配置的合法与不合法样例
    /// </summary>
    /// <param name="Valid">合法的样例</param>
    /// <param name="Invalid">不合法的样例</param>
    private sealed record TierConfigurations(TierConfiguration[] Valid, TierConfiguration[] Invalid);

    /// <summary>
    /// 一份档位配置
    /// </summary>
    /// <param name="Name">名字</param>
    /// <param name="Values">配置里的各项文本</param>
    /// <param name="TiersSeconds">读出的档位（升序，只在合法的样例里）</param>
    private sealed record TierConfiguration(string Name, string[] Values, long[]? TiersSeconds);

    /// <summary>
    /// 一次选档
    /// </summary>
    /// <param name="Name">名字</param>
    /// <param name="TiersSeconds">档位；为空用缺省档位</param>
    /// <param name="RemainingMs">剩余延迟（毫秒）</param>
    /// <param name="TierMs">进的档位（毫秒）；为空表示直接投递</param>
    private sealed record TierSelection(string Name, long[]? TiersSeconds, long RemainingMs, long? TierMs);
}
