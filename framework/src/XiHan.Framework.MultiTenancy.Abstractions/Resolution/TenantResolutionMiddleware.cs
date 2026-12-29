// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.MultiTenancy.Abstractions.Resolution;

/// <summary>
/// Tenant 阶段的中间件
/// </summary>
/// <remarks>
/// 按注册顺序调用 <see cref="ITenantResolver"/>，取第一个解析结果（没有时用默认租户；解析器拒绝时以它的错误结束），校验格式，按选项核对 <see cref="ITenantStore"/>（存在且启用），然后写入安全上下文。失败以结果返回：解析器的错误、<see cref="MultiTenancyErrors.InvalidTenantId"/>、<see cref="MultiTenancyErrors.MissingTenant"/>、<see cref="MultiTenancyErrors.NotFound"/>、<see cref="MultiTenancyErrors.Disabled"/>
/// </remarks>
/// <param name="options">多租户选项</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class TenantResolutionMiddleware(MultiTenancyOptions options) : IPipelineMiddleware
{
    /// <summary>
    /// 默认租户、是否必须带租户、是否对照存储校验
    /// </summary>
    private readonly MultiTenancyOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);

        // 先记下由本阶段裁定租户：之后拒绝也好、裁定为无租户也好，审计等观察者都只信安全上下文，不回退到调用方自报的 Baggage
        context.MarkTenantResolved();

        // 平台调用由进程内的代码声明、有意不带租户：缺省租户与「必须带租户」只为外部调用里缺的租户而设，不把它改成某个租户的调用
        if (context.IsPlatformCall())
        {
            context.SetTenant(null);
            await nextStep(context).ConfigureAwait(false);
            return;
        }
        // 第一步：问解析器要候选租户
        // 解析器拒绝即结束调用；都没给出结果时才退回默认租户，默认租户同样要走下面的格式与存储校验
        var resolution = await ResolveAsync(context).ConfigureAwait(false);
        if (!resolution.TryGetValue(out var candidate))
        {
            context.SetOutcome(resolution.Error!);
            return;
        }

        // 没有候选时用默认租户；默认租户也没配就是无租户
        var tenantId = candidate.TryGetValue(out var value) ? value : _options.DefaultTenant;
        if (tenantId is null)
        {
            // 配置要求必须带租户：以缺租户结束，不往下执行
            if (_options.RequireTenant)
            {
                context.SetOutcome(Error.Validation(MultiTenancyErrors.MissingTenant, MultiTenancyMessages.TenantRequired));
                return;
            }

            // 不强制带租户：无租户调用照常放行，安全上下文里租户保持为空
            await nextStep(context).ConfigureAwait(false);
            return;
        }

        // 第二步：校验候选租户
        // 先校验文法再查存储：不把来自外部、未经校验的 ID 直接交给 Provider
        if (!TenantIdentifier.IsValid(tenantId))
        {
            context.SetOutcome(Error.Validation(MultiTenancyErrors.InvalidTenantId, MultiTenancyMessages.InvalidTenantId, MessageArguments.Of(("tenantId", tenantId))));
            return;
        }

        TenantContext tenant;
        // 第三步：对照存储核对租户存在且启用
        if (_options.ValidateAgainstStore)
        {
            var store = context.Services.GetRequiredService<ITenantStore>();
            var found = await store.FindAsync(tenantId, context.CancellationToken).ConfigureAwait(false);
            // 存储读不到不是没有：故障原样返回（503），不当作租户不存在（404）
            if (!found.TryGetValue(out var maybe))
            {
                context.SetOutcome(found.Error!);
                return;
            }

            // 存储里没有这个租户
            if (!maybe.TryGetValue(out var info))
            {
                context.SetOutcome(Error.NotFound(MultiTenancyErrors.NotFound, MultiTenancyMessages.TenantNotFound, MessageArguments.Of(("tenantId", tenantId))));
                return;
            }

            // 租户被停用：拒绝，不往下执行
            if (!info.IsEnabled)
            {
                context.SetOutcome(Error.Denied(MultiTenancyErrors.Disabled, MultiTenancyMessages.TenantDisabled, MessageArguments.Of(("tenantId", tenantId))));
                return;
            }

            // 以存储里的记录为准，显示名随之带入安全上下文
            tenant = new TenantContext { Id = info.Id, DisplayName = info.DisplayName };
        }
        else
        {
            // 关闭存储校验：只保证格式合法，没有显示名
            tenant = new TenantContext { Id = tenantId };
        }

        // 第四步：租户裁定完成，写进安全上下文
        context.SetTenant(tenant);

        // 装配了分片能力才解析分片：解析失败是基础设施故障，不降级为共库，直接失败
        if (context.Services.GetService<ITenantShardResolver>() is { } shards)
        {
            var resolved = await shards.ResolveAsync(tenant.Id, context.CancellationToken).ConfigureAwait(false);
            // 分片解析失败：以它的错误结束调用
            if (!resolved.TryGetValue(out var shard))
            {
                context.SetOutcome(resolved.Error!);
                return;
            }

            // 有自己的库才写入分片；没有时是共库租户，用默认连接
            if (shard.TryGetValue(out var tenantShard))
            {
                context.SetTenantShard(tenantShard);
            }
        }

        await nextStep(context).ConfigureAwait(false);
    }

    /// <summary>
    /// 按注册顺序依次调用解析器，返回第一个解析出的租户 ID 或第一个拒绝
    /// </summary>
    /// <remarks>
    /// 都没有给出时成功且无值
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <returns>第一个有结论的结果；都没有结论时成功且无值</returns>
    private static async ValueTask<Result<Maybe<string>>> ResolveAsync(InvocationContext context)
    {
        // 注册顺序即优先级：先注册的解析器（如已认证主体的声明）压过后注册的（如调用方自报的 Baggage）
        foreach (var resolver in context.Services.GetServices<ITenantResolver>())
        {
            var resolved = await resolver.ResolveAsync(context).ConfigureAwait(false);
            // 拒绝不往下问：否则优先级更低的解析器（调用方自报的 Baggage）能绕过前面的拒绝
            if (!resolved.TryGetValue(out var candidate) || candidate.HasValue)
            {
                return resolved;
            }
        }

        return Result.Success(Maybe.None<string>());
    }
}
