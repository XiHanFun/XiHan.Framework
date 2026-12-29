// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Security.Abstractions.Tests.Fixtures;

/// <summary>
/// 取值超出 <see cref="long"/> 的枚举
/// </summary>
internal enum WideFlags : ulong
{
    /// <summary>
    /// 没有标志
    /// </summary>
    None = 0,

    /// <summary>
    /// 全部标志
    /// </summary>
    All = ulong.MaxValue,
}
