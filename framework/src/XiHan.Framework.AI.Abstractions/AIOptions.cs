// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.AI.Abstractions.Guardrails;
using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.AI.Abstractions.Prompts;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions;

/// <summary>
/// AI 子系统选项（配置节 <c>XiHan:AI</c>）
/// </summary>
/// <remarks>
/// 默认 Provider、Provider 表、工具名覆盖、护栏、知识库与配置里的提示词。读取配置时值不合法即抛出 <see cref="ArgumentException"/>（启动失败），不按缺省处理
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record AIOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:AI";

    /// <summary>
    /// 默认聊天 Provider
    /// </summary>
    /// <remarks>
    /// 空且只有一个 Provider 时取它。框架自带的目录由此给出 <see cref="IAIProviderCatalog.DefaultProvider"/>；聊天与知识库只问目录，应用替换了目录时这一项不起作用
    /// </remarks>
    public string? DefaultProvider { get; init; }

    /// <summary>
    /// 默认嵌入 Provider
    /// </summary>
    /// <remarks>
    /// 空时同 <see cref="DefaultProvider"/>。框架自带的目录由此给出 <see cref="IAIProviderCatalog.DefaultEmbeddingProvider"/>
    /// </remarks>
    public string? DefaultEmbeddingProvider { get; init; }

    /// <summary>
    /// Provider 表（名字 → 配置）
    /// </summary>
    public IReadOnlyDictionary<string, AIProviderOptions> Providers { get; init; } = new Dictionary<string, AIProviderOptions>(StringComparer.Ordinal);

    /// <summary>
    /// 操作工具名覆盖（操作 ID → 工具名）
    /// </summary>
    public IReadOnlyDictionary<string, string> Tools { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 护栏选项
    /// </summary>
    public AIGuardrailOptions Guardrails { get; init; } = new();

    /// <summary>
    /// 知识库选项
    /// </summary>
    public KnowledgeOptions Knowledge { get; init; } = new();

    /// <summary>
    /// 配置里声明的提示词模板
    /// </summary>
    public IReadOnlyList<AIPromptTemplate> Prompts { get; init; } = [];

    /// <summary>
    /// 按配置推出的默认聊天 Provider 名（框架自带目录的 <see cref="IAIProviderCatalog.DefaultProvider"/>）
    /// </summary>
    /// <returns>显式配置的默认名；没写时取唯一的那个 Provider；没有或不止一个时为 <see langword="null"/></returns>
    public string? ResolveDefaultProvider() => DefaultProvider ?? (Providers.Count == 1 ? Providers.Keys.First() : null);

    /// <summary>
    /// 按配置推出的默认嵌入 Provider 名（框架自带目录的 <see cref="IAIProviderCatalog.DefaultEmbeddingProvider"/>）
    /// </summary>
    /// <returns>显式配置的默认嵌入名；没写时与默认聊天 Provider 相同；都没有为 <see langword="null"/></returns>
    public string? ResolveDefaultEmbeddingProvider() => DefaultEmbeddingProvider ?? ResolveDefaultProvider();

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// Provider 缺 <c>Kind</c>、<c>Endpoint</c> 不是绝对的 http(s) 地址、数值项不是要求的整数或正数、布尔项不是 <c>true</c> / <c>false</c>、提示词缺模板时抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:AI</c> 节读取</param>
    /// <returns>读出的选项；没写的项保持默认值</returns>
    public static AIOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // Providers 的每个子节是一个 Provider，子节名就是它的名字
        var section = configuration.GetSection(ConfigurationSection);
        var providers = new Dictionary<string, AIProviderOptions>(StringComparer.Ordinal);
        foreach (var child in section.GetSection("Providers").GetChildren())
        {
            providers[child.Key] = ReadProvider(child);
        }

        // Tools 的键值原样收下，子节点没有值（写成了对象）的跳过
        var tools = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var child in section.GetSection("Tools").GetChildren())
        {
            if (child.Value is { } name)
            {
                tools[child.Key] = name;
            }
        }

        // Prompts 的每项可以写成对象（Template、Description），也可以直接写一个字符串当模板；两样都没有即报错
        var prompts = new List<AIPromptTemplate>();
        foreach (var child in section.GetSection("Prompts").GetChildren())
        {
            var template = child["Template"] ?? child.Value ?? throw new ArgumentException($"'{child.Path}:Template' is required.", nameof(configuration));
            prompts.Add(new AIPromptTemplate(child.Key, template, child["Description"]));
        }

        return new AIOptions
        {
            DefaultProvider = section["DefaultProvider"],
            DefaultEmbeddingProvider = section["DefaultEmbeddingProvider"],
            Providers = providers,
            Tools = tools,
            Guardrails = ReadGuardrails(section.GetSection("Guardrails")),
            Knowledge = ReadKnowledge(section.GetSection("Knowledge")),
            Prompts = prompts,
        };
    }

    /// <summary>
    /// 读一个 Provider
    /// </summary>
    /// <param name="section">这个 Provider 的配置节，节名就是 Provider 名</param>
    /// <returns>读出的 Provider 选项；没写的项保持默认值</returns>
    private static AIProviderOptions ReadProvider(IConfigurationSection section)
    {
        // Properties 是给具体实现用的扩展项，只收有值的键
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var child in section.GetSection("Properties").GetChildren())
        {
            if (child.Value is { } value)
            {
                properties[child.Key] = value;
            }
        }

        // 种类没有缺省：写漏了不能悄悄当成 openai，把请求与密钥发给官方端点
        var kind = section["Kind"];
        if (string.IsNullOrWhiteSpace(kind))
        {
            throw new ArgumentException($"'{section.Path}:Kind' is required.", nameof(section));
        }

        var options = new AIProviderOptions(section.Key, kind)
        {
            Endpoint = ReadHttpUrl(section, "Endpoint"),
            ApiKey = section["ApiKey"],
            ChatModel = section["ChatModel"],
            EmbeddingModel = section["EmbeddingModel"],
            EmbeddingDimensions = ConfigurationValues.ReadInt32(section, "EmbeddingDimensions", 1),
            EmbeddingBatchSize = ConfigurationValues.ReadInt32(section, "EmbeddingBatchSize", 1) ?? AIProviderOptions.DefaultEmbeddingBatchSize,
            Properties = properties,
        };
        // 写了时限才覆盖默认值
        if (ConfigurationValues.ReadSeconds(section, "TimeoutSeconds") is { } timeout)
        {
            options = options with { Timeout = timeout };
        }

        return options;
    }

    /// <summary>
    /// 读护栏选项
    /// </summary>
    /// <param name="section"><c>Guardrails</c> 节</param>
    /// <returns>读出的护栏选项；没写时护栏关闭，内置注入规则视为开启</returns>
    private static AIGuardrailOptions ReadGuardrails(IConfigurationSection section) => new()
    {
        Enabled = ConfigurationValues.ReadBoolean(section, "Enabled") ?? false,
        BlockedKeywords = ReadList(section.GetSection("BlockedKeywords")),
        InjectionPatterns = ReadList(section.GetSection("InjectionPatterns")),
        UseBuiltInInjectionHeuristics = ConfigurationValues.ReadBoolean(section, "UseBuiltInInjectionHeuristics") ?? true,
    };

    /// <summary>
    /// 读知识库选项
    /// </summary>
    /// <param name="section"><c>Knowledge</c> 节</param>
    /// <returns>读出的知识库选项；没写的项保持默认值</returns>
    private static KnowledgeOptions ReadKnowledge(IConfigurationSection section)
    {
        var options = new KnowledgeOptions { EmbeddingProvider = section["EmbeddingProvider"], PromptName = section["PromptName"] };
        // 以下各项都是写了才覆盖默认值；值不合法时读取方法直接抛配置错误
        if (section["Collection"] is { } collection)
        {
            options = options with { Collection = collection };
        }

        if (ConfigurationValues.ReadInt32(section, "Dimensions", 1) is { } dimensions)
        {
            options = options with { Dimensions = dimensions };
        }

        if (ConfigurationValues.ReadInt32(section, "ChunkSize", 1) is { } size)
        {
            options = options with { ChunkSize = size };
        }

        if (ConfigurationValues.ReadInt32(section, "ChunkOverlap", 0) is { } overlap)
        {
            options = options with { ChunkOverlap = overlap };
        }

        // 上界与属性一致：留给属性去拒绝的话，消息里没有配置键
        if (ConfigurationValues.ReadInt32(section, "Top", 1, KnowledgeSearch.MaxTop) is { } top)
        {
            options = options with { Top = top };
        }

        return options;
    }

    /// <summary>
    /// 读取 http(s) 地址键
    /// </summary>
    /// <remarks>
    /// 缺省或空串返回 <see langword="null"/>，不是绝对的 http 或 https 地址抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="section">键所在的配置节</param>
    /// <param name="key">相对 <paramref name="section"/> 的键</param>
    /// <returns>绝对的 http(s) 地址；没写或为空串时为 <see langword="null"/></returns>
    private static Uri? ReadHttpUrl(IConfigurationSection section, string key)
    {
        var raw = section[key];
        // 没写地址：由具体 Provider 用自己的默认端点
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        return Uri.TryCreate(raw, UriKind.Absolute, out var value) && AIProviderOptions.IsHttpUrl(value)
            ? value
            : throw new ArgumentException($"'{section.Path}:{key}' must be an absolute http or https URL, but the value is '{raw}'.", nameof(section));
    }

    /// <summary>
    /// 读字符串数组节（<c>:0</c>、<c>:1</c>…）
    /// </summary>
    /// <param name="section">数组所在的配置节</param>
    /// <returns>非空白的各项，按配置顺序；没有时为空列表</returns>
    private static List<string> ReadList(IConfigurationSection section)
        => section.GetChildren().Select(static child => child.Value).Where(static value => !string.IsNullOrWhiteSpace(value)).Select(static value => value!).ToList();
}
