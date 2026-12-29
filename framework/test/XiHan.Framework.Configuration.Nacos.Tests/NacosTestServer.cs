// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace XiHan.Framework.Configuration.Nacos.Tests;

/// <summary>
/// 真实 Nacos 来自环境变量 <c>XIHAN_TEST_NACOS</c>（如 <c>http://localhost:8848</c>）
/// </summary>
/// <remarks>
/// 鉴权用 <c>XIHAN_TEST_NACOS_USERNAME</c> / <c>XIHAN_TEST_NACOS_PASSWORD</c>：服务端开着鉴权时（3.3 起缺省开启），发布与核对都要带令牌，必须给出。未设置地址时跳过需要它的用例。服务端是 2.x 还是 3.x 与客户端一样按存活接口探测，发布与核对可见分别走 v1 的配置接口或 v3 的管理与客户端接口
/// </remarks>
internal static class NacosTestServer
{
    /// <summary>
    /// 指向测试 Nacos 的环境变量名
    /// </summary>
    public const string EnvironmentVariable = "XIHAN_TEST_NACOS";

    /// <summary>
    /// 发布配置用的共享 HTTP 客户端
    /// </summary>
    private static readonly HttpClient _http = new();

    /// <summary>
    /// 探测出的服务端是否是 3.x
    /// </summary>
    /// <remarks>
    /// 同一次测试运行只连一台服务，探测一次
    /// </remarks>
    private static readonly Lazy<Task<bool>> _isV3 = new(DetectV3Async);

    /// <summary>
    /// 环境变量里的服务地址
    /// </summary>
    /// <remarks>
    /// 未设置为 <see langword="null"/>
    /// </remarks>
    public static string? ServiceUrl => Environment.GetEnvironmentVariable(EnvironmentVariable);

    /// <summary>
    /// 环境变量里的登录用户名
    /// </summary>
    public static string? UserName => Environment.GetEnvironmentVariable("XIHAN_TEST_NACOS_USERNAME");

    /// <summary>
    /// 环境变量里的登录密码
    /// </summary>
    public static string? Password => Environment.GetEnvironmentVariable("XIHAN_TEST_NACOS_PASSWORD");

    /// <summary>
    /// 返回服务地址
    /// </summary>
    /// <remarks>
    /// 未设置时跳过当前用例
    /// </remarks>
    public static string RequireServiceUrl()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(ServiceUrl), $"Set the environment variable '{EnvironmentVariable}' to a Nacos server address to run this test.");
        return ServiceUrl!;
    }

    /// <summary>
    /// 指向测试服务的选项
    /// </summary>
    /// <remarks>
    /// 接口版本按缺省逐个地址探测，2.x 与 3.x 都跑同一套用例
    /// </remarks>
    public static NacosOptions Options(NacosConfigFormat format = NacosConfigFormat.Json) => new()
    {
        ServerAddresses = [RequireServiceUrl()],
        UserName = UserName,
        Password = Password,
        // 测试容器只开了 http（ADR-0220）
        AllowInsecureHttp = true,
        Format = format,
        LongPollTimeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>
    /// 把键值以 JSON 对象发布为 <paramref name="dataId"/> 的内容（<c>null</c> 值保留为 JSON <c>null</c>）
    /// </summary>
    public static async Task PublishAsync(string dataId, IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken)
    {
        var content = JsonSerializer.Serialize(values);
        await PublishRawAsync(dataId, content, "json", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 发布原始内容
    /// </summary>
    /// <remarks>
    /// 2.x 经 v1 的 <c>POST /v1/cs/configs</c>，答 <c>true</c>；3.x 经管理接口 <c>POST /v3/admin/cs/config</c>，答 <c>{"code":0,"data":true}</c>
    /// </remarks>
    public static async Task PublishRawAsync(string dataId, string content, string type, CancellationToken cancellationToken)
    {
        var v3 = await _isV3.Value.ConfigureAwait(false);
        var form = new List<KeyValuePair<string, string>>
        {
            new("dataId", dataId),
            new(v3 ? "groupName" : "group", "DEFAULT_GROUP"),
            new("content", content),
            new("type", type),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(v3 ? "/v3/admin/cs/config" : "/v1/cs/configs")) { Content = new FormUrlEncodedContent(form) };
        await AuthorizeAsync(request, v3, cancellationToken).ConfigureAwait(false);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)).Trim();
        var published = response.IsSuccessStatusCode && (v3 ? V3Data(body) is { ValueKind: JsonValueKind.True } : body == "true");
        Assert.True(published, $"Publishing '{dataId}' failed: {(int)response.StatusCode} {body}");
        await WaitUntilVisibleAsync(dataId, content, v3, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 发布接口返回后内容要经通知落到服务端的本地缓存才可读
    /// </summary>
    /// <remarks>
    /// 经客户端读取的接口轮询到取回的内容与发布的一致为止（最多 10 秒），免得用例读到上一版
    /// </remarks>
    private static async Task WaitUntilVisibleAsync(string dataId, string content, bool v3, CancellationToken cancellationToken)
    {
        var url = Url(v3 ? "/v3/client/cs/config" : "/v1/cs/configs") + "?dataId=" + Uri.EscapeDataString(dataId) + (v3 ? "&groupName=" : "&group=") + "DEFAULT_GROUP";
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            await AuthorizeAsync(request, v3, cancellationToken).ConfigureAwait(false);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var current = !response.IsSuccessStatusCode ? null
                : v3 ? V3Data(body) is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty("content", out var text) ? text.GetString() : null
                : body;
            if (current == content)
            {
                return;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        Assert.Fail($"The published configuration '{dataId}' did not become visible within 10 seconds.");
    }

    /// <summary>
    /// 开启了鉴权时登录，令牌以 <c>Authorization: Bearer</c> 头带上
    /// </summary>
    private static async Task AuthorizeAsync(HttpRequestMessage request, bool v3, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(UserName) || Password is null)
        {
            return;
        }

        using var response = await _http.PostAsync(Url(v3 ? "/v3/auth/user/login" : "/v1/auth/login"), new FormUrlEncodedContent([new("username", UserName), new("password", Password)]), cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("accessToken").GetString());
    }

    /// <summary>
    /// 探测服务端是否是 3.x：存活接口 <c>/v3/admin/core/state/liveness</c> 只有 3.x 有
    /// </summary>
    private static async Task<bool> DetectV3Async()
    {
        using var response = await _http.GetAsync(Url("/v3/admin/core/state/liveness")).ConfigureAwait(false);
        return response.StatusCode != HttpStatusCode.NotFound && response.IsSuccessStatusCode;
    }

    /// <summary>
    /// v3 应答信封里 <c>code</c> 为 0 时的 <c>data</c>
    /// </summary>
    /// <remarks>
    /// 不是信封或 <c>code</c> 不为 0 时为 <see langword="null"/>
    /// </remarks>
    private static JsonElement? V3Data(string body)
    {
        using var json = JsonDocument.Parse(body);
        return json.RootElement.TryGetProperty("code", out var code) && code.GetInt32() == 0 && json.RootElement.TryGetProperty("data", out var data) ? data.Clone() : null;
    }

    /// <summary>
    /// 测试服务缺省上下文路径下的接口地址
    /// </summary>
    private static string Url(string apiPath) => RequireServiceUrl().TrimEnd('/') + "/nacos" + apiPath;
}
