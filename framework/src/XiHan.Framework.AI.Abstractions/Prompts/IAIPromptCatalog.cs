// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Prompts;

/// <summary>
/// 提示词目录：<c>AddAIPrompt</c> 的显式登记（优先）与配置 <c>XiHan:AI:Prompts</c> 的合并
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public interface IAIPromptCatalog
{
    /// <summary>
    /// 按名字查
    /// </summary>
    /// <param name="name">模板名</param>
    /// <returns>对应的模板；没有时无值</returns>
    Maybe<AIPromptTemplate> Find(string name);

    /// <summary>
    /// 全部模板，按名字排序
    /// </summary>
    /// <returns>全部模板</returns>
    IReadOnlyList<AIPromptTemplate> All();
}
