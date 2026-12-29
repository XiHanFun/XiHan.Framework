// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Tests.Migration;

/// <summary>
/// <see cref="InventoryFixer"/> 在第一遍收集的跨文件事实
/// </summary>
internal sealed class InventoryState
{
    /// <summary>
    /// 原文里用到 <c>LegacyClock</c> 的文件（相对路径）
    /// </summary>
    public List<string> Files { get; } = [];
}
