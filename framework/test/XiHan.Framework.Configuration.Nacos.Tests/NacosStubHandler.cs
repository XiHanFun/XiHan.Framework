// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;

namespace XiHan.Framework.Configuration.Nacos.Tests;

/// <summary>
/// 按 Nacos 2.x 的 v1 配置接口或 3.x 的 v3 客户端接口作答的 HTTP 桩
/// </summary>
/// <remarks>
/// 只认一份配置、只在 <see cref="ContextPath"/> 下作答。<see cref="Api"/> 为 <see cref="NacosApiVersion.V1"/> 时像 2.x：取配置返回 <see cref="Content"/>，监听按 Nacos 的约定把报来的 MD5 与 <see cref="ContentMd5"/> 逐字比较，相同为未变化（空响应），不同报告这一项变化，v3 的路径一律 404。为 <see cref="NacosApiVersion.V3"/> 时像 3.3：存活接口答 v3 信封，取配置答 <c>{code, message, data}</c>，不存在是 HTTP 200 + <c>code</c> 20004，v1 的路径一律 404。两种都在各自的登录路径发一个令牌。记录收到的每个请求
/// </remarks>
internal sealed class NacosStubHandler : HttpMessageHandler
{
    /// <summary>
    /// 扮演的服务端接口版本
    /// </summary>
    /// <remarks>
    /// 缺省是 2.x 的 <see cref="NacosApiVersion.V1"/>
    /// </remarks>
    public NacosApiVersion Api { get; set; } = NacosApiVersion.V1;

    /// <summary>
    /// 服务端的上下文路径
    /// </summary>
    /// <remarks>
    /// 缺省是 Nacos 的 <c>/nacos</c>
    /// </remarks>
    public string ContextPath { get; set; } = "/nacos";

    /// <summary>
    /// 配置是否存在
    /// </summary>
    public bool Exists { get; set; } = true;

    /// <summary>
    /// 配置内容
    /// </summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// 服务端存的内容 MD5（Nacos 按 UTF-8 编码计算的小写十六进制）
    /// </summary>
    public string ContentMd5 { get; set; } = string.Empty;

    /// <summary>
    /// 取配置的应答是否给出 MD5
    /// </summary>
    /// <remarks>
    /// v1 是 <c>Content-MD5</c> 头，v3 是 <c>data.md5</c>（不给时为空串）
    /// </remarks>
    public bool SendContentMd5Header { get; set; }

    /// <summary>
    /// 收到的请求：方法与路径（不含查询）
    /// </summary>
    public ConcurrentQueue<(HttpMethod Method, string Path)> Requests { get; } = new();

    /// <summary>
    /// 收到的取配置请求的查询串
    /// </summary>
    public ConcurrentQueue<string> FetchQueries { get; } = new();

    /// <summary>
    /// 监听请求里报来的 MD5，按收到的顺序
    /// </summary>
    public ConcurrentQueue<string> ListenedMd5 { get; } = new();

    /// <summary>
    /// 登录之后的请求怎样带令牌：<c>Authorization</c> 头与查询串
    /// </summary>
    /// <remarks>
    /// 不含登录与探测版本的请求
    /// </remarks>
    public ConcurrentQueue<(string? Authorization, string Query)> Credentials { get; } = new();

    /// <summary>
    /// 为非空时取配置以这个状态码与正文作答
    /// </summary>
    public (HttpStatusCode Status, string Body)? FailFetch { get; set; }

    /// <summary>
    /// 为真时取配置只答响应头，正文一直不来
    /// </summary>
    /// <remarks>
    /// 读正文的一方只能等到自己超时或取消
    /// </remarks>
    public bool StallFetchBody { get; set; }

    /// <summary>
    /// 为非空时登录以这个状态码与正文作答
    /// </summary>
    public (HttpStatusCode Status, string Body)? FailLogin { get; set; }

    /// <summary>
    /// 为非空时存活接口以这个状态码与正文作答
    /// </summary>
    public (HttpStatusCode Status, string Body)? FailProbe { get; set; }

    /// <summary>
    /// 登录发出的令牌
    /// </summary>
    /// <remarks>
    /// <see cref="RequiresToken"/> 时也是唯一认的令牌：改掉它就是服务端作废了先前发出的
    /// </remarks>
    public string Token { get; set; } = "stub-token";

    /// <summary>
    /// 为非空时，没有带现行令牌的取配置与监听以这个状态码作答
    /// </summary>
    public HttpStatusCode? RequiresToken { get; set; }

    /// <summary>
    /// 是否已释放
    /// </summary>
    public bool Disposed { get; private set; }

    /// <summary>
    /// 取配置的次数
    /// </summary>
    public int Fetches => Requests.Count(r => r.Method == HttpMethod.Get && r.Path == ConfigPath);

    /// <summary>
    /// 登录的次数
    /// </summary>
    public int Logins => Requests.Count(r => r.Method == HttpMethod.Post && r.Path == LoginPath);

