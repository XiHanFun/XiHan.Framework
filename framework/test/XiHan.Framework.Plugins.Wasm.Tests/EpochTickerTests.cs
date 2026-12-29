// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Wasmtime;
using XiHan.Framework.Plugins.Wasm.Runtime;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// epoch 计时器的间隔范围与停止
/// </summary>
/// <remarks>
/// 到点中断客体的行为在 <see cref="WasmDeadlineTests"/>
/// </remarks>
public sealed class EpochTickerTests
{
    [Theory]
    [InlineData(0.5)]
    [InlineData(2147483648d)]
    public void Interval_OutsideTheSupportedRange_IsRejected(double milliseconds)
    {
        using var engine = new Engine();

        Assert.Throws<ArgumentOutOfRangeException>("interval", () => new EpochTicker(engine, TimeSpan.FromMilliseconds(milliseconds)));
    }

    [Fact]
    public async Task Dispose_DoesNotWaitOutTheInterval_AndCanBeRepeated()
    {
        using var engine = new Engine();
        var ticker = new EpochTicker(engine, TimeSpan.FromHours(1));

        await Task.Run(ticker.Dispose).WaitAsync(TimeSpan.FromSeconds(10));

        ticker.Dispose();
    }
}
