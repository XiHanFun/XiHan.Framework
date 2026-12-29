// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Wasm.Runtime;
using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// 宿主导入 <c>xihan.invoke</c> / <c>xihan.publish</c> 的权限（<c>spec/plugin/wasm.md</c> §4）
/// </summary>
/// <remarks>
/// 以现场生成的 WAT 插件驱动：清单声明的权限与宿主授予分别可控
/// </remarks>
public sealed class WasmCallbackTests
{
    [Fact]
    public async Task Invoke_IsDenied_WhenThePermissionIsGrantedButNotDeclared()
    {
        using var undeclared = WatPlugin.Invoking("pings.create", []);
        await using (var host = await StartAsync(undeclared, [WasmHostFunctions.PipelinePermission]))
        {
            Assert.Equal(LifecycleState.Ready, EchoWasmPluginHost.PluginHost(host).FindStatus(WatPlugin.PluginId).ValueOrThrow().Status.State);

            var response = await CallAsync(host);

            Assert.Equal(PluginErrors.CallbackDenied, response.Outcome.Error?.Code);
        }

        // 对照：声明且授予时回调以插件身份执行
        using var declared = WatPlugin.Invoking("pings.create", [WasmHostFunctions.PipelinePermission]);
        await using (var host = await StartAsync(declared, [WasmHostFunctions.PipelinePermission]))
        {
            var response = await CallAsync(host);

            Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
            Assert.Equal(WatPlugin.PluginId, EchoWasmPluginHost.Payload(response).GetProperty("principal").GetString());
        }
    }

    [Fact]
    public async Task Publish_IsDenied_WhenThePermissionIsGrantedButNotDeclared()
    {
        using var undeclared = WatPlugin.Publishing("wat.events", []);
        var denied = new ProbePublisher();
        await using (var host = await StartAsync(undeclared, [WasmHostFunctions.MessagingPermission], services: s => s.AddSingleton<IMessagePublisher>(denied)))
        {
            var response = await CallAsync(host);

            // 插件丢弃 xihan.publish 的应答、回成功；发布是否发生看发布器（回调在导入函数返回前同步完成）
            Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
            Assert.Equal(0, denied.Published);
        }

        using var declared = WatPlugin.Publishing("wat.events", [WasmHostFunctions.MessagingPermission]);
        var allowed = new ProbePublisher();
        await using (var host = await StartAsync(declared, [WasmHostFunctions.MessagingPermission], services: s => s.AddSingleton<IMessagePublisher>(allowed)))
        {
            var response = await CallAsync(host);

            Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
            Assert.Equal(1, allowed.Published);
        }
    }

    [Fact]
    public async Task Invoke_IsBoundByTheOuterDeadline_WhenTheRequestCarriesNone()
    {
        // 插件经 xihan.invoke 调用一直等待的宿主操作，请求里没有截止时间：新调用要随外层调用在截止时间被取消（wasm.md §4）
        // 截止时间按注入的时钟判定，宿主操作开始等待之后才推进时钟，不受墙钟快慢影响；回调上下文的截止时间必须就是外层的那一个
        var clock = new FakeTimeProvider(_clockStart);
        var probe = new CancellationProbe();
        using var plugin = WatPlugin.Invoking("waits.create", [WasmHostFunctions.PipelinePermission]);
        await using var host = await StartAsync(plugin, [WasmHostFunctions.PipelinePermission], ctx =>
        {
            ctx.Services.AddSingleton(probe);
            ctx.AddOperation<WaitOperation, PingRequest, PingResponse>(new OperationContract("waits.create"), PingJsonContext.Default.PingRequest, PingJsonContext.Default.PingResponse);
        }, s => s.AddSingleton<TimeProvider>(clock));
        var deadline = clock.GetUtcNow() + _deadlineAfter;

        var call = CallAsync(host, deadline);
        await WaitUntilEnteredAsync(probe, call);
        Assert.Equal(deadline, probe.Deadline);
        clock.Advance(_deadlineAfter);
        var response = await call.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(KernelErrors.DeadlineExceeded, response.Outcome.Error?.Code);
        Assert.True(await probe.Observed.WaitAsync(TimeSpan.FromSeconds(30)), "the host operation behind xihan.invoke must be cancelled at the outer deadline");
    }

