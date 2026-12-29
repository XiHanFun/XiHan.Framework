// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

namespace XiHan.Framework.Security.InMemory;

/// <summary>
/// 内存安全选项
/// </summary>
/// <remarks>
/// 配置节 <c>XiHan:Security:InMemory</c>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record InMemorySecurityOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Security:InMemory";

    /// <summary>
    /// 租户声明类型的配置键
    /// </summary>
    /// <remarks>
    /// 与多租户选项读同一个键，Tenant 阶段的声明解析器按它认租户声明（RFC-0008 认证第 4 条）
    /// </remarks>
    public const string TenantClaimKey = "XiHan:MultiTenancy:TenantClaim";

    /// <summary>
    /// 主体上限
    /// </summary>
    /// <remarks>
    /// 默认 1000
    /// </remarks>
    public int MaxPrincipals
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum number of principals must be positive.");
    } = 1_000;

    /// <summary>
    /// 授予上限
    /// </summary>
    /// <remarks>
    /// 默认 10000
    /// </remarks>
    public int MaxGrants
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum number of grants must be positive.");
    } = 10_000;

    /// <summary>
    /// 主体记录的租户写成声明时用的声明类型
    /// </summary>
    /// <remarks>
    /// 默认 <c>tenant</c>，从 <see cref="TenantClaimKey"/> 读取，与多租户选项的 <c>TenantClaim</c> 一致
    /// </remarks>
    public string TenantClaim
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The tenant claim type cannot be empty.", nameof(value));
    } = "tenant";

    /// <summary>
    /// 装载的主体
    /// </summary>
    public IReadOnlyList<PrincipalRecord> Principals
    {
        get => field;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = [];

    /// <summary>
    /// 装载的授予
    /// </summary>
    public IReadOnlyList<PermissionGrant> Grants
    {
        get => field;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = [];

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// <c>MaxPrincipals</c>、<c>MaxGrants</c>、<c>Principals:&lt;id&gt;:{ApiKey, DisplayName, Roles, Tenant, Claims:*}</c>、<c>Grants:role:&lt;role&gt;</c> 与 <c>Grants:user:&lt;id&gt;</c>（逗号分隔的权限码，平台授予）、<c>AnyTenantGrants:role:&lt;role&gt;</c> 与 <c>AnyTenantGrants:user:&lt;id&gt;</c>（每个租户的授予，ADR-0197）；租户声明类型另从 <see cref="TenantClaimKey"/> 读取
    /// </remarks>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Security:InMemory</c> 节读取</param>
    /// <returns>读出的选项；没写的项保持默认值</returns>
    public static InMemorySecurityOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new InMemorySecurityOptions();
        // 以下各项都是写了才覆盖默认值
        if (ConfigurationValues.ReadInt32(configuration, $"{ConfigurationSection}:MaxPrincipals", 1) is { } maxPrincipals)
        {
            options = options with { MaxPrincipals = maxPrincipals };
        }

        if (ConfigurationValues.ReadInt32(configuration, $"{ConfigurationSection}:MaxGrants", 1) is { } maxGrants)
        {
            options = options with { MaxGrants = maxGrants };
        }

        if (configuration[TenantClaimKey] is { } tenantClaim)
        {
            options = options with { TenantClaim = tenantClaim };
        }

        // 每个子节是一个主体，节名就是主体 ID；API Key 必填
        var principals = new List<PrincipalRecord>();
        foreach (var section in configuration.GetSection($"{ConfigurationSection}:Principals").GetChildren())
        {
            principals.Add(new PrincipalRecord
            {
                Id = section.Key,
                ApiKey = section["ApiKey"] ?? throw new ArgumentException($"{ConfigurationSection}:Principals:{section.Key}:ApiKey is required."),
                DisplayName = section["DisplayName"],
                Roles = Split(section["Roles"]),
                Tenant = section["Tenant"],
                Claims = section.GetSection("Claims").GetChildren()
                    .Where(static c => c.Value is not null)
                    .Select(static c => new KeyValuePair<string, string>(c.Key, c.Value!))
                    .ToList(),
            });
        }

        // Grants 是平台授予、AnyTenantGrants 是每个租户的授予（ADR-0197）；租户专属授予只能在运行时通过 Grant 添加
        var grants = new List<PermissionGrant>();
        foreach (var (section, scope) in new (string Section, string? Scope)[] { ("Grants", null), ("AnyTenantGrants", PermissionGrant.AnyTenant) })
        {
            // 两种范围各分角色与用户两个配置节
            foreach (var kind in new[] { GrantSubject.Role, GrantSubject.User })
            {
                // 子节名是角色名或用户 ID，值是逗号分隔的权限码
                foreach (var subject in configuration.GetSection($"{ConfigurationSection}:{section}:{kind}").GetChildren())
                {
                    foreach (var permission in Split(subject.Value))
                    {
                        grants.Add(new PermissionGrant { Subject = new GrantSubject(kind, subject.Key), Permission = permission, TenantId = scope });
                    }
                }
            }
        }

        return options with { Principals = principals, Grants = grants };
    }

    /// <summary>
    /// 按逗号拆分并去掉空白与空项
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 得到空列表
    /// </remarks>
    /// <param name="value">逗号分隔的文本；没有时为 <see langword="null"/></param>
    /// <returns>拆出的各项</returns>
    private static List<string> Split(string? value)
        => value is null ? [] : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
