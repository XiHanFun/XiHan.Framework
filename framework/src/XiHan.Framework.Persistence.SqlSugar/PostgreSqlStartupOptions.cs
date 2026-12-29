// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 让 PostgreSQL 会话固定 <c>standard_conforming_strings = on</c> 与 <c>TimeZone = UTC</c>
/// </summary>
/// <remarks>
/// 两项都在会话建立时由服务器施加，优先于库、角色与配置文件里的缺省值，连接池复用连接时的重置（<c>DISCARD ALL</c>）也回到它们。
/// <c>standard_conforming_strings</c>：SqlSugar 在多行写入、批量更新、按主键删除、<c>In</c> 与集合 <c>Contains</c> 里把字符串内联成 <c>'…'</c> 字面量，只把单引号写成两个（<c>ToSqlFilter</c>），这只在 on（PostgreSQL 9.1 起的缺省）时正确；库、角色或服务器把它设成 off 时，普通字面量里的反斜杠是转义符：<c>x\'y</c> 让语句不合法，<c>a\b</c>、<c>line\n</c> 被静默改成退格与换行，按主键的更新、删除与查找静默漏掉行。所以在 Npgsql 连接串的启动参数（<c>Options</c>）里追加 <c>-c standard_conforming_strings=on</c>（ADR-0100）。
/// <c>TimeZone</c>：框架里的时刻一律是 UTC，<see cref="DateTimeOffset"/> 按 UTC 日期时间写入，到了 PostgreSQL 是不带时区的 <c>timestamp</c> 参数（SqlSugar 打开的 Npgsql legacy 时间戳模式），写进 <c>timestamptz</c> 列与同它比较时由服务器按会话时区解释；会话时区缺省取服务器的 <c>timezone</c>，装在非 UTC 系统上的服务器多是当地时区，存下的时刻就差出这个时区的偏移。所以连接串写 Npgsql 的 <c>Timezone=UTC</c>，Npgsql 把它作为启动参数 <c>TimeZone</c> 交给服务器，同时不再取 <c>PGTZ</c> 环境变量（ADR-0364）。
/// 会话里再执行 <c>SET standard_conforming_strings = off</c> 或 <c>SET TimeZone</c> 的，仍会让 SqlSugar 的内联字面量或写入的时刻出错
/// </remarks>
internal static partial class PostgreSqlStartupOptions
{
    /// <summary>
    /// Npgsql 连接串里启动参数的键
    /// </summary>
    private const string OptionsKey = "Options";

    /// <summary>
    /// Npgsql 连接串里会话时区的键
    /// </summary>
    private const string TimeZoneKey = "Timezone";

    /// <summary>
    /// 追加的启动参数
    /// </summary>
    private const string StandardConformingStringsOn = "-c standard_conforming_strings=on";

    /// <summary>
    /// 会话时区
    /// </summary>
    private const string Utc = "UTC";

