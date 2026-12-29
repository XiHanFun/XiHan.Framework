// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Authentication;

namespace XiHan.Framework.Security.Abstractions.Tests.Fixtures;

/// <summary>
/// 固定方案名、把认证委托给回调的处理器
/// </summary>
internal sealed class StaticHandler(string scheme, Func<AuthenticationCredential, Result<Principal>> authenticate) : ICredentialHandler
{
    /// <inheritdoc />
    public string Scheme => scheme;

    /// <inheritdoc />
    public ValueTask<Result<Principal>> AuthenticateAsync(AuthenticationCredential credential, InvocationContext context)
        => ValueTask.FromResult(authenticate(credential));
}
