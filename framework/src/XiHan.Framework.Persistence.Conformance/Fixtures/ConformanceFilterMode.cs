// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 金额过滤器给出的条件
/// </summary>
internal enum ConformanceFilterMode
{
    /// <summary>
    /// 不限制
    /// </summary>
    Unrestricted,

    /// <summary>
    /// 金额不超过上限
    /// </summary>
    MaxAmount,

    /// <summary>
    /// 不匹配任何行
    /// </summary>
    Nothing,

    /// <summary>
    /// 返回失败
    /// </summary>
    Fail,
}
