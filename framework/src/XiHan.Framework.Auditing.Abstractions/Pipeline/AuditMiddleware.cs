// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Diagnostics;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Auditing.Abstractions.Pipeline;

/// <summary>
/// Observe 阶段末尾的审计中间件
/// </summary>
/// <remarks>
/// 调用结束后，按显式动作或选择规则决定是否把这次调用写成一条 <see cref="AuditEvent"/>。接收器的故障只记日志，不影响调用结果。主体与租户优先取安全上下文（认证后的 <see cref="Principal"/>、解析后的 <see cref="TenantContext"/>），没有时回退到 Baggage 的 <see cref="BaggageKeys.Principal"/> / <see cref="BaggageKeys.Tenant"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial class AuditMiddleware : IPipelineMiddleware
{
    /// <summary>
    /// 接收器
    /// </summary>
    private readonly IAuditSink _sink;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly AuditingOptions _options;

    /// <summary>
    /// 按操作排除的匹配器
    /// </summary>
    private readonly AuditExclusions _exclusions;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="sink">审计事件的接收器，由选中的审计 Provider 提供</param>
    /// <param name="options">选择规则、是否记成功的调用与排除项</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    public AuditMiddleware(IAuditSink sink, AuditingOptions options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _exclusions = new AuditExclusions(options.Exclude);
        _clock =clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = loggerFactory.CreateLogger<AuditMiddleware>();
    }

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);
        // 先执行后面的整条管道，结束后再记审计：这时结果、主体与租户都已确定
        Error? thrown = null;
        try
        {
            await nextStep(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 异常继续向外传给 ObserveMiddleware 处理；这里只记住它，让审计事件能反映失败原因
            thrown = new Error(KernelErrors.Cancelled, KernelMessages.Cancelled);
            throw;
        }
        catch (Exception exception)
        {
            // 其他异常也只记住再抛出；框架异常带着自己的错误码，作为内部错误一并记下
            thrown = Error.Unexpected(KernelErrors.Unexpected, KernelMessages.UnhandledException, null, exception is FrameworkException framework ? framework.ToError() : null);
            throw;
        }
        finally
        {
            // 成功、失败、取消都走到这里，一次调用只记一次
            await RecordAsync(context, thrown).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 决定并写入审计事件
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="thrown">管道抛出的异常换成的错误；正常返回时为 <see langword="null"/></param>
    private async ValueTask RecordAsync(InvocationContext context, Error? thrown)
    {
        // 先确定动作名，它同时决定这次调用要不要记
        var action = ResolveAction(context);
        // 没有动作：既没有显式声明，也没有被选择规则挑中，这次调用不记
        if (action is null)
        {
            return;
        }

        // 结果优先取管道里已写入的；没有写入而又抛出了异常，按异常记失败；正常返回却没写结果视为成功
        Result outcome;
        if (context.FindOutcome().TryGetValue(out var written))
        {
            outcome = written;
        }
        else if (thrown is not null)
        {
            // 管道抛出了异常又没写结果：按异常记失败
            outcome = thrown;
        }
        else
        {
            outcome = Result.Success();
        }

        // 选项关掉了成功调用的审计，只留失败的
        if (outcome.IsSuccess && !_options.IncludeSuccesses)
        {
            return;
        }

        // 主体与租户先看安全上下文：Observe 在 Authenticate 之外、事件在调用结束时构造，认证后的主体与解析后的租户此时都已就绪，
        // 而 HTTP + JWT 这条路上没有中间件写 Baggage；匿名调用或只带 Baggage 的调用（插件协议、消息派发、命令行）再回退到 Baggage。
        // Tenant 阶段裁定过租户就不回退：被它拒绝的调用没有租户，调用方自报的租户只是请求的内容，已在结果的错误参数里（ADR-0191）
        var security = context.GetSecurity();
        var tenantId = security.Tenant?.Id ?? (!context.IsTenantResolved() && context.TryGetBaggage(BaggageKeys.Tenant, out var tenant) ? tenant : null);
        var auditEvent = new AuditEvent
        {
            Timestamp = _clock.GetUtcNow(),
            Action = action,
            Outcome = outcome,
            TraceId = context.TraceId,
            Resource = context.FindAuditResource().TryGetValue(out var resource) ? resource : null,
            PrincipalId = security.Principal.IsAuthenticated ? security.Principal.Id : context.TryGetBaggage(BaggageKeys.Principal, out var principal) ? principal : null,
            TenantId = tenantId,
            Details = context.FindAuditDetails().TryGetValue(out var details) ? details : null,
        };

        // 不带调用的取消令牌：被取消的调用同样要记录。契约规定接收器不抛出（ADR-0147），这里兜住的是实现缺陷，不能让业务调用失败
        try
        {
            await _sink.WriteAsync(auditEvent, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // 丢掉的只是这一条审计：记日志后正常结束，调用方照常拿到业务结果
            LogWriteFailed(_logger, exception, action, context.TraceId);
        }
    }

    /// <summary>
    /// 动作
    /// </summary>
    /// <remarks>
    /// 显式声明优先；否则按选择规则看当前操作，再去掉按操作排除的
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <returns>动作名；这次调用不该记时为 <see langword="null"/></returns>
    private string? ResolveAction(InvocationContext context)
    {
        // 显式动作是代码要求必须留痕的调用（登录、导出），按操作排除只针对按规则挑出的操作，不压掉它
        if (context.FindAuditAction().TryGetValue(out var explicitAction))
        {
            return explicitAction;
        }

        // 没有匹配到操作，也没有显式声明动作：没有可记的对象
        if (!context.FindOperation().TryGetValue(out var operation))
        {
            return null;
        }

        // 按选择规则判断这个操作要不要记：全部都记，或只记受保护的
        var selected = _options.Selection switch
        {
            AuditSelection.All => true,
            // 受保护 = 需要授权：声明了权限码或策略名的操作都算，只用策略保护的操作同样是敏感入口
            AuditSelection.Protected => operation.Contract.Permission is not null || operation.Contract.Policy is not null,
            _ => false,
        };

        return selected && !_exclusions.Excludes(operation.Id) ? operation.Id : null;
    }

    /// <summary>
    /// 接收器写入失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="action">没写成的事件的动作</param>
    /// <param name="traceId">所属调用的 trace-id</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The audit sink failed to record '{Action}' for invocation '{TraceId}'.")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, string action, string traceId);
}
