// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Pipes;
using System.Net.Sockets;
using Grpc.Net.Client;
using XiHan.Framework.Plugins.Protocol.Handshake;

namespace XiHan.Framework.Plugins.OutOfProcess.Processes;

/// <summary>
/// 为本机端点创建 gRPC 通道
/// </summary>
/// <remarks>
/// Unix 域套接字与命名管道经 <see cref="SocketsHttpHandler.ConnectCallback"/> 连接，TCP 直接连接回环地址
/// </remarks>
internal static class PluginChannelFactory
{
    /// <summary>
    /// 命名管道地址前缀
    /// </summary>
    private const string PipePrefix = @"\\.\pipe\";

    /// <summary>
    /// 创建通道（HTTP/2 明文）
    /// </summary>
    /// <param name="endpoint">插件公布的端点</param>
    /// <returns>新建的通道，由调用方释放；第一次调用时才连接</returns>
    public static GrpcChannel Create(PluginEndpoint endpoint)
    {
        // 空闲连接不回收；30 秒没收到数据就发一次保活，再过 10 秒没有应答就断开
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            KeepAlivePingDelay = TimeSpan.FromSeconds(30),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(10),
            EnableMultipleHttp2Connections = true,
        };

        var address = "http://localhost";
        // Unix 域套接字与命名管道由回调建立连接，http 地址只是占位
        switch (endpoint.Network)
        {
            case PluginEndpoint.Unix:
                var socketPath = endpoint.Address;
                handler.ConnectCallback = async (_, cancellationToken) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        // 没连上：释放套接字，异常照常抛出
                        socket.Dispose();
                        throw;
                    }
                };
                break;
            case PluginEndpoint.NamedPipe:
                // 客户端只认管道名，去掉地址里的前缀
                var pipeName = endpoint.Address.StartsWith(PipePrefix, StringComparison.OrdinalIgnoreCase) ? endpoint.Address[PipePrefix.Length..] : endpoint.Address;
                handler.ConnectCallback = async (_, cancellationToken) =>
                {
                    var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    try
                    {
                        await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
                        return pipe;
                    }
                    catch
                    {
                        // 没连上：释放管道，异常照常抛出
                        await pipe.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                };
                break;
            default:
                // TCP：直接按回环地址与端口连接
                address = "http://" + endpoint.Address;
                break;
        }

        return GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
    }
}
