// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// <see cref="IHostApplicationBuilder"/> 的接入点
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class HostApplicationBuilderExtensions
{
    /// <summary>
    /// 在宿主构建器上装配 XiHan 应用：共享宿主的服务集合与配置，<see cref="App"/> 随宿主启动与停止
    /// </summary>
    /// <typeparam name="TBuilder">宿主构建器的类型</typeparam>
    /// <param name="builder">宿主构建器</param>
    /// <param name="configure">对应用构建器的配置：加入特性、指定提供者等</param>
    /// <returns><paramref name="builder"/> 本身，便于连写</returns>
    public static TBuilder AddXiHan<TBuilder>(this TBuilder builder, Action<AppBuilder> configure)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        // 依次创建应用构建器、执行调用方的配置、求解并登记全部服务；装配错误在这里就抛出
        var appBuilder = new AppBuilder(builder.Services, builder.Configuration);
        configure(appBuilder);
        appBuilder.Build();
        return builder;
    }
}
