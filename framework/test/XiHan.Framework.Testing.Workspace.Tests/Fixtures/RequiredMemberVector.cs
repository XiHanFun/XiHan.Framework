// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Testing.Workspace.Tests.Fixtures;

/// <summary>
/// 带 <see langword="required"/> 成员与可缺省成员的向量模型
/// </summary>
internal sealed record RequiredMemberVector
{
    /// <summary>
    /// 必须出现在文件里的成员
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 可以不出现的成员
    /// </summary>
    public int Count { get; init; }
}
