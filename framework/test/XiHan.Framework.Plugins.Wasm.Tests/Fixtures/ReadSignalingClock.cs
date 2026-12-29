// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

/// <summary>
/// 每次读取当前时刻都先通知用例的系统时钟
/// </summary>
internal sealed class ReadSignalingClock : TimeProvider
{
    /// <summary>
    /// 读取之前要做的事
    /// </summary>
    /// <remarks>
    /// 在读时钟的线程上同步执行；为空时什么都不做
    /// </remarks>
    public Action? Read { get; set; }

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        Read?.Invoke();
        return base.GetUtcNow();
    }
}
