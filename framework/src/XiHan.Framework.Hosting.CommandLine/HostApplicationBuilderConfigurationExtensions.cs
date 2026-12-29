// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.CommandLine;

/// <summary>
/// 通用宿主构建器上的装配
/// </summary>
/// <remarks>
/// 在内核的 <c>AddXiHan</c> 之前把 <c>XIHAN_CONFIG_PATH</c> 目录里的 JSON 文件作为可重载的配置源，插在 <c>appsettings.{环境}.json</c> 之后（RFC-0016）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class HostApplicationBuilderConfigurationExtensions
{
    /// <summary>
    /// 装配 XiHan 应用，并装载挂载的配置目录（存在时）
    /// </summary>
    /// <remarks>
    /// 目录里的文件紧接最后一个 appsettings 文件源（<c>appsettings.json</c> 或 <c>appsettings.{环境}.json</c>）插入：覆盖 appsettings，又被其后的开发环境用户机密、环境变量、命令行参数与应用随后添加的配置源覆盖。构建器里没有 appsettings 文件源（关掉了默认配置）时追加在末尾。文件变化触发 <c>IOptionsMonitor</c> 重载。随后登记启动 Banner 的选项（<see cref="StartupBannerOptions"/>，应用版本取自入口程序集），应用先登记的不覆盖；以命令行方式运行时 <see cref="CommandLineServiceCollectionExtensions.AddXiHanCommandLine"/> 会把它换成缺省关闭
    /// </remarks>
    /// <param name="builder">通用宿主构建器</param>
    /// <param name="configure">声明启用哪些特性与选项</param>
    /// <returns>传入的构建器，供链式调用</returns>
    public static HostApplicationBuilder AddXiHan(this HostApplicationBuilder builder, Action<AppBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        AddConfigurationDirectory(builder.Configuration, builder.Environment.EnvironmentName);
        // 启动 Banner 的应用版本取自入口程序集；在内核登记缺省选项之前登记，应用先登记的选项不覆盖
        builder.Services.TryAddSingleton(StartupBannerOptions.FromConfiguration(builder.Configuration, new StartupBannerOptions { ApplicationVersion = EntryAssemblyVersion.Resolve() }));
        return HostApplicationBuilderExtensions.AddXiHan(builder, configure);
    }

    /// <summary>
    /// 把挂载目录里的 JSON 文件按装载顺序插到最后一个 appsettings 文件源之后
    /// </summary>
    /// <param name="configuration">宿主的配置管理器，直接往里加配置源</param>
    /// <param name="environmentName">宿主的环境名，用来认出 <c>appsettings.{环境}.json</c></param>
    private static void AddConfigurationDirectory(ConfigurationManager configuration, string environmentName)
    {
        var files = ConfigurationDirectory.Resolve();
        // 没有挂载配置目录，配置源保持原样
        if (files.Count == 0)
        {
            return;
        }

        var sources = configuration.Sources;
        // 挂载目录是部署侧的文件配置，与 appsettings 同层：放在 appsettings.{环境}.json 之后才覆盖它；
        // 环境变量与命令行（以及开发环境的用户机密）在默认构建器里注册得更晚，因而仍覆盖目录里的文件
        var index = sources.Count;
        for (var i = sources.Count - 1; i >= 0; i--)
        {
            // 从后往前找到最后一个 appsettings 文件源，插到它的后面
            if (sources[i] is FileConfigurationSource { Path: { } path } && ConfigurationDirectory.IsApplicationSettings(path, environmentName))
            {
                index = i + 1;
                break;
            }
        }

        // 按装载顺序依次插入，后插的覆盖先插的；文件变化时自动重载
        foreach (var file in files)
        {
            var source = new JsonConfigurationSource { Path = file, Optional = true, ReloadOnChange = true };
            // 绝对路径要换成以所在目录为根的文件提供器，否则会按内容根目录去找
            source.ResolveFileProvider();
            sources.Insert(index++, source);
        }
    }
}
