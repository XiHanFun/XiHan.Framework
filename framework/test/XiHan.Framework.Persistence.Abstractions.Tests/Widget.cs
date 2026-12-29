// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// 不实现任何协议的测试实体，用于验证约定对普通实体不生效
/// </summary>
internal sealed class Widget : IEntity<Guid>
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 名称
    /// </summary>
    /// <remarks>
    /// 查询测试按它过滤与排序
    /// </remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 排名
    /// </summary>
    /// <remarks>
    /// 查询测试按它过滤与排序
    /// </remarks>
    public int Rank { get; set; }
}
