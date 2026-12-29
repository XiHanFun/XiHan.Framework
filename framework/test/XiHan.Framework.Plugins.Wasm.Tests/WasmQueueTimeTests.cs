// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Plugins.Wasm.Runtime;
using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// 排队时间计入截止时间（<c>spec/plugin/wasm.md</c> §5）
/// </summary>
/// <remarks>
/// 每个插件一个实例、调用串行：第一次调用停在宿主操作里占住实例，后来的调用排在它后面。时间由注入的时钟推进，不受墙钟快慢影响；只有客体开始执行之后的中断按真实时间走
/// </remarks>
public sealed class WasmQueueTimeTests
{
    /// <summary>
    /// 时钟的起点
    /// </summary>
    private static readonly DateTimeOffset _clockStart = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 没有截止时间的调用的时限
    /// </summary>
    private static readonly TimeSpan _callTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 轮到排队的调用时还剩多少时间
    /// </summary>
    /// <remarks>
    /// 长于宿主给排队调用的最短执行时间（1 秒），中断按剩余时间走
    /// </remarks>
    private static readonly TimeSpan _left = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 实例放开之后，最多等排队的调用多久（真实时间）
    /// </summary>
    /// <remarks>
    /// 比剩下的时间长得多、比整个时限短得多：没扣排队时间的实现过了它还在跑
    /// </remarks>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(null)]
    [InlineData(40)]
    public async Task QueuedCall_GetsOnlyTheTimeThatIsLeft(int? deadlineSeconds)
    {
        // 第一次占住实例，第二次轮到时一直空转，只有截止时间能让它停
        using var plugin = Holding("(loop $spin (br $spin)) (unreachable)");
        var clock = new FakeTimeProvider(_clockStart);
        var probe = new CancellationProbe();
        await using var host = await StartAsync(plugin, clock, probe);
        using var release = new CancellationTokenSource();
        var holder = CallAsync(host, null, release.Token);
        await probe.Entered.WaitAsync(_patience);

        // 有截止时间的按截止时间，没有的按调用时限；排队用掉大半，只剩一点
        TimeSpan? limit = deadlineSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
        var queued = CallAsync(host, clock.GetUtcNow() + limit, CancellationToken.None);
        clock.Advance((limit ?? _callTimeout) - _left);
        Assert.False(queued.IsCompleted, "the second call must wait while the first one holds the instance");
        await release.CancelAsync();
        await holder;

        var ended = await Task.WhenAny(queued, Task.Delay(_patience));

        Assert.True(ended == queued, $"the queued call had {_left} left, but was still running {_patience} after it got the instance");
        Assert.Equal(KernelErrors.DeadlineExceeded, (await queued).Outcome.Error?.Code);
    }

    [Fact]
    public async Task HealthyCallThatGetsItsTurnLate_IsNotInterrupted()
    {
        // 轮到时只剩 1 毫秒，客体要算几十毫秒：照剩余时间中断会把正常的实例当成坏的重建，繁忙时一个接一个，直到用完重建次数
        using var plugin = Holding("""
            (local.set 0 (i32.const 200000000))
            (loop $work (local.set 0 (i32.sub (local.get 0) (i32.const 1))) (br_if $work (local.get 0)))
            {ok}
            """);
        var clock = new FakeTimeProvider(_clockStart);
        var probe = new CancellationProbe();
        await using var host = await StartAsync(plugin, clock, probe);
        using var release = new CancellationTokenSource();
        var holder = CallAsync(host, null, release.Token);
        await probe.Entered.WaitAsync(_patience);

        var queued = CallAsync(host, null, CancellationToken.None);
        clock.Advance(_callTimeout - TimeSpan.FromMilliseconds(1));
        await release.CancelAsync();
        await holder;
        var response = await queued.WaitAsync(_patience);

        Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
        Assert.Equal(0, Status(host).Restarts);
    }

