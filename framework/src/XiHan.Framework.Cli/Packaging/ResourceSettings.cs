// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 资源请求与上限
/// </summary>
internal sealed record ResourceSettings
{
    /// <summary>
    /// 请求
    /// </summary>
    public ResourceQuantities? Requests { get; set; }

    /// <summary>
    /// 上限
    /// </summary>
    public ResourceQuantities? Limits { get; set; }
}
