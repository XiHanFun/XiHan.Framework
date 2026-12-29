// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using XiHan.Framework.Plugins.Protocol.V1;
using PluginHost = XiHan.Framework.Plugins.Protocol.V1.Host;
using Status = XiHan.Framework.Plugins.Protocol.V1.Status;

namespace EchoPlugin;

/// <summary>
/// 回调宿主 <c>Host</c> 服务的客户端：按环境变量选宿主端点，每次调用带会话令牌
/// </summary>
/// <remarks>
/// <c>XIHAN_PLUGIN_HOST_ADDRESS</c> 是按宿主偏好排序、以 <c>;</c> 分隔的端点列表，取第一个本进程能连的（<c>spec/plugin/handshake.md</c> §4）。变量缺失、不合法或没有能连的项时照常服务，回调一律以 <c>PLUGINS_UNAVAILABLE_001</c> + <c>plugins.host.unavailable</c> 失败、不发请求
/// </remarks>
internal sealed class HostClient : IDisposable
{
    /// <summary>
    /// 命名管道地址前缀
    /// </summary>
    private const string PipePrefix = @"\\.\pipe\";

    /// <summary>
    /// 没有可用回调端点时 <c>reason</c> 的固定文本
    /// </summary>
    private const string NoEndpoint = "no supported callback endpoint";

    /// <summary>
    /// 会话令牌
    /// </summary>
    private readonly string _session = Environment.GetEnvironmentVariable("XIHAN_PLUGIN_SESSION") ?? string.Empty;

    /// <summary>
    /// 按需创建的通道
    /// </summary>
    /// <remarks>
    /// 没有可用端点时不创建
    /// </remarks>
    private readonly Lazy<GrpcChannel>? _channel;

    /// <summary>
    /// 按环境变量选定端点
    /// </summary>
    public HostClient()
    {
        Endpoint = Select(Environment.GetEnvironmentVariable("XIHAN_PLUGIN_HOST_ADDRESS"));
        // 选到了端点才备好通道，第一次回调时才真正创建
        if (Endpoint is { } endpoint)
        {
            _channel = new Lazy<GrpcChannel>(() => CreateChannel(endpoint.Network, endpoint.Address));
        }
    }

    /// <summary>
    /// 选定的回调端点
    /// </summary>
    /// <remarks>
    /// 没有可用的为 <see langword="null"/>
    /// </remarks>
    public (string Network, string Address)? Endpoint { get; }

