// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// profile 请求里的嵌套对象
/// </summary>
internal sealed class VectorProfileInner
{
    /// <summary>
    /// 必填的 64 位整数
    /// </summary>
    public required long N { get; set; }
}
