// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// 首次调用在按需启动插件的中途被取消
/// </summary>
/// <remarks>
/// <c>spec/plugin/lifecycle.md</c> §2：每个实例都要依次走握手、<c>Configure</c>、<c>Start</c>。半途的实例留着，下一次调用就会跳过握手，或对已经配置过的实例再配置一遍
/// </remarks>
public sealed class WasmActivationCancellationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task CancelledHalfway_DropsTheInstance_AndTheNextCallStartsFromTheHandshake(int step)
    {
        using var plugin = WatPlugin.Lazy();
        using var logs = new LogCapture();
        using var cancellation = new CancellationTokenSource();
        var clock = new ReadSignalingClock();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<WasmPluginsFeature>(),
            [new("XiHan:Plugins:Wasm:Directories:0", plugin.Directory), new("XiHan:Plugins:Wasm:EpochIntervalMilliseconds", "5")],
            s => s.AddSingleton<TimeProvider>(clock).AddSingleton<ILoggerFactory>(new LoggerFactory([logs])));
        var plugins = EchoWasmPluginHost.PluginHost(host);
        Assert.Equal(LifecycleState.Resolved, plugins.FindStatus(WatPlugin.PluginId).ValueOrThrow().Status.State);

        // 实例建好之后，每次导出调用读两次时钟：进入时算截止时间，开始执行时算还剩多少。在第 step 次调用进入时取消，正好落在握手（1）、配置（2）或启动（3）之前
        var reads = 0;
        clock.Read = () =>
        {
            if (plugins.FindStatus(WatPlugin.PluginId).ValueOrThrow().AbiVersion is not null && ++reads == (2 * step) - 1)
            {
                cancellation.Cancel();
            }
        };
        var request = new OperationRequest(WatPlugin.Operation, Encoding.UTF8.GetBytes("{}"));
        var cancelled = await Record.ExceptionAsync(async () =>
        {
            var response = await host.InvokeOperationRawAsync(request, null, cancellation.Token);
            Assert.False(response.Outcome.IsSuccess, "The cancelled call must not succeed.");
        });
        Assert.True(cancelled is null or OperationCanceledException, cancelled?.ToString());
        Assert.True(cancellation.IsCancellationRequested);

        // 半途的实例已经丢弃；取消的是调用方，不算插件失败
        var status = plugins.FindStatus(WatPlugin.PluginId).ValueOrThrow();
        Assert.Null(status.AbiVersion);
        Assert.Equal(LifecycleState.Resolved, status.Status.State);
        Assert.Null(status.Status.Error);

        // 下一次调用重新实例化，从握手走起
        clock.Read = null;
        var handshakes = Handshakes(logs);
        var served = await host.InvokeOperationRawAsync(request, null, CancellationToken.None);
        Assert.True(served.Outcome.IsSuccess, served.Outcome.ToString());
        Assert.Equal(handshakes + 1, Handshakes(logs));
        Assert.Equal(LifecycleState.Ready, plugins.FindStatus(WatPlugin.PluginId).ValueOrThrow().Status.State);
    }

    /// <summary>
    /// 日志里记了几次握手
    /// </summary>
    private static int Handshakes(LogCapture logs) => logs.Entries.Count(static e => e.Message.Contains("completed the handshake", StringComparison.Ordinal));
}
