// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Localization.Database.Translations;

/// <summary>
/// 一份不可变的翻译快照
/// </summary>
/// <remarks>
/// 键 → 区域 → 模板；整份替换，读取无锁
/// </remarks>
internal sealed class TranslationOverlay
{
    /// <summary>
    /// 空快照
    /// </summary>
    public static TranslationOverlay Empty { get; } = new(new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal), 0);

    /// <summary>
    /// 键 → 区域（忽略大小写）→ 模板
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, string>> _templates;

    /// <summary>
    /// 由已分组的字典创建
    /// </summary>
    /// <param name="templates">键 → 区域 → 模板，创建后不再修改</param>
    /// <param name="count">翻译条数</param>
    private TranslationOverlay(Dictionary<string, Dictionary<string, string>> templates, int count)
    {
        _templates = templates;
        Count = count;
    }

    /// <summary>
    /// 翻译条数
    /// </summary>
    public int Count { get; }

    /// <summary>
    /// 由翻译实体建立快照
    /// </summary>
    /// <remarks>
    /// 同一键与区域重复时后者覆盖
    /// </remarks>
    /// <param name="translations">翻译实体</param>
    /// <returns>新的快照</returns>
    public static TranslationOverlay From(IEnumerable<MessageTranslation> translations)
    {
        ArgumentNullException.ThrowIfNull(translations);
        var templates = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var count = 0;
        // 按键分组，再按区域存模板
        foreach (var translation in translations)
        {
            if (!templates.TryGetValue(translation.Key, out var byLocale))
            {
                byLocale = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                templates[translation.Key] = byLocale;
            }

            // 新的一条才计数；重复的只覆盖模板
            if (byLocale.TryAdd(translation.Locale, translation.Template))
            {
                count++;
            }
            else
            {
                byLocale[translation.Locale] = translation.Template;
            }
        }

        return new TranslationOverlay(templates, count);
    }

    /// <summary>
    /// 取模板
    /// </summary>
    /// <param name="key">消息键</param>
    /// <param name="locale">区域名，不区分大小写</param>
    /// <param name="template">找到的模板；没有找到时为空字符串</param>
    /// <returns>找到为真</returns>
    public bool TryGet(string key, string locale, out string template)
    {
        // 键与区域都对得上才算找到，回退由调用方负责
        if (_templates.TryGetValue(key, out var byLocale) && byLocale.TryGetValue(locale, out var found))
        {
            template = found;
            return true;
        }

        template = string.Empty;
        return false;
    }
}
