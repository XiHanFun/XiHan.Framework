// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Configuration.Nacos.Tests;

/// <summary>
/// 按主机名把请求转给各自的 HTTP 桩，扮演多台 Nacos
/// </summary>
/// <remarks>
/// <see cref="Down"/> 里的主机像连不上一样抛出 <see cref="HttpRequestException"/>。转给的桩归调用方，不随本处理器释放
/// </remarks>
internal sealed class NacosHostRouter : HttpMessageHandler
{
    /// <summary>
    /// 主机名到它的桩
    /// </summary>
    private readonly Dictionary<string, HttpMessageInvoker> _hosts;

    /// <summary>
    /// 创建
    /// </summary>
    public NacosHostRouter(IReadOnlyDictionary<string, NacosStubHandler> hosts)
        => _hosts = hosts.ToDictionary(static pair => pair.Key, static pair => new HttpMessageInvoker(pair.Value, disposeHandler: false), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 当作宕机的主机名
    /// </summary>
    public HashSet<string> Down { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var host = request.RequestUri!.Host;
        return Down.Contains(host)
            ? throw new HttpRequestException($"Connection refused ({host}).")
            : _hosts[host].SendAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var invoker in _hosts.Values)
            {
                invoker.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
