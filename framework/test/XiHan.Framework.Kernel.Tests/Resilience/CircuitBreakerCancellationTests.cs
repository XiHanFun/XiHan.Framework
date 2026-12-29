// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Tests.Fixtures;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Tests.Resilience;

/// <summary>
/// 熔断器对取消的归因
/// </summary>
/// <remarks>
/// 与截止时间中间件同一规则：截止令牌已触发即超时、算失败；只有调用方取消时既不算失败也不算成功。下游抛出取消与写下取消结果两条路径相同（ADR-0391）
/// </remarks>
public sealed class CircuitBreakerCancellationTests
{
    /// <summary>
    /// 截止时间距调用开始的时长
    /// </summary>
    private static readonly TimeSpan _deadlineAfter = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerCancellation_IsNotAFailure(bool throws)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        await using var provider = await StartAsync(clock, failureThreshold: 1);
        var gate = provider.GetRequiredService<GateMiddleware>();

        // 带截止时间与不带截止时间各一次：客户端断开不说明下游坏了
        foreach (var withDeadline in new[] { true, false })
        {
            using var caller = new CancellationTokenSource();
            gate.Behavior = async (context, _) =>
            {
                await caller.CancelAsync();
                ReportCancellation(context, throws);
            };
            Assert.Equal(KernelErrors.Cancelled, (await InvokeAsync(provider, withDeadline ? clock.GetUtcNow() + _deadlineAfter : null, caller.Token)).Error?.Code);
        }

        gate.Behavior = static (context, next) => next(context);
        Assert.True((await InvokeAsync(provider)).IsSuccess);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task DeadlineExceeded_IsAFailure_EvenWhenTheCallerAlsoCancels(bool throws, bool callerCancels)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        await using var provider = await StartAsync(clock, failureThreshold: 1);
        using var caller = new CancellationTokenSource();
        provider.GetRequiredService<GateMiddleware>().Behavior = async (context, _) =>
        {
            if (callerCancels)
            {
                await caller.CancelAsync();
            }

            clock.Advance(_deadlineAfter);
            ReportCancellation(context, throws);
        };

        // 截止时间到了：下游太慢，算一次失败，熔断器打开
        Assert.Equal(KernelErrors.DeadlineExceeded, (await InvokeAsync(provider, clock.GetUtcNow() + _deadlineAfter, caller.Token)).Error?.Code);
        Assert.Equal(KernelErrors.CircuitOpen, (await InvokeAsync(provider)).Error?.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HalfOpen_CallerCancellation_ReleasesTheProbe_WithoutClosing(bool throws)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        await using var provider = await StartAsync(clock, failureThreshold: 2);
        var gate = provider.GetRequiredService<GateMiddleware>();
        gate.Behavior = FailUnavailable;
        await InvokeAsync(provider);
        await InvokeAsync(provider);
        Assert.Equal(KernelErrors.CircuitOpen, (await InvokeAsync(provider)).Error?.Code);
        clock.Advance(TimeSpan.FromSeconds(30));

        // 试探途中调用方断开：没有得出结论，让出试探名额
        using var caller = new CancellationTokenSource();
        gate.Behavior = async (context, _) =>
        {
            await caller.CancelAsync();
            ReportCancellation(context, throws);
        };
        Assert.Equal(KernelErrors.Cancelled, (await InvokeAsync(provider, cancellationToken: caller.Token)).Error?.Code);

        // 下一个调用接着试探，一次失败就重新打开：说明仍是半开，没有被当成恢复而关闭（关闭态要连续失败两次）
        gate.Behavior = FailUnavailable;
        Assert.Equal("ECHOES_UNAVAILABLE_001", (await InvokeAsync(provider)).Error?.Code);
        Assert.Equal(KernelErrors.CircuitOpen, (await InvokeAsync(provider)).Error?.Code);
    }

    [Fact]
    public async Task DownstreamCancellation_WithoutAnyTokenFired_IsStillAFailure()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        await using var provider = await StartAsync(clock, failureThreshold: 1);
        // 驱动自己的超时也抛取消异常：两个令牌都没触发，是下游的问题
        provider.GetRequiredService<GateMiddleware>().Behavior = static (_, _) => throw new TaskCanceledException("The driver timed out.");

