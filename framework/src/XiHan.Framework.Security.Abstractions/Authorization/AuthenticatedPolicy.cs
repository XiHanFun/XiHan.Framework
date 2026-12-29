// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Authorization;

/// <summary>
/// 策略：主体已认证
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class AuthenticatedPolicy : IPolicy
{
    /// <summary>
    /// 策略名 <c>authenticated</c>
    /// </summary>
    public const string PolicyName = "authenticated";

    /// <inheritdoc />
    public string Name => PolicyName;

    /// <inheritdoc />
    public ValueTask<Result<AuthorizationDecision>> EvaluateAsync(AuthorizationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromResult(Result.Success(request.Security.Principal.IsAuthenticated
            ? AuthorizationDecision.Allow()
            : AuthorizationDecision.Deny(Error.Denied(SecurityErrors.NotAuthenticated, SecurityMessages.AuthenticationRequired))));
    }
}
