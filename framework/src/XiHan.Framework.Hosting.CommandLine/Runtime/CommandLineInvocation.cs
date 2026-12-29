// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Localization.Abstractions.Locales;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;

namespace XiHan.Framework.Hosting.CommandLine.Runtime;

/// <summary>
/// 命令行选项与调用上下文之间的翻译（RFC-0003 的命令行载体映射）
/// </summary>
/// <remarks>
/// <c>--tenant</c>、<c>--correlation</c>、<c>--locale</c> 进 Baggage，<c>--timeout</c>（秒）换算为截止时间，<c>--authorization</c>（或环境变量 <c>XIHAN_AUTHORIZATION</c>）原样进入凭据由 Authenticate 阶段解释
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class CommandLineInvocation
{
    /// <summary>
    /// 凭据的环境变量
    /// </summary>
    /// <remarks>
    /// <c>--authorization</c> 优先
    /// </remarks>
    public const string AuthorizationVariable = "XIHAN_AUTHORIZATION";

    /// <summary>
    /// 被这里消费、不属于操作载荷的选项名
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedOptions = new HashSet<string>(StringComparer.Ordinal) { "json", "data", "authorization", "tenant", "correlation", "locale", "timeout", "help" };

    /// <summary>
    /// 从命令环境构造调用上下文
    /// </summary>
    /// <remarks>
    /// 选项不合法返回 <see cref="CommandLineErrors.UsageInvalid"/>。调用来源记命令行与被调用的操作 ID，没有远端地址与 User-Agent
    /// </remarks>
    /// <param name="context">命令环境</param>
    /// <param name="operationId">被调用的操作 ID，记为调用来源的请求目标</param>
    /// <returns>调用上下文；选项不合法时为用法错误</returns>
    public static Result<InvocationContext> Create(CommandContext context, string operationId)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Create(context, context.Services, operationId);
    }

    /// <summary>
    /// 从命令环境在给定的服务作用域里构造调用上下文
    /// </summary>
    /// <remarks>
    /// 选项映射与 <see cref="Create(CommandContext, string)"/> 相同，服务取自 <paramref name="services"/>：供一条命令里发起多次独立调用的宿主（如 MCP 的 stdio 传输）为每次调用建自己的作用域与上下文，截止时间按构造时刻换算
    /// </remarks>
    /// <param name="context">命令环境</param>
    /// <param name="services">本次调用的服务作用域</param>
    /// <param name="operationId">被调用的操作 ID，记为调用来源的请求目标</param>
    /// <returns>调用上下文；选项不合法时为用法错误</returns>
    public static Result<InvocationContext> Create(CommandContext context, IServiceProvider services, string operationId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(operationId);
        var baggage = new Dictionary<string, string>(StringComparer.Ordinal);
        // 给了哪个选项就把哪个键写进 Baggage，没给的不写
        if (context.Option("tenant").TryGetValue(out var tenant))
        {
            baggage[BaggageKeys.Tenant] = tenant;
        }

        if (context.Option("correlation").TryGetValue(out var correlation))
        {
            baggage[BaggageKeys.Correlation] = correlation;
        }

        if (FindLocale(context).TryGetValue(out var locale))
        {
            baggage[BaggageKeys.Locale] = locale;
        }

        DateTimeOffset? deadline = null;
        // --timeout 是从现在起的秒数，换算成绝对的截止时间
        if (context.Option("timeout").TryGetValue(out var timeout))
        {
            var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
            // 不是数字、不大于 0（含非数），或大到截止时刻超出能表示的范围（含无穷）
            if (!double.TryParse(timeout, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !(seconds > 0 && seconds < (DateTimeOffset.MaxValue - now).TotalSeconds))
            {
                return Error.Validation(CommandLineErrors.UsageInvalid, CommandLineMessages.InvokeTimeoutInvalid);
            }

            deadline = now + TimeSpan.FromSeconds(seconds);
        }

        var invocation = App.CreateContext(services, new InvocationContextOptions { Deadline = deadline, Baggage = baggage }, context.CancellationToken);
        // 记下调用来自命令行以及调的是哪个操作
        invocation.SetOrigin(new InvocationOrigin { Protocol = InvocationProtocols.CommandLine, Target = operationId });

        // 凭据只做格式拆分，不在这里验证；解释交给安全子系统的 Authenticate 阶段
        var authorization = context.Option("authorization").ValueOr(Environment.GetEnvironmentVariable(AuthorizationVariable) ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(authorization))
        {
            // 凭据要写成「方案 值」，拆不开按用法错误处理
            if (!AuthenticationCredential.TryParse(authorization, out var credential))
            {
                return Error.Validation(CommandLineErrors.UsageInvalid, CommandLineMessages.InvokeAuthorizationInvalid);
            }

            invocation.SetCredential(credential);
        }

        return Result.Success(invocation);
    }

    /// <summary>
    /// 命令行给出的区域
    /// </summary>
    /// <remarks>
    /// <c>--locale</c> 是合法的区域名时交出规范形式；没给或不合法时无值，按默认区域。调用写进 Baggage 的与没有发起调用的失败翻译用的是同一个值（ADR-0325）
    /// </remarks>
    /// <param name="context">命令环境</param>
    /// <returns>规范化的区域名；没给或不合法时无值</returns>
    internal static Maybe<string> FindLocale(CommandContext context)
        => context.Option("locale").TryGetValue(out var locale) && LocaleName.IsValid(locale) ? Maybe.Some(LocaleName.Normalize(locale)) : default;
}