    /// <summary>
    /// 经宿主管道调用一个操作
    /// </summary>
    /// <remarks>
    /// 返回宿主的结果与载荷；没有可用端点时不发请求，返回不可用
    /// </remarks>
    /// <param name="operation">要调用的操作 ID</param>
    /// <param name="payload">JSON 载荷</param>
    /// <param name="metadata">随调用转发的元数据；<see langword="null"/> 为不带</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>宿主的应答；没有可用端点时是不可用的失败</returns>
    public async Task<InvokeResponse> InvokeAsync(string operation, ByteString payload, InvocationMetadata? metadata, CancellationToken cancellationToken)
    {
        // 没有可用的回调端点：不发请求，直接返回不可用
        if (_channel is null)
        {
            return new InvokeResponse { Status = Unavailable() };
        }

        var client = new PluginHost.HostClient(_channel.Value);
        var request = new InvokeRequest { Operation = operation, Payload = payload };
        // 有元数据才写进请求，租户等上下文随它带回宿主
        if (metadata is not null)
        {
            request.Metadata = metadata;
        }

        return await client.InvokeAsync(request, Headers(), cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 经宿主的消息代理发布一批信封
    /// </summary>
    /// <remarks>
    /// 逐项结果与信封一一对应；没有可用端点时不发请求，每一项都是不可用
    /// </remarks>
    /// <param name="envelopes">要发布的信封</param>
    /// <param name="metadata">随调用转发的元数据；<see langword="null"/> 为不带</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>逐项结果，与信封一一对应</returns>
    public async Task<PublishResponse> PublishAsync(IEnumerable<Envelope> envelopes, InvocationMetadata? metadata, CancellationToken cancellationToken)
    {
        var request = new PublishRequest { Envelopes = { envelopes } };
        // 有元数据才写进请求
        if (metadata is not null)
        {
            request.Metadata = metadata;
        }

        // 没有可用的回调端点：不发请求，每一项都答不可用
        if (_channel is null)
        {
            return new PublishResponse { Results = { request.Envelopes.Select(static _ => Unavailable()) } };
        }

        var client = new PluginHost.HostClient(_channel.Value);
        return await client.PublishAsync(request, Headers(), cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // 通道创建过才释放，不为了释放再去创建
        if (_channel is { IsValueCreated: true } channel)
        {
            channel.Value.Dispose();
        }
    }

    /// <summary>
    /// 从端点列表里取第一个本进程能连的
    /// </summary>
    /// <remarks>
    /// 任何一项不合法整个值就不合法；Windows 上命名管道、Unix 域套接字与 TCP 都能连，其他系统没有命名管道
    /// </remarks>
    /// <param name="text">环境变量 <c>XIHAN_PLUGIN_HOST_ADDRESS</c> 的值</param>
    /// <returns>选中的网络类型与地址；没有值、值不合法或没有能连的为 <see langword="null"/></returns>
    internal static (string Network, string Address)? Select(string? text)
    {
        // 宿主没给回调端点
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var entries = new List<(string Network, string Address)>();
        // 先校验全部端点：每项是「网络 地址」，以分号分隔
        foreach (var item in text.Split(';'))
        {
            var space = item.IndexOf(' ', StringComparison.Ordinal);
            // 缺少空格或网络为空：整个值作废
            if (space <= 0)
            {
                return null;
            }

            var network = item[..space];
            var address = item[(space + 1)..];
            // 网络不认识、地址为空或含空白、TCP 不是回环地址：整个值作废
            if (network is not ("unix" or "tcp" or "npipe") || address.Length == 0 || address.Any(char.IsWhiteSpace) || (network == "tcp" && !IsLoopback(address)))
            {
                return null;
            }

            entries.Add((network, address));
        }

        // 按宿主的偏好顺序取第一个能连的
        foreach (var entry in entries)
        {
            // 命名管道只有 Windows 能连，其他系统跳过
            if (entry.Network != "npipe" || OperatingSystem.IsWindows())
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// 每次调用的元数据：会话令牌
    /// </summary>
    /// <returns>带会话令牌的 gRPC 元数据</returns>
    private Metadata Headers() => new() { { "xihan-plugin-session", _session } };

    /// <summary>
    /// 没有可用回调端点时的状态
    /// </summary>
    /// <returns>不可用的失败，说明里写没有可用的回调端点</returns>
    private static Status Unavailable() => new()
    {
        Ok = false,
        Error = new Error
        {
            Code = "PLUGINS_UNAVAILABLE_001",
            MessageKey = "plugins.host.unavailable",
            Details = new JsonObject { ["id"] = EchoPluginService.PluginId, ["reason"] = NoEndpoint }.ToJsonString(),
        },
    };

    /// <summary>
    /// TCP 地址是规范写法的回环地址加端口
    /// </summary>
    /// <remarks>
    /// <c>127.0.0.0/8</c> 的点分十进制（四段、不带前导零）或 <c>[::1]</c>，端口 1–65535、不带前导零（handshake.md §2）
    /// </remarks>
    /// <param name="address">「主机:端口」形式的地址</param>
    /// <returns>是规范写法的回环地址加合法端口为真</returns>
    private static bool IsLoopback(string address)
    {
        var colon = address.LastIndexOf(':');
        // 没有端口，或端口不在 1–65535
        if (colon <= 0 || !IsNumber(address[(colon + 1)..], 1, 65535))
        {
            return false;
        }

        var host = address[..colon];
        // IPv6 只认 [::1] 这一种写法
        if (host == "[::1]")
        {
            return true;
        }

        // IPv4 必须是 127 开头的四段，每段 0–255
        var segments = host.Split('.');
        return segments.Length == 4 && segments[0] == "127" && segments.All(static s => IsNumber(s, 0, 255));
    }

    /// <summary>
    /// 不带正负号与前导零的 ASCII 十进制数，在范围内
    /// </summary>
    /// <param name="text">要检查的文本</param>
    /// <param name="min">允许的最小值</param>
    /// <param name="max">允许的最大值</param>
    /// <returns>写法规范且在范围内为真</returns>
    private static bool IsNumber(string text, int min, int max)
    {
        // 先挡掉空串、过长、前导零与非数字，之后的解析不会失败
        if (text.Length is 0 or > 5 || (text.Length > 1 && text[0] == '0') || !text.All(char.IsAsciiDigit))
        {
            return false;
        }

        var value = int.Parse(text, CultureInfo.InvariantCulture);
        return value >= min && value <= max;
    }

    /// <summary>
    /// 按端点建通道
    /// </summary>
    /// <param name="network">网络类型：<c>unix</c>、<c>npipe</c> 或 <c>tcp</c></param>
    /// <param name="address">该网络类型的地址</param>
    /// <returns>新建的通道，由调用方释放</returns>
    private static GrpcChannel CreateChannel(string network, string address)
    {
        // 命名管道在没有服务端时会一直等：连接也要有超时
        var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) };
        switch (network)
        {
            case "unix":
                // Unix 域套接字：连接改由回调接到套接字文件，下面的 http 地址只是占位
                handler.ConnectCallback = async (_, cancellationToken) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(address), cancellationToken).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        // 没连上：释放套接字，异常照常抛出
                        socket.Dispose();
                        throw;
                    }
                };
                return Open("http://localhost");
            case "npipe":
                // 命名管道：客户端只认管道名，去掉地址里的前缀
                var pipeName = address.StartsWith(PipePrefix, StringComparison.OrdinalIgnoreCase) ? address[PipePrefix.Length..] : address;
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
                return Open("http://localhost");
            default:
                // TCP：直接按回环地址与端口连接
                return Open("http://" + address);
        }

        // 处理器是这里建的：释放通道时一起释放，连接才会关掉
        GrpcChannel Open(string target) => GrpcChannel.ForAddress(target, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
    }
}
