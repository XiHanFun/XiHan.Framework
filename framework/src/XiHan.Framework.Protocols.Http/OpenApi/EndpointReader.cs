// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Security.Abstractions.Authorization;

namespace XiHan.Framework.Protocols.Http.OpenApi;

/// <summary>
/// 从宿主的端点里挑出进文档的普通端点
/// </summary>
/// <remarks>
/// 有路由模板、不是操作端点（没有 <see cref="OperationDescriptor"/> 元数据）、有 HTTP 方法元数据、带 <see cref="IAcceptsMetadata"/> 或 <see cref="IProducesResponseTypeMetadata"/> 之一、没有标 <see cref="IExcludeFromDescriptionMetadata"/>。Hub、健康探针、重定向、静态资源都没有这两种描述元数据，自然不进，不另做名单
/// </remarks>
internal static partial class EndpointReader
{
    /// <summary>
    /// 读出进文档的端点，每个 HTTP 方法一条，按模板与方法排序
    /// </summary>
    /// <param name="endpoints">宿主的全部端点</param>
    /// <returns>进文档的端点；一个都没有时为空列表</returns>
    public static IReadOnlyList<EndpointDescription> Read(IEnumerable<Endpoint> endpoints)
    {
        var descriptions = new List<EndpointDescription>();
        foreach (var endpoint in endpoints)
        {
            // 操作端点由登记表单独写，明确排除的端点不进文档
            if (endpoint is not RouteEndpoint route
                || route.Metadata.GetMetadata<OperationDescriptor>() is not null
                || route.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>() is { ExcludeFromDescription: true })
            {
                continue;
            }

            var methods = route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            // 没有限定 HTTP 方法的端点写不成文档条目
            if (methods is not { Count: > 0 })
            {
                continue;
            }

            var accepts = route.Metadata.GetMetadata<IAcceptsMetadata>();
            var produces = route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>();
            // 请求体与响应都没声明过类型：不知道写什么，不进文档
            if (accepts is null && produces.Count == 0)
            {
                continue;
            }

            var template = Normalize(route.RoutePattern.RawText);
            var display = route.DisplayName ?? template;
            // 一个端点可以接受几种方法，每种方法各成一条
            foreach (var method in methods)
            {
                descriptions.Add(new EndpointDescription(
                    template,
                    method.ToUpperInvariant(),
                    display,
                    route.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                    route.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary,
                    route.Metadata.GetMetadata<IEndpointDescriptionMetadata>()?.Description,
                    route.Metadata.GetMetadata<ITagsMetadata>()?.Tags ?? [],
                    route.Metadata.GetMetadata<AuthorizationRequirement>(),
                    accepts,
                    produces,
                    route.Metadata.GetMetadata<OperationSchemaReference>()));
            }
        }

        return descriptions
            .OrderBy(static d => d.Template, StringComparer.Ordinal)
            .ThenBy(static d => d.Method, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 把 ASP.NET Core 路由模板改成 OpenAPI 形式
    /// </summary>
    /// <remarks>
    /// 补上开头的斜杠，<c>{id:int}</c>、<c>{id?}</c>、<c>{*path}</c> 都只留 <c>{name}</c>
    /// </remarks>
    /// <param name="rawText">路由模板的原文；没有时为 <see langword="null"/></param>
    /// <returns>以斜杠开头、参数只剩名字的模板</returns>
    private static string Normalize(string? rawText)
    {
        var template = string.IsNullOrEmpty(rawText) ? "/" : rawText;
        if (!template.StartsWith('/'))
        {
            template = "/" + template;
        }

        return RouteParameter().Replace(template, static m => "{" + m.Groups["name"].Value + "}");
    }

    /// <summary>
    /// 路由模板里的参数：可带 <c>*</c> / <c>**</c> 前缀、约束与可选标记
    /// </summary>
    /// <returns>匹配路由参数的正则，<c>name</c> 组为参数名</returns>
    [GeneratedRegex(@"\{\**(?<name>[A-Za-z_][A-Za-z0-9_]*)[^}]*\}")]
    private static partial Regex RouteParameter();
}
