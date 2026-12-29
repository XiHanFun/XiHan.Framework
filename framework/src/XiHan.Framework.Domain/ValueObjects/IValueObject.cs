// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Domain.ValueObjects;

/// <summary>
/// 值对象标记
/// </summary>
/// <remarks>
/// 用 <c>record</c> 声明以获得值相等
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IValueObject;
