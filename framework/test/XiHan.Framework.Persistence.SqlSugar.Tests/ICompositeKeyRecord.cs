// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 主键由几列组成的测试实体共有的部分
/// </summary>
public interface ICompositeKeyRecord : IEntity<Guid>
{
    /// <summary>
    /// 标识，主键的一列
    /// </summary>
    new Guid Id { get; set; }

    /// <summary>
    /// 名字，不在主键里
    /// </summary>
    string Name { get; set; }
}
