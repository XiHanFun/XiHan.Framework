// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 读值时经过 <see cref="SplitWindowGate"/> 的按月分表实体
/// </summary>
/// <remarks>
/// 读 <see cref="Text"/> 时交给闸门判断是否停住；闸门不是公开属性，不映射到列
/// </remarks>
[SugarTable("gated_split_records_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
public sealed class GatedSplitRecord : IEntity<Guid>
{
    /// <summary>
    /// 内容
    /// </summary>
    private string _text = string.Empty;

    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 记录时刻（UTC）
    /// </summary>
    /// <remarks>
    /// SqlSugar 据此决定落在哪张分表
    /// </remarks>
    [SplitField]
    public DateTime RecordedAt { get; set; }

    /// <summary>
    /// 内容
    /// </summary>
    /// <remarks>
    /// 读取时先经过闸门
    /// </remarks>
    public string Text
    {
        get
        {
            Gate?.OnRead();
            return _text;
        }

        set => _text = value;
    }

    /// <summary>
    /// 读值时经过的闸门
    /// </summary>
    internal SplitWindowGate? Gate { get; init; }
}
