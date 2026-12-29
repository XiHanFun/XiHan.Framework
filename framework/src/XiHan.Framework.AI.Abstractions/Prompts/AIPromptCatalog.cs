// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Prompts;

/// <summary>
/// 提示词目录的实现（单例）
/// </summary>
internal sealed class AIPromptCatalog : IAIPromptCatalog
{
    /// <summary>
    /// 名字 → 模板
    /// </summary>
    private readonly SortedDictionary<string, AIPromptTemplate> _templates = new(StringComparer.Ordinal);

    /// <summary>
    /// 创建：先放配置里的，再用显式登记覆盖
    /// </summary>
    /// <param name="options">AI 子系统选项，其中的 <c>Prompts</c> 是配置里的模板</param>
    /// <param name="registered">应用用 <c>AddAIPrompt</c> 登记的模板</param>
    public AIPromptCatalog(AIOptions options, IEnumerable<AIPromptTemplate> registered)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registered);
        // 先放配置里的；同名的后写覆盖先写
        foreach (var template in options.Prompts)
        {
            _templates[template.Name] = template;
        }

        // 再放代码里登记的，与配置同名时以它为准
        foreach (var template in registered)
        {
            _templates[template.Name] = template;
        }
    }

    /// <inheritdoc />
    public Maybe<AIPromptTemplate> Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _templates.TryGetValue(name, out var template) ? Maybe.Some(template) : Maybe.None<AIPromptTemplate>();
    }

    /// <inheritdoc />
    public IReadOnlyList<AIPromptTemplate> All() => _templates.Values.ToList();
}
