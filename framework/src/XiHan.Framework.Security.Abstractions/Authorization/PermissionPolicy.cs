// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

namespace XiHan.Framework.Security.Abstractions.Authorization;

/// <summary>
/// 策略
/// </summary>
/// <remarks>
/// 主体持有某个权限（经 <see cref="IPermissionChecker"/>）。匿名主体先按未认证拒绝；检查器失败（授予存储不可达等）时判定失败，不当作缺少权限
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class PermissionPolicy : IPolicy
{
    /// <summary>
    /// 策略名前缀 <c>permission:</c>
    /// </summary>
    public const string Prefix = "permission:";

    /// <summary>
    /// 权限检查器
    /// </summary>
    /// <remarks>
    /// 判定主体是否持有 <see cref="PermissionCode"/>
    /// </remarks>
    private readonly IPermissionChecker _checker;

    /// <summary>
    /// 创建权限策略
    /// </summary>
    /// <param name="permissionCode">权限码，不能为空白</param>
    /// <param name="checker">权限检查器</param>
    public PermissionPolicy(string permissionCode, IPermissionChecker checker)
    {
        PermissionCode = !string.IsNullOrWhiteSpace(permissionCode) ? permissionCode : throw new ArgumentException("The permission code must not be empty.", nameof(permissionCode));
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
    }

    /// <summary>
    /// 权限码
    /// </summary>
    public string PermissionCode { get; }

    /// <inheritdoc />
    public string Name => NameFor(PermissionCode);

    /// <summary>
    /// 权限码对应的策略名
    /// </summary>
    /// <param name="permissionCode">权限码，不能为空白</param>
    /// <returns>带 <c>permission:</c> 前缀的策略名</returns>
    public static string NameFor(string permissionCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionCode);
        return Prefix + permissionCode;
    }

    /// <summary>
    /// 从策略名取权限码
    /// </summary>
    /// <remarks>
    /// 不是权限策略返回 <see langword="null"/>
    /// </remarks>
    /// <param name="policyName">策略名</param>
    /// <returns>权限码；不是权限策略时为 <see langword="null"/></returns>
    public static string? CodeOf(string policyName)
        // 前缀之后必须还有内容："permission:" 本身不是权限策略
        => policyName is not null && policyName.StartsWith(Prefix, StringComparison.Ordinal) && policyName.Length > Prefix.Length
            ? policyName[Prefix.Length..]
            : null;

    /// <inheritdoc />
    public async ValueTask<Result<AuthorizationDecision>> EvaluateAsync(AuthorizationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 先判未认证：匿名主体得到 NotAuthenticated 而不是 PermissionMissing，调用方可以区分未登录与越权
        if (!request.Security.Principal.IsAuthenticated)
        {
            return AuthorizationDecision.Deny(Error.Denied(SecurityErrors.NotAuthenticated, SecurityMessages.AuthenticationRequired));
        }

        // 检查器的失败（授予存储不可达等）原样作为判定失败返回：它不是拒绝，不能变成 SECURITY_DENIED_004
        var held = await _checker.HasPermissionAsync(request.Security, PermissionCode, cancellationToken).ConfigureAwait(false);
        if (!held.TryGetValue(out var granted))
        {
            return held.Error!;
        }

        return granted
            ? AuthorizationDecision.Allow()
            : AuthorizationDecision.Deny(Error.Denied(SecurityErrors.PermissionMissing, SecurityMessages.PermissionMissing, MessageArguments.Of(("permission", PermissionCode))));
    }
}
