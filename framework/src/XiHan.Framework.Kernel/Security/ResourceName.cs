// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Security;

/// <summary>
/// 统一资源名：<c>xrn:&lt;partition&gt;:&lt;service&gt;:&lt;tenant&gt;:&lt;type&gt;/&lt;id&gt;</c>，用于策略判定与审计
/// </summary>
/// <remarks>
/// 构造与初始化器（含 <see langword="with"/>）按 <c>xrn</c> 文法校验每一段，不合法抛出 <see cref="ArgumentException"/>；全局资源的租户为 <see langword="null"/>，文本里是空段（ADR-0145）。<see langword="default"/> 不是合法的资源名
/// </remarks>
/// <param name="Partition">分区，例如 <c>cn</c>（<c>[a-z0-9-]+</c>）</param>
/// <param name="Service">服务（<c>[a-z0-9-]+</c>）</param>
/// <param name="Tenant">租户 ID，文法与 RFC-0007 的租户 ID 相同（只用小写，可含 <c>.</c>、<c>_</c>）；全局资源为 <see langword="null"/></param>
/// <param name="Type">资源类型（<c>[a-z0-9-]+</c>）</param>
/// <param name="Id">资源 ID，不含斜杠、空白、控制字符与孤立的代理项</param>
[ApiLevel(Stability.Stable, "5.0")]
public readonly partial record struct ResourceName(string Partition, string Service, string? Tenant, string Type, string Id)
{
    /// <summary>
    /// 分区
    /// </summary>
    public string Partition { get; init => field = Segment(value, SegmentPattern(), nameof(Partition)); } = Segment(Partition, SegmentPattern(), nameof(Partition));

    /// <summary>
    /// 服务
    /// </summary>
    public string Service { get; init => field = Segment(value, SegmentPattern(), nameof(Service)); } = Segment(Service, SegmentPattern(), nameof(Service));

    /// <summary>
    /// 租户 ID
    /// </summary>
    /// <remarks>
    /// 全局资源为 <see langword="null"/>；空字符串不是合法的租户段
    /// </remarks>
    public string? Tenant { get; init => field = TenantSegment(value); } = TenantSegment(Tenant);

    /// <summary>
    /// 资源类型
    /// </summary>
    public string Type { get; init => field = Segment(value, SegmentPattern(), nameof(Type)); } = Segment(Type, SegmentPattern(), nameof(Type));

    /// <summary>
    /// 资源 ID
    /// </summary>
    public string Id { get; init => field = Segment(value, IdPattern(), nameof(Id)); } = Segment(Id, IdPattern(), nameof(Id));

    /// <summary>
    /// 解析资源名
    /// </summary>
    /// <param name="text">资源名文本</param>
    /// <returns>解析出的资源名；不合格式时抛出，不会返回</returns>
    public static ResourceName Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParse(text, out var name) ? name : throw new ArgumentException($"'{text}' is not a valid resource name; expected 'xrn:<partition>:<service>:<tenant>:<type>/<id>'.", nameof(text));
    }

    /// <summary>
    /// 尝试解析资源名
    /// </summary>
    /// <param name="text">资源名文本</param>
    /// <param name="name">解析出的资源名；解析失败时为默认值</param>
    /// <returns>格式合法为真</returns>
    public static bool TryParse([NotNullWhen(true)] string? text, out ResourceName name)
    {
        name = default;
        // 没有文本：不是合法的资源名
        if (text is null)
        {
            return false;
        }

        // 正则只管字符类，孤立的代理项另判：ID 段有它时构造会抛出，这里要返回假（ADR-0321）
        var match = Pattern().Match(text);
        if (!match.Success || UnicodeText.HasLoneSurrogate(text))
        {
            return false;
        }

        // 文本里的空租户段就是全局资源
        var tenant = match.Groups["t"].Value;
        name = new ResourceName(match.Groups["p"].Value, match.Groups["s"].Value, tenant.Length == 0 ? null : tenant, match.Groups["type"].Value, match.Groups["id"].Value);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => $"xrn:{Partition}:{Service}:{Tenant}:{Type}/{Id}";

    /// <summary>
    /// 校验一段并原样返回
    /// </summary>
    /// <remarks>
    /// 只有 ID 段的字符类放得进代理项，其余各段只有 ASCII；孤立的代理项各段一并判定：资源名进审计记录与 JSON 时编成 UTF-8，宽松的编码把它换成 U+FFFD，两个资源就分不开（ADR-0321）
    /// </remarks>
    /// <param name="value">这一段的文本</param>
    /// <param name="pattern">这一段的正则，整串匹配</param>
    /// <param name="name">段名，写进异常</param>
    /// <returns>原来的文本；不合法时抛出，不会返回</returns>
    private static string Segment(string value, Regex pattern, string name)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        return pattern.IsMatch(value) && !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException($"'{value}' is not a valid resource name {name.ToLowerInvariant()} segment.", name);
    }

    /// <summary>
    /// 校验租户段：<see langword="null"/> 是全局资源
    /// </summary>
    /// <param name="value">租户 ID；全局资源为 <see langword="null"/></param>
    /// <returns>原来的值；不合法时抛出，不会返回</returns>
    private static string? TenantSegment(string? value) => value is null ? null : Segment(value, TenantPattern(), nameof(Tenant));

    /// <summary>
    /// 分区、服务、类型段的正则
    /// </summary>
    /// <remarks>
    /// 本类型的正则都以 <c>\z</c> 结尾整串匹配，<c>$</c> 会放过结尾的换行（ADR-0196）
    /// </remarks>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^[a-z0-9-]+\\z")]
    private static partial Regex SegmentPattern();

    /// <summary>
    /// 租户段的正则，与 RFC-0007 的租户 ID 同一文法
    /// </summary>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}\\z")]
    private static partial Regex TenantPattern();

    /// <summary>
    /// ID 段的正则：不含斜杠、空白与控制字符
    /// </summary>
    /// <remarks>
    /// 控制字符是 <c>\p{Cc}</c>，即 U+0000–U+001F 与 U+007F–U+009F（ADR-0330）；孤立的代理项不在这里排除，由 <see cref="Segment"/> 另判
    /// </remarks>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^[^/\\s\\p{Cc}]+\\z")]
    private static partial Regex IdPattern();

    /// <summary>
    /// 资源名格式的正则
    /// </summary>
    /// <remarks>
    /// 分区、服务、类型段为 <c>[a-z0-9-]+</c>；租户段为空（全局资源）或租户 ID，文法与 RFC-0007 的租户 ID 相同（小写字母或数字开头，之后是小写字母、数字、<c>.</c>、<c>_</c>、<c>-</c>，不超过 64 个字符），任何合法的租户 ID 拼进来都能原样解析回去；ID 段不含斜杠、空白与控制字符
    /// </remarks>
    /// <returns>编译期生成的正则，各段是命名分组</returns>
    [GeneratedRegex("^xrn:(?<p>[a-z0-9-]+):(?<s>[a-z0-9-]+):(?<t>(?:[a-z0-9][a-z0-9._-]{0,63})?):(?<type>[a-z0-9-]+)/(?<id>[^/\\s\\p{Cc}]+)\\z")]
    private static partial Regex Pattern();
}
