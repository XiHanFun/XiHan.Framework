// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按条件写入测试用的实体，各种类型的列各一个
/// </summary>
[SugarTable("conditional_record")]
public sealed class ConditionalRecord : IEntity<Guid>, IHasModificationTime, IHasConcurrencyStamp
{
    /// <summary>
    /// 标识
    /// </summary>
    public Guid Id { get; init; }

    /// <summary>
    /// 名称，列名与属性名不同
    /// </summary>
    [StringLength(100)]
    [SugarColumn(ColumnName = "display_name")]
    public string Name { get; set; } = "unnamed";

    /// <summary>
    /// 金额
    /// </summary>
    public int Amount { get; set; }

    /// <summary>
    /// 可空的整数
    /// </summary>
    public int? Score { get; set; }

    /// <summary>
    /// 布尔
    /// </summary>
    public bool Flag { get; set; }

    /// <summary>
    /// 另一个布尔
    /// </summary>
    public bool Other { get; set; }

    /// <summary>
    /// 可空的布尔
    /// </summary>
    public bool? Maybe { get; set; }

    /// <summary>
    /// 类别
    /// </summary>
    public ConditionalKind Kind { get; set; }

    /// <summary>
    /// 小数
    /// </summary>
    public decimal Price { get; set; }

    /// <summary>
    /// 时刻
    /// </summary>
    public DateTimeOffset StartsAt { get; set; }

    /// <summary>
    /// 可空的时刻
    /// </summary>
    public DateTimeOffset? EndsAt { get; set; }

    /// <summary>
    /// 可空的文本
    /// </summary>
    public string? Note { get; set; }

    /// <summary>
    /// 存成 Json 的对象
    /// </summary>
    [SugarColumn(IsJson = true, IsNullable = true)]
    public ConditionalDetail? Detail { get; set; }

    /// <summary>
    /// 修改人，由写库回调填
    /// </summary>
    public string? UpdatedBy { get; set; }

    /// <summary>
    /// 来源，更新时不写
    /// </summary>
    [SugarColumn(IsOnlyIgnoreUpdate = true)]
    public string Origin { get; set; } = "seed";

    /// <summary>
    /// 不映射成列
    /// </summary>
    [SugarColumn(IsIgnore = true)]
    public string Title { get; set; } = string.Empty;

    /// <inheritdoc />
    public DateTimeOffset? ModifiedAt { get; set; }

    /// <inheritdoc />
    public string ConcurrencyStamp { get; set; } = string.Empty;
}
