// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 连接一个外部 MCP 服务的配置
/// </summary>
/// <remarks>
/// 打印出来不带密钥
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record McpEndpoint
{
    /// <summary>
    /// 失败原因最多多少个字符
    /// </summary>
    private const int MaxReasonLength = 500;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="name">名字，只用于日志</param>
    /// <param name="address">地址：绝对的 http 或 https 地址，不能带用户名与口令</param>
    /// <exception cref="ArgumentException">名字为空，或地址不合要求</exception>
    public McpEndpoint(string name, Uri address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(address);
        // 地址里的用户名与口令会进日志，密钥只能经 Credential 给；异常消息不带地址
        if (!address.IsAbsoluteUri || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps) || address.UserInfo.Length > 0)
        {
            throw new ArgumentException("The address must be an absolute http or https address without user information.", nameof(address));
        }

        Name = name;
        Address = address;
    }

    /// <summary>
    /// 名字，只用于日志
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// 地址
    /// </summary>
    public Uri Address { get; }

    /// <summary>
    /// 密钥
    /// </summary>
    /// <remarks>
    /// 对方不要密钥时为 <see langword="null"/>
    /// </remarks>
    public McpCredential? Credential { get; init; }

    /// <summary>
    /// 读一次工具清单或调用一次工具的时限，连接也算在内
    /// </summary>
    /// <remarks>
    /// 缺省 30 秒；必须为正，且不超过 <see cref="int.MaxValue"/> 毫秒
    /// </remarks>
    public TimeSpan Timeout
    {
        get => field;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromMilliseconds(int.MaxValue));
            field = value;
        }
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 能显示、能写进日志的失败原因
    /// </summary>
    /// <param name="exception">异常</param>
    /// <returns>抹掉密钥、截到固定长度的异常消息</returns>
    internal string ReasonOf(Exception exception) => McpText.Clip(Redact(exception.Message), MaxReasonLength);

    /// <summary>
    /// 抹掉文字里的密钥
    /// </summary>
    /// <param name="text">文字</param>
    /// <returns>不带密钥的文字</returns>
    internal string Redact(string text) => Credential?.Redact(text) ?? text;
}
