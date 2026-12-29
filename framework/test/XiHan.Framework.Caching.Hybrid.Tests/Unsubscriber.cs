// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Caching.Hybrid.Tests;

/// <summary>
/// 释放时退订
/// </summary>
internal sealed class Unsubscriber(Action unsubscribe) : IDisposable
{
    /// <inheritdoc />
    public void Dispose() => unsubscribe();
}
