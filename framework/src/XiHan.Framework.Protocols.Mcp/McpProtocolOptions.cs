// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Mcp.Tools;

namespace XiHan.Framework.Protocols.Mcp;

/// <summary>
/// MCP 协议适配器选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Protocols:Mcp</c> 显式读取：<c>ServerName</c>、<c>ServerVersion</c>、<c>Instructions</c>，<c>Tools:&lt;操作 ID&gt;</c> = tool 名显式覆盖推导的名字，HTTP 入口的 <c>AllowedOrigins</c> 与 <c>MaxRequestBodyBytes</c>（ADR-0199），stdio 传输的 <c>MaxStdioLineBytes</c>（ADR-0331）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record McpProtocolOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Protocols:Mcp";

    /// <summary>
    /// <c>initialize</c> 答复里的服务端名
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/>（没有配置）时用应用名；空串照写
    /// </remarks>
    public string? ServerName { get; init; }

    /// <summary>
    /// <c>initialize</c> 答复里的服务端版本
    /// </summary>
    /// <remarks>
    /// 默认为应用的版本（入口程序集的信息版本，去掉 <c>+</c> 之后的构建元数据；没有时取程序集版本，都取不到为 <c>0.0.0</c>），不是框架版本：<c>initialize</c> 匿名可调，框架版本会告诉访问者该找哪个版本的已知缺陷（ADR-0209）
    /// </remarks>
    public string ServerVersion
    {
        get => field;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    } = ApplicationVersion();

    /// <summary>
    /// 应用的版本
    /// </summary>
    /// <remarks>
    /// 入口程序集的信息版本去掉构建元数据，没有时取程序集版本，都取不到为 <c>0.0.0</c>
    /// </remarks>
    /// <returns>版本文本</returns>
    private static string ApplicationVersion()
    {
        var entry = System.Reflection.Assembly.GetEntryAssembly();
        var informational = entry?.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        // 信息版本形如 1.2.3+提交哈希，只留加号前面的部分
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+', StringComparison.Ordinal);
            return plus > 0 ? informational[..plus] : informational;
        }

        return entry?.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    /// <summary>
    /// <c>initialize</c> 答复里给客户端模型的使用说明
    /// </summary>
    /// <remarks>
    /// 空表示不给
    /// </remarks>
    public string? Instructions { get; init; }

    /// <summary>
    /// 显式覆盖
    /// </summary>
    /// <remarks>
    /// 操作 ID → tool 名；未覆盖的操作按 <see cref="McpToolNameConvention"/> 推导
    /// </remarks>
    public IReadOnlyDictionary<string, string> Tools
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach (var (id, name) in value)
            {
                OperationId.Validate(id);
                McpToolName.Validate(name);
            }

            field = value;
        }
    } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 请求体的缺省上限
    /// </summary>
    /// <remarks>
    /// 4 MiB，与 HTTP 操作端点的缺省一致
    /// </remarks>
    public const long DefaultMaxRequestBodyBytes = 4 * 1024 * 1024;

    /// <summary>
    /// HTTP 入口允许的浏览器源
    /// </summary>
    /// <remarks>
    /// 请求带 <c>Origin</c> 时必须是其中之一，否则 <see cref="McpErrors.OriginDenied"/>（HTTP 403）；不带 <c>Origin</c> 的非浏览器客户端不受影响。每项是 <c>scheme://host[:port]</c>（只收 http 与 https，没有路径、查询与片段），保存为规范形式（小写、缺省端口省略）。缺省为空：浏览器里的客户端要把它的源配进来（ADR-0199）
    /// </remarks>
    public IReadOnlyList<string> AllowedOrigins
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Select(static origin => NormalizeOrigin(origin) ?? throw new ArgumentException($"'{origin}' is not an origin; write it as 'scheme://host[:port]' with scheme http or https and no path.", nameof(AllowedOrigins))).Distinct(StringComparer.Ordinal).ToList();
        }
    } = [];

    /// <summary>
    /// HTTP 入口的请求体上限（字节）
    /// </summary>
    /// <remarks>
    /// 缺省 <see cref="DefaultMaxRequestBodyBytes"/>。<c>Content-Length</c> 超过时不读，没有声明长度的边读边计数，超过即 <see cref="McpErrors.BodyTooLarge"/>（HTTP 413，ADR-0199）
    /// </remarks>
    public long MaxRequestBodyBytes
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The request body limit must be positive.");
    } = DefaultMaxRequestBodyBytes;

    /// <summary>
    /// stdio 一行的缺省上限
    /// </summary>
    /// <remarks>
    /// 4 MiB，与 HTTP 入口请求体的缺省上限 <see cref="DefaultMaxRequestBodyBytes"/> 相同：同一条消息经两种传输都收得下
    /// </remarks>
    public const int DefaultMaxStdioLineBytes = 4 * 1024 * 1024;

    /// <summary>
    /// stdio 传输一行的上限（字节）
    /// </summary>
    /// <remarks>
    /// 缺省 <see cref="DefaultMaxStdioLineBytes"/>，行尾与输入开头的 UTF-8 BOM 不算。超过的一行读不进：已读到的部分不再保留，其余的字节读到行尾为止丢弃、不缓冲，与非法的 UTF-8 一样答复解析错误（-32700），接着读下一行（ADR-0331）
    /// </remarks>
    public int MaxStdioLineBytes
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The stdio line limit must be positive.");
    } = DefaultMaxStdioLineBytes;

    /// <summary>
    /// 请求的 <c>Origin</c> 是否允许
    /// </summary>
    /// <remarks>
    /// 按规范形式比较；<c>null</c> 与解析不了的值一律不允许
    /// </remarks>
    /// <param name="origin">请求头 <c>Origin</c> 的值</param>
    /// <returns>在允许列表里为真</returns>
    public bool IsAllowedOrigin(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return NormalizeOrigin(origin) is { } normalized && AllowedOrigins.Contains(normalized, StringComparer.Ordinal);
    }

    /// <summary>
    /// 源的规范形式
    /// </summary>
    /// <remarks>
    /// 不是 http / https 的绝对地址、带路径（<c>/</c> 以外）、查询、片段或用户信息时为 <see langword="null"/>
    /// </remarks>
    /// <param name="origin">要规范化的源；没有时为 <see langword="null"/></param>
    /// <returns>小写的 <c>scheme://host[:port]</c>；不是合法的源时为 <see langword="null"/></returns>
    private static string? NormalizeOrigin(string? origin)
    {
        // 空白或不是绝对地址，浏览器对不透明来源发的 null 也落在这里
        if (string.IsNullOrWhiteSpace(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return null;
        }

        // 源只由方案、主机与端口组成，多带了别的部分就不是源
        var bare = uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;
        return bare && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant()
            : null;
    }

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// <c>AllowedOrigins</c> 有不是源的项、<c>MaxRequestBodyBytes</c> 不是正整数、<c>MaxStdioLineBytes</c> 不是 32 位的正整数时抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="configuration">应用的根配置</param>
    /// <returns>配置覆盖后的选项；没写的用默认值</returns>
    public static McpProtocolOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var tools = new Dictionary<string, string>(StringComparer.Ordinal);
        // 逐个读显式指定的 tool 名：键是操作 ID，值是名字
        foreach (var child in section.GetSection("Tools").GetChildren())
        {
            // 没有值的键（只有子节点）不是覆盖项
            if (child.Value is { } name)
            {
                tools[child.Key] = name;
            }
        }

        return new McpProtocolOptions
        {
            ServerName = section["ServerName"],
            ServerVersion = section["ServerVersion"] ?? ApplicationVersion(),
            Instructions = section["Instructions"],
            Tools = tools,
            AllowedOrigins = section.GetSection("AllowedOrigins").GetChildren().Select(static child => child.Value ?? string.Empty).ToList(),
            MaxRequestBodyBytes = ConfigurationValues.ReadInt64(section, "MaxRequestBodyBytes", 1) ?? DefaultMaxRequestBodyBytes,
            MaxStdioLineBytes = ConfigurationValues.ReadInt32(section, "MaxStdioLineBytes", 1) ?? DefaultMaxStdioLineBytes,
        };
    }

    /// <summary>
    /// 操作最终的 tool 名：显式覆盖优先，否则按约定推导
    /// </summary>
    /// <param name="contract">操作契约</param>
    /// <returns>tool 名</returns>
    public string ToolNameFor(OperationContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return Tools.TryGetValue(contract.Id, out var overridden) ? overridden : McpToolNameConvention.Derive(contract);
    }
}
