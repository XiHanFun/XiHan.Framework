// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace XiHan.Framework.Cli.Integration;

/// <summary>
/// 识别当前项目的根目录与引用的框架版本
/// </summary>
/// <remarks>
/// 从起点向上定位项目根，再向下扫描项目文件与 <c>.props</c> 里的 <c>XiHan.Framework.*</c> 包引用（含中央包管理的 <c>PackageVersion</c>）；扫描有文件数上限，跳过构建产物与依赖目录
/// </remarks>
internal static partial class ProjectDetector
{
    /// <summary>
    /// 最多扫描的构建文件数
    /// </summary>
    private const int MaxFiles = 2000;

    /// <summary>
    /// 不进入的目录
    /// </summary>
    private static readonly HashSet<string> _skippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "node_modules", "dist", "artifacts", "TestResults",
    };

    /// <summary>
    /// 识别
    /// </summary>
    /// <param name="start">起点目录</param>
    /// <returns>项目根与引用的框架版本；找不到根时两者都为 <see langword="null"/>，没有引用框架包时只有版本为 <see langword="null"/></returns>
    public static ProjectInfo Detect(string start)
    {
        ArgumentNullException.ThrowIfNull(start);
        var root = Directory.Exists(start) ? FindRoot(start) : null;
        // 起点不是目录，或一路向上都没有项目的痕迹
        if (root is null)
        {
            return new ProjectInfo(null, null);
        }

        var versions = new Dictionary<string, int>(StringComparer.Ordinal);
        // 统计每个框架版本被引用的次数，扫描的文件数有上限
        foreach (var file in EnumerateBuildFiles(root).Take(MaxFiles))
        {
            foreach (Match match in PackageReference().Matches(File.ReadAllText(file)))
            {
                var version = match.Groups["version"].Value;
                versions[version] = versions.GetValueOrDefault(version) + 1;
            }
        }

        // 同一项目混用多个版本时取引用次数最多的；次数相同取字典序靠后的（通常是较新的）
        var detected = versions.Count == 0 ? null : versions.OrderByDescending(static p => p.Value).ThenByDescending(static p => p.Key, StringComparer.Ordinal).First().Key;
        return new ProjectInfo(root, detected);
    }

    /// <summary>
    /// 向上找项目根：先找 git 仓库根，再找含解决方案或项目文件的目录
    /// </summary>
    /// <param name="start">起点目录</param>
    /// <returns>项目根的完整路径；找不到时为 <see langword="null"/></returns>
    private static string? FindRoot(string start)
        // worktree 与子模块里的 .git 是文件而不是目录，两种都认
        => FindUp(start, static d => Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git")))
            ?? FindUp(start, static d => d.EnumerateFiles("*.sln*").Any() || d.EnumerateFiles("*.csproj").Any());

    /// <summary>
    /// 从起点向上找第一个满足条件的目录
    /// </summary>
    /// <param name="start">起点目录</param>
    /// <param name="match">目录是否满足条件</param>
    /// <returns>第一个满足条件的目录的完整路径；一直到文件系统的根都没有时为 <see langword="null"/></returns>
    private static string? FindUp(string start, Func<DirectoryInfo, bool> match)
    {
        // 从起点自身开始逐级向上
        for (var directory = new DirectoryInfo(Path.GetFullPath(start)); directory is not null; directory = directory.Parent)
        {
            if (match(directory))
            {
                return directory.FullName;
            }
        }

        return null;
    }

    /// <summary>
    /// 深度优先列出项目文件与 <c>.props</c>
    /// </summary>
    /// <param name="root">项目根目录</param>
    /// <returns>项目文件与 <c>.props</c> 的路径，边遍历边给出</returns>
    private static IEnumerable<string> EnumerateBuildFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        // 用栈代替递归；结果逐个给出，调用方取够上限就停止遍历
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                // 不跟随目录链接：链接成环时遍历不停，指向树外时读到别的项目（ADR-0221）
                if (!_skippedDirectories.Contains(Path.GetFileName(child)) && new DirectoryInfo(child).LinkTarget is null)
                {
                    pending.Push(child);
                }
            }

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                // 包引用只会写在项目文件与 .props（含中央包管理）里
                if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".props", StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }
        }
    }

    /// <summary>
    /// <c>PackageReference</c> 或 <c>PackageVersion</c> 里的框架包版本
    /// </summary>
    /// <returns>源生成的正则，版本在 <c>version</c> 组里；含 <c>$</c> 的 MSBuild 变量不匹配</returns>
    [GeneratedRegex("""<Package(?:Reference|Version)\s+Include="XiHan\.Framework\.[\w.]+"\s+Version="(?<version>[^"$]+)"\s*/?>""")]
    private static partial Regex PackageReference();
}