    /// <summary>
    /// 在连接串里确保 <c>standard_conforming_strings</c> 是 on、会话时区是 UTC
    /// </summary>
    /// <remarks>
    /// 启动参数里没有 <c>standard_conforming_strings</c> 时追加，已有的其他参数保留；已经写成 on（<c>on</c>、<c>true</c>、<c>yes</c>、<c>1</c> 及其前缀）时不动。
    /// 没有写 <c>Timezone</c> 时写成 <c>UTC</c>；已经写成 <c>UTC</c> 或 <c>Etc/UTC</c> 时不动。都不用改时原样返回。
    /// 把 <c>standard_conforming_strings</c> 写成 on 以外的值，或把 <c>Timezone</c>、启动参数里的 <c>TimeZone</c> 写成 UTC 以外的时区，是与约定冲突的显式配置，抛出而不是改写它
    /// </remarks>
    /// <param name="connectionString">应用配置的连接串</param>
    /// <returns>补齐设置的连接串；都不用改时为原来的字符串</returns>
    /// <exception cref="ArgumentException">启动参数把 <c>standard_conforming_strings</c> 设成了 on 以外的值，或会话时区设成了 UTC 以外的时区</exception>
    public static string Enforce(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        // DbConnectionStringBuilder 是 NpgsqlConnectionStringBuilder 的基类，解析与引号规则相同，不必引用 Npgsql 的类型
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var options = builder.TryGetValue(OptionsKey, out var existing) ? Convert.ToString(existing, CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;
        var changed = false;

        // 第一步：核对启动参数里的 standard_conforming_strings
        var settings = StandardConformingStrings().Matches(options);
        // 写了几次都要是 on：不按「最后一个生效」替应用挑，写成 off 的意图不被静默推翻
        foreach (Match setting in settings)
        {
            var value = setting.Groups["value"].Value;
            if (!IsOn(value))
            {
                throw new ArgumentException($"The PostgreSQL connection string sets 'standard_conforming_strings' to '{value}' in '{OptionsKey}'; SqlSugar inlines string literals that are only correct when it is 'on', so remove the setting or set it to 'on'.", nameof(connectionString));
            }
        }

        // 没写过：追加成 on，原有的其他启动参数保留在前面
        if (settings.Count == 0)
        {
            builder[OptionsKey] = options.Length == 0 ? StandardConformingStringsOn : $"{options} {StandardConformingStringsOn}";
            changed = true;
        }

        // 第二步：核对启动参数里的时区
        // 启动参数里的 TimeZone 与 Timezone 键是同一个会话设置，两处写了别的时区都算冲突
        foreach (Match setting in TimeZone().Matches(options))
        {
            var value = setting.Groups["value"].Value;
            if (!IsUtc(value))
            {
                throw new ArgumentException($"The PostgreSQL connection string sets 'TimeZone' to '{value}' in '{OptionsKey}'; timestamps are written as UTC and the session must run in UTC, so remove the setting or set it to 'UTC'.", nameof(connectionString));
            }
        }

        // 第三步：核对连接串自己的时区键；写了就必须是 UTC，没写就补上
        if (builder.TryGetValue(TimeZoneKey, out var zone))
        {
            var value = Convert.ToString(zone, CultureInfo.InvariantCulture) ?? string.Empty;
            if (!IsUtc(value))
            {
                throw new ArgumentException($"The PostgreSQL connection string sets '{TimeZoneKey}' to '{value}'; timestamps are written as UTC and the session must run in UTC, so remove the setting or set it to 'UTC'.", nameof(connectionString));
            }
        }
        else
        {
            builder[TimeZoneKey] = Utc;
            changed = true;
        }

        return changed ? builder.ConnectionString : connectionString;
    }

    /// <summary>
    /// 布尔设置的值是否为真
    /// </summary>
    /// <remarks>
    /// 照 PostgreSQL 的布尔解析：<c>on</c>、<c>1</c>，以及 <c>true</c>、<c>yes</c> 的非空前缀，不区分大小写
    /// </remarks>
    /// <param name="value">启动参数里写的值</param>
    /// <returns>会被 PostgreSQL 当成 on 为真</returns>
    private static bool IsOn(string value)
    {
        var lower = value.ToLowerInvariant();
        return lower is "on" or "1" || (lower.Length > 0 && ("true".StartsWith(lower, StringComparison.Ordinal) || "yes".StartsWith(lower, StringComparison.Ordinal)));
    }

    /// <summary>
    /// 时区名是否就是 UTC
    /// </summary>
    /// <remarks>
    /// 只认 <c>UTC</c> 与 <c>Etc/UTC</c>，不区分大小写（PostgreSQL 的时区名不区分大小写）；同为零偏移的别名（<c>GMT</c>、<c>Zulu</c> 等）不认，配置里写明 UTC
    /// </remarks>
    /// <param name="value">时区名，前后空白不计</param>
    /// <returns>是 UTC 为真</returns>
    private static bool IsUtc(string value)
    {
        var name = value.Trim();
        return string.Equals(name, Utc, StringComparison.OrdinalIgnoreCase) || string.Equals(name, "Etc/UTC", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 启动参数里的 <c>standard_conforming_strings</c> 设置
    /// </summary>
    /// <remarks>
    /// <c>-c name=value</c>、<c>-cname=value</c> 与 <c>--name=value</c> 三种写法，不区分大小写
    /// </remarks>
    /// <returns>编译期生成的正则，设置的值在名为 <c>value</c> 的组里</returns>
    [GeneratedRegex(@"(?:^|\s)(?:-c\s*|--)standard_conforming_strings\s*=\s*(?<value>\S*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StandardConformingStrings();

    /// <summary>
    /// 启动参数里的 <c>TimeZone</c> 设置
    /// </summary>
    /// <remarks>
    /// 写法同 <see cref="StandardConformingStrings"/>，不区分大小写
    /// </remarks>
    /// <returns>编译期生成的正则，设置的值在名为 <c>value</c> 的组里</returns>
    [GeneratedRegex(@"(?:^|\s)(?:-c\s*|--)timezone\s*=\s*(?<value>\S*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimeZone();
}
