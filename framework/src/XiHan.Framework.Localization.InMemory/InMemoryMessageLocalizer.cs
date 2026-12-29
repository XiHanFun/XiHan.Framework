// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Locales;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Localization.InMemory;

/// <summary>
/// 汇集全部已注册目录的本地化器，同时是安装到 <see cref="MessageScope"/> 的解析器
/// </summary>
/// <remarks>
/// 回退链：精确区域 → 同语言的其他启用区域 → 默认区域 → 源语言 <c>en-US</c>。查找先按区域、再按目录：沿回退链逐个区域找，每个区域里按注册顺序问每个目录，后注册的目录有请求区域的模板时优先于先注册的目录里回退区域的模板，同一区域里才是先注册的目录优先（RFC-0010「解析」，ADR-0286）。占位符按命中区域的文化格式化（<c>{amount:N2}</c> 在 <c>de-DE</c> 得到 <c>1.234,50</c>）。每次查找读 <see cref="MessageCatalogRegistry"/> 的当前快照，运行期按归属登记与撤回的目录立即生效
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class InMemoryMessageLocalizer : IMessageLocalizer, IMessageResolver
{
    /// <summary>
    /// 目录登记表
    /// </summary>
    /// <remarks>
    /// 同一键同一区域先找到的目录优先
    /// </remarks>
    private readonly MessageCatalogRegistry _catalogs;

    /// <summary>
    /// 用一组固定的目录创建本地化器
    /// </summary>
    /// <param name="catalogs">已注册的目录，按注册顺序</param>
    /// <param name="options">选项</param>
    public InMemoryMessageLocalizer(IEnumerable<MessageCatalog> catalogs, LocalizationOptions options)
        : this(new MessageCatalogRegistry(catalogs), options)
    {
    }

    /// <summary>
    /// 用目录登记表创建本地化器
    /// </summary>
    /// <remarks>
    /// 容器里由 <see cref="InMemoryLocalizationFeature"/> 按容器的登记表创建
    /// </remarks>
    /// <param name="catalogs">目录登记表</param>
    /// <param name="options">选项</param>
    public InMemoryMessageLocalizer(MessageCatalogRegistry catalogs, LocalizationOptions options)
    {
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        Options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public LocalizationOptions Options { get; }

    /// <inheritdoc />
    public Maybe<string> Find(string key, string locale)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(locale);
        return TryFind(key, locale, out var template, out _) ? Maybe.Some(template) : default;
    }

    /// <inheritdoc />
    public string? Negotiate(string? locale) => locale is null ? null : Options.Negotiate([locale]);

    /// <inheritdoc />
    public bool TryResolve(string key, string? locale, IReadOnlyDictionary<string, object?>? arguments, [NotNullWhen(true)] out string? text)
    {
        ArgumentNullException.ThrowIfNull(key);
        // 没有模板，或模板的占位符缺值，都算解析失败，由调用方退回键与参数的描述，绝不输出半截文案
        if (TryFind(key, locale ?? Options.DefaultLocale, out var template, out var resolvedLocale)
            && MessageTemplate.TryFormat(template, arguments, LocaleName.CultureOf(resolvedLocale), out text))
        {
            return true;
        }

        text = null;
        return false;
    }

    /// <inheritdoc />
    public Maybe<LocalizedText> Resolve(string key, string locale, IReadOnlyDictionary<string, object?>? arguments)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(locale);
        return TryFind(key, locale, out var template, out var resolvedLocale)
            && MessageTemplate.TryFormat(template, arguments, LocaleName.CultureOf(resolvedLocale), out var text)
            ? Maybe.Some(new LocalizedText(text, resolvedLocale))
            : default;
    }

    /// <summary>
    /// 沿回退链在全部目录里找模板，返回命中的模板与其区域
    /// </summary>
    /// <param name="key">消息键</param>
    /// <param name="locale">请求的区域，没有模板时沿回退链继续找</param>
    /// <param name="template">找到的模板；没有找到时为空字符串</param>
    /// <param name="resolvedLocale">实际命中的区域；没有找到时为空字符串</param>
    /// <returns>找到为真</returns>
    private bool TryFind(string key, string locale, out string template, out string resolvedLocale)
    {
        // 一次查找只用一份快照：并发的登记与撤回不会让同一次查找前后看到不同的目录
        // 外层是回退链上的区域、内层是目录：区域优先于目录的次序，调用方的语言有模板就不退到别的语言
        var catalogs = _catalogs.Catalogs;
        foreach (var candidate in Options.FallbackChain(locale))
        {
            for (var index = 0; index < catalogs.Count; index++)
            {
                // 先找到的目录优先，后面的不再看
                if (catalogs[index].Find(key, candidate).TryGetValue(out var found))
                {
                    template = found;
                    resolvedLocale = candidate;
                    return true;
                }
            }
        }

        template = string.Empty;
        resolvedLocale = string.Empty;
        return false;
    }
}
