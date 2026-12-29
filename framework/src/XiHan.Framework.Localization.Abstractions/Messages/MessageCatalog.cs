// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Localization.Abstractions.Locales;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Localization.Abstractions.Messages;

/// <summary>
/// 只读的消息目录
/// </summary>
/// <remarks>
/// 消息键 → 区域 → 模板。一种语言一个文件（<c>Localization/&lt;区域&gt;.json</c>，内容是键 → 模板的平面对象），各包用 <see cref="FromEmbeddedResources(string, Type)"/> 装载自己嵌入的全部语言文件。区域名在装载时规范化，查找不区分大小写
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class MessageCatalog
{
    /// <summary>
    /// 嵌入资源的默认前缀
    /// </summary>
    public const string DefaultResourcePrefix = "Localization/";

    /// <summary>
    /// 消息键 → 区域（规范化、不区分大小写）→ 模板
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, string>> _byKey;

    /// <summary>
    /// 目录里出现过的区域，按装载顺序
    /// </summary>
    private readonly List<string> _locales;

    /// <summary>
    /// 用按区域分组的模板创建目录
    /// </summary>
    /// <remarks>
    /// 键与区域名会被校验，区域名规范化
    /// </remarks>
    /// <param name="name">目录名，同名目录注册时合并为一份</param>
    /// <param name="templatesByLocale">区域 → 消息键 → 模板</param>
    public MessageCatalog(string name, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> templatesByLocale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(templatesByLocale);
        Name = name;
        _byKey = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        _locales = [];
        foreach (var (locale, templates) in templatesByLocale)
        {
            // 区域名不合法：整份目录作废，不装一半
            if (!LocaleName.IsValid(locale))
            {
                throw Invalid(name, $"locale '{locale}' is not valid");
            }

            ArgumentNullException.ThrowIfNull(templates);
            var normalized = LocaleName.Normalize(locale);
            // 规范化后撞上已有的区域，如 zh-cn 与 zh-CN：分不清用哪份，拒绝
            if (_locales.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                throw Invalid(name, $"locale '{normalized}' is listed more than once");
            }

            _locales.Add(normalized);
            foreach (var (key, template) in templates)
            {
                // 键的格式不对：拒绝，这样的键调用方也引用不到
                if (!MessageTemplate.IsValidKey(key))
                {
                    throw Invalid(name, $"message key '{key}' in locale '{normalized}' is not valid");
                }

                // 模板为空引用：多半是文件里写成了 null，拒绝
                if (template is null)
                {
                    throw Invalid(name, $"template for key '{key}' in locale '{normalized}' is null");
                }

                // 第一次遇到这个键：先建它的区域表，区域不区分大小写
                if (!_byKey.TryGetValue(key, out var byLocale))
                {
                    byLocale = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    _byKey[key] = byLocale;
                }

                byLocale[normalized] = template;
            }
        }
    }

    /// <summary>
    /// 目录名
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// 目录里出现过的区域，按装载顺序
    /// </summary>
    public IReadOnlyCollection<string> Locales => _locales;

    /// <summary>
    /// 全部消息键
    /// </summary>
    public IReadOnlyCollection<string> Keys => _byKey.Keys;

    /// <summary>
    /// 消息键的数量
    /// </summary>
    public int Count => _byKey.Count;

    /// <summary>
    /// 从 <paramref name="anchor"/> 所在程序集的嵌入资源装载全部 <c>&lt;前缀&gt;&lt;区域&gt;.json</c>
    /// </summary>
    /// <remarks>
    /// 没有任何语言文件或文件不合法时抛出携带 <see cref="LocalizationErrors.InvalidCatalog"/> 的 <see cref="FrameworkException"/>
    /// <c>prefix</c> 取 <c>DefaultResourcePrefix</c>
    /// </remarks>
    /// <param name="name">目录名</param>
    /// <param name="anchor">目录所在程序集里的任意类型，用于定位程序集</param>
    /// <returns>装好全部语言文件的目录</returns>
    public static MessageCatalog FromEmbeddedResources(string name, Type anchor)
        => FromEmbeddedResources(name, anchor, DefaultResourcePrefix);

    /// <summary>
    /// 从 <paramref name="anchor"/> 所在程序集的嵌入资源装载全部 <c>&lt;前缀&gt;&lt;区域&gt;.json</c>
    /// </summary>
    /// <remarks>
    /// 没有任何语言文件或文件不合法时抛出携带 <see cref="LocalizationErrors.InvalidCatalog"/> 的 <see cref="FrameworkException"/>
    /// </remarks>
    /// <param name="name">目录名</param>
    /// <param name="anchor">目录所在程序集里的任意类型，用于定位程序集</param>
    /// <param name="prefix">嵌入资源的逻辑名前缀，默认 <see cref="DefaultResourcePrefix"/></param>
    /// <returns>装好全部语言文件的目录</returns>
    public static MessageCatalog FromEmbeddedResources(string name, Type anchor, string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(prefix);
        var assembly = anchor.Assembly;
        var templatesByLocale = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            // 只认 <前缀><区域>.json 形态的资源，文件名就是区域名
            if (!resource.StartsWith(prefix, StringComparison.Ordinal) || !resource.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var locale = resource[prefix.Length..^".json".Length];
            // 前缀对得上但文件名不是区域名：多半是写错了，报错而不是跳过
            if (!LocaleName.IsValid(locale))
            {
                throw Invalid(name, $"embedded resource '{resource}' is not named after a valid locale");
            }

            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw Invalid(name, $"embedded resource '{resource}' could not be opened");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            templatesByLocale[LocaleName.Normalize(locale)] = ParseLocaleFile(name, locale, buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }

        // 一个语言文件都没找到：通常是没有嵌入或前缀不对，尽早失败
        if (templatesByLocale.Count == 0)
        {
            throw Invalid(name, $"assembly '{assembly.GetName().Name}' has no embedded '{prefix}<locale>.json' resources");
        }

        return new MessageCatalog(name, templatesByLocale);
    }

    /// <summary>
    /// 解析一种语言的文件（键 → 模板的平面 JSON 对象）
    /// </summary>
    /// <remarks>
    /// 不合法抛出携带 <see cref="LocalizationErrors.InvalidCatalog"/> 的 <see cref="FrameworkException"/>
    /// </remarks>
    /// <param name="name">目录名，只用在错误消息里</param>
    /// <param name="locale">区域名，只用在错误消息里</param>
    /// <param name="utf8Json">文件内容，UTF-8 编码的 JSON</param>
    /// <returns>消息键 → 模板</returns>
    internal static IReadOnlyDictionary<string, string> ParseLocaleFile(string name, string locale, ReadOnlySpan<byte> utf8Json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(locale);
        Dictionary<string, string>? document;
        try
        {
            document = JsonSerializer.Deserialize(utf8Json, LocalizationJsonContext.Default.DictionaryStringString);
        }
        catch (JsonException exception)
        {
            // 不是合法的 JSON，或值不是字符串：带上原因换成目录不合法的异常
            throw new FrameworkException(LocalizationErrors.InvalidCatalog, $"Message catalog '{name}' locale '{locale}' is not valid JSON: {exception.Message}", exception);
        }

        // 整个文件就是一个 null：按不合法处理
        if (document is null)
        {
            throw Invalid(name, $"locale '{locale}' document is null");
        }

        foreach (var (key, template) in document)
        {
            // 逐项检查：键要合法，模板不能是 null
            if (!MessageTemplate.IsValidKey(key))
            {
                throw Invalid(name, $"message key '{key}' in locale '{locale}' is not valid");
            }

            if (template is null)
            {
                throw Invalid(name, $"template for key '{key}' in locale '{locale}' is null");
            }
        }

        return document;
    }

    /// <summary>
    /// 取某键在某区域的模板，只做精确匹配
    /// </summary>
    /// <remarks>
    /// 回退由 <see cref="IMessageLocalizer"/> 负责
    /// </remarks>
    /// <param name="key">消息键</param>
    /// <param name="locale">区域名，不区分大小写</param>
    /// <returns>模板；这个区域没有这个键时无值</returns>
    public Maybe<string> Find(string key, string locale)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(locale);
        return _byKey.TryGetValue(key, out var templates) && templates.TryGetValue(locale, out var template)
            ? Maybe.Some(template)
            : default;
    }

    /// <summary>
    /// 某键已有模板的区域
    /// </summary>
    /// <param name="key">消息键</param>
    /// <returns>有模板的区域；没有这个键时为空集合</returns>
    public IReadOnlyCollection<string> LocalesOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _byKey.TryGetValue(key, out var templates) ? templates.Keys : [];
    }

    /// <summary>
    /// 与同名目录合并
    /// </summary>
    /// <remarks>
    /// 同名目录可以互为补充（如插件带两种语言、宿主包带全部十种）：区域与键取并集，先有的在前。同一键同一区域的模板必须逐字相同，否则抛出携带 <see cref="LocalizationErrors.DuplicateCatalog"/> 的 <see cref="FrameworkException"/>。<paramref name="other"/> 没有带来新的区域或模板时返回本目录自身
    /// </remarks>
    /// <param name="other">同名的另一份目录</param>
    /// <returns>合并后的新目录，或没有新内容时的本目录</returns>
    internal MessageCatalog MergeWith(MessageCatalog other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var templatesByLocale = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var locale in _locales)
        {
            templatesByLocale[locale] = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        foreach (var (key, templates) in _byKey)
        {
            foreach (var (locale, template) in templates)
            {
                templatesByLocale[locale][key] = template;
            }
        }

        var added = false;
        // 先并入对方独有的区域；有新区域就算带来了新内容
        foreach (var locale in other._locales)
        {
            if (templatesByLocale.TryAdd(locale, new Dictionary<string, string>(StringComparer.Ordinal)))
            {
                added = true;
            }
        }

        foreach (var (key, templates) in other._byKey)
        {
            foreach (var (locale, template) in templates)
            {
                // 本目录没有这一条：补上
                if (!templatesByLocale[locale].TryGetValue(key, out var existing))
                {
                    templatesByLocale[locale][key] = template;
                    added = true;
                }
                else if (!string.Equals(existing, template, StringComparison.Ordinal))
                {
                    // 两边都有却不一样：分不清哪份对，不替使用者选
                    throw new FrameworkException(LocalizationErrors.DuplicateCatalog, $"Message catalog '{Name}' is registered more than once with different templates for key '{key}' in locale '{locale}'.");
                }
            }
        }

        return added
            ? new MessageCatalog(Name, templatesByLocale.ToDictionary(static p => p.Key, static p => (IReadOnlyDictionary<string, string>)p.Value, StringComparer.OrdinalIgnoreCase))
            : this;
    }

    /// <summary>
    /// 找出与另一份目录在同一键同一区域上不同的第一个模板
    /// </summary>
    /// <remarks>
    /// 只比较两份都有的键与区域，不看目录名；没有冲突时无值
    /// </remarks>
    /// <param name="other">要比较的目录</param>
    /// <returns>冲突的键与区域；没有冲突时为 <see langword="null"/></returns>
    internal (string Key, string Locale)? FindConflict(MessageCatalog other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach (var (key, templates) in other._byKey)
        {
            // 这个键只有对方有：不会冲突
            if (!_byKey.TryGetValue(key, out var existing))
            {
                continue;
            }

            foreach (var (locale, template) in templates)
            {
                // 两边都有而模板不同：报告第一处就够了
                if (existing.TryGetValue(locale, out var current) && !string.Equals(current, template, StringComparison.Ordinal))
                {
                    return (key, locale);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 构造"目录不合法"异常
    /// </summary>
    /// <param name="name">目录名</param>
    /// <param name="reason">不合法的原因，英文，接在消息末尾</param>
    /// <returns>携带目录不合法错误码的异常，由调用方抛出</returns>
    private static FrameworkException Invalid(string name, string reason)
        => new(LocalizationErrors.InvalidCatalog, $"Message catalog '{name}' is not valid: {reason}.");
}
