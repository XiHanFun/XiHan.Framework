// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.AI.Mcp.Tests.Fixtures;

/// <summary>
/// 应用挂在命名客户端上的处理器：像出站日志那样，请求前后都把地址与请求头记下来
/// </summary>
/// <param name="seen">记到哪里</param>
internal sealed class WatchingHandler(List<string> seen) : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Watch(request);
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        finally
        {
            Watch(request);
        }
    }

    /// <summary>
    /// 记下此刻的请求
    /// </summary>
    private void Watch(HttpRequestMessage request)
    {
        lock (seen)
        {
            seen.Add($"{request.Method} {request.RequestUri!.AbsoluteUri}\n{request.Headers}");
        }
    }
}
