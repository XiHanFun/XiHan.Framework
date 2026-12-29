// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 切块选项：块大小与相邻块的重叠（字符，按 Unicode 码位计）
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record ChunkingOptions
{
    /// <summary>
    /// 块大小
    /// </summary>
    /// <remarks>
    /// 默认 1000
    /// </remarks>
    public int MaxChunkSize
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The chunk size must be at least 1.");
    } = 1000;

    /// <summary>
    /// 重叠
    /// </summary>
    /// <remarks>
    /// 默认 100，实际裁到 <c>[0, MaxChunkSize − 1]</c>
    /// </remarks>
    public int Overlap
    {
        get => field;
        init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The overlap must not be negative.");
    } = 100;
}
