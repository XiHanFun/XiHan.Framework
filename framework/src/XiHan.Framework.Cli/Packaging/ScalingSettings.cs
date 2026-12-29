// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 自动伸缩（HPA）
/// </summary>
internal sealed record ScalingSettings
{
    /// <summary>
    /// 最少副本
    /// </summary>
    public int Min { get; set; } = 1;

    /// <summary>
    /// 最多副本
    /// </summary>
    public int Max { get; set; } = 1;

    /// <summary>
    /// 目标 CPU 利用率（百分比）
    /// </summary>
    public int CpuPercent { get; set; } = 70;
}
