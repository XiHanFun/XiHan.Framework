// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Authorization;
using XiHan.Framework.Security.Abstractions.Permissions;
using XiHan.Framework.Security.Abstractions.Tests.Fixtures;

namespace XiHan.Framework.Security.Abstractions.Tests.Authorization;

/// <summary>
/// Authorize 阶段按契约的二次验证有效期判定
/// </summary>
/// <remarks>
/// 与权限码叠加、过期与缺声明、模仿身份、租户两侧
/// </remarks>
public sealed class StepUpAuthorizationTests
{
    /// <summary>
    /// 现在：2026-11-30T00:00:00Z
    /// </summary>
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 编辑角色可读订单
    /// </summary>
    private static readonly PermissionGrant[] _grants = [new() { Subject = GrantSubject.ForRole("editor"), Permission = "orders.read" }];

    /// <summary>
    /// 带权限策略、订单读授予与停在 <see cref="_now"/> 的时间源的容器
    /// </summary>
    private static IServiceProvider Services()
        => SecurityHosts.Services(s =>
        {
            s.AddSingleton<TimeProvider>(new FakeTimeProvider(_now));
            s.AddSingleton(new PolicyCatalog(
                [new AuthenticatedPolicy()],
                SecurityHosts.Registry(SecurityHosts.OrdersRead),
                new PermissionChecker(new DictionaryGrantStore(_grants), new SecurityOptions())));
        });

    /// <summary>
    /// 编辑角色的主体，最近一次认证在 <paramref name="secondsAgo"/> 秒前
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 时没有 <c>auth_time</c>
    /// </remarks>
    private static Principal Editor(double? secondsAgo, string? actor = null)
    {
        var claims = new List<KeyValuePair<string, string>> { new("role", "editor") };
        if (secondsAgo is { } ago)
        {
            claims.Add(new(StepUpAuthentication.AuthTimeClaim, (_now.ToUnixTimeSeconds() - ago).ToString(CultureInfo.InvariantCulture)));
        }

        if (actor is not null)
        {
            claims.Add(new(StepUpAuthentication.ActorClaim, actor));
        }

        return new Principal("alice", "test") { Claims = claims };
    }

    /// <summary>
    /// 带操作描述与主体的上下文
    /// </summary>
    private static InvocationContext Context(OperationContract contract, Principal principal, TenantContext? tenant = null)
    {
        var context = SecurityHosts.Context(Services());
        context.SetOperation(new OperationDescriptor<NoopOperation, NoopRequest, NoopResponse>(contract, "xihan.test.security", NoopJsonContext.Default.NoopRequest, NoopJsonContext.Default.NoopResponse));
        context.SetSecurity(new SecurityContext { Principal = principal, Tenant = tenant });
        return context;
    }

    /// <summary>
    /// 跑授权中间件，返回终点是否到达与结果的错误码
    /// </summary>
    private static async Task<(bool Reached, string? Code, Error? Error)> RunAsync(InvocationContext context)
    {
        var reached = false;
        await new AuthorizationMiddleware().InvokeAsync(context, _ =>
        {
            reached = true;
            return ValueTask.CompletedTask;
        });
        var error = context.FindOutcome().TryGetValue(out var outcome) ? outcome.Error : null;
        return (reached, error?.Code, error);
    }

    [Fact]
    public async Task WithinMaxAge_Passes_AndExpired_IsStepUpRequiredWithMaxAge()
    {
        var contract = new OperationContract("orders.export") { Permission = "orders.read", StepUpMaxAge = 300 };

        Assert.True((await RunAsync(Context(contract, Editor(300)))).Reached);

        var expired = await RunAsync(Context(contract, Editor(301)));
        Assert.False(expired.Reached);
        Assert.Equal(SecurityErrors.StepUpRequired, expired.Code);
        Assert.Equal(300, expired.Error!.Details!["maxAge"]);
        Assert.Equal(SecurityMessages.StepUpRequired, expired.Error.MessageKey);
    }

    [Fact]
    public async Task MissingAuthTime_IsStepUpRequired()
    {
        var outcome = await RunAsync(Context(new OperationContract("orders.export") { Permission = "orders.read", StepUpMaxAge = 300 }, Editor(null)));

        Assert.False(outcome.Reached);
        Assert.Equal(SecurityErrors.StepUpRequired, outcome.Code);
    }

    [Fact]
    public async Task PermissionIsCheckedFirst_StepUpDoesNotReplaceIt()
    {
        // 没有权限的调用者先得到缺少权限，不会被引导去重新验证
        var viewer = new Principal("bob", "test") { Claims = [new("role", "viewer"), new(StepUpAuthentication.AuthTimeClaim, _now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))] };
        var outcome = await RunAsync(Context(new OperationContract("orders.export") { Permission = "orders.read", StepUpMaxAge = 300 }, viewer));

        Assert.False(outcome.Reached);
        Assert.Equal(SecurityErrors.PermissionMissing, outcome.Code);
    }

    [Fact]
    public async Task StepUpAlone_StillRequiresAuthentication()
    {
        var contract = new OperationContract("orders.export") { StepUpMaxAge = 60 };

        Assert.True((await RunAsync(Context(contract, Editor(10)))).Reached);
        Assert.Equal(SecurityErrors.NotAuthenticated, (await RunAsync(Context(contract, Principal.Anonymous))).Code);
    }

    [Fact]
    public async Task ActorClaim_NeverSatisfiesStepUp()
    {
        // 模仿者刚验证过也不行：敏感操作只能由本人做
        var outcome = await RunAsync(Context(new OperationContract("orders.export") { Permission = "orders.read", StepUpMaxAge = 300 }, Editor(0, actor: "admin")));

        Assert.False(outcome.Reached);
        Assert.Equal(SecurityErrors.StepUpDelegated, outcome.Code);

        // 没有声明二次验证的操作，模仿身份照常按权限判定
        Assert.True((await RunAsync(Context(new OperationContract("orders.list") { Permission = "orders.read" }, Editor(null, actor: "admin")))).Reached);
    }

    [Fact]
    public async Task TenantSide_DoesNotChangeTheJudgement()
    {
        // 判定只看主体的声明与时间：平台侧（没有租户）与租户侧给出同样的结果；夹具的授予只在平台侧，这里不带权限码
        var contract = new OperationContract("orders.export") { StepUpMaxAge = 300 };
        foreach (var tenant in new[] { null, new TenantContext { Id = "t1" } })
        {
            Assert.True((await RunAsync(Context(contract, Editor(100), tenant))).Reached);
            Assert.Equal(SecurityErrors.StepUpRequired, (await RunAsync(Context(contract, Editor(400), tenant))).Code);
        }
    }

    [Fact]
    public void Evaluate_RejectsANonPositiveMaxAge()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StepUpAuthentication.Evaluate(Editor(0), 0, _now));
    }
}
