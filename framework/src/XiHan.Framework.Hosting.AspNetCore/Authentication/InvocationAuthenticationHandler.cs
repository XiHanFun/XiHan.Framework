// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;

namespace XiHan.Framework.Hosting.AspNetCore.Authentication;

/// <summary>
/// 认证方案 <c>XiHan</c> 的处理器
/// </summary>
/// <remarks>
/// 凭据按 <see cref="HttpInvocation.CreateContext(HttpContext, IServiceProvider)"/> 的同一规则取（<c>Authorization</c> 头，或登记路径下的查询串令牌），以本次请求建调用上下文，交给方案匹配的内核 <see cref="ICredentialHandler"/>（与管道的 Authenticate 阶段同一个处理器），再依次过 <see cref="IInvocationAuthenticationFilter"/>。只认带 <see cref="PipelineBypassMetadata"/> 的端点（其余请求由管道认证，这里为未认证）；没有凭据为未认证；方案不支持、凭据无效或挂点拒绝为认证失败，质询与管道一致（401 带 <c>WWW-Authenticate</c>）。主体转成 <see cref="ClaimsPrincipal"/>：声明按原始类型名保留，另加 <see cref="ClaimTypes.NameIdentifier"/> 承载主体 ID 并作为名称声明，角色声明类型取 <see cref="SecurityOptions.RoleClaim"/>
/// </remarks>
/// <param name="options">方案选项</param>
/// <param name="logger">日志工厂</param>
/// <param name="encoder">URL 编码器</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class InvocationAuthenticationHandler(IOptionsMonitor<InvocationAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<InvocationAuthenticationOptions>(options, logger, encoder)
{
    /// <summary>
    /// 本次请求出示的凭据
    /// </summary>
    /// <remarks>
    /// 质询时用
    /// </remarks>
    private Maybe<AuthenticationCredential> _presented;

    /// <summary>
    /// 本次请求认证失败的错误
    /// </summary>
    /// <remarks>
    /// 质询时用
    /// </remarks>
    private Error? _failure;

    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // 只认绕过管道的端点：只登记了这一个方案时它会成为缺省方案，普通请求由管道认证，这里不再认证一遍
        if (Context.GetEndpoint()?.Metadata.GetMetadata<PipelineBypassMetadata>() is null)
        {
            return AuthenticateResult.NoResult();
        }

        // 按与管道相同的规则取凭据，没有凭据就不发表意见，由端点的授权要求决定拒不拒绝
        _presented = HttpInvocation.CredentialOf(Context);
        if (!_presented.TryGetValue(out var credential))
        {
            return AuthenticateResult.NoResult();
        }

        var services = Context.RequestServices;
        // 按方案名找处理器，方案名不区分大小写
        var handler = services.GetServices<ICredentialHandler>().FirstOrDefault(h => string.Equals(h.Scheme, credential.Scheme, StringComparison.OrdinalIgnoreCase));
        // 出示了凭据，但没有装配认得这种方案的处理器
        if (handler is null)
        {
            return Fail(Error.Validation(SecurityErrors.UnsupportedScheme, SecurityMessages.UnsupportedScheme, MessageArguments.Of(("scheme", credential.Scheme))));
        }

        // 与管道同一套载体映射：链路、区域、来源与凭据；不记录到 HttpContext.Items，不影响之后经过 UseXiHan() 的同一请求
        // 上下文的令牌就是 RequestAborted，处理器从上下文取令牌（ADR-0263）
        var context = HttpInvocation.CreateContext(Context, services);
        var authenticated = await handler.AuthenticateAsync(credential, context).ConfigureAwait(false);
        if (!authenticated.TryGetValue(out var principal))
        {
            return Fail(authenticated.Error!);
        }

        // 处理器给出匿名主体时与管道一致按匿名处理，不生成 ASP.NET Core 身份
        if (!principal.IsAuthenticated)
        {
            return AuthenticateResult.NoResult();
        }

        context.SetSecurity(new SecurityContext { Principal = principal, Tenant = context.GetSecurity().Tenant });
        // 凭据有效之后依次过各个挂点，任何一个拒绝都算认证失败
        foreach (var filter in services.GetServices<IInvocationAuthenticationFilter>())
        {
            var checkedPrincipal = await filter.AuthenticatedAsync(principal, context).ConfigureAwait(false);
            if (checkedPrincipal.IsFailure)
            {
                return Fail(checkedPrincipal.Error!);
            }
        }

        // 把主体转成 ASP.NET Core 的身份，声明按原来的类型名保留
        var identity = new ClaimsIdentity(Scheme.Name, ClaimTypes.NameIdentifier, services.GetRequiredService<SecurityOptions>().RoleClaim);
        foreach (var (type, value) in principal.Claims)
        {
            identity.AddClaim(new Claim(type, value));
        }

        // 处理器没有给出主体标识声明时补上，ASP.NET Core 靠它取用户 ID
        if (!identity.HasClaim(ClaimTypes.NameIdentifier, principal.Id))
        {
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, principal.Id));
        }

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        // 不是认证失败的错误（方案不支持）与没有凭据一样，按已装配的方案逐个质询
        var error = _failure is not null && ProblemResponse.IsAuthenticationFailure(_failure)
            ? _failure
            : Error.Denied(SecurityErrors.NotAuthenticated, SecurityMessages.AuthenticationRequired);
        var presented = ReferenceEquals(error, _failure) ? _presented : Maybe.None<AuthenticationCredential>();
        var schemes = Context.RequestServices.GetServices<ICredentialHandler>().Select(static h => h.Scheme);
        foreach (var challenge in AuthenticationChallenge.For(error, presented, schemes))
        {
            Response.Headers.Append(HeaderNames.WWWAuthenticate, challenge);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 记下错误并返回失败
    /// </summary>
    /// <remarks>
    /// 失败原因只进日志，响应只有状态码与质询
    /// </remarks>
    /// <param name="error">认证失败的错误，留给质询时用</param>
    /// <returns>失败的认证结果</returns>
    private AuthenticateResult Fail(Error error)
    {
        _failure = error;
        return AuthenticateResult.Fail(error.Code + ": " + error.Message);
    }
}