        await Assert.ThrowsAsync<TaskCanceledException>(() => InvokeAsync(provider, clock.GetUtcNow() + _deadlineAfter));
        Assert.Equal(KernelErrors.CircuitOpen, (await InvokeAsync(provider)).Error?.Code);
    }

    [Fact]
    public async Task DeadlineExceeded_AfterANestedCallOnTheSameContext_IsStillAFailure()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        await using var provider = await StartAsync(clock, failureThreshold: 1);
        var gate = provider.GetRequiredService<GateMiddleware>();
        gate.Behavior = async (context, _) =>
        {
            // 同一个上下文上先嵌套调用一次：它有自己的截止令牌，不能顶掉外层的
            gate.Behavior = static (inner, next) => next(inner);
            Assert.True((await provider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, Request())).IsSuccess);
            clock.Advance(_deadlineAfter);
            ReportCancellation(context, throws: true);
        };

        Assert.Equal(KernelErrors.DeadlineExceeded, (await InvokeAsync(provider, clock.GetUtcNow() + _deadlineAfter)).Error?.Code);
        Assert.Equal(KernelErrors.CircuitOpen, (await InvokeAsync(provider)).Error?.Code);
    }

    /// <summary>
    /// 启动装配了回声特性与 Handle 阶段门闸的应用
    /// </summary>
    /// <param name="clock">时钟，熔断与截止时间都用它</param>
    /// <param name="failureThreshold">连续失败几次打开熔断器</param>
    /// <returns>应用的根容器，门闸可以从中取出</returns>
    private static async Task<ServiceProvider> StartAsync(FakeTimeProvider clock, int failureThreshold)
    {
        var gate = new GateMiddleware();
        var (provider, app) = Hosts.BuildApp(
            b =>
            {
                b.Services.AddSingleton<TimeProvider>(clock);
                b.Services.AddSingleton(gate);
                b.UseFeature(new EchoFeature());
                b.Pipeline.UseInstance(gate, PipelineStage.Handle, Placement.Beginning);
            },
            Hosts.Configuration(("XiHan:Kernel:Resilience:FailureThreshold", failureThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("XiHan:Kernel:Resilience:BreakSeconds", "30")));
        await app.StartAsync(CancellationToken.None);
        return provider;
    }

    /// <summary>
    /// 在新作用域里调用一次回声操作
    /// </summary>
    /// <param name="provider">根容器</param>
    /// <param name="deadline">截止时间；为 <see langword="null"/> 时没有</param>
    /// <param name="cancellationToken">调用方的取消令牌</param>
    /// <returns>操作的响应</returns>
    private static async Task<OperationResponse> InvokeAsync(ServiceProvider provider, DateTimeOffset? deadline = null, CancellationToken cancellationToken = default)
    {
        await using var scope = provider.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Deadline = deadline }, cancellationToken);
        return await provider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, Request());
    }

    /// <summary>
    /// 一次合法的回声请求
    /// </summary>
    /// <returns>操作请求</returns>
    private static OperationRequest Request() => new(EchoOperation.Id, Encoding.UTF8.GetBytes("""{"text":"hi"}"""));

    /// <summary>
    /// 按给定的方式报告取消
    /// </summary>
    /// <param name="context">下游拿到的上下文，它的令牌已触发</param>
    /// <param name="throws">为真时抛出取消异常；为假时写下取消结果（插件运行时的写法）</param>
    private static void ReportCancellation(InvocationContext context, bool throws)
    {
        Assert.True(context.CancellationToken.IsCancellationRequested);
        if (throws)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
        }

        context.SetOutcome(new Error(KernelErrors.Cancelled, KernelMessages.Cancelled));
    }

    /// <summary>
    /// 以不可用结果结束而不进处理器
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="next">下一步，不调用</param>
    /// <returns>已完成的任务</returns>
    private static ValueTask FailUnavailable(InvocationContext context, PipelineStep next)
    {
        context.SetOutcome(Error.Unavailable("ECHOES_UNAVAILABLE_001", "echoes.down"));
        return ValueTask.CompletedTask;
    }
}
