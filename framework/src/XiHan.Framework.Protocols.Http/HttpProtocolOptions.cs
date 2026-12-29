// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Http.Routing;

namespace XiHan.Framework.Protocols.Http;

/// <summary>
/// HTTP 协议适配器选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Protocols:Http</c> 显式读取：<c>RoutePrefix</c>，<c>Routes:&lt;操作 ID&gt;</c> = <c>METHOD /template</c> 显式覆盖操作声明或推导的路由
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record HttpProtocolOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Protocols:Http";

    /// <summary>
    /// 操作请求体的缺省上限
    /// </summary>
    /// <remarks>
    /// 4 MiB
    /// </remarks>
    public const long DefaultMaxRequestBodyBytes = 4 * 1024 * 1024;

    /// <summary>
    /// 操作请求体的上限（字节）
    /// </summary>
    /// <remarks>
    /// 超过即 <see cref="HttpErrors.RequestBodyTooLarge"/>，缺省 <see cref="DefaultMaxRequestBodyBytes"/>；只管操作端点，宿主自己映射的端点照 Kestrel 的限制（ADR-0176）
    /// </remarks>
    public long MaxRequestBodyBytes
    {
        get => field;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum request body size must be positive.");
    } = DefaultMaxRequestBodyBytes;

    /// <summary>
    /// 所有操作路由的前缀（如 <c>/api</c>）
    /// </summary>
    /// <remarks>
    /// 空表示无前缀。不能以 <c>/</c> 结尾
    /// </remarks>
    public string RoutePrefix
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > 0 && (!value.StartsWith('/') || value.EndsWith('/')))
            {
                throw new ArgumentException($"Route prefix '{value}' must start with '/' and must not end with '/'.", nameof(value));
            }

            field = value;
        }
    } = string.Empty;

    /// <summary>
    /// 显式覆盖
    /// </summary>
    /// <remarks>
    /// 操作 ID → 路由；未覆盖的操作取自己声明的 <see cref="OperationContract.HttpRoute"/>，没有声明的按 <see cref="HttpRouteConvention"/> 推导
    /// </remarks>
    public IReadOnlyDictionary<string, HttpRoute> Routes
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach (var id in value.Keys)
            {
                OperationId.Validate(id);
            }

            field = value;
        }
    } = new Dictionary<string, HttpRoute>(StringComparer.Ordinal);

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <param name="configuration">应用的根配置</param>
    /// <returns>配置覆盖后的选项；没写的用默认值</returns>
    public static HttpProtocolOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var routes = new Dictionary<string, HttpRoute>(StringComparer.Ordinal);
        // 逐个读显式指定的路由：键是操作 ID，值是路由文本
        foreach (var child in section.GetSection("Routes").GetChildren())
        {
            // 没有值的键（只有子节点）不是覆盖项；写法不对由 Parse 抛出
            if (child.Value is { } text)
            {
                routes[child.Key] = HttpRoute.Parse(text);
            }
        }

        return new HttpProtocolOptions
        {
            RoutePrefix = section["RoutePrefix"] ?? string.Empty,
            Routes = routes,
            // 0 也在读配置处拒绝：留给属性去拒绝的话，消息里没有配置键，看不出错在哪一项
            MaxRequestBodyBytes = ConfigurationValues.ReadInt64(section, "MaxRequestBodyBytes", 1) ?? DefaultMaxRequestBodyBytes,
        };
    }

    /// <summary>
    /// 操作最终的路由
    /// </summary>
    /// <remarks>
    /// 显式覆盖 → 操作声明的 <see cref="OperationContract.HttpRoute"/> → 按约定推导，取先有的那个；都加上前缀
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <returns>带前缀的最终路由</returns>
    public HttpRoute RouteFor(OperationDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var route = Routes.TryGetValue(descriptor.Id, out var overridden) ? overridden : DeclaredOrDerived(descriptor);
        // 前缀只加在模板上，方法不变
        return RoutePrefix.Length == 0 ? route : new HttpRoute(route.Method, RoutePrefix + route.Template);
    }

    /// <summary>
    /// 操作声明的路由，没有声明时按约定推导
    /// </summary>
    /// <param name="descriptor">操作描述符</param>
    /// <returns>声明的或推导出的路由，不含前缀</returns>
    private static HttpRoute DeclaredOrDerived(OperationDescriptor descriptor) => descriptor.Contract.HttpRoute switch
    {
        null => HttpRouteConvention.Derive(descriptor),
        // 只写了模板：方法照约定推导，请求加了嵌套对象时同样从 GET 变成 POST
        ['/', ..] template => new HttpRoute(HttpRouteConvention.Derive(descriptor).Method, template),
        var text => HttpRoute.Parse(text),
    };
}