    /// <summary>
    /// 探测版本的次数
    /// </summary>
    public int Probes => Requests.Count(r => r.Path == ContextPath + "/v3/admin/core/state/liveness");

    /// <summary>
    /// 本版本取配置的路径
    /// </summary>
    private string ConfigPath => ContextPath + (Api == NacosApiVersion.V3 ? "/v3/client/cs/config" : "/v1/cs/configs");

    /// <summary>
    /// 本版本登录的路径
    /// </summary>
    private string LoginPath => ContextPath + (Api == NacosApiVersion.V3 ? "/v3/auth/user/login" : "/v1/auth/login");

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.Enqueue((request.Method, path));
        if (request.Method == HttpMethod.Post && path == LoginPath)
        {
            return FailLogin is { } failedLogin
                ? Text(failedLogin.Status, failedLogin.Body)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"accessToken":"{{Token}}","tokenTtl":18000}""", Encoding.UTF8, "application/json") };
        }

        if (request.Method == HttpMethod.Get && path == ContextPath + "/v3/admin/core/state/liveness")
        {
            // 2.x 没有这个路径
            return FailProbe is { } failedProbe ? Text(failedProbe.Status, failedProbe.Body)
                : Api == NacosApiVersion.V3 ? Json(HttpStatusCode.OK, """{"code":0,"data":"ok","message":"success"}""")
                : NotFound(path);
        }

        Credentials.Enqueue((request.Headers.Authorization?.ToString(), request.RequestUri.Query));
        if (RequiresToken is { } denied && request.Headers.Authorization?.Parameter != Token)
        {
            return Text(denied, "token invalid!");
        }

        if (request.Method == HttpMethod.Get && path == ConfigPath)
        {
            FetchQueries.Enqueue(request.RequestUri.Query);
            if (FailFetch is { } failure)
            {
                return Text(failure.Status, failure.Body);
            }

            if (StallFetchBody)
            {
                // 没有人往管道里写：读它一直等到令牌取消
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Pipe().Reader.AsStream()) };
            }

            return Api == NacosApiVersion.V3 ? FetchV3() : FetchV1();
        }

        if (Api == NacosApiVersion.V1 && request.Method == HttpMethod.Post && path == ContextPath + "/v1/cs/configs/listener")
        {
            // Listening-Configs：dataId ^2 group ^2 md5 [^2 tenant] ^1
            var form = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var listening = WebUtility.UrlDecode(form["Listening-Configs=".Length..]);
            var fields = listening.TrimEnd('\u0001').Split('\u0002');
            ListenedMd5.Enqueue(fields[2]);
            var changed = fields[2] == ContentMd5 && Exists ? string.Empty : WebUtility.UrlEncode($"{fields[0]}\u0002{fields[1]}\u0001");
            return Text(HttpStatusCode.OK, changed);
        }

        return NotFound(path);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }

    /// <summary>
    /// 纯文本应答
    /// </summary>
    private static HttpResponseMessage Text(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    /// <summary>
    /// 路径不存在的应答
    /// </summary>
    /// <remarks>
    /// 与 Spring 的缺省 404 一样：没有 v3 信封
    /// </remarks>
    private static HttpResponseMessage NotFound(string path) => Json(HttpStatusCode.NotFound, $$"""{"timestamp":"2026-12-03T00:00:00Z","status":404,"error":"Not Found","path":"{{path}}"}""");

    /// <summary>
    /// JSON 应答
    /// </summary>
    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>
    /// 按 v1 作答取配置
    /// </summary>
    /// <remarks>
    /// 不存在是 404；与真实响应一致，HttpClient 把 <c>Content-MD5</c> 归入内容头
    /// </remarks>
    private HttpResponseMessage FetchV1()
    {
        if (!Exists)
        {
            return Text(HttpStatusCode.NotFound, "config data not exist");
        }

        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Content, Encoding.UTF8, "text/plain") };
        if (SendContentMd5Header)
        {
            response.Content.Headers.TryAddWithoutValidation("Content-MD5", ContentMd5);
        }

        return response;
    }

    /// <summary>
    /// 按 v3 作答取配置
    /// </summary>
    /// <remarks>
    /// 与 3.3 一致：不存在也是 HTTP 200，信封的 <c>code</c> 是 20004
    /// </remarks>
    private HttpResponseMessage FetchV3()
    {
        if (!Exists)
        {
            return Json(HttpStatusCode.OK, """{"code":20004,"data":null,"message":"resource not found"}""");
        }

        var data = new Dictionary<string, object?>
        {
            ["content"] = Content,
            ["contentType"] = "json",
            ["md5"] = SendContentMd5Header ? ContentMd5 : string.Empty,
            ["lastModified"] = 1796279025164,
        };
        return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new Dictionary<string, object?> { ["code"] = 0, ["data"] = data, ["message"] = "success" }));
    }
}
