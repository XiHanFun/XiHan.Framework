// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 把文档正文切成块
/// </summary>
/// <remarks>
/// 默认 <see cref="FixedWindowChunkingStrategy"/>，应用可替换
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IChunkingStrategy
{
    /// <summary>
    /// 切块
    /// </summary>
    /// <remarks>
    /// 空白文本返回空列表
    /// </remarks>
    /// <param name="text">文档正文</param>
    /// <param name="options">切块选项：块的大小与相邻块的重叠</param>
    /// <returns>按原文顺序排列的块</returns>
    IReadOnlyList<string> Chunk(string text, ChunkingOptions options);
}
