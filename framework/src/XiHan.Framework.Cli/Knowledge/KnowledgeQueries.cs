// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Knowledge;

/// <summary>
/// 知识库的三类查询：包与能力、配置节、文档
/// </summary>
/// <remarks>
/// 查不到时返回 <see cref="CliErrors.KnowledgeNotFound"/>，文案里带上最接近的候选，编码助手据此改写名字再查
/// </remarks>
internal static class KnowledgeQueries
{
    /// <summary>
    /// 检索结果的缺省条数
    /// </summary>
    public const int DefaultLimit = 10;

    /// <summary>
    /// 检索结果的最大条数
    /// </summary>
    public const int MaxLimit = 50;

    /// <summary>
    /// 包 ID 的公共前缀
    /// </summary>
    private const string PackagePrefix = "XiHan.Framework.";

    /// <summary>
    /// 候选的最大个数
    /// </summary>
    private const int MaxCandidates = 8;

    /// <summary>
    /// 摘录的最大长度
    /// </summary>
    private const int MaxSnippetLength = 160;

    /// <summary>
    /// 查包、特性或能力
    /// </summary>
    /// <remarks>
    /// 依次按包（ID、短名、文档页名、清单 ID、特性类型名）与能力 ID 匹配；名字为空时列出全部包
    /// </remarks>
    /// <param name="knowledge">知识库</param>
    /// <param name="name">包、特性或能力的名字；为空时列出全部包</param>
    /// <returns>命中的包或能力，或全部包的摘要；查不到时为失败</returns>
    public static Result<InfoResponse> Info(FrameworkKnowledge knowledge, string? name)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        // 没给名字：列出全部包，每个包带上它的特性
        if (string.IsNullOrWhiteSpace(name))
        {
            var index = knowledge.Packages
                .Select(p => new PackageSummary(p.Id, p.Ring, p.Summary, knowledge.Features.Where(f => f.Package == p.Id).Select(static f => f.Id).ToList()))
                .ToList();
            return new InfoResponse(FrameworkKnowledge.Version, null, index, null);
        }

        var text = name.Trim();
        // 先当成包或特性的名字找，命中即给出包的详情
        if (FindPackage(knowledge, text) is { } package)
        {
            return new InfoResponse(FrameworkKnowledge.Version, [ViewOf(knowledge, package)], null, null);
        }

        // 再当成能力 ID 找，命中即给出提供者与依赖方
        if (FindCapability(knowledge, text) is { } capability)
        {
            return new InfoResponse(FrameworkKnowledge.Version, null, null, capability);
        }

