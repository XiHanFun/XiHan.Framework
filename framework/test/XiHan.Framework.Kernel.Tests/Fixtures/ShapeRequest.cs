// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 枚举载荷用例的请求
/// </summary>
/// <param name="Level">级别</param>
/// <param name="Mode">模式</param>
/// <param name="Levels">级别列表</param>
/// <param name="Count">数量</param>
internal sealed record ShapeRequest(ShapeLevel Level, ShapeMode Mode, List<ShapeLevel>? Levels, int Count);
