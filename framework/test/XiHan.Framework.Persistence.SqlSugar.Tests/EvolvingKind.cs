// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 演进用例的枚举：没有零值成员，验证缺省值取的是 CLR 缺省（0）而不是第一个成员
/// </summary>
public enum EvolvingKind
{
    /// <summary>
    /// 一
    /// </summary>
    One = 1,

    /// <summary>
    /// 二
    /// </summary>
    Two = 2,
}
