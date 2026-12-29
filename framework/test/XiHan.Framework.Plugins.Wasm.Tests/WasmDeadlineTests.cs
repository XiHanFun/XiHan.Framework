// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// 线程池被占满时，截止时间照样中断客体
/// </summary>
/// <remarks>
/// 插件的调用同步占着线程池线程，写坏的插件多了就能把线程池占满：中断它们的计时不能再依赖线程池
/// </remarks>
[Collection(nameof(ThreadPoolGroup))]
public sealed class WasmDeadlineTests
{
    /// <summary>
    /// 占满线程池之后最多等多久
    /// </summary>
    /// <remarks>
    /// 调用时限是 1 秒，留足慢机器的余量
    /// </remarks>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task SaturatedThreadPool_StillInterruptsTheGuestAtTheDeadline()
    {
        // 先记一条日志说明客体已经在跑，然后一直空转
        using var plugin = WatPlugin.Custom(
            imports: """(import "xihan" "log" (func $log (param i32 i32 i32)))""",
            body: """
                (i32.store (i32.const 60000) (i32.const 0x6e697073))
                (call $log (i32.const 2) (i32.const 60000) (i32.const 4))
                (loop $spin (br $spin))
                (unreachable)
                """);
        var logs = new LogCapture();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<WasmPluginsFeature>(),
            [new("XiHan:Plugins:Wasm:Directories:0", plugin.Directory), new("XiHan:Plugins:Wasm:CallTimeoutSeconds", "1")],
            services => services.AddSingleton<ILoggerFactory>(logs));

        using var interrupted = new ManualResetEventSlim();
        var call = host.InvokeOperationRawAsync(new OperationRequest(WatPlugin.Operation, "{}"u8.ToArray())).AsTask();
        // 在完成调用的那个线程上当场记下，不等线程池
        var observed = call.ContinueWith(_ => interrupted.Set(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Assert.True(await EchoWasmPluginHost.WaitUntilAsync(() => logs.Entries.Any(static e => e.Message.Contains("spin", StringComparison.Ordinal)), TimeSpan.FromSeconds(10)));

        bool inTime;
        bool held;
        var watch = Stopwatch.StartNew();
        using (var pool = new SaturatedThreadPool())
        {
            // 同步等：异步等待的延续同样要排线程池
            inTime = interrupted.Wait(_patience);
            held = pool.IsHeld;
        }

        var elapsed = watch.Elapsed;
        var response = await call;
        await observed;

        Assert.True(held, "the thread pool must stay saturated until the guest is interrupted");
        Assert.True(inTime, $"the guest must be interrupted at the deadline while the thread pool is saturated, but was still running after {elapsed}");
        Assert.Equal(KernelErrors.DeadlineExceeded, response.Outcome.Error?.Code);
    }
}
