// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Routing.Patterns;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Http.Routing;

/// <summary>
/// 一个操作在 HTTP 上的位置
/// </summary>
/// <remarks>
/// 方法与路由模板（ASP.NET Core 路由语法，以 <c>/</c> 开头，<c>{id}</c> 等参数绑定到请求对象的同名属性）。文本形态 <c>POST /orders:export</c> 用于配置覆盖
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record HttpRoute
{
    /// <summary>
    /// 允许的 HTTP 方法
    /// </summary>
    public static readonly IReadOnlyList<string> Methods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    /// <summary>
    /// 创建路由
    /// </summary>
    /// <param name="method">HTTP 方法，不区分大小写</param>
    /// <param name="template">路由模板，以 <c>/</c> 开头，ASP.NET Core 能解析</param>
    public HttpRoute(string method, string template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        var normalized = method.ToUpperInvariant();
        if (!Methods.Contains(normalized, StringComparer.Ordinal))
        {
            throw new ArgumentException($"HTTP method '{method}' is not supported; expected one of {string.Join(", ", Methods)}.", nameof(method));
        }

        if (!template.StartsWith('/'))
        {
            throw new ArgumentException($"Route template '{template}' must start with '/'.", nameof(template));
        }

        // 花括号不配对、参数重名这类错误在这里带着模板报出；留到建端点时，异常里只有原因，看不出是哪一条
        try
        {
            _ = RoutePatternFactory.Parse(template);
        }
        catch (RoutePatternException exception)
        {
            // 换成带模板原文的参数异常，看得出是哪一条写错了
            throw new ArgumentException($"Route template '{template}' is not valid: {exception.Message}", nameof(template), exception);
        }

        Method = normalized;
        Template = template;
    }

    /// <summary>
    /// HTTP 方法（大写）
    /// </summary>
    public string Method { get; }

    /// <summary>
    /// 路由模板
    /// </summary>
    public string Template { get; }

    /// <summary>
    /// 匹配同一批请求的路由得到同一个键
    /// </summary>
    /// <remarks>
    /// ASP.NET Core 匹配时字面段不分大小写、不看参数名：<c>GET /orders/{id}</c> 与 <c>GET /Orders/{no}</c> 会在请求到来时报匹配不唯一。键把字面段写成小写、去掉参数名，留下约束、可选与通配，它们影响匹配
    /// </remarks>
    /// <returns>只用于比较的文本，不是合法的路由模板</returns>
    internal string MatchKey() => Method + " /" + string.Join('/', RoutePatternFactory.Parse(Template).PathSegments.Select(static segment => string.Concat(segment.Parts.Select(static part => part switch
    {
        RoutePatternLiteralPart literal => literal.Content.ToLowerInvariant(),
        // 参数名不影响匹配，只留通配、约束与可选标记
        RoutePatternParameterPart parameter => "{" + (parameter.IsCatchAll ? "*" : string.Empty) + string.Concat(parameter.ParameterPolicies.Select(static policy => ":" + policy.Content)) + (parameter.IsOptional ? "?}" : "}"),
        RoutePatternSeparatorPart separator => separator.Content,
        _ => string.Empty,
    }))));

    /// <summary>
    /// 解析 <c>METHOD /template</c> 形态的文本
    /// </summary>
    /// <param name="text">形如 <c>POST /orders:export</c> 的文本</param>
    /// <returns>解析出的路由；写法不对时抛出参数异常</returns>
    public static HttpRoute Parse(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            throw new ArgumentException($"Route '{text}' is not valid; expected 'METHOD /template' such as 'POST /orders:export'.", nameof(text));
        }

        return new HttpRoute(parts[0], parts[1]);
    }

    /// <inheritdoc />
    public override string ToString() => $"{Method} {Template}";
}
