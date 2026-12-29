// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Knowledge;

/// <summary>
/// 随工具嵌入的框架离线知识库
/// </summary>
/// <remarks>
/// 包与特性清单（<c>catalog.json</c>）、配置节（<c>configuration.json</c>）与文档页（文档站、RFC 与约定、各包 README）都在构建时嵌入本程序集，数据与工具的版本一致（ADR-0076）
/// </remarks>
internal sealed class FrameworkKnowledge
{
    /// <summary>
    /// 包与特性清单的资源名
    /// </summary>
    public const string CatalogResource = "knowledge/catalog.json";

    /// <summary>
    /// 配置节索引的资源名
    /// </summary>
    public const string ConfigurationResource = "knowledge/configuration.json";

    /// <summary>
    /// 使用技能的资源名
    /// </summary>
    public const string SkillResource = "skills/xihan-framework/SKILL.md";

    /// <summary>
    /// 文档页资源名的前缀，其后是仓库内路径
    /// </summary>
    public const string DocsPrefix = "docs/";

    /// <summary>
    /// 摘要的最大长度
    /// </summary>
    private const int MaxSummaryLength = 160;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="catalog">包与特性的索引</param>
    /// <param name="configuration">配置节的索引</param>
    /// <param name="pages">文档页</param>
    public FrameworkKnowledge(CatalogDocument catalog, ConfigurationDocument configuration, IReadOnlyList<DocPage> pages)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(pages);
        Packages = catalog.Packages;
        Features = catalog.Features;
        Sections = configuration.Sections;
        Pages = pages;
    }

    /// <summary>
    /// 数据对应的框架版本，即工具自身的版本
    /// </summary>
    public static string Version => FrameworkInfo.Version;

    /// <summary>
    /// 全部正式包
    /// </summary>
    public IReadOnlyList<PackageEntry> Packages { get; }

    /// <summary>
    /// 全部公开特性的清单
    /// </summary>
    public IReadOnlyList<FeatureEntry> Features { get; }

    /// <summary>
    /// 全部配置节
    /// </summary>
    public IReadOnlyList<ConfigSectionEntry> Sections { get; }

    /// <summary>
    /// 全部文档页，按路径排序
    /// </summary>
    public IReadOnlyList<DocPage> Pages { get; }

    /// <summary>
    /// 从本程序集的嵌入资源读出
    /// </summary>
    /// <returns>知识库</returns>
    public static FrameworkKnowledge Load() => Load(typeof(FrameworkKnowledge).Assembly);

    /// <summary>
    /// 从给定程序集的嵌入资源读出
    /// </summary>
    /// <remarks>
    /// 缺少索引资源是构建缺陷，抛 <see cref="InvalidOperationException"/>
    /// </remarks>
    /// <param name="assembly">带有索引与文档嵌入资源的程序集</param>
    /// <returns>知识库</returns>
    public static FrameworkKnowledge Load(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var catalog = JsonSerializer.Deserialize(ReadResource(assembly, CatalogResource), KnowledgeJsonContext.Files.CatalogDocument)
            ?? throw new InvalidOperationException($"Embedded resource '{CatalogResource}' is empty.");
        var configuration = JsonSerializer.Deserialize(ReadResource(assembly, ConfigurationResource), KnowledgeJsonContext.Files.ConfigurationDocument)
            ?? throw new InvalidOperationException($"Embedded resource '{ConfigurationResource}' is empty.");
        var pages = new List<DocPage>();
        // 资源名里的目录分隔符在 Windows 上构建时是反斜杠，统一成正斜杠再当路径用
        foreach (var name in assembly.GetManifestResourceNames().Select(static n => (Raw: n, Normalized: n.Replace('\\', '/'))).OrderBy(static n => n.Normalized, StringComparer.Ordinal))
        {
            // 只收文档目录下的 Markdown，其余嵌入资源（索引、文案、技能）跳过
            if (!name.Normalized.StartsWith(DocsPrefix, StringComparison.Ordinal) || !name.Normalized.EndsWith(".md", StringComparison.Ordinal))
            {
                continue;
            }

            var page = ParsePage(name.Normalized[DocsPrefix.Length..], ReadResource(assembly, name.Raw));
            // 只有 frontmatter 的页没有正文，不收
            if (page.Markdown.Length > 0)
            {
                pages.Add(page);
            }
        }

        return new FrameworkKnowledge(catalog, configuration, pages);
    }

    /// <summary>
    /// 读使用技能 <c>SKILL.md</c> 的原文
    /// </summary>
    /// <remarks>
    /// <c>setup</c> 把它写进项目，供编码助手按任务加载
    /// </remarks>
    /// <returns>使用技能的 Markdown 原文</returns>
    public static string ReadSkill() => ReadResource(typeof(FrameworkKnowledge).Assembly, SkillResource);

    /// <summary>
    /// 解析一页 Markdown
    /// </summary>
    /// <remarks>
    /// 去掉开头的 frontmatter；标题取第一个一级标题，摘要取标题后第一段正文的首行
    /// </remarks>
    /// <param name="path">页在仓库内的相对路径，没有标题时用它当标题</param>
    /// <param name="content">页的原文</param>
    /// <returns>解析后的文档页</returns>
    public static DocPage ParsePage(string path, string content)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(content);
        var markdown = StripFrontmatter(content.Replace("\r\n", "\n", StringComparison.Ordinal)).Trim();
        var title = path;
        var summary = string.Empty;
        // 从头找第一个一级标题与第一行正文，两样都只取一次
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            // 标题仍等于路径说明还没取过，后面的一级标题不再覆盖
            if (line.StartsWith("# ", StringComparison.Ordinal) && title == path)
            {
                title = line[2..].Trim();
                continue;
            }

            // 摘要只取正文段落：跳过标题、引用、表格、代码围栏、列表、容器与图片
            if (line.Length == 0 || line[0] is '#' or '>' or '|' or '`' or '-' or '*' or ':' or '<' or '!' or '[')
            {
                continue;
            }

            // 找到第一行正文：去掉加粗符号当摘要，不再往下看
            summary = line.Replace("**", string.Empty, StringComparison.Ordinal);
            break;
        }

        // 摘要超长时截断并补省略号
        return new DocPage(path, title, summary.Length > MaxSummaryLength ? summary[..MaxSummaryLength] + "…" : summary, markdown);
    }

    /// <summary>
    /// 去掉开头 <c>---</c> 包围的 frontmatter
    /// </summary>
    /// <param name="text">换行已统一成 LF 的原文</param>
    /// <returns>去掉 frontmatter 的正文；没有或没有结束行时为原文</returns>
    private static string StripFrontmatter(string text)
    {
        // 不以 --- 行开头：没有 frontmatter
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return text;
        }

        // 从开头的 --- 之后找结束行，正文从结束行的下一行开始
        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        return end < 0 ? text : text[(text.IndexOf('\n', end + 1) is var next and >= 0 ? next + 1 : text.Length)..];
    }

    /// <summary>
    /// 读一个嵌入资源的文本
    /// </summary>
    /// <param name="assembly">资源所在的程序集</param>
    /// <param name="name">资源的清单名</param>
    /// <returns>资源的全文</returns>
    private static string ReadResource(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource '{name}' is missing from '{assembly.GetName().Name}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
