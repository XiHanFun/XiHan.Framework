// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Localization.Abstractions.Locales;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Localization.Abstractions;

/// <summary>
/// 本地化选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Localization</c> 显式读取
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record LocalizationOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Localization";

    /// <summary>
    /// 默认区域
    /// </summary>
    /// <remarks>
    /// 协商不到时使用。默认 <see cref="SupportedLocales.Default"/>（英文）
    /// </remarks>
    public string DefaultLocale
    {
        get => field;
        init => field = LocaleName.Validate(value);
    } = SupportedLocales.Default;

    /// <summary>
    /// 启用的区域，按优先级排列
    /// </summary>
    /// <remarks>
    /// 默认是内置的 10 种
    /// </remarks>
    public IReadOnlyList<string> Locales
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count == 0)
            {
                throw new ArgumentException("At least one locale must be enabled.", nameof(value));
            }

            field = value.Select(LocaleName.Validate).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    } = SupportedLocales.All;

    /// <summary>
    /// 回退链
    /// </summary>
    /// <remarks>
    /// 请求的区域（规范化，非法时取默认区域）→ 启用列表里同语言的其他区域 → 默认区域 → 源语言；去重并保持顺序
    /// </remarks>
    /// <param name="locale">请求的区域；不合法时按默认区域处理</param>
    /// <returns>按次序尝试的区域，不重复，至少一个</returns>
    public IReadOnlyList<string> FallbackChain(string locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        var chain = new List<string>(4);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requested = LocaleName.IsValid(locale) ? LocaleName.Normalize(locale) : DefaultLocale;
        // 最先是请求的区域本身
        if (seen.Add(requested))
        {
            chain.Add(requested);
        }

        var language = LocaleName.LanguageOf(requested);
        // 再是启用列表里同语言的其他区域，按列表的次序
        foreach (var enabled in Locales)
        {
            if (string.Equals(LocaleName.LanguageOf(enabled), language, StringComparison.Ordinal) && seen.Add(enabled))
            {
                chain.Add(enabled);
            }
        }

        // 然后是默认区域，前面已经有了就不重复加
        if (seen.Add(DefaultLocale))
        {
            chain.Add(DefaultLocale);
        }

        // 源语言是代码与语言文件的基准，永远是最后一道回退
        if (seen.Add(SupportedLocales.Default))
        {
            chain.Add(SupportedLocales.Default);
        }

        return chain;
    }

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// <c>DefaultLocale</c>、<c>Locales</c>（逗号分隔）。默认区域必须在启用列表里
    /// </remarks>
    /// <param name="configuration">应用配置的根</param>
    /// <returns>校验过的选项；没有配置的项保持默认值</returns>
    public static LocalizationOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new LocalizationOptions();
        // 给出了启用列表：整份替换内置的 10 种
        if (configuration[$"{ConfigurationSection}:Locales"] is { } locales)
        {
            options = options with { Locales = locales.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) };
        }

        // 给出了默认区域：覆盖；是否在启用列表里由最后的校验判断
        if (configuration[$"{ConfigurationSection}:DefaultLocale"] is { } defaultLocale)
        {
            options = options with { DefaultLocale = defaultLocale };
        }

        return options.Validated();
    }

    /// <summary>
    /// 校验组合约束：默认区域必须在启用列表里
    /// </summary>
    /// <returns>本实例；默认区域不在启用列表里时抛出</returns>
    public LocalizationOptions Validated()
        => Locales.Any(l => LocaleName.AreEqual(l, DefaultLocale))
            ? this
            : throw new ArgumentException($"Default locale '{DefaultLocale}' is not in the enabled locales.");

    /// <summary>
    /// 从候选区域（按偏好顺序）协商出启用的区域
    /// </summary>
    /// <remarks>
    /// 先精确匹配，再按语言匹配（<c>zh</c> 或 <c>zh-HK</c> 命中第一个 <c>zh-*</c>），都没有则用默认区域
    /// </remarks>
    /// <param name="candidates">候选区域，偏好高的在前；空的与不合法的忽略</param>
    /// <returns>启用列表里的区域，协商不到时为默认区域</returns>
    public string Negotiate(IEnumerable<string?> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var list = candidates.Where(static c => LocaleName.IsValid(c)).Select(static c => c!).ToList();

        // 第一轮：任一候选精确命中启用列表
        foreach (var candidate in list)
        {
            var exact = Locales.FirstOrDefault(l => LocaleName.AreEqual(l, candidate));
            // 精确命中：不再看偏好更低的候选
            if (exact is not null)
            {
                return exact;
            }
        }

        // 第二轮：按语言子标签命中启用列表里第一个同语言的区域
        foreach (var candidate in list)
        {
            var language = LocaleName.LanguageOf(candidate);
            var sameLanguage = Locales.FirstOrDefault(l => string.Equals(LocaleName.LanguageOf(l), language, StringComparison.Ordinal));
            // 启用了同语言的区域：用它
            if (sameLanguage is not null)
            {
                return sameLanguage;
            }
        }

        return DefaultLocale;
    }

    /// <summary>
    /// 解析调用的区域：Baggage <see cref="BaggageKeys.Locale"/> 经协商，缺失时为默认区域
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>启用列表里的区域，协商不到时为默认区域</returns>
    public string Resolve(InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.TryGetBaggage(BaggageKeys.Locale, out var locale) ? Negotiate([locale]) : DefaultLocale;
    }
}