    [Fact]
    public async Task CallThatExpiresInTheQueue_NeverEntersTheGuest_AndKeepsTheInstance()
    {
        // 轮到的调用记一条日志再回成功：日志条数就是进入客体的次数
        using var plugin = Holding(EnterAndSucceed);
        var clock = new FakeTimeProvider(_clockStart);
        var probe = new CancellationProbe();
        var logs = new LogCapture();
        await using var host = await StartAsync(plugin, clock, probe, logs);
        using var release = new CancellationTokenSource();
        var holder = CallAsync(host, clock.GetUtcNow() + TimeSpan.FromHours(1), release.Token);
        await probe.Entered.WaitAsync(_patience);

        var queued = CallAsync(host, null, CancellationToken.None);
        clock.Advance(_callTimeout + _left);
        await release.CancelAsync();
        await holder;
        var expired = await queued.WaitAsync(_patience);

        // 码与执行途中超时相同，消息说明调用没有开始
        var error = expired.Outcome.Error;
        Assert.Equal((KernelErrors.DeadlineExceeded, KernelMessages.DeadlineBeforeStart), (error?.Code, error?.MessageKey));
        Assert.Equal(0, Entered(logs));

        // 客体没有运行过，状态没有问题：实例留着，下一次调用照常
        var next = await CallAsync(host, null, CancellationToken.None).WaitAsync(_patience);
        Assert.True(next.Outcome.IsSuccess, next.Outcome.ToString());
        Assert.Equal(1, Entered(logs));
        Assert.Equal(0, Status(host).Restarts);
    }

    [Fact]
    public async Task HookThatExpiresInTheQueue_ClosesTheCall_AndKeepsTheInstance()
    {
        // 插件自己的操作也经过它的钩子：第一次调用占住实例，第二次的 before 钩子排在后面，等过了中间件时限
        using var plugin = Holding(EnterAndSucceed, new JsonArray(new JsonObject { ["middleware"] = "guard", ["stage"] = "observe" }));
        var clock = new FakeTimeProvider(_clockStart);
        var probe = new CancellationProbe();
        var logs = new LogCapture();
        await using var host = await StartAsync(plugin, clock, probe, logs);
        using var release = new CancellationTokenSource();
        var holder = CallAsync(host, null, release.Token);
        await probe.Entered.WaitAsync(_patience);

        var queued = CallAsync(host, null, CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(1));
        await release.CancelAsync();
        await holder;
        var closed = await queued.WaitAsync(_patience);

        // 失败即关闭：操作没有执行；钩子没有运行过，实例留着
        Assert.Equal(KernelErrors.DeadlineExceeded, closed.Outcome.Error?.Code);
        Assert.Equal(0, Entered(logs));
        var next = await CallAsync(host, null, CancellationToken.None).WaitAsync(_patience);
        Assert.True(next.Outcome.IsSuccess, next.Outcome.ToString());
        Assert.Equal(0, Status(host).Restarts);
    }

    [Fact]
    public async Task HealthProbeThatExpiresInTheQueue_SaysNothingAboutTheInstance()
    {
        // 这里一次探测失败就按崩溃重建：探测排在占着实例的调用后面、到时限也没轮到，不能算失败
        using var plugin = Holding(EnterAndSucceed);
        var interval = TimeSpan.FromSeconds(10);
        var clock = new TimerRecordingClock(_clockStart);
        var probe = new CancellationProbe();
        await using var host = await StartAsync(plugin, clock, probe, healthInterval: interval);
        using var release = new CancellationTokenSource();
        var holder = CallAsync(host, null, release.Token);
        await probe.Entered.WaitAsync(_patience);

        // 到了轮询的时刻：探测开始排队，排队的计时器就是它的调用时限
        var waiting = clock.CountTimers(_callTimeout);
        clock.Advance(interval);
        Assert.True(await EchoWasmPluginHost.WaitUntilAsync(() => clock.CountTimers(_callTimeout) > waiting, _patience), "the health probe must wait for the instance");

        // 探测的时限用完：轮询照常排下一轮，不去重建
        var rounds = clock.CountTimers(interval);
        clock.Advance(_callTimeout);
        Assert.True(await EchoWasmPluginHost.WaitUntilAsync(() => clock.CountTimers(interval) > rounds, _patience), "the health loop must go on after a probe that never reached the guest");
        await release.CancelAsync();
        await holder;

        var next = await CallAsync(host, null, CancellationToken.None).WaitAsync(_patience);
        Assert.True(next.Outcome.IsSuccess, next.Outcome.ToString());
        Assert.Equal(0, Status(host).Restarts);
    }

