// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authorization;

namespace XiHan.Framework.Hosting.AspNetCore.Endpoints;

/// <summary>
/// 核对端点元数据上的授权要求引用的策略都存在
/// </summary>
/// <remarks>
/// <c>UseXiHan()</c> 在宿主建请求管道时调用一次（ADR-0080）：此刻路由已全部映射（<c>UseEndpoints</c> 已把数据源交给路由），容器里的策略也都已注册。<c>RequireXiHanPermission</c> 的权限码未登记、<c>RequireXiHanPolicy</c> 的策略未注册，都抛出携带 <see cref="SecurityErrors.UnregisteredPolicy"/> 的 <see cref="FrameworkException"/>，一次列出全部，宿主启动失败，而不是等到调用时以 <see cref="SecurityErrors.PolicyNotFound"/> 拒绝。没有装配授权能力（容器里没有 <see cref="PolicyCatalog"/>）时 Authorize 阶段不判定任何要求，这里也不核对
/// </remarks>
internal static class EndpointRequirementCheck
{
    /// <summary>
    /// 核对全部端点的授权要求
    /// </summary>
    /// <param name="app">宿主的应用构建器；是 <see cref="IEndpointRouteBuilder"/>（<c>WebApplication</c>）时连同它自己的数据源一起看</param>
    public static void Verify(IApplicationBuilder app)
    {
        var services = app.ApplicationServices;
        var catalog = services.GetService<PolicyCatalog>();
        // 路由的全局数据源（UseEndpoints 交进来的）是主要来源；WebApplication 自己的数据源也看一遍，
        // 应对没有经过 UseEndpoints 的装配方式。同一端点可能从两处各读到一次，按文字去重
        var sources = new List<EndpointDataSource>();
        if (services.GetService<EndpointDataSource>() is { } global)
        {
            sources.Add(global);
        }

        // WebApplication 自己就是路由构建器，连同它的数据源一起看
        if (app is IEndpointRouteBuilder routes)
        {
            sources.AddRange(routes.DataSources);
        }

        var violations = new SortedSet<string>(StringComparer.Ordinal);
        var bypassed = new SortedSet<string>(StringComparer.Ordinal);
        var unjudged = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in sources.SelectMany(static s => s.Endpoints))
        {
            // 绕过宿主管道的端点不会判定要求：除非处理器自己带着要求走管道（gRPC），挂了要求就是静默放行，启动即失败（ADR-0175）
            if (endpoint.Metadata.GetMetadata<PipelineBypassMetadata>() is { EvaluatesEndpointRequirements: false } && endpoint.Metadata.GetMetadata<AuthorizationRequirement>() is not null)
            {
                bypassed.Add(endpoint.DisplayName ?? (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint.ToString() ?? string.Empty);
            }

            // 没有装配授权能力：要求只会进上下文、不被判定，端点等于敞开，挂了要求就启动失败（ADR-0217）
            if (catalog is null)
            {
                if (endpoint.Metadata.GetMetadata<AuthorizationRequirement>() is not null)
                {
                    unjudged.Add(endpoint.DisplayName ?? (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint.ToString() ?? string.Empty);
                }

                continue;
            }

            // 端点上的要求全部核对：组与端点各自加的约定叠加判定（ADR-0174），每一条都要存在
            foreach (var requirement in endpoint.Metadata.GetOrderedMetadata<AuthorizationRequirement>())
            {
                if (!catalog.Find(requirement.Policy).HasValue)
                {
                    var name = endpoint.DisplayName ?? (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint.ToString() ?? string.Empty;
                    violations.Add(PermissionPolicy.CodeOf(requirement.Policy) is { } code
                        ? $"'{name}' requires permission '{code}', which is not registered"
                        : $"'{name}' requires policy '{requirement.Policy}', which is not registered");
                }
            }
        }

        // 看完全部端点再报错，同一类问题一次列全：先报没有人判定要求的
        if (unjudged.Count > 0)
        {
            throw new FrameworkException(KernelErrors.AuthorizationMissing, $"Endpoints carry XiHan authorization requirements, but no 'security.authorization@1' provider is assembled, so they would never be checked: {string.Join("; ", unjudged.Select(static name => $"'{name}'"))}. Assemble an authorization provider, or remove the requirements.");
        }

        // 再报绕过管道却挂了要求的
        if (bypassed.Count > 0)
        {
            throw new FrameworkException(SecurityErrors.RequirementBypassed, $"Endpoints that bypass the XiHan pipeline carry XiHan authorization requirements, which would never be evaluated: {string.Join("; ", bypassed.Select(static name => $"'{name}'"))}. Remove the bypass, remove the requirement, or protect the endpoint with ASP.NET Core authorization.");
        }

        // 最后报引用了不存在的策略或权限码的
        if (violations.Count > 0)
        {
            throw new FrameworkException(SecurityErrors.UnregisteredPolicy, $"Endpoints reference policies that do not exist: {string.Join("; ", violations)}. Register permission codes with 'FeatureContext.AddPermission' and policies as 'IPolicy' services.");
        }
    }
}
