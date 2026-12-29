// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using System.Reflection.Emit;
using XiHan.Framework.Kernel;

namespace XiHan.Framework.Plugins.InProcess.Tests;

/// <summary>
/// 插件加载上下文解析程序集的次序
/// </summary>
/// <remarks>
/// 框架与 .NET 的程序集先用宿主的；宿主一份都没有时才用插件自带的
/// </remarks>
public sealed class PluginLoadContextTests : IDisposable
{
    /// <summary>
    /// 插件目录
    /// </summary>
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("xihan-plugin-context-");

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 加载上下文还没回收时程序集文件仍被占用：留给系统清理临时目录
        }
    }

    [Theory]
    [InlineData("Microsoft.Extensions.XiHanTestsOnly")]
    [InlineData("XiHan.Framework.TestsOnly")]
    public void SharedAssemblyThatTheHostLacks_IsLoadedFromThePlugin(string name)
    {
        Emit(name, new Version(1, 0, 0, 0));
        var context = new PluginLoadContext("test", Emit("Plugin", new Version(1, 0, 0, 0)));
        try
        {
            var assembly = context.LoadFromAssemblyName(new AssemblyName(name));

            Assert.Equal(Path.Combine(_directory.FullName, name + ".dll"), assembly.Location);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void SharedAssemblyThatTheHostHas_IsTheHostsOwn()
    {
        Emit("XiHan.Framework.Kernel", new Version(1, 0, 0, 0));
        var context = new PluginLoadContext("test", Emit("Plugin", new Version(1, 0, 0, 0)));
        try
        {
            Assert.Same(typeof(KernelErrors).Assembly, context.LoadFromAssemblyName(new AssemblyName("XiHan.Framework.Kernel")));
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void SharedAssemblyThatTheHostHasInAnOlderVersion_IsNotDuplicated()
    {
        // 插件要的版本比宿主的新：加载第二份会让同名类型在两边不是同一个，不如照旧报加载失败
        Emit("XiHan.Framework.Kernel", new Version(99, 0, 0, 0));
        var context = new PluginLoadContext("test", Emit("Plugin", new Version(1, 0, 0, 0)));
        try
        {
            Assert.ThrowsAny<IOException>(() => context.LoadFromAssemblyName(new AssemblyName("XiHan.Framework.Kernel, Version=99.0.0.0")));
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>
    /// 在插件目录里写一个空程序集
    /// </summary>
    /// <param name="name">程序集名，也是文件名</param>
    /// <param name="version">程序集版本</param>
    /// <returns>程序集文件的路径</returns>
    private string Emit(string name, Version version)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = version }, typeof(object).Assembly);
        builder.DefineDynamicModule(name);
        var path = Path.Combine(_directory.FullName, name + ".dll");
        builder.Save(path);
        return path;
    }
}
