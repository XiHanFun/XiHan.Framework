// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace XiHan.Framework.ObjectStorage.FileSystem.Tests;

/// <summary>
/// 造出删不掉、读不了的文件与目录
/// </summary>
internal static class FilePermissions
{
    /// <summary>
    /// 特权进程不受文件权限约束，造不出删不掉、读不了的文件：跳过
    /// </summary>
    public static void SkipWhenNotEnforced()
        => Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "A privileged process is not bound by file permissions.");

    /// <summary>
    /// 让一个目录里的文件删不掉
    /// </summary>
    /// <param name="directory">文件所在的目录</param>
    /// <param name="held">Windows 上被别的程序占用的文件；其他平台上占用不妨碍删除，改为去掉目录的写权限</param>
    /// <returns>释放时恢复成能删</returns>
    public static IDisposable Undeletable(string directory, string held)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(Assert.Single(Directory.GetFiles(directory, held)), FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        var mode = File.GetUnixFileMode(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(directory, mode);
            }
        });
    }

    /// <summary>
    /// 让一个文件删不掉，它正被独占着写也行
    /// </summary>
    /// <param name="file">文件路径；Windows 上标成只读，其他平台上去掉所在目录的写权限</param>
    /// <returns>释放时恢复成能删</returns>
    public static IDisposable Undeletable(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Undeletable(Path.GetDirectoryName(file)!, Path.GetFileName(file));
        }

        File.SetAttributes(file, FileAttributes.ReadOnly);
        return new Restore(() =>
        {
            // 可以重复释放：恢复之后文件可能已经被清掉
            if (File.Exists(file))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
        });
    }

    /// <summary>
    /// 让当前用户能在一个目录里建文件、不能删文件
    /// </summary>
    /// <param name="directory">目录</param>
    /// <returns>释放时恢复成能删</returns>
    [SupportedOSPlatform("windows")]
    public static IDisposable CreateOnly(string directory)
    {
        var rule = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny);
        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        return new Restore(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                var current = info.GetAccessControl();
                current.RemoveAccessRule(rule);
                info.SetAccessControl(current);
            }
        });
    }

    /// <summary>
    /// 让当前用户读不了一个文件，或列不出一个目录
    /// </summary>
    /// <param name="path">文件或目录的路径</param>
    /// <returns>释放时恢复原来的权限</returns>
    public static IDisposable Unreadable(string path)
    {
        // Windows 上加一条拒绝读取的规则，其他平台去掉全部权限位
        if (OperatingSystem.IsWindows())
        {
            DenyRead(path, true);
            return new Restore(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    DenyRead(path, false);
                }
            });
        }

        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, mode);
            }
        });
    }

    /// <summary>
    /// 加上或去掉拒绝当前用户读取的规则
    /// </summary>
    /// <param name="path">文件或目录的路径；对目录来说读取就是列出内容</param>
    /// <param name="deny">加上为真，去掉为假</param>
    [SupportedOSPlatform("windows")]
    private static void DenyRead(string path, bool deny)
    {
        var file = new FileInfo(path);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        var security = file.GetAccessControl();
        if (deny)
        {
            security.AddAccessRule(rule);
        }
        else
        {
            security.RemoveAccessRule(rule);
        }

        file.SetAccessControl(security);
    }

    /// <summary>
    /// 释放时执行一个动作
    /// </summary>
    /// <param name="action">要执行的动作</param>
    private sealed class Restore(Action action) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose() => action();
    }
}
