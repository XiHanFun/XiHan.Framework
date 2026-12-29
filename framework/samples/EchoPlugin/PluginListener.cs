// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace EchoPlugin;

/// <summary>
/// 插件自己的监听端点：Windows 用命名管道，其他系统用临时目录下的 Unix 域套接字
/// </summary>
/// <remarks>
/// 套接字放在新建的私有目录里（0700），文件 0600；命名管道只允许当前用户（handshake.md §4）
/// </remarks>
internal sealed class PluginListener
{
    /// <summary>
    /// 命名管道地址前缀
    /// </summary>
    private const string PipePrefix = @"\\.\pipe\";

    /// <summary>
    /// 以网络类型与地址创建
    /// </summary>
    /// <param name="network">网络类型：<c>npipe</c> 或 <c>unix</c></param>
    /// <param name="address">命名管道的完整名，或套接字文件的路径</param>
    private PluginListener(string network, string address)
    {
        Network = network;
        Address = address;
    }

    /// <summary>
    /// 网络类型（<c>unix</c> / <c>npipe</c>）
    /// </summary>
    public string Network { get; }

    /// <summary>
    /// 地址
    /// </summary>
    public string Address { get; }

    /// <summary>
    /// 握手行
    /// </summary>
    public string HandshakeLine => $"xihan-plugin/1 {Network} {Address}";

    /// <summary>
    /// 选一个随机名字的端点
    /// </summary>
    /// <returns>还没开始监听的端点</returns>
    public static PluginListener Create()
    {
        var name = "xihan-echo-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        // Windows：用命名管道，不需要准备目录
        if (OperatingSystem.IsWindows())
        {
            return new PluginListener("npipe", PipePrefix + name);
        }

        // 新建只有本用户能进入的目录；随机名字已经存在说明有人抢先建了，不用
        var directory = Path.Combine(Path.GetTempPath(), name);
        if (Directory.Exists(directory) || File.Exists(directory))
        {
            throw new InvalidOperationException($"The plugin socket directory '{directory}' already exists.");
        }

        // 目录只给当前用户读、写、进入
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new PluginListener("unix", Path.Combine(directory, "plugin.sock"));
    }

    /// <summary>
    /// 监听开始后把套接字文件收紧到只给本用户读写
    /// </summary>
    public void Restrict()
    {
        // 只有套接字文件需要收紧权限，命名管道没有文件
        if (Network == "unix" && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Address, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>
    /// 退出时删掉套接字与私有目录
    /// </summary>
    public void Delete()
    {
        // 命名管道没有文件可删
        if (Network != "unix")
        {
            return;
        }

        try
        {
            File.Delete(Address);
            Directory.Delete(Path.GetDirectoryName(Address)!);
        }
        catch (IOException)
        {
            // 留给临时目录清理
        }
    }

    /// <summary>
    /// 让 Kestrel 以 HTTP/2 明文监听本端点
    /// </summary>
    /// <param name="kestrel">要加上监听的 Kestrel 选项</param>
    public void Listen(KestrelServerOptions kestrel)
    {
        if (Network == "npipe")
        {
            // 命名管道只允许当前用户连接
            kestrel.ListenNamedPipe(Address[PipePrefix.Length..], static listen => listen.Protocols = HttpProtocols.Http2);
        }
        else
        {
            // Unix 域套接字：按文件路径监听
            kestrel.ListenUnixSocket(Address, static listen => listen.Protocols = HttpProtocols.Http2);
        }
    }
}
