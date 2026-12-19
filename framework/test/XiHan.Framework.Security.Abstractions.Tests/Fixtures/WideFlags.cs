// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
