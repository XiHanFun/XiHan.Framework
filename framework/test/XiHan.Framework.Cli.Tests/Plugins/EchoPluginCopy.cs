// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Cli.Tests.Plugins;

/// <summary>
/// 示例插件 EchoPlugin 输出目录的一份副本，用来改出有问题的插件
/// </summary>
/// <remarks>
/// 释放时删除副本：Windows 上还有插件进程没退出时删不掉，测试随之失败
/// </remarks>
internal sealed class EchoPluginCopy : IDisposable
{
    /// <summary>
    /// 清单文件名
    /// </summary>
    private const string ManifestFile = "xihan.manifest.json";

    /// <summary>
    /// 复制示例插件的输出目录
    /// </summary>
    public EchoPluginCopy()
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("xihan-cli-plugin-").FullName;
        // 示例的输出目录没有子目录
        foreach (var file in System.IO.Directory.EnumerateFiles(BuiltDirectory))
        {
            File.Copy(file, Path.Combine(Directory, Path.GetFileName(file)));
        }
    }

    /// <summary>
    /// 示例插件已构建的输出目录
    /// </summary>
    /// <remarks>
    /// 测试输出在 .../bin/&lt;Configuration&gt;/net10.0/，示例在 samples/EchoPlugin/bin/&lt;Configuration&gt;/net10.0/
    /// </remarks>
    public static string BuiltDirectory { get; } = Locate();

    /// <summary>
    /// 副本的目录
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// 改写副本里的清单
    /// </summary>
    /// <param name="edit">对清单根对象的改动</param>
    public void EditManifest(Action<JsonObject> edit)
    {
        var path = Path.Combine(Directory, ManifestFile);
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edit(manifest);
        File.WriteAllText(path, manifest.ToJsonString());
    }

    /// <summary>
    /// 删除副本里的一个文件
    /// </summary>
    /// <param name="name">文件名</param>
    public void Delete(string name) => File.Delete(Path.Combine(Directory, name));

    /// <inheritdoc />
    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

    /// <summary>
    /// 按测试输出目录的构建配置找到示例的输出目录
    /// </summary>
    /// <returns>示例插件的输出目录</returns>
    private static string Locate()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.Combine(FrameworkWorkspace.Root, "samples", "EchoPlugin", "bin", output.Parent!.Name, output.Name);
    }
}
