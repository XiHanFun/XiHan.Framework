// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.ComponentModel.DataAnnotations;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按月分表、分表字段也在主键里的实体
/// </summary>
[SugarTable("split_timed_keys_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
public sealed class SplitTimedKeyRecord : ICompositeKeyRecord
{
    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <summary>
    /// 记录时刻（UTC），决定落在哪张分表，也是主键的一列
    /// </summary>
    [SplitField]
    [SugarColumn(IsPrimaryKey = true)]
    public DateTime RecordedAt { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;
}
