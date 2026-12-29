// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Authentication;
using XiHan.Framework.Security.Abstractions.Authorization;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 按令牌文本给出最近一次认证时刻的 Bearer 处理器桩
/// </summary>
/// <remarks>
/// <c>ago-&lt;秒&gt;</c> 认证成主体 <c>alice</c>，<c>auth_time</c> 是现在减这么多秒；<c>act-&lt;秒&gt;</c> 同上，另带 <c>act</c> 声明（模仿身份）；其余为凭据无效
/// </remarks>
internal sealed class StepUpBearerHandler : ICredentialHandler
{
    /// <inheritdoc />
    public string Scheme => "Bearer";

    /// <inheritdoc />
    public ValueTask<Result<Principal>> AuthenticateAsync(AuthenticationCredential credential, InvocationContext context)
    {
        var parts = credential.Value.Split('-', 2);
        if (parts.Length != 2 || parts[0] is not ("ago" or "act") || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ago))
        {
            return ValueTask.FromResult<Result<Principal>>(Error.Literal("SECURITY_DENIED_003", "The stub handler does not know this token."));
        }

        var claims = new List<KeyValuePair<string, string>> { new(StepUpAuthentication.AuthTimeClaim, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ago).ToString(CultureInfo.InvariantCulture)) };
        if (parts[0] == "act")
        {
            claims.Add(new(StepUpAuthentication.ActorClaim, "admin"));
        }

        return ValueTask.FromResult<Result<Principal>>(new Principal("alice", Scheme) { Claims = claims });
    }
}
