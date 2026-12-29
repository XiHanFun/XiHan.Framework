// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Architecture.Tests.Model;

/// <summary>
/// 按相对路径定位规范里的文件
/// </summary>
internal static class SpecDocuments
{
    /// <summary>
    /// 一个规范文件的绝对路径
    /// </summary>
    /// <param name="relative">相对规范根目录的路径，用正斜杠</param>
    /// <returns>绝对路径，不核对文件在不在</returns>
    public static string PathOf(string relative) => Path.Combine([Workspace.SpecRoot, .. relative.Split('/')]);

    /// <summary>
    /// 枚举规范某个目录下的文件，含子目录
    /// </summary>
    /// <remarks>
    /// 不跟随链接：<c>.claude/skills</c> 指向 <c>.agents/skills</c>，跟进去会把同一份文件看两遍
    /// </remarks>
    /// <param name="directory">相对规范根目录的目录，用正斜杠；空串为规范根目录</param>
    /// <param name="extensions">要的扩展名，带点</param>
    /// <returns>相对规范根目录的路径，用正斜杠，按序号排序</returns>
    public static IReadOnlyList<string> Files(string directory, params string[] extensions)
    {
        // 点开头的目录在 Linux 上算隐藏，缺省会被跳过，这里只跳过链接
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return
        [
            .. Directory.EnumerateFiles(directory.Length == 0 ? Workspace.SpecRoot : PathOf(directory), "*", options)
                .Where(file => extensions.Contains(Path.GetExtension(file), StringComparer.Ordinal))
                .Select(static file => Path.GetRelativePath(Workspace.SpecRoot, file).Replace('\\', '/'))
                .Order(StringComparer.Ordinal),
        ];
    }
}
