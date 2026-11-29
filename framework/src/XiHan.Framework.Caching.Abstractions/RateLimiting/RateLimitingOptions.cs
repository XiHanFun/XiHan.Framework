// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Collections.Frozen;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 限流选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Caching:RateLimiting</c> 显式读取，不经反射绑定：<c>Rules:&lt;规则名&gt;</c> 下是一条规则的 <c>PartitionBy</c>、<c>Operations</c>、<c>Protocols</c>、<c>PermitLimit</c>、<c>PeriodSeconds</c>、<c>Burst</c>（RFC-0006「限流」）。未知的键与非法值抛出 <see cref="ArgumentException"/>：写错的 <c>PartitionBy</c> 若被忽略，规则就成了全部调用共用一个分区
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record RateLimitingOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Caching:RateLimiting";

    /// <summary>
    /// 规则的子节名
    /// </summary>
    public const string RulesSection = "Rules";

    /// <summary>
    /// 一条规则的节里认得的键
    /// </summary>
    private static readonly FrozenSet<string> _ruleKeys = new[] { "PartitionBy", "Operations", "Protocols", "PermitLimit", "PeriodSeconds", "Burst" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 分区维度在配置里的写法
    /// </summary>
    private static readonly FrozenDictionary<string, RateLimitDimensions> _dimensions = new Dictionary<string, RateLimitDimensions>(StringComparer.Ordinal)
    {
        ["operation"] = RateLimitDimensions.Operation,
        ["address"] = RateLimitDimensions.Address,
        ["tenant"] = RateLimitDimensions.Tenant,
        ["principal"] = RateLimitDimensions.Principal,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// 规则，按名字的序数次序
    /// </summary>
    /// <remarks>
    /// 名字不能重复；没有规则时不登记限流中间件
    /// </remarks>
    public IReadOnlyList<RateLimitRule> Rules
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var ordered = value.OrderBy(static rule => rule.Name, StringComparer.Ordinal).ToArray();
            for (var index = 1; index < ordered.Length; index++)
            {
                if (string.Equals(ordered[index - 1].Name, ordered[index].Name, StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Rate limit rule '{ordered[index].Name}' is defined more than once.", nameof(value));
                }
            }

            field = ordered;
        }
    } = [];

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <exception cref="ArgumentException">有未知的键、规则名不合文法、缺少必填的额度或取值非法</exception>
    public static RateLimitingOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        foreach (var child in section.GetChildren())
        {
            if (!string.Equals(child.Key, RulesSection, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"'{ConfigurationSection}' contains the unknown key '{child.Key}'.");
            }
        }

        var rules = new List<RateLimitRule>();
        foreach (var rule in section.GetSection(RulesSection).GetChildren())
        {
            rules.Add(ReadRule(rule));
        }

        return new RateLimitingOptions { Rules = rules };
    }

    /// <summary>
    /// 读一条规则
    /// </summary>
    private static RateLimitRule ReadRule(IConfigurationSection section)
    {
        var path = $"{ConfigurationSection}:{RulesSection}:{section.Key}";
        if (!RateLimitRule.IsValidName(section.Key))
        {
            throw new ArgumentException($"'{path}' is not a valid rate limit rule name: it must start with a lowercase letter, contain only lowercase letters, digits and single hyphens, and be at most {RateLimitRule.MaxNameLength} characters long.");
        }

        foreach (var child in section.GetChildren())
        {
            if (!_ruleKeys.Contains(child.Key))
            {
                throw new ArgumentException($"'{path}' contains the unknown key '{child.Key}'.");
            }
        }

        var permitLimit = ConfigurationValues.ReadInt32(section, "PermitLimit", 1) ?? throw new ArgumentException($"'{path}:PermitLimit' is required.");
        var period = ConfigurationValues.ReadSeconds(section, "PeriodSeconds") ?? throw new ArgumentException($"'{path}:PeriodSeconds' is required.");
        var burst = ConfigurationValues.ReadInt32(section, "Burst", 1);
        RateLimit limit;
        try
        {
            limit = new RateLimit(permitLimit, period, burst);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            // 额度的异常只说哪一项越界，补上配置路径
            throw new ArgumentException($"'{path}' has an invalid limit: {exception.Message}", exception);
        }

        var dimensions = RateLimitDimensions.None;
        foreach (var value in ReadArray(section, "PartitionBy", path))
        {
            if (!_dimensions.TryGetValue(value, out var dimension))
            {
                throw new ArgumentException($"'{path}:PartitionBy' contains '{value}'; the dimensions are 'operation', 'address', 'tenant' and 'principal'.");
            }

            if ((dimensions & dimension) != 0)
            {
                throw new ArgumentException($"'{path}:PartitionBy' contains '{value}' more than once.");
            }

            dimensions |= dimension;
        }

        IReadOnlySet<string>? operations = null;
        if (section.GetSection("Operations").Exists())
        {
            var ids = ReadArray(section, "Operations", path);
            var invalid = ids.FirstOrDefault(static id => !OperationId.IsValid(id));
            if (ids.Count == 0 || invalid is not null)
            {
                throw new ArgumentException($"'{path}:Operations' must be a non-empty array of operation IDs" + (invalid is null ? "." : $"; '{invalid}' is not one."));
            }

            operations = ids.ToFrozenSet(StringComparer.Ordinal);
        }

        var protocols = RateLimitRule.DefaultProtocols;
        if (section.GetSection("Protocols").Exists())
        {
            var names = ReadArray(section, "Protocols", path);
            var invalid = names.FirstOrDefault(static name => !RateLimitRule.IsValidName(name));
            if (names.Count == 0 || invalid is not null)
            {
                throw new ArgumentException($"'{path}:Protocols' must be a non-empty array of lowercase protocol names" + (invalid is null ? "." : $"; '{invalid}' is not one."));
            }

            protocols = names.ToFrozenSet(StringComparer.Ordinal);
        }

        return new RateLimitRule(section.Key, limit) { PartitionBy = dimensions, Operations = operations, Protocols = protocols };
    }

    /// <summary>
    /// 读字符串数组
    /// </summary>
    /// <remarks>
    /// 缺省为空。写成单个字符串（没有子项、只有值）也算写错：配置的数组是 <c>键:0</c>、<c>键:1</c> 这样的子项
    /// </remarks>
    private static List<string> ReadArray(IConfigurationSection section, string key, string path)
    {
        var array = section.GetSection(key);
        if (array.Value is not null)
        {
            throw new ArgumentException($"'{path}:{key}' must be an array.");
        }

        var values = new List<string>();
        foreach (var item in array.GetChildren())
        {
            if (string.IsNullOrWhiteSpace(item.Value))
            {
                throw new ArgumentException($"'{path}:{key}:{item.Key}' must be a non-empty string.");
            }

            values.Add(item.Value);
        }

        return values;
    }
}
