// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
