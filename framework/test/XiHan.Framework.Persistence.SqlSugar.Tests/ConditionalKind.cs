// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按条件写入测试用的类别
/// </summary>
public enum ConditionalKind
{
    /// <summary>
    /// 草稿
    /// </summary>
    Draft,

    /// <summary>
    /// 生效
    /// </summary>
    Active,

    /// <summary>
    /// 归档
    /// </summary>
    Archived,
}
