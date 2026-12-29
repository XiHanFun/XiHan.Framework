// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions;

/// <summary>
/// 安全选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Security</c> 显式读取
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record SecurityOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Security";

    /// <summary>
    /// 为真时匿名调用在 Authenticate 阶段被拒绝（<see cref="SecurityErrors.NotAuthenticated"/>）
    /// </summary>
    /// <remarks>
    /// 默认 <see langword="false"/>：由策略决定
    /// </remarks>
    public bool RequireAuthentication { get; init; }

    /// <summary>
    /// 承载角色的声明类型
    /// </summary>
    /// <remarks>
    /// 默认 <c>role</c>
    /// </remarks>
    public string RoleClaim
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The role claim type must not be empty.", nameof(value));
    } = "role";

    /// <summary>
    /// 从配置读取：<c>RequireAuthentication</c>、<c>RoleClaim</c>
    /// </summary>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Security</c> 节读取</param>
    /// <returns>读出的选项；没写的项保持默认值</returns>
    public static SecurityOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new SecurityOptions();
        // 以下各项都是写了才覆盖默认值；布尔项写了就必须是 true 或 false
        if (ConfigurationValues.ReadBoolean(configuration, $"{ConfigurationSection}:RequireAuthentication") is { } require)
        {
            options = options with { RequireAuthentication = require };
        }

        if (configuration[$"{ConfigurationSection}:RoleClaim"] is { } roleClaim)
        {
            options = options with { RoleClaim = roleClaim };
        }

        return options;
    }
}
