// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// CPU 与内存数量（k8s 数量文法，如 <c>500m</c>、<c>512Mi</c>）
/// </summary>
internal sealed record ResourceQuantities
{
    /// <summary>
    /// CPU
    /// </summary>
    public string? Cpu { get; set; }

    /// <summary>
    /// 内存
    /// </summary>
    public string? Memory { get; set; }
}
