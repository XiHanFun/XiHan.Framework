// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Diagnostics;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;

/// <summary>
/// 示例插件输出目录的一份临时副本
/// </summary>
/// <remarks>
/// 用例在副本上改清单或拿掉文件，不碰示例的构建产物；释放时删除副本（应在宿主停止之后）。EchoPlugin 从自己所在目录读清单，改副本里的清单等于同时改了宿主与插件两边看到的清单
/// </remarks>
internal sealed class PluginCopy : IDisposable
{
    /// <summary>
    /// 复制示例插件的输出目录
    /// </summary>
    public PluginCopy(string source)
    {
        Directory = Path.Combine(Path.GetTempPath(), "xihan-plugin-tests", Guid.NewGuid().ToString("N"));
        CopyTree(source, Directory);
    }

    /// <summary>
    /// 副本目录
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// 副本里的清单路径
    /// </summary>
    public string ManifestPath => Path.Combine(Directory, "xihan.manifest.json");

    /// <summary>
    /// 改写副本里的清单文本
    /// </summary>
    public void EditManifest(Func<string, string> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var original = File.ReadAllText(ManifestPath);
        var edited = edit(original);
        if (string.Equals(original, edited, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The manifest edit did not change anything.");
        }

        File.WriteAllText(ManifestPath, edited);
    }

    /// <summary>
    /// 从副本启动、还在运行的插件进程
    /// </summary>
    /// <remarks>
    /// 宿主启动失败的用例据此核对插件没有留下：那时没有宿主实例可以问
    /// </remarks>
    /// <returns>进程 ID；没有时为空列表</returns>
    public IReadOnlyList<int> RunningProcesses()
    {
        var running = new List<int>();
        foreach (var process in Process.GetProcessesByName("EchoPlugin"))
        {
            using (process)
            {
                try
                {
                    // 并行的用例也在跑同名进程，只算这份副本里的；临时目录可能是短路径或链接，所以只比目录名
                    if (process.MainModule?.FileName.Contains(Path.GetFileName(Directory), StringComparison.OrdinalIgnoreCase) == true)
                    {
                        running.Add(process.Id);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    // 列出之后它自己退出了：不算在运行
                }
            }
        }

        return running;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 插件进程刚退出时文件句柄可能还没释放：留给 PrivateTempDirectory 在全部用例跑完后删除
        }
    }

    /// <summary>
    /// 递归复制目录（Unix 上 File.Copy 保留可执行位）
    /// </summary>
    private static void CopyTree(string source, string target)
    {
        System.IO.Directory.CreateDirectory(target);
        foreach (var file in System.IO.Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in System.IO.Directory.EnumerateDirectories(source))
        {
            CopyTree(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}