    [Theory]
    [InlineData(false, KernelErrors.Cancelled)]
    [InlineData(true, KernelErrors.DeadlineExceeded)]
    public async Task Invoke_CancelledByTheCallerWhileTheCallbackWaits_IsATimeoutOnlyOnceTheDeadlineIsReached(bool deadlineReached, string expected)
    {
        // 调用方在插件的回调等待期间取消：截止时间没到是取消；截止时间先到、调用方随后也取消，仍是超时（RFC-0004，ADR-0092）
        // 运行时原样返回插件写下的结果、不按时钟改写，回调交给插件的结果与外层由截止时间中间件按截止令牌归因
        var clock = new FakeTimeProvider(_clockStart);
        var probe = new CancellationProbe();
        using var plugin = WatPlugin.Invoking("waits.create", [WasmHostFunctions.PipelinePermission]);
        await using var host = await StartAsync(plugin, [WasmHostFunctions.PipelinePermission], ctx =>
        {
            ctx.Services.AddSingleton(probe);
            ctx.AddOperation<WaitOperation, PingRequest, PingResponse>(new OperationContract("waits.create"), PingJsonContext.Default.PingRequest, PingJsonContext.Default.PingResponse);
        }, s => s.AddSingleton<TimeProvider>(clock));
        using var caller = new CancellationTokenSource();
        await using var scope = host.Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Deadline = clock.GetUtcNow() + _deadlineAfter }, caller.Token);
        var call = scope.ServiceProvider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, new OperationRequest(WatPlugin.Operation, Encoding.UTF8.GetBytes("{}"))).AsTask();

        await WaitUntilEnteredAsync(probe, call);
        if (deadlineReached)
        {
            clock.Advance(_deadlineAfter);
        }

        await caller.CancelAsync();
        var response = await call.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(expected, response.Outcome.Error?.Code);
        Assert.True(await probe.Observed.WaitAsync(TimeSpan.FromSeconds(30)), "the host operation behind xihan.invoke must be cancelled with the outer call");
    }

    [Fact]
    public async Task Publish_IsBoundByTheOuterDeadline()
    {
        // 截止时间按注入的时钟判定：发布器开始等待之后才推进时钟。用墙钟的 300 毫秒时，调用在机器繁忙时可能还没走到 xihan.publish
        // 就过了截止时间，回调按超时直接返回、不调发布器（CI 上 Published 为 0 的那次失败）
        var clock = new FakeTimeProvider(_clockStart);
        var probe = new CancellationProbe();
        var publisher = new ProbePublisher(probe);
        using var plugin = WatPlugin.Publishing("wat.events", [WasmHostFunctions.MessagingPermission]);
        await using var host = await StartAsync(plugin, [WasmHostFunctions.MessagingPermission], services: s =>
        {
            s.AddSingleton<IMessagePublisher>(publisher);
            s.AddSingleton<TimeProvider>(clock);
        });

        var call = CallAsync(host, clock.GetUtcNow() + _deadlineAfter);
        await WaitUntilEnteredAsync(probe, call);
        clock.Advance(_deadlineAfter);
        await call.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, publisher.Published);
        Assert.True(await probe.Observed.WaitAsync(TimeSpan.FromSeconds(30)), "xihan.publish must be cancelled at the outer deadline");
    }

    /// <summary>
    /// 注入时钟的起点：远离墙钟，宿主若有哪处仍按墙钟计时，截止时间的判定就对不上
    /// </summary>
    private static readonly DateTimeOffset _clockStart = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 截止时间距调用开始的时长
    /// </summary>
    /// <remarks>
    /// 短于调用时限（缺省 30 秒），回调受外层截止时间约束而不是受调用时限约束
    /// </remarks>
    private static readonly TimeSpan _deadlineAfter = TimeSpan.FromSeconds(20);

    /// <summary>
    /// 等到回调到达宿主、开始等待
    /// </summary>
    /// <remarks>
    /// 调用先结束说明回调没有到达，带上调用结果失败
    /// </remarks>
    private static async Task WaitUntilEnteredAsync(CancellationProbe probe, Task<OperationResponse> call)
    {
        var first = await Task.WhenAny(probe.Entered, call).WaitAsync(TimeSpan.FromSeconds(30));
        if (first != probe.Entered)
        {
            Assert.Fail($"The call ended before its callback reached the host: {(await call).Outcome}.");
        }
    }

    /// <summary>
    /// 只装配 Wasm 插件特性与宿主侧 pings.create 的宿主
    /// </summary>
    private static Task<TestHost> StartAsync(WatPlugin plugin, IReadOnlyList<string> grants, Action<FeatureContext>? configure = null, Action<IServiceCollection>? services = null)
    {
        var configuration = new List<KeyValuePair<string, string?>>
        {
            new("XiHan:Plugins:Wasm:Directories:0", plugin.Directory),
            new("XiHan:Plugins:Wasm:EpochIntervalMilliseconds", "5"),
        };
        configuration.AddRange(grants.Select(static (grant, index) => new KeyValuePair<string, string?>($"XiHan:Plugins:Wasm:Grants:{WatPlugin.PluginId}:{index}", grant)));
        return TestHost.StartAsync(
            b => b.UseFeature<WasmPluginsFeature>().UseFeature(new StubFeature(TestManifests.Create("xihan.app.pings"))
            {
                OnConfigure = ctx =>
                {
                    ctx.AddOperation<PingOperation, PingRequest, PingResponse>(new OperationContract("pings.create"), PingJsonContext.Default.PingRequest, PingJsonContext.Default.PingResponse);
                    configure?.Invoke(ctx);
                },
            }),
            configuration,
            services);
    }

    /// <summary>
    /// 调用插件唯一的操作
    /// </summary>
    private static async Task<OperationResponse> CallAsync(TestHost host, DateTimeOffset? deadline = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Deadline = deadline }, CancellationToken.None);
        return await scope.ServiceProvider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, new OperationRequest(WatPlugin.Operation, Encoding.UTF8.GetBytes("{}")));
    }
}
