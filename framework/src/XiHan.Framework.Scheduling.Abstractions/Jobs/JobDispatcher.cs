// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Jobs;

/// <summary>
/// 把一次运行变成一次内核调用
/// </summary>
/// <remarks>
/// 新作用域、新上下文（关联 ID = 运行 ID），经完整管道执行作业；失败或异常都是调用结果
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class JobDispatcher
{
    /// <summary>
    /// 调用上下文里存放当前运行的键
    /// </summary>
    private static readonly ContextItemKey<JobRun> _runKey = new("xihan.scheduling.run");

    /// <summary>
    /// 根服务提供者
    /// </summary>
    /// <remarks>
    /// 每次运行从它创建新作用域
    /// </remarks>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 应用
    /// </summary>
    /// <remarks>
    /// 运行经它的完整管道执行
    /// </remarks>
    private readonly App _app;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="app">应用，运行经它的调用管道执行</param>
    public JobDispatcher(IServiceProvider services, App app)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _app = app ?? throw new ArgumentNullException(nameof(app));
    }

    /// <summary>
    /// 读取本次调用正在执行的运行
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>正在执行的运行；不是由调度器发起的调用为无值</returns>
    public static Maybe<JobRun> FindRun(InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Find(_runKey);
    }

    /// <summary>
    /// 执行一次运行：<paramref name="jobType"/> 是已登记的作业类型（作用域服务）
    /// </summary>
    /// <param name="run">要执行的运行</param>
    /// <param name="jobType">作业类型，须已登记为作用域服务</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业返回的结果，或由异常翻译成的失败；令牌取消时可能抛出取消异常</returns>
    public async ValueTask<Result> DispatchAsync(JobRun run, Type jobType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(jobType);
        // 每次运行一个新作用域与新调用上下文：运行 ID 作为关联 ID，便于在日志与追踪里串起一次运行
        await using var scope = _services.CreateAsyncScope();
        var baggage = new Dictionary<string, string>(StringComparer.Ordinal) { [BaggageKeys.Correlation] = run.Id };
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Baggage = baggage }, cancellationToken);
        // 把运行放进上下文：作业里经 FindRun 能取回它；来源标成作业，供管道与审计区分入口
        context.Set(_runKey, run);
        context.SetOrigin(new InvocationOrigin { Protocol = InvocationProtocols.Job, Target = run.Name.Value });
        try
        {
            // 经应用的调用管道执行，作业与普通操作走同一套中间件
            return await _app.InvokeAsync(context, async ctx =>
            {
                var job = (IJob)ctx.Services.GetRequiredService(jobType);
                var result = await job.RunAsync(run, ctx).ConfigureAwait(false);
                // 作业返回失败：写进上下文的结局，让管道里的中间件按失败处理，而不是当作正常返回
                if (result.IsFailure)
                {
                    ctx.SetOutcome(result);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 令牌已取消引起的取消异常：原样抛出，由调度引擎归类成取消或超时
            throw;
        }
        catch (Exception exception)
        {
            // 管道外（如上下文构造、应用未就绪）抛出的异常也翻译为运行失败，调度器据此记录状态
            return Error.Unexpected(SchedulingErrors.JobFailed, SchedulingMessages.JobFailed, details: MessageArguments.Of(("name", run.Name.Value), ("reason", exception.Message)));
        }
    }
}
