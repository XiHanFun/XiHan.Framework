// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.ObjectStorage.FileSystem.Tests;

/// <summary>
/// 时刻固定、取时刻时先执行一个动作的时钟
/// </summary>
/// <param name="now">固定的时刻</param>
internal sealed class CallbackClock(DateTimeOffset now) : TimeProvider
{
    /// <summary>
    /// 取时刻之前执行的动作
    /// </summary>
    public Action? OnRead { get; set; }

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        OnRead?.Invoke();
        return now;
    }
}