    /// <summary>
    /// 记一条日志再回成功的函数体
    /// </summary>
    private const string EnterAndSucceed = """
        (i32.store (i32.const 60000) (i32.const 0x21544948))
        (call $log (i32.const 2) (i32.const 60000) (i32.const 4))
        {ok}
        """;

    /// <summary>
    /// 第一次调用停在宿主操作里、之后的调用执行 <paramref name="body"/> 的插件
    /// </summary>
    /// <param name="body">第二次起的函数体</param>
    /// <param name="pipeline">插件贡献的中间件；为空时没有</param>
    private static WatPlugin Holding(string body, JsonArray? pipeline = null)
        => WatPlugin.Custom(
            imports: """(import "xihan" "log" (func $log (param i32 i32 i32)))""",
            body: $$"""
                (global.set $calls (i32.add (global.get $calls) (i32.const 1)))
                (if (i32.eq (global.get $calls) (i32.const 1)) (then (drop {callback}) (return {ok})))
                {{body}}
                """,
            fields: "(global $calls (mut i32) (i32.const 0))",
            permissions: [WasmHostFunctions.PipelinePermission],
            pipeline: pipeline);

    /// <summary>
    /// 装配这个插件与它回调的宿主操作：操作一直等到被取消
    /// </summary>
    /// <param name="plugin">插件</param>
    /// <param name="clock">宿主的时钟</param>
    /// <param name="probe">宿主操作何时开始等待</param>
    /// <param name="logs">收日志；为空时不收</param>
    /// <param name="healthInterval">健康轮询的间隔；为空时长到推进时钟也碰不到它</param>
    private static Task<TestHost> StartAsync(WatPlugin plugin, FakeTimeProvider clock, CancellationProbe probe, LogCapture? logs = null, TimeSpan? healthInterval = null)
        => TestHost.StartAsync(
            b => b.UseFeature<WasmPluginsFeature>().UseFeature(new StubFeature(TestManifests.Create("xihan.app.pings"))
            {
                OnConfigure = ctx => ctx.AddOperation<WaitOperation, PingRequest, PingResponse>(new OperationContract("pings.create"), PingJsonContext.Default.PingRequest, PingJsonContext.Default.PingResponse),
            }),
            [
                new("XiHan:Plugins:Wasm:Directories:0", plugin.Directory),
                new($"XiHan:Plugins:Wasm:Grants:{WatPlugin.PluginId}:0", WasmHostFunctions.PipelinePermission),
                new("XiHan:Plugins:Wasm:CallTimeoutSeconds", "60"),
                new("XiHan:Plugins:Wasm:HealthIntervalSeconds", (healthInterval ?? TimeSpan.FromDays(1)).TotalSeconds.ToString(CultureInfo.InvariantCulture)),
                // 一次探测失败就重建，不用等满三次
                new("XiHan:Plugins:Wasm:HealthFailures", "1"),
            ],
            services =>
            {
                services.AddSingleton<TimeProvider>(clock).AddSingleton(probe);
                if (logs is not null)
                {
                    services.AddSingleton<ILoggerFactory>(logs);
                }
            });

    /// <summary>
    /// 调用插件唯一的操作
    /// </summary>
    /// <remarks>
    /// 一路同步走到等待实例为止：返回时这次调用已经在排队
    /// </remarks>
    /// <param name="host">宿主</param>
    /// <param name="deadline">截止时间；为空时没有</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task<OperationResponse> CallAsync(TestHost host, DateTimeOffset? deadline, CancellationToken cancellationToken)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Deadline = deadline }, cancellationToken);
        return await scope.ServiceProvider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, new OperationRequest(WatPlugin.Operation, "{}"u8.ToArray()));
    }

    /// <summary>
    /// 第一次之后，客体的操作被进入了几次
    /// </summary>
    /// <param name="logs">收到的日志</param>
    private static int Entered(LogCapture logs) => logs.Entries.Count(static e => e.Message.Contains("HIT!", StringComparison.Ordinal));

    /// <summary>
    /// 插件的诊断快照
    /// </summary>
    /// <param name="host">宿主</param>
    private static WasmPluginStatus Status(TestHost host) => EchoWasmPluginHost.PluginHost(host).FindStatus(WatPlugin.PluginId).ValueOrThrow();
}