        // 都没找到：从包 ID、特性 ID 与能力 ID（去掉 @版本）里挑相近的当候选
        var candidates = knowledge.Packages.Select(static p => p.Id)
            .Concat(knowledge.Features.Select(static f => f.Id))
            .Concat(knowledge.Features.SelectMany(static f => f.Provides.Select(static p => p[..p.IndexOf('@', StringComparison.Ordinal)])))
            .Distinct(StringComparer.Ordinal);
        return NotFound(text, Suggest(text, candidates));
    }

    /// <summary>
    /// 查配置节
    /// </summary>
    /// <remarks>
    /// 依次按节路径（含子节）、完整键路径、包、Options 类名与键名或说明里的文字匹配；查询为空时列出全部配置节
    /// </remarks>
    /// <param name="knowledge">知识库</param>
    /// <param name="query">节路径、键路径、包、Options 类名或文字；为空时列出全部配置节</param>
    /// <returns>命中的配置节与键，或全部配置节的摘要；查不到时为失败</returns>
    public static Result<ConfigResponse> Config(FrameworkKnowledge knowledge, string? query)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        // 没给查询：列出全部配置节与各自的键数
        if (string.IsNullOrWhiteSpace(query))
        {
            var index = knowledge.Sections.Select(static s => new SectionSummary(s.Section, s.Package, s.Options, s.Keys.Count)).ToList();
            return new ConfigResponse(FrameworkKnowledge.Version, null, index);
        }

        var text = query.Trim();
        // 第一步按节路径找，连同它下面的子节
        var bySection = knowledge.Sections
            .Where(s => s.Section.Equals(text, StringComparison.OrdinalIgnoreCase) || s.Section.StartsWith(text + ":", StringComparison.OrdinalIgnoreCase))
            .ToList();
        // 命中节：给出这些节的全部键
        if (bySection.Count > 0)
        {
            return Sections(bySection.Select(static s => (s, s.Keys)));
        }

        // 完整键路径：键按占位符逐段匹配（绝对键可能登记在别的节下，所以查全部节）
        var byPath = knowledge.Sections
            .Select(s => (Section: s, Keys: (IReadOnlyList<ConfigKeyEntry>)s.Keys.Where(k => PathMatches(PathOf(s.Section, k), text)).ToList()))
            .Where(static m => m.Keys.Count > 0)
            .ToList();
        if (byPath.Count > 0)
        {
            return Sections(byPath);
        }

        // 再当成包名找：给出该包的全部配置节；包没有配置节时用专门的文案说明
        if (FindPackage(knowledge, text) is { } package)
        {
            var own = knowledge.Sections.Where(s => s.Package == package.Id).ToList();
            return own.Count > 0
                ? Sections(own.Select(static s => (s, s.Keys)))
                : Error.NotFound(CliErrors.KnowledgeNotFound, CliMessages.KnowledgeNoSections, MessageArguments.Of(("package", package.Id)));
        }

        // 然后按 Options 类名找，带不带命名空间都认
        var byOptions = knowledge.Sections
            .Where(s => s.Options.Equals(text, StringComparison.OrdinalIgnoreCase) || s.Options.EndsWith("." + text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byOptions.Count > 0)
        {
            return Sections(byOptions.Select(static s => (s, s.Keys)));
        }

        // 最后按键名与说明里的文字找：只列出命中的键
        var byText = knowledge.Sections
            .Select(s => (Section: s, Keys: (IReadOnlyList<ConfigKeyEntry>)s.Keys.Where(k => k.Key.Contains(text, StringComparison.OrdinalIgnoreCase) || k.Summary.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList()))
            .Where(static m => m.Keys.Count > 0)
            .ToList();
        if (byText.Count > 0)
        {
            return Sections(byText);
        }

        return NotFound(text, Suggest(text, knowledge.Sections.Select(static s => s.Section)));
    }

    /// <summary>
    /// 检索文档，或取一页全文
    /// </summary>
    /// <remarks>
    /// 给了页面时取全文；否则按检索词计分（标题 20、小节标题 5、正文每行 1，每个词封顶 60），所有词都要出现
    /// </remarks>
    /// <param name="knowledge">知识库</param>
    /// <param name="query">以空格分隔的检索词</param>
    /// <param name="page">要取全文的页；给了时忽略检索词</param>
    /// <param name="limit">最多返回的条数；为 <see langword="null"/> 时取缺省值</param>
    /// <returns>检索结果或一页全文；没有命中、参数不合法时为失败</returns>
    public static Result<SearchResponse> Search(FrameworkKnowledge knowledge, string? query, string? page, int? limit)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        // 给了页面：直接取全文
        if (!string.IsNullOrWhiteSpace(page))
        {
            var found = FindPage(knowledge, page.Trim());
            return found.TryGetValue(out var document) ? new SearchResponse(FrameworkKnowledge.Version, null, document) : found.Error!;
        }

        // 既没给页面也没给检索词：无从检索
        if (string.IsNullOrWhiteSpace(query))
        {
            return Error.Validation(CliErrors.KnowledgeSearchInvalid, CliMessages.KnowledgeQueryRequired);
        }

        var take = limit ?? DefaultLimit;
        // 条数超出允许的范围
        if (take is < 1 or > MaxLimit)
        {
            return Error.Validation(CliErrors.KnowledgeSearchInvalid, CliMessages.KnowledgeLimitInvalid, MessageArguments.Of(("limit", take), ("max", MaxLimit)));
        }

        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var hits = new List<SearchHit>();
        // 逐页计分，有词没出现的页不进结果
        foreach (var document in knowledge.Pages)
        {
            if (Score(document, terms) is { } hit)
            {
                hits.Add(hit);
            }
        }

        // 没有一页包含全部检索词；检索词不是名字，不给候选
        if (hits.Count == 0)
        {
            return NotFound(query.Trim(), []);
        }

        // 得分高的在前，同分按路径排，保证每次的次序相同
        return new SearchResponse(FrameworkKnowledge.Version, hits.OrderByDescending(static h => h.Score).ThenBy(static h => h.Path, StringComparer.Ordinal).Take(take).ToList(), null);
    }

    /// <summary>
    /// 按包 ID、短名、文档页名、清单 ID 或特性类型名找包
    /// </summary>
    /// <param name="knowledge">知识库</param>
    /// <param name="name">包 ID、短名、文档页名、清单 ID 或特性类型名</param>
    /// <returns>命中的包；没有时为 <see langword="null"/></returns>
    public static PackageEntry? FindPackage(FrameworkKnowledge knowledge, string name)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        ArgumentNullException.ThrowIfNull(name);
        var exact = knowledge.Packages.FirstOrDefault(p => p.Id.Equals(name, StringComparison.OrdinalIgnoreCase) || p.Id.Equals(PackagePrefix + name, StringComparison.OrdinalIgnoreCase));
        // 包 ID 或去掉前缀的短名完全相同
        if (exact is not null)
        {
            return exact;
        }

        // 短名与文档页名：去掉前缀与分隔符后比较，Caching.Redis、caching-redis、packages/caching-redis 都指向同一个包
        var slug = name.StartsWith("packages/", StringComparison.OrdinalIgnoreCase) ? name["packages/".Length..] : name;
        slug = slug.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? slug[..^3] : slug;
        var key = Normalize(slug);
        var byKey = knowledge.Packages.FirstOrDefault(p => Normalize(p.Id) == key);
        if (byKey is not null)
        {
            return byKey;
        }

        // 最后当成特性的清单 ID 或类型名找，再由特性找到它所在的包
        var feature = knowledge.Features.FirstOrDefault(f => f.Id.Equals(name, StringComparison.OrdinalIgnoreCase)
            || f.Type.Equals(name, StringComparison.OrdinalIgnoreCase)
            || SimpleTypeName(f.Type).Equals(name, StringComparison.OrdinalIgnoreCase));
        return feature is null ? null : knowledge.Packages.FirstOrDefault(p => p.Id == feature.Package);
    }

    /// <summary>
    /// 按仓库内路径、文件名、RFC 编号或包 ID 找一页文档
    /// </summary>
    /// <param name="knowledge">知识库</param>
    /// <param name="name">页的路径、文件名、RFC 编号或包 ID</param>
    /// <returns>命中的文档页；没有或不止一页时为失败，带上候选</returns>
    public static Result<DocPage> FindPage(FrameworkKnowledge knowledge, string name)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        ArgumentNullException.ThrowIfNull(name);
        // 统一成正斜杠并去掉首尾的斜杠，再依次补上常见目录与 .md 试
        var path = name.Replace('\\', '/').Trim('/');
        string[] candidates =
        [
            path,
            path + ".md",
            "docs/" + path,
            "docs/" + path + ".md",
            "framework/spec/rfcs/" + path,
            "framework/spec/rfcs/" + path + ".md",
            "framework/spec/conventions/" + path,
            "framework/spec/conventions/" + path + ".md",
        ];
        foreach (var candidate in candidates)
        {
            var exact = knowledge.Pages.FirstOrDefault(p => p.Path.Equals(candidate, StringComparison.OrdinalIgnoreCase));
            // 路径完全对上，不用再试别的写法
            if (exact is not null)
            {
                return exact;
            }
        }

        // 当成包名找：给出该包的 README
        if (FindPackage(knowledge, path) is { } package
            && knowledge.Pages.FirstOrDefault(p => p.Path == ReadmePath(package.Id)) is { } readme)
        {
            return readme;
        }

        // 只写文件名或 RFC 编号（0006、rfc-0006）时取唯一的那一页
        var number = path.StartsWith("rfc-", StringComparison.OrdinalIgnoreCase) ? path[4..] : path;
        var tail = knowledge.Pages
            .Where(p => p.Path.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase)
                || p.Path.EndsWith("/" + path + ".md", StringComparison.OrdinalIgnoreCase)
                || (number.Length == 4 && number.All(char.IsAsciiDigit) && p.Path.StartsWith("framework/spec/rfcs/" + number + "-", StringComparison.Ordinal)))
            .ToList();
        if (tail.Count == 1)
        {
            return tail[0];
        }

        // 没有命中或不止一页：把这些页与路径里含有该文字的页当候选，都没有时再按相近程度挑
        var near = tail.Select(static p => p.Path)
            .Concat(knowledge.Pages.Where(p => p.Path.Contains(path, StringComparison.OrdinalIgnoreCase)).Select(static p => p.Path))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxCandidates)
            .ToList();
        return NotFound(name, near.Count > 0 ? near : Suggest(path, knowledge.Pages.Select(static p => p.Path)));
    }

    /// <summary>
    /// 包 README 的路径
    /// </summary>
    /// <param name="packageId">包 ID</param>
    /// <returns>仓库内的相对路径</returns>
    public static string ReadmePath(string packageId) => "framework/src/" + packageId + "/README.md";

    /// <summary>
    /// 包在文档站的参考页路径
    /// </summary>
    /// <remarks>
    /// <c>XiHan.Framework.Caching.Redis</c> → <c>docs/packages/caching-redis.md</c>
    /// </remarks>
    /// <param name="packageId">包 ID</param>
    /// <returns>仓库内的相对路径</returns>
    public static string PackagePagePath(string packageId)
    {
        ArgumentNullException.ThrowIfNull(packageId);
        var name = packageId.StartsWith(PackagePrefix, StringComparison.Ordinal) ? packageId[PackagePrefix.Length..] : packageId;
        return "docs/packages/" + name.Replace('.', '-').ToLowerInvariant() + ".md";
    }

    /// <summary>
    /// 一个包的详情
    /// </summary>
    /// <param name="knowledge">知识库</param>
    /// <param name="package">要给出详情的包</param>
    /// <returns>包的依赖、特性、配置节与文档页</returns>
    private static PackageView ViewOf(FrameworkKnowledge knowledge, PackageEntry package)
    {
        // 只列出知识库里确实有的文档页
        var docs = new[] { PackagePagePath(package.Id), ReadmePath(package.Id) }
            .Where(path => knowledge.Pages.Any(p => p.Path == path))
            .ToList();
        return new PackageView(
            package.Id,
            package.Ring,
            package.Summary,
            package.Description,
            $"dotnet add package {package.Id} --version {FrameworkKnowledge.Version}",
            package.References,
            package.Dependencies,
            package.FrameworkReferences,
            knowledge.Features.Where(f => f.Package == package.Id).ToList(),
            knowledge.Sections.Where(s => s.Package == package.Id).Select(static s => s.Section).ToList(),
            docs);
    }

    /// <summary>
    /// 按能力 ID 找提供者与依赖方
    /// </summary>
    /// <remarks>
    /// 名字可带 <c>@版本</c> 与可选标记 <c>?</c>，只按 ID 匹配
    /// </remarks>
    /// <param name="knowledge">知识库</param>
    /// <param name="name">能力名，可带版本与可选标记</param>
    /// <returns>能力的提供者与依赖方；两者都没有时为 <see langword="null"/></returns>
    private static CapabilityView? FindCapability(FrameworkKnowledge knowledge, string name)
    {
        // 去掉 @版本 与末尾的 ?，只留能力 ID
        var at = name.IndexOf('@', StringComparison.Ordinal);
        var id = (at >= 0 ? name[..at] : name).TrimEnd('?').ToLowerInvariant();
        var providers = new List<CapabilityProvider>();
        var consumers = new List<CapabilityConsumer>();
        // 逐个特性看：提供该能力的记为提供者，依赖它的记为依赖方
        foreach (var feature in knowledge.Features)
        {
            foreach (var provided in feature.Provides)
            {
                var separator = provided.IndexOf('@', StringComparison.Ordinal);
                // 清单里写的是「能力@版本」，ID 对上时把版本一并取出
                if (string.Equals(provided[..separator], id, StringComparison.Ordinal))
                {
                    providers.Add(new CapabilityProvider(feature.Id, feature.Type, feature.Package, feature.Role, int.Parse(provided[(separator + 1)..], CultureInfo.InvariantCulture)));
                }
            }

            consumers.AddRange(feature.Requires.Where(r => r.Id == id).Select(r => new CapabilityConsumer(feature.Id, feature.Package, r.Version, r.Optional)));
        }

        // 没有任何特性提供或依赖它，说明不是能力 ID
        return providers.Count == 0 && consumers.Count == 0 ? null : new CapabilityView(id, providers, consumers);
    }

    /// <summary>
    /// 把命中的节与键组装成输出
    /// </summary>
    /// <param name="matches">命中的节与每个节要列出的键</param>
    /// <returns>配置查询的输出，每个节附一段 appsettings 示例</returns>
    private static ConfigResponse Sections(IEnumerable<(ConfigSectionEntry Section, IReadOnlyList<ConfigKeyEntry> Keys)> matches)
    {
        var views = matches.Select(static m => new SectionView(
                m.Section.Section,
                m.Section.Options,
                m.Section.Package,
                m.Section.Binding,
                m.Keys.Select(k => new KeyView(PathOf(m.Section.Section, k), k.Type, k.Default, k.Required, k.Minimum, k.ExclusiveMinimum, k.Maximum, k.Values, k.Summary, k.ReadBy)).ToList(),
                Appsettings(m.Section.Section, m.Keys)))
            .ToList();
        return new ConfigResponse(FrameworkKnowledge.Version, views, null);
    }

    /// <summary>
    /// 按缺省值与必填键的示例写出 appsettings 片段
    /// </summary>
    /// <remarks>
    /// 只含没有占位符、且有缺省值或是必填的键；数值与布尔按 JSON 类型写
    /// </remarks>
    /// <param name="section">配置节路径</param>
    /// <param name="keys">要写进片段的键</param>
    /// <returns>缩进后的 JSON 文本</returns>
    public static string Appsettings(string section, IReadOnlyList<ConfigKeyEntry> keys)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(keys);
        var root = new JsonObject();
        foreach (var key in keys)
        {
            // 值取缺省值；没有缺省值的必填键取示例值
            var value = key.Default ?? (key.Required ? key.Sample : null);
            // 既没有缺省值也不必填的键不写；带占位符的键不知道实际名字，也不写
            if (value is null || key.Key.Contains('{', StringComparison.Ordinal))
            {
                continue;
            }

            // 完整键路径按冒号拆开，前面的各段建成嵌套对象，最后一段放值
            var segments = PathOf(section, key).Split(':');
            var node = root;
            foreach (var segment in segments[..^1])
            {
                // 这一层还没有对象：新建后挂上去，再往下走
                if (node[segment] is not JsonObject child)
                {
                    child = [];
                    node[segment] = child;
                }

                node = child;
            }

            // 数值与布尔写成 JSON 的同类字面量，解析不了的与其余类型写成字符串
            node[segments[^1]] = key.Type switch
            {
                "integer" or "number" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => JsonValue.Create(number),
                "boolean" when bool.TryParse(value, out var flag) => JsonValue.Create(flag),
                _ => JsonValue.Create(value),
            };
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            root.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// 键的完整路径
    /// </summary>
    /// <remarks>
    /// 以 <c>XiHan:</c> 开头的键是绝对路径（Options 类读了自己节以外的键），其余接在节后
    /// </remarks>
    /// <param name="section">配置节路径</param>
    /// <param name="key">配置键</param>
    /// <returns>以冒号分隔的完整路径</returns>
    public static string PathOf(string section, ConfigKeyEntry key)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(key);
        return key.Key.StartsWith("XiHan:", StringComparison.Ordinal) ? key.Key : section + ":" + key.Key;
    }

    /// <summary>
    /// 键的模式（占位符匹配任意一段）是否与路径相同
    /// </summary>
    /// <param name="pattern">键的完整路径，占位符写成 <c>{name}</c></param>
    /// <param name="path">用户给出的键路径</param>
    /// <returns>段数相同且逐段匹配时为真；占位符匹配任意一段，其余不区分大小写</returns>
    private static bool PathMatches(string pattern, string path)
    {
        var expected = pattern.Split(':');
        var actual = path.Split(':');
        // 段数不同，不可能是同一个键
        if (expected.Length != actual.Length)
        {
            return false;
        }

        for (var index = 0; index < expected.Length; index++)
        {
            // 不是占位符的段必须相同
            if (!(expected[index].StartsWith('{') && expected[index].EndsWith('}')) && !expected[index].Equals(actual[index], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 一页对一组检索词的得分
    /// </summary>
    /// <remarks>
    /// 任何一个词没出现即不命中
    /// </remarks>
    /// <param name="page">要计分的文档页</param>
    /// <param name="terms">检索词</param>
    /// <returns>带得分与摘录的命中；有词没出现时为 <see langword="null"/></returns>
    private static SearchHit? Score(DocPage page, IReadOnlyList<string> terms)
    {
        var score = 0;
        var snippet = string.Empty;
        var lines = page.Markdown.Split('\n');
        foreach (var term in terms)
        {
            // 先看标题与路径，再逐行累加正文的得分
            var termScore = page.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || page.Path.Contains(term, StringComparison.OrdinalIgnoreCase) ? 20 : 0;
            foreach (var line in lines)
            {
                // 这一行没有这个词
                if (!line.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 小节标题里出现比正文里出现更有分量
                termScore += line.StartsWith('#') ? 5 : 1;
                // 摘录取第一处命中的行，去掉行首的 Markdown 记号；一级标题不当摘录
                if (snippet.Length == 0 && !line.StartsWith("# ", StringComparison.Ordinal))
                {
                    snippet = line.Trim().TrimStart('>', '|', '-', '*', ' ').Replace("**", string.Empty, StringComparison.Ordinal);
                }
            }

            // 这个词在标题、路径与正文里都没出现：整页不算命中
            if (termScore == 0)
            {
                return null;
            }

            // 每个词的得分有上限，长文不会靠反复出现同一个词排到前面
            score += Math.Min(termScore, 60);
        }

        return new SearchHit(page.Path, page.Title, page.Summary, score, snippet.Length > MaxSnippetLength ? snippet[..MaxSnippetLength] + "…" : snippet);
    }

    /// <summary>
    /// 查不到：有候选时文案带上候选
    /// </summary>
    /// <param name="subject">用户要查的名字</param>
    /// <param name="candidates">相近的候选，可以为空</param>
    /// <returns>带或不带候选的未找到错误</returns>
    private static Error NotFound(string subject, List<string> candidates) => candidates.Count == 0
        ? Error.NotFound(CliErrors.KnowledgeNotFound, CliMessages.KnowledgeNotFound, MessageArguments.Of(("subject", subject)))
        : Error.NotFound(CliErrors.KnowledgeNotFound, CliMessages.KnowledgeNotFoundCandidates, MessageArguments.Of(("subject", subject), ("candidates", string.Join(", ", candidates))));

    /// <summary>
    /// 候选：规范化后互相包含，或编辑距离不超过 2
    /// </summary>
    /// <param name="text">用户要查的名字</param>
    /// <param name="names">全部可选的名字</param>
    /// <returns>相近的名字，越像的越靠前，个数有上限</returns>
    private static List<string> Suggest(string text, IEnumerable<string> names)
    {
        var key = Normalize(text);
        // 去掉分隔符后什么都不剩，没有可比较的内容
        if (key.Length == 0)
        {
            return [];
        }

        return names
            .Select(n => (Name: n, Key: Normalize(n)))
            // 互相包含记 0 分，其余按编辑距离记分，超过 2 的丢弃
            .Select(n => (n.Name, Score: n.Key.Contains(key, StringComparison.Ordinal) || key.Contains(n.Key, StringComparison.Ordinal) ? 0 : Distance(n.Key, key)))
            .Where(static n => n.Score <= 2)
            .OrderBy(static n => n.Score)
            .ThenBy(static n => n.Name, StringComparer.Ordinal)
            .Select(static n => n.Name)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxCandidates)
            .ToList();
    }

    /// <summary>
    /// 规范化：去掉包 ID 前缀与分隔符，转小写
    /// </summary>
    /// <param name="text">要规范化的文本</param>
    /// <returns>规范化后的文本，可能为空</returns>
    private static string Normalize(string text)
    {
        var trimmed = text.Trim();
        trimmed = trimmed.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase) ? trimmed[PackagePrefix.Length..] : trimmed;
        return new string([.. trimmed.Where(static c => c is not ('.' or '-' or '_' or ':' or '/' or ' ')).Select(char.ToLowerInvariant)]);
    }

    /// <summary>
    /// 类型名去掉命名空间与泛型参数
    /// </summary>
    /// <param name="type">类型全名</param>
    /// <returns>简单类型名</returns>
    private static string SimpleTypeName(string type)
    {
        var generic = type.IndexOf('<', StringComparison.Ordinal);
        var name = generic >= 0 ? type[..generic] : type;
        return name[(name.LastIndexOf('.') + 1)..];
    }

    /// <summary>
    /// 编辑距离
    /// </summary>
    /// <param name="a">第一个文本</param>
    /// <param name="b">第二个文本</param>
    /// <returns>把一个文本改成另一个最少要增、删、换几个字符</returns>
    private static int Distance(string a, string b)
    {
        // 只保留上一行与当前行两份距离，不存整张表
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        // 每轮算出 a 的前 i 个字符改成 b 的各个前缀要几步
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                // 取三种改法里最省的：增一个、删一个、换一个（字符相同时不计）
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            // 当前行变成下一轮的上一行，旧的那份留着复用
            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
