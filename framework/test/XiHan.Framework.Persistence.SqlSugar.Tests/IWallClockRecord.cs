// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 带 <see cref="DateTime"/> 列的测试实体共有的部分
/// </summary>
public interface IWallClockRecord : IEntity<Guid>
{
    /// <summary>
    /// 标识
    /// </summary>
    new Guid Id { get; set; }

    /// <summary>
    /// 时间
    /// </summary>
    DateTime RecordedAt { get; set; }

    /// <summary>
    /// 可空的时间
    /// </summary>
    DateTime? ClosedAt { get; set; }
}
