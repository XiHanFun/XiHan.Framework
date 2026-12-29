// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Resilience;

/// <summary>
/// Resilience 阶段的内置中间件（在 <see cref="DeadlineMiddleware"/> 之后）
/// </summary>
/// <remarks>
/// 对带操作描述的调用按 <see cref="ResilienceOptions"/> 施加熔断、固定窗口限流与并发上限，拒绝以 UNAVAILABLE 种类的结果返回（<see cref="KernelErrors.CircuitOpen"/>、<see cref="KernelErrors.RateLimited"/>、<see cref="KernelErrors.ConcurrencyExceeded"/>），不进后续阶段。限制实例按操作 ID 各一份（登记表有界，所以这里也有界）；没有操作描述的调用（宿主自定义端点、消息派发）不受限
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ResilienceMiddleware : IPipelineMiddleware, IDisposable
{
    /// <summary>
    /// 熔断器计为失败的错误码 KIND
    /// </summary>
    /// <remarks>
    /// 下游不可用、超时、意外；校验、不存在、拒绝等是调用方的问题，不算下游坏了
    /// </remarks>
    private static readonly string[] _failureKinds = ["UNAVAILABLE", "TIMEOUT", "UNEXPECTED"];

    /// <summary>
    /// 选项
    /// </summary>
    private readonly ResilienceOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    /// <remarks>
    /// 熔断器据此判定到期
    /// </remarks>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 按操作 ID 的限制实例
    /// </summary>
    private readonly ConcurrentDictionary<string, OperationLimits> _limits = new(StringComparer.Ordinal);

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">弹性选项</param>
    /// <param name="clock">时钟</param>
    public ResilienceMiddleware(ResilienceOptions options, TimeProvider clock)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);
        // 不是操作调用：没有操作 ID 可以对应限制，直接放行
        if (!context.FindOperation().TryGetValue(out var descriptor))
        {
            await nextStep(context).ConfigureAwait(false);
            return;
        }

        // 每个操作首次调用时按策略建一份限制，之后一直共用
        var limits = _limits.GetOrAdd(descriptor.Id, id => OperationLimits.Create(_options.PolicyFor(id), _clock));
        // 这个操作没有配置任何限制
        if (limits.IsEmpty)
        {
            await nextStep(context).ConfigureAwait(false);
            return;
        }

        // 判定顺序：先熔断（打开时连许可都不消耗），再限流，再并发；任一拒绝都不进后续阶段
        var breaker = limits.Breaker;
        var round = 0L;
        // 熔断器打开或试探名额已被占用：快速失败，不再去打不健康的下游
        if (breaker is not null && !breaker.TryEnter(out round, out var retryAfter))
        {
            context.SetOutcome(Error.Unavailable(KernelErrors.CircuitOpen, KernelMessages.CircuitOpen, MessageArguments.Of(("id", descriptor.Id), ("retryAfter", Seconds(retryAfter)))));
            return;
        }

        var admitted = false;
        try
        {
            // 排队等待受调用的取消令牌约束：截止时间到了由 DeadlineMiddleware 按超时结束，不会无限等
            using var rateLease = limits.Rate is { } rate ? await rate.AcquireAsync(1, context.CancellationToken).ConfigureAwait(false) : null;
            // 本窗口的额度与排队位置都用完了：优先取限流器给的等待时长，没有时用窗口长度
            if (rateLease is { IsAcquired: false })
            {
                var wait = rateLease.TryGetMetadata(MetadataName.RetryAfter, out var hint) ? hint : _options.PolicyFor(descriptor.Id).Window;
                context.SetOutcome(Error.Unavailable(KernelErrors.RateLimited, KernelMessages.RateLimited, MessageArguments.Of(("id", descriptor.Id), ("retryAfter", Seconds(wait)))));
                return;
            }

            using var concurrencyLease = limits.Concurrency is { } concurrency ? await concurrency.AcquireAsync(1, context.CancellationToken).ConfigureAwait(false) : null;
            // 同时执行的调用已达上限，排队位置也满了
            if (concurrencyLease is { IsAcquired: false })
            {
                context.SetOutcome(Error.Unavailable(KernelErrors.ConcurrencyExceeded, KernelMessages.ConcurrencyExceeded, MessageArguments.Of(("id", descriptor.Id))));
                return;
            }

            // 全部许可都拿到了：从这里起由执行的结论决定熔断器的状态
            admitted = true;
            await ExecuteAsync(context, nextStep, breaker, round).ConfigureAwait(false);
        }
        finally
        {
            if (!admitted)
            {
                // 放行后没执行到下游（被限流 / 并发拒绝或排队被取消）：半开态把试探名额让出来
                breaker?.Abandon(round);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var limits in _limits.Values)
        {
            limits.Dispose();
        }

        _limits.Clear();
    }

    /// <summary>
    /// 执行下游并把结论记给熔断器
    /// </summary>
    /// <remarks>
    /// 异常与基础设施类失败结果算失败，下游的限流结果不计（ADR-0361），其余算成功。取消按 <see cref="DeadlineMiddleware"/> 的同一规则归因，抛出与写成结果两条路径相同：截止令牌已触发是超时、算失败，只有调用方取消时不计（ADR-0391）
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="nextStep">下一步</param>
    /// <param name="breaker">熔断器；不熔断为 <see langword="null"/></param>
    /// <param name="round">熔断器放行时给的轮次</param>
    private static async ValueTask ExecuteAsync(InvocationContext context, PipelineStep nextStep, CircuitBreaker? breaker, long round)
    {
        // 没有熔断器：不需要看结论
        if (breaker is null)
        {
            await nextStep(context).ConfigureAwait(false);
            return;
        }

        // 进入下游之前取出这一次调用的截止令牌：下游在同一个上下文上嵌套调用时会换成它自己的
        var deadline = context.Find(DeadlineMiddleware.DeadlineTokenKey).ValueOr(CancellationToken.None);
        try
        {
            await nextStep(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (IsCancelledByCaller(context, deadline))
        {
            // 调用方自己放弃了：没有得出下游是否健康的结论，半开态让出试探名额
            breaker.Abandon(round);
            throw;
        }
        catch
        {
            // 其余异常是最明确的失败信号，超时与下游自己的取消也在内；记完再原样抛给外层翻译
            breaker.RecordFailure(round);
            throw;
        }

        // 没有抛出异常，再看管道写下的结果
        var error = context.FindOutcome().TryGetValue(out var outcome) ? outcome.Error : null;
        if (error is not null && string.Equals(error.Code, KernelErrors.RateLimited, StringComparison.Ordinal))
        {
            // 下游的分区限流挡下了调用方：额度用超与下游是否健康无关，既不算失败也不算成功；半开态让出试探名额，由下一个调用接着试探
            breaker.Abandon(round);
        }
        else if (IsCancelled(error) && IsCancelledByCaller(context, deadline))
        {
            // 下游接住调用方的取消、写成了取消结果：与抛出来的一样不计
            breaker.Abandon(round);
        }
        else if (error is not null && (IsInfrastructureFailure(error) || (IsCancelled(error) && deadline.IsCancellationRequested)))
        {
            // 下游不可用、意外错误或超时：算一次失败；写成取消结果而截止时间已到的，外层会改报超时，这里按超时算
            breaker.RecordFailure(round);
        }
        else
        {
            // 成功，或校验、拒绝这类与下游健康无关的失败：都说明下游能正常应答
            breaker.RecordSuccess(round);
        }
    }

    /// <summary>
    /// 错误是否属于熔断器关心的基础设施类失败（按错误码的 KIND 段）
    /// </summary>
    /// <param name="error">调用结果里的错误</param>
    /// <returns>说明下游不健康为真</returns>
    private static bool IsInfrastructureFailure(Error error)
        => Array.IndexOf(_failureKinds, ErrorCode.KindOf(error.Code)) >= 0;

    /// <summary>
    /// 错误是否是取消
    /// </summary>
    /// <param name="error">调用结果里的错误；成功为 <see langword="null"/></param>
    /// <returns>错误码是 <see cref="KernelErrors.Cancelled"/> 为真</returns>
    private static bool IsCancelled(Error? error)
        => string.Equals(error?.Code, KernelErrors.Cancelled, StringComparison.Ordinal);

    /// <summary>
    /// 取消是否只由调用方触发
    /// </summary>
    /// <param name="context">调用上下文，令牌由调用方的取消与截止时间链接而成</param>
    /// <param name="deadline">截止令牌；没有截止时间时是不会触发的令牌</param>
    /// <returns>调用方取消而截止时间没到为真；两个都触发按超时算，为假</returns>
    private static bool IsCancelledByCaller(InvocationContext context, CancellationToken deadline)
        => context.CancellationToken.IsCancellationRequested && !deadline.IsCancellationRequested;

    /// <summary>
    /// 时长按秒向上取整（至少 1 秒），作为 <c>retryAfter</c> 参数
    /// </summary>
    /// <param name="duration">等待时长</param>
    /// <returns>秒数，至少为 1</returns>
    private static int Seconds(TimeSpan duration) => Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds));
}
