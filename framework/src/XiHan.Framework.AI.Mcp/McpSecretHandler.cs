// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net.Http.Headers;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 把密钥写进请求，并限制响应的大小
/// </summary>
/// <remarks>
/// 在处理器链的最里层，发完就从请求上拿掉：外层的处理器在请求前后都看不到密钥。响应多大由对方决定，SDK 会整个读进内存，超过上限即中断这次请求
/// </remarks>
internal sealed class McpSecretHandler : DelegatingHandler
{
    /// <summary>
    /// 一个响应最多读多少字节
    /// </summary>
    public const long MaxResponseBytes = 4 * 1024 * 1024;

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri;
        // 应用拿同名客户端发的请求不是经连接发出的，没有密钥可写
        var credential = McpEndpointHandler.Of(request)?.Credential;
        if (credential is not null)
        {
            Attach(request, credential);
        }

        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 外层的处理器（如出站日志）在这之后还会读请求，成功失败都要还原
            request.RequestUri = address;
            if (credential is { Placement: not McpCredentialPlacement.Query })
            {
                request.Headers.Remove(credential.Name);
            }
        }

        try
        {
            // 先说了有多大的当场拒绝，没说的边读边数
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
            {
                throw LimitedReadStream.TooLarge(MaxResponseBytes);
            }

            response.Content = await LimitAsync(response.Content, cancellationToken).ConfigureAwait(false);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 把密钥写进请求
    /// </summary>
    /// <param name="request">请求</param>
    /// <param name="credential">密钥与它放在哪</param>
    private static void Attach(HttpRequestMessage request, McpCredential credential)
    {
        switch (credential.Placement)
        {
            case McpCredentialPlacement.Bearer:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.Secret);
                break;
            case McpCredentialPlacement.Header:
                request.Headers.TryAddWithoutValidation(credential.Name, credential.Secret);
                break;
            default:
                // 地址本来就带参数的接在后面
                var address = new UriBuilder(request.RequestUri!);
                var pair = $"{Uri.EscapeDataString(credential.Name)}={Uri.EscapeDataString(credential.Secret)}";
                address.Query = address.Query.Length > 1 ? $"{address.Query[1..]}&{pair}" : pair;
                request.RequestUri = address.Uri;
                break;
        }
    }

    /// <summary>
    /// 换成有上限的响应正文
    /// </summary>
    /// <param name="content">原来的正文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>读过上限即报错的正文，正文头照旧</returns>
    private static async Task<HttpContent> LimitAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var limited = new StreamContent(new LimitedReadStream(await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), MaxResponseBytes));
        foreach (var (name, values) in content.Headers.NonValidated)
        {
            limited.Headers.TryAddWithoutValidation(name, values);
        }

        return limited;
    }
}
