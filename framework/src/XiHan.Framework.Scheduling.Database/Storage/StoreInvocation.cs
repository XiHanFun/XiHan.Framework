// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;

namespace XiHan.Framework.Scheduling.Database.Storage;

/// <summary>
/// 存储与租约共用的执行方式
/// </summary>
/// <remarks>
/// 每个操作在根提供者的新作用域里经 <see cref="App.InvokeAsync"/> 走完整管道，仓储只能在 Transaction 阶段内使用，动作返回时工作单元提交。动作返回失败时把失败写成调用结果让工作单元回滚；管道自身的失败原样返回；应用不在服务状态时返回 <see cref="SchedulingErrors.StoreUnavailable"/>。管道之外抛出的异常同样归为存储不可达：原因只写异常类型全名（框架异常写它的错误码），完整异常进日志（ADR-0259）
/// </remarks>
internal sealed partial class StoreInvocation
{
    /// <summary>
    /// 调度子系统错误码的前缀
    /// </summary>
    /// <remarks>
    /// 带此前缀的失败是业务语义（作业不存在等），不归为存储不可达
    /// </remarks>
    private const string SchedulingPrefix = "SCHEDULING_";

    /// <summary>
    /// 根服务提供者
    /// </summary>
    /// <remarks>
    /// 每次操作开新作用域
    /// </remarks>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 应用
    /// </summary>
    /// <remarks>
    /// 操作经它的管道执行
    /// </remarks>
    private readonly App _app;

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 记录管道之外抛出的异常：错误本身不带异常的文本
    /// </remarks>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="app">应用，动作经它的调用管道执行</param>
    /// <param name="logger">日志</param>
    public StoreInvocation(IServiceProvider services, App app, ILogger logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// 在新作用域的管道里执行并取回动作的值
    /// </summary>
    /// <typeparam name="T">动作返回值的类型</typeparam>
    /// <param name="action">在管道里执行的动作，参数是本次调用的上下文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>动作的值；动作失败、提交失败或抛出异常时为失败</returns>
    public async ValueTask<Result<T>> RunAsync<T>(Func<InvocationContext, ValueTask<Result<T>>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        Result<T> inner = default;
        Result outcome;
        try
        {
            await using var scope = _services.CreateAsyncScope();
            var context = App.CreateContext(scope.ServiceProvider, cancellationToken);
            // 动作放在管道里执行，由管道的 Transaction 阶段负责提交与回滚
            outcome = await _app.InvokeAsync(context, async ctx =>
            {
                inner = await action(ctx).ConfigureAwait(false);
                // 动作失败时把失败写成调用结果：Transaction 阶段据此回滚，本次写入一条也不落库
                if (inner.IsFailure)
                {
                    ctx.SetOutcome(Result.Failure(inner.Error!));
                }
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 应用不在服务状态时 InvokeAsync 直接抛出：那是预期的状态，不是故障，不记日志
            // 其余异常在管道内已被转成 Unexpected 结果，这里只剩调用管道前后的意外，完整异常进日志
            if (exception is not FrameworkException { Code: KernelErrors.InvalidAppState })
            {
                LogInvocationFailed(_logger, exception);
            }

            return Unavailable(exception);
        }

        // 取消不以失败结果掩盖：调用方按异步约定收到 OperationCanceledException
        cancellationToken.ThrowIfCancellationRequested();
        return outcome.IsFailure ? Result.Failure<T>(outcome.Error!) : inner;
    }

    /// <summary>
    /// 在新作用域的管道里执行没有返回值的动作
    /// </summary>
    /// <param name="action">在管道里执行的动作，参数是本次调用的上下文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>动作成功且已提交为成功，否则为失败</returns>
    public async ValueTask<Result> RunAsync(Func<InvocationContext, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        // 借用带值的版本：成功时补一个占位的值，返回前再去掉
        var result = await RunAsync(async ctx =>
        {
            var outcome = await action(ctx).ConfigureAwait(false);
            return outcome.IsSuccess ? Result.Success(true) : Result.Failure<bool>(outcome.Error!);
        }, cancellationToken).ConfigureAwait(false);
        return result.ToResult();
    }

    /// <summary>
    /// 取当前调用作用域里的仓储
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="context">调用上下文</param>
    /// <returns>作用域内的仓储，参与当前调用的事务</returns>
    public static IRepository<TEntity, string> Repository<TEntity>(InvocationContext context)
        where TEntity : class, IEntity<string>
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Services.GetRequiredService<IRepository<TEntity, string>>();
    }

    /// <summary>
    /// 把失败归为存储不可达
    /// </summary>
    /// <remarks>
    /// 调度子系统自己的错误（作业不存在、运行不存在、已经是存储不可达）原样返回，其余以原错误码为原因、原错误为内部错误包一层
    /// </remarks>
    /// <param name="cause">原错误</param>
    /// <returns>存储不可达的错误，或原样的调度错误</returns>
    public static Error Unavailable(Error cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return cause.Code.StartsWith(SchedulingPrefix, StringComparison.Ordinal)
            ? cause
            : new Error(SchedulingErrors.StoreUnavailable, SchedulingMessages.StoreUnavailable, MessageArguments.Of(("reason", cause.Code)), cause);
    }

    /// <summary>
    /// 把抛出的异常归为存储不可达
    /// </summary>
    /// <remarks>
    /// 框架自己的异常带错误码：以它为原因、它转成的错误为内部错误。其余异常的消息是驱动写的，可能带连接串与主机名：原因只写类型全名，完整异常由调用方记进日志
    /// </remarks>
    /// <param name="exception">异常</param>
    /// <returns>存储不可达的错误</returns>
    public static Error Unavailable(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        // 框架自己的异常：带上它的错误码与转成的错误
        if (exception is FrameworkException framework)
        {
            return new Error(SchedulingErrors.StoreUnavailable, SchedulingMessages.StoreUnavailable, MessageArguments.Of(("reason", framework.Code)), framework.ToError());
        }

        // 其余异常：只带类型名，不带消息
        var type = exception.GetType();
        return new Error(SchedulingErrors.StoreUnavailable, SchedulingMessages.StoreUnavailable, MessageArguments.Of(("reason", type.FullName ?? type.Name)));
    }

    /// <summary>
    /// 失败归为存储不可达，成功原样返回
    /// </summary>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="result">存储操作的结果</param>
    /// <returns>成功原样返回，失败归为存储不可达</returns>
    public static Result<T> OrUnavailable<T>(Result<T> result) => result.IsSuccess ? result : Unavailable(result.Error!);

    /// <summary>
    /// 失败归为存储不可达，成功原样返回
    /// </summary>
    /// <param name="result">存储操作的结果</param>
    /// <returns>成功原样返回，失败归为存储不可达</returns>
    public static Result OrUnavailable(Result result) => result.IsSuccess ? result : Unavailable(result.Error!);

    /// <summary>
    /// 管道之外抛出异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "A scheduling store operation threw outside the pipeline; the store is reported as unavailable.")]
    private static partial void LogInvocationFailed(ILogger logger, Exception exception);
}
