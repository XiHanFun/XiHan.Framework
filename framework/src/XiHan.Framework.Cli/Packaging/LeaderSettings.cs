// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 领导选举（Kubernetes Lease）
/// </summary>
internal sealed record LeaderSettings
{
    /// <summary>
    /// Lease 名
    /// </summary>
    public string Lease { get; set; } = string.Empty;
}
