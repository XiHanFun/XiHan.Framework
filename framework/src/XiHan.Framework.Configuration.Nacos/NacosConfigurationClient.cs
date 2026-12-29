// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XiHan.Framework.Configuration.Abstractions;
using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Nacos;

/// <summary>
/// Nacos 远程配置客户端
/// </summary>
/// <remarks>
/// 命名空间即 <c>dataId</c>，版本是内容的 MD5（v1 取响应头 <c>Content-MD5</c>，v3 取应答的 <c>md5</c>，没有时按 UTF-8 自己算）。直接用 Nacos 的 HTTP 接口：v1 配置接口（Nacos 1.x、2.x）或 v3 客户端接口（Nacos 3.x），按 <see cref="NacosOptions.ApiVersion"/> 选定或逐个地址探测（ADR-0374）。<c>knownVersion</c> 非空时，v1 先用它长轮询监听、服务端报告变化才取整份文档，v3 没有 HTTP 的监听接口、取一次配置比较 MD5。有用户名密码时先登录取令牌并在到期前续；多个地址按序尝试。地址的路径是 Nacos 的上下文路径，接口路径接在它后面，没有路径时用缺省的 <c>/nacos</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class NacosConfigurationClient : IRemoteConfigurationClient, IDisposable
{
    /// <summary>
    /// 宿主里登记的 <c>HttpClient</c> 名
    /// </summary>
    public const string HttpClientName = "xihan.configuration.nacos";

    /// <summary>
    /// Nacos 的缺省上下文路径
    /// </summary>
    /// <remarks>
    /// 服务地址没有路径时用它
    /// </remarks>
    private const string DefaultContextPath = "/nacos";

    /// <summary>
    /// v1 取配置的接口（相对上下文路径）
    /// </summary>
    private const string V1ConfigsPath = "/v1/cs/configs";

    /// <summary>
    /// v1 长轮询监听的接口（相对上下文路径）
    /// </summary>
    private const string V1ListenerPath = "/v1/cs/configs/listener";

    /// <summary>
    /// v1 登录接口（相对上下文路径）
    /// </summary>
    private const string V1LoginPath = "/v1/auth/login";

    /// <summary>
    /// v3 取配置的客户端接口（相对上下文路径）
    /// </summary>
    private const string V3ConfigPath = "/v3/client/cs/config";

    /// <summary>
    /// v3 登录接口（相对上下文路径）
    /// </summary>
    private const string V3LoginPath = "/v3/auth/user/login";

    /// <summary>
    /// 探测接口版本用的存活接口（相对上下文路径）
    /// </summary>
    /// <remarks>
    /// Nacos 3.x 的公开接口，不要求身份；2.x 及以前没有这个路径，答 404
    /// </remarks>
    private const string V3LivenessPath = "/v3/admin/core/state/liveness";

    /// <summary>
    /// v3 应答信封里表示资源不存在的 <c>code</c>
    /// </summary>
    private const int V3NotFoundCode = 20004;

    /// <summary>
    /// 令牌提前续期的余量
    /// </summary>
    private static readonly TimeSpan _tokenRenewMargin = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 选项
    /// </summary>
    private readonly NacosOptions _options;

    /// <summary>
    /// 解析过的服务地址，与 <see cref="NacosOptions.ServerAddresses"/> 同序
    /// </summary>
    private readonly Uri[] _addresses;

    /// <summary>
    /// 各地址探测出的接口版本，与 <see cref="_addresses"/> 同序
    /// </summary>
    /// <remarks>
    /// 存 <see cref="NacosApiVersion"/> 的数值，以便按 <see cref="Volatile"/> 读写；<see cref="NacosApiVersion.Auto"/> 表示还没有探测出来。只在 <see cref="NacosOptions.ApiVersion"/> 为 <see cref="NacosApiVersion.Auto"/> 时使用
    /// </remarks>
    private readonly int[] _detected;

    /// <summary>
    /// HTTP 客户端
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 是否由本实例创建并在释放时关闭 HTTP 客户端
    /// </summary>
    private readonly bool _ownsHttp;

    /// <summary>
    /// 保护登录的锁
    /// </summary>
    private readonly SemaphoreSlim _loginGate = new(1, 1);

    /// <summary>
    /// 当前令牌
    /// </summary>
    private string? _token;

    /// <summary>
    /// 令牌到期时刻
    /// </summary>
    private DateTimeOffset _tokenExpiresAt;

    /// <summary>
    /// 创建（HTTP 客户端由外部持有，超时应为无限，由本类按请求控制）
    /// </summary>
    /// <param name="options">Nacos 的地址、凭据与格式等选项</param>
    /// <param name="httpClient">HTTP 客户端，由调用方释放</param>
    /// <param name="clock">时钟</param>
    public NacosConfigurationClient(NacosOptions options, HttpClient httpClient, TimeProvider clock)
        : this(options, httpClient, clock, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// 创建，并指明 HTTP 客户端是否归本实例所有
    /// </summary>
    /// <param name="options">Nacos 的地址、凭据与格式等选项</param>
    /// <param name="httpClient">HTTP 客户端，超时应为无限，由本类按请求控制</param>
    /// <param name="clock">时钟</param>
    /// <param name="ownsHttpClient">HTTP 客户端归本实例、随本实例一起释放为真</param>
    private NacosConfigurationClient(NacosOptions options, HttpClient httpClient, TimeProvider clock, bool ownsHttpClient)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        RequireProtectedTransport(options);
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _ownsHttp = ownsHttpClient;
        _addresses = [.. options.ServerAddresses.Select(static address => new Uri(address))];
        _detected = new int[_addresses.Length];
    }

    /// <summary>
    /// 自建 HTTP 客户端创建（配置构建期没有容器时用），释放时一并关闭
    /// </summary>
    /// <param name="options">Nacos 的地址、凭据与格式等选项</param>
    /// <param name="clock">时钟</param>
    /// <returns>自带 HTTP 客户端的实例，由调用方释放</returns>
    public static NacosConfigurationClient Create(NacosOptions options, TimeProvider? clock = null) => Create(options, clock, handler: null);

    /// <summary>
    /// 自建 HTTP 客户端创建，HTTP 处理器由测试替换
    /// </summary>
    /// <remarks>
    /// <paramref name="handler"/> 为空时用缺省处理器；给出时归自建的 HTTP 客户端所有，随它释放
    /// </remarks>
    /// <param name="options">Nacos 的地址、凭据与格式等选项</param>
    /// <param name="clock">时钟</param>
    /// <param name="handler">HTTP 处理器；<see langword="null"/> 表示用缺省处理器</param>
    /// <returns>自带 HTTP 客户端的实例，由调用方释放</returns>
    internal static NacosConfigurationClient Create(NacosOptions options, TimeProvider? clock, HttpMessageHandler? handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        http.Timeout = Timeout.InfiniteTimeSpan;
        return new NacosConfigurationClient(options, http, clock ?? TimeProvider.System, ownsHttpClient: true);
    }

    /// <inheritdoc />
    public async ValueTask<Result<Maybe<ConfigurationDocument>>> FetchAsync(string namespaceName, string? knownVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(namespaceName);
        try
        {
            var fetched = await FetchContentAsync(namespaceName, knownVersion, cancellationToken).ConfigureAwait(false);
            // 监听窗口内没有变化：返回无值，调用方继续用手里的文档
            if (fetched.Unchanged)
            {
                return Result.Success(Maybe.None<ConfigurationDocument>());
            }

            // 服务端没有这份配置
            if (fetched.Text is null || fetched.Version is null)
            {
                return Error.NotFound(ConfigurationErrors.NamespaceNotFound, ConfigurationMessages.NamespaceNotFound, MessageArguments.Of(("namespace", namespaceName)));
            }

            // 取回来的版本与已知的相同：同样是没有变化
            if (fetched.Version == knownVersion)
            {
                return Result.Success(Maybe.None<ConfigurationDocument>());
            }

            IReadOnlyDictionary<string, string?> values;
            try
            {
                values = NacosDocumentParser.Parse(fetched.Text, _options.Format);
            }
            catch (FormatException exception)
            {
                // 内容不是声明的格式：是配置写错了，不是服务端不可达
                return Error.Validation(ConfigurationErrors.DocumentInvalid, ConfigurationMessages.DocumentInvalid, MessageArguments.Of(("namespace", namespaceName), ("format", _options.Format.ToString()), ("reason", exception.Message)));
            }

            return Result.Success(Maybe.Some(new ConfigurationDocument(fetched.Version, values)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 调用方取消：按契约返回无值，不抛出
            return Result.Success(Maybe.None<ConfigurationDocument>());
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            // 超时表现为 OperationCanceledException（不是调用方的取消），与连接失败一样是不可达
            return Error.Unavailable(ConfigurationErrors.RemoteUnavailable, ConfigurationMessages.RemoteUnavailable, MessageArguments.Of(("namespace", namespaceName), ("reason", exception.Message)));
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _loginGate.Dispose();
        // 外部传进来的 HTTP 客户端由外部关闭，这里只关自己创建的
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    /// <summary>
    /// 取内容，令牌被服务端拒绝时重新登录再取一次
    /// </summary>
    /// <remarks>
    /// 服务端重启、换了密钥或改了口令都会让先前发出的令牌提前失效，本地记的到期时刻看不出来。Nacos 对失效的令牌与没有权限都可能答 403，分不清，所以每次取值只重登一次：换了新令牌仍被拒绝就是没有权限，按不可达失败
    /// </remarks>
    /// <param name="dataId">配置的 <c>dataId</c></param>
    /// <param name="knownVersion">已知的版本；<see langword="null"/> 表示还没有，直接取内容</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>未变化、不存在，或内容与版本</returns>
    private async Task<Fetched> FetchContentAsync(string dataId, string? knownVersion, CancellationToken cancellationToken)
    {
        var token = await EnsureTokenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await FetchContentAsync(dataId, knownVersion, token, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (token is not null && exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // 只丢掉被拒绝的这一个：并发的调用可能已经换上新的，那就直接用新的
            Interlocked.CompareExchange(ref _token, null, token);
        }

        token = await EnsureTokenAsync(cancellationToken).ConfigureAwait(false);
        return await FetchContentAsync(dataId, knownVersion, token, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 按地址顺序取内容：探测或选定接口版本，再按该版本取
    /// </summary>
    /// <remarks>
    /// 连接失败、超时与探测不出版本换下一个地址，全部如此抛出最后一个异常；服务端答了非 2xx 或不认得的应答不换地址，直接失败
    /// </remarks>
    /// <param name="dataId">配置的 <c>dataId</c></param>
    /// <param name="knownVersion">已知的版本；<see langword="null"/> 表示还没有，直接取内容</param>
    /// <param name="token">请求带的令牌；<see langword="null"/> 表示按匿名访问</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>未变化、不存在，或内容与版本</returns>
    private async Task<Fetched> FetchContentAsync(string dataId, string? knownVersion, string? token, CancellationToken cancellationToken)
    {
        // 按次序逐个试地址，有一个作答就用它的结果
        HttpRequestException? last = null;
        for (var index = 0; index < _addresses.Length; index++)
        {
            var address = _addresses[index];
            try
            {
                var api = await ApiOfAsync(index, cancellationToken).ConfigureAwait(false);
                if (api == NacosApiVersion.V3)
                {
                    // 3.x 没有 HTTP 的监听接口：取一次，由调用方拿版本与已知版本比较
                    return await GetV3Async(address, dataId, token, cancellationToken).ConfigureAwait(false);
                }

                // 已知版本：先长轮询，窗口到期当作未变化
                if (knownVersion is not null && !await ListenV1Async(address, dataId, knownVersion, token, cancellationToken).ConfigureAwait(false))
                {
                    return Fetched.NotChanged;
                }

                return await GetV1Async(address, dataId, token, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (exception.StatusCode is null)
            {
                // 状态码为空的是连接失败、超时或探测不出版本：服务端没有作答，换下一个地址
                last = exception;
            }
        }

        throw last ?? new HttpRequestException("No Nacos server address is configured.");
    }

    /// <summary>
    /// v1 取整份内容
    /// </summary>
    /// <remarks>
    /// 不存在答 404。版本取响应头 <c>Content-MD5</c>（Nacos 1.x / 2.x 总是给出）；它是内容头，<c>HttpClient</c> 把它归入 <c>Content.Headers</c>，按原文读取不经解析。没有时（如经过去掉该头的代理）按服务端的算法自己算内容的 MD5，监听接口照样认得这个版本
    /// </remarks>
    /// <param name="address">服务地址</param>
    /// <param name="dataId">配置的 <c>dataId</c></param>
    /// <param name="token">请求带的令牌；<see langword="null"/> 表示按匿名访问</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>不存在，或内容与版本</returns>
    private async Task<Fetched> GetV1Async(Uri address, string dataId, string? token, CancellationToken cancellationToken)
    {
        var builder = Endpoint(address, V1ConfigsPath);
        builder.Query = $"dataId={Uri.EscapeDataString(dataId)}&group={Uri.EscapeDataString(_options.Group)}" + (_options.Tenant.Length == 0 ? string.Empty : $"&tenant={Uri.EscapeDataString(_options.Tenant)}");
        using var request = Authorized(new HttpRequestMessage(HttpMethod.Get, builder.Uri), token);
        using var response = await SendAsync(address, request, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
        // 这个地址作答了，只是没有这份配置
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return Fetched.Missing;
        }

        EnsureSuccess(response, "fetch");
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var version = response.Content.Headers.NonValidated.TryGetValues("Content-MD5", out var md5) ? md5.FirstOrDefault() : null;
        return Fetched.Of(text, version);
    }

    /// <summary>
    /// v1 长轮询监听：服务端在窗口内发现 MD5 变化就返回变化的条目，否则窗口到期返回空
    /// </summary>
    /// <param name="address">服务地址</param>
    /// <param name="dataId">配置的 <c>dataId</c></param>
    /// <param name="knownVersion">已知的版本，即内容的 MD5</param>
    /// <param name="token">请求带的令牌；<see langword="null"/> 表示按匿名访问</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>有变化为真；窗口到期仍没有变化为假</returns>
    private async Task<bool> ListenV1Async(Uri address, string dataId, string knownVersion, string? token, CancellationToken cancellationToken)
    {
        // 监听条目的固定写法：字段以 0x02 分隔、以 0x01 结尾；有租户时末尾多一段
        var listening = _options.Tenant.Length == 0
            ? $"{dataId}\u0002{_options.Group}\u0002{knownVersion}\u0001"
            : $"{dataId}\u0002{_options.Group}\u0002{knownVersion}\u0002{_options.Tenant}\u0001";
        using var request = Authorized(new HttpRequestMessage(HttpMethod.Post, Endpoint(address, V1ListenerPath).Uri)
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("Listening-Configs", listening)]),
        }, token);
        request.Headers.TryAddWithoutValidation("Long-Pulling-Timeout", ((long)_options.LongPollTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));
        using var response = await SendAsync(address, request, _options.LongPollTimeout + _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "listen");
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        // 有变化时应答里是变化的条目，没有变化时应答是空的
        return !string.IsNullOrWhiteSpace(body);
    }

    /// <summary>
    /// v3 取整份内容
    /// </summary>
    /// <remarks>
    /// 应答是 <c>{code, message, data}</c> 信封：<c>code</c> 0 时 <c>data.content</c> 是内容、<c>data.md5</c> 是版本（空时自己算），<c>code</c> 20004 是不存在（3.3 答 HTTP 200，也认 404）。其余非 2xx 与不认得的应答是不可达，原因只带状态码或 <c>code</c>
    /// </remarks>
    /// <param name="address">服务地址</param>
    /// <param name="dataId">配置的 <c>dataId</c></param>
    /// <param name="token">请求带的令牌；<see langword="null"/> 表示按匿名访问</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>不存在，或内容与版本</returns>
    private async Task<Fetched> GetV3Async(Uri address, string dataId, string? token, CancellationToken cancellationToken)
    {
        var builder = Endpoint(address, V3ConfigPath);
        builder.Query = $"dataId={Uri.EscapeDataString(dataId)}&groupName={Uri.EscapeDataString(_options.Group)}" + (_options.Tenant.Length == 0 ? string.Empty : $"&namespaceId={Uri.EscapeDataString(_options.Tenant)}");
        using var request = Authorized(new HttpRequestMessage(HttpMethod.Get, builder.Uri), token);
        using var response = await SendAsync(address, request, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var json = TryParseJson(body);
        var code = json is not null && json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("code", out var codeElement) && codeElement.TryGetInt32(out var value) ? value : (int?)null;
        // 先认不存在：它的 HTTP 状态随版本可能是 200 也可能是 404
        if (code == V3NotFoundCode)
        {
            return Fetched.Missing;
        }

        EnsureSuccess(response, "fetch");
        // 信封里拿不到内容：不是成功的结果，或结构不认得；带上状态码抛出，不再换地址
        if (code != 0
            || !json!.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.String)
        {
            throw new HttpRequestException(code is { } failed ? $"Nacos fetch returned code {failed}." : "Nacos fetch returned a response that is not a Nacos v3 result.", null, response.StatusCode);
        }

        var md5 = data.TryGetProperty("md5", out var md5Element) && md5Element.ValueKind == JsonValueKind.String ? md5Element.GetString() : null;
        return Fetched.Of(content.GetString()!, md5);
    }

    /// <summary>
    /// 地址的接口版本：选项写死的直接用，<see cref="NacosApiVersion.Auto"/> 时第一次用到该地址先探测
    /// </summary>
    /// <remarks>
    /// 探测不带凭据 <c>GET</c> 上下文路径下的 <c>/v3/admin/core/state/liveness</c>：404 是 v1；2xx 且应答是 v3 信封是 v3；其余抛出状态码为空的 <see cref="HttpRequestException"/>，调用方换下一个地址，结果不记住
    /// </remarks>
    /// <param name="index">地址在地址表里的下标</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这个地址用哪一版接口，不会是自动</returns>
    private async Task<NacosApiVersion> ApiOfAsync(int index, CancellationToken cancellationToken)
    {
        // 选项写死了版本：不探测
        if (_options.ApiVersion != NacosApiVersion.Auto)
        {
            return _options.ApiVersion;
        }

        // 并发的首次请求可能各自探测同一个地址，写入的是同一个结果；读到旧值最多多探测一次
        if ((NacosApiVersion)Volatile.Read(ref _detected[index]) is var known and not NacosApiVersion.Auto)
        {
            return known;
        }

        var address = _addresses[index];
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint(address, V3LivenessPath).Uri);
        using var response = await SendAsync(address, request, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
        NacosApiVersion detected;
        // 没有 v3 的存活接口：是 1.x 或 2.x，用 v1 接口
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            detected = NacosApiVersion.V1;
        }
        else
        {
            // 2xx 还要是 v3 的信封：经过把未知路径都答成首页的网关时，不把它当成 3.x
            var body = response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false) : null;
            using var json = body is null ? null : TryParseJson(body);
            detected = json is not null && json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number
                ? NacosApiVersion.V3
                : throw new HttpRequestException($"Could not tell the Nacos API version at '{address}': the liveness probe answered status {(int)response.StatusCode}. Set '{NacosOptions.ConfigurationSection}:ApiVersion' to 'V1' or 'V3'.");
        }

        // 记住探测结果，这个地址之后不再探测
        Volatile.Write(ref _detected[index], (int)detected);
        return detected;
    }

    /// <summary>
    /// 向一个地址发送一次请求，超时折算成状态码为空的 <see cref="HttpRequestException"/>
    /// </summary>
    /// <remarks>
    /// 每次请求各自计超时，正文也在时限内收完；调用方的取消照常抛出 <see cref="OperationCanceledException"/>
    /// </remarks>
    /// <param name="address">服务地址，写进超时的说明</param>
    /// <param name="request">要发送的请求，由调用方释放</param>
    /// <param name="timeout">这次请求的时限</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>连同正文都已收到的应答，由调用方释放</returns>
    private async Task<HttpResponseMessage> SendAsync(Uri address, HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(timeout);
        try
        {
            // 正文读完才返回：只等响应头的话，之后读正文就不在这个时限里，服务端中途不发会一直挂住轮询
            return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, window.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 是这次请求超时，不是调用方取消：折算成可以换下一个地址的失败
            throw new HttpRequestException($"The request to '{address}' timed out after {timeout}.");
        }
    }

    /// <summary>
    /// 有令牌时给请求带上
    /// </summary>
    /// <remarks>
    /// 令牌走请求头而不是查询串：查询串会进 Nacos、网关与代理的访问日志。Nacos 1.x、2.x 与 3.x 的缺省鉴权插件都认 Bearer 头（ADR-0220）
    /// </remarks>
    /// <param name="request">要带上令牌的请求</param>
    /// <param name="token">令牌；<see langword="null"/> 表示没有配置凭据</param>
    /// <returns>传入的 <paramref name="request"/></returns>
    private static HttpRequestMessage Authorized(HttpRequestMessage request, string? token)
    {
        // 没有令牌就不带，按匿名访问
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    /// <summary>
    /// 配置了用户名密码时取令牌，到期前一分钟续
    /// </summary>
    /// <remarks>
    /// 按地址顺序登录，登录接口随该地址的接口版本；任何失败都换下一个地址
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>可用的令牌；<see langword="null"/> 表示没有配齐凭据，按匿名访问</returns>
    private async Task<string?> EnsureTokenAsync(CancellationToken cancellationToken)
    {
        // 用户名与密码没有配齐：按匿名访问，不登录
        if (_options.UserName is null || _options.Password is null)
        {
            return null;
        }

        // 令牌还有效，离到期还有余量：直接用，不进锁
        if (_token is { } current && _clock.GetUtcNow() < _tokenExpiresAt - _tokenRenewMargin)
        {
            return current;
        }

        // 令牌没有或快到期：同一时刻只让一个调用去登录，其余的等它
        await _loginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 双检：等锁期间别的调用可能已经续好了
            if (_token is { } renewed && _clock.GetUtcNow() < _tokenExpiresAt - _tokenRenewMargin)
            {
                return renewed;
            }

            HttpRequestException? last = null;
            // 按次序逐个地址登录，第一个成功的就用它发的令牌
            for (var index = 0; index < _addresses.Length; index++)
            {
                var address = _addresses[index];
                try
                {
                    var api = await ApiOfAsync(index, cancellationToken).ConfigureAwait(false);
                    using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(address, api == NacosApiVersion.V3 ? V3LoginPath : V1LoginPath).Uri)
                    {
                        Content = new FormUrlEncodedContent([new("username", _options.UserName), new("password", _options.Password)]),
                    };
                    using var response = await SendAsync(address, request, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
                    // 这个地址拒绝了登录：抛出后由下面的 catch 记下，再试下一个
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new HttpRequestException($"Logging in to Nacos at '{address}' failed with status {(int)response.StatusCode}.");
                    }

                    // v1 与 v3 的登录应答同形：accessToken 与以秒计的 tokenTtl
                    using var json = TryParseJson(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                    var token = json is not null && json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("accessToken", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String ? tokenElement.GetString() : null;
                    if (string.IsNullOrWhiteSpace(token))
                    {
                        throw new HttpRequestException($"Logging in to Nacos at '{address}' returned no access token.");
                    }

                    // 应答里没写有效期时按 5 小时算
                    var ttl = json!.RootElement.TryGetProperty("tokenTtl", out var ttlElement) && ttlElement.TryGetInt64(out var seconds) ? seconds : 18_000;
                    _token = token;
                    _tokenExpiresAt = _clock.GetUtcNow().AddSeconds(ttl);
                    return token;
                }
                catch (HttpRequestException exception)
                {
                    // 这个地址登录不成：记下原因，换下一个
                    last = exception;
                }
            }

            throw last ?? new HttpRequestException("No Nacos server address is configured.");
        }
        finally
        {
            // 无论登录成败都放开，否则后面的调用会一直等下去
            _loginGate.Release();
        }
    }

    /// <summary>
    /// 非 2xx 视为不可达，原因只带动作与状态码
    /// </summary>
    /// <remarks>
    /// 不带响应正文：原因会进错误结果与日志，正文里可能有服务端回显的请求内容（ADR-0220）。异常带上状态码：服务端作答了，不换地址重试
    /// </remarks>
    /// <param name="response">服务端的应答</param>
    /// <param name="action">正在做的动作，英文，写进异常</param>
    private static void EnsureSuccess(HttpResponseMessage response, string action)
    {
        // 服务端作答了但不是成功：按不可达抛出
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Nacos {action} failed with status {(int)response.StatusCode}.", null, response.StatusCode);
        }
    }

    /// <summary>
    /// 把应答当 JSON 解析
    /// </summary>
    /// <remarks>
    /// 不是 JSON 为 <see langword="null"/>，由调用方按不认得的应答处理，异常不漏出客户端
    /// </remarks>
    /// <param name="body">应答的正文</param>
    /// <returns>解析出的文档，由调用方释放；不是 JSON 时为 <see langword="null"/></returns>
    private static JsonDocument? TryParseJson(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            // 不是 JSON：常见于网关的错误页
            return null;
        }
    }

    /// <summary>
    /// 配置了凭据时，非本机的 http 地址要显式允许
    /// </summary>
    /// <remarks>
    /// 登录把口令以表单明文发出，令牌随每个请求发出；回环地址不出本机，不要求（ADR-0220）
    /// </remarks>
    /// <param name="options">要核对的选项</param>
    private static void RequireProtectedTransport(NacosOptions options)
    {
        // 显式允许了明文传输，或没有凭据可泄露：不用核对
        if (options.AllowInsecureHttp || (options.UserName is null && options.Password is null))
        {
            return;
        }

        // 找出会明文送出凭据的地址：用 http 又不是本机回环
        var exposed = options.ServerAddresses.Where(static address => new Uri(address) is { Scheme: "http", IsLoopback: false }).ToList();
        if (exposed.Count > 0)
        {
            throw new ArgumentException($"Nacos credentials would be sent in clear text to {string.Join(", ", exposed.Select(static address => $"'{address}'"))}. Use https, or set '{NacosOptions.ConfigurationSection}:AllowInsecureHttp' to true when the link is otherwise protected.", nameof(options));
        }
    }

    /// <summary>
    /// 接口地址：服务地址的路径（Nacos 的上下文路径）后面接上接口路径
    /// </summary>
    /// <remarks>
    /// 地址没有路径（或只有 <c>/</c>）时用缺省的 <c>/nacos</c>。Nacos 改了 <c>server.servlet.contextPath</c>，或经网关挂在别的前缀下时，把完整的上下文路径写进地址
    /// </remarks>
    /// <param name="address">服务地址</param>
    /// <param name="apiPath">接口路径，以斜杠开头</param>
    /// <returns>可以继续补查询串的地址</returns>
    private static UriBuilder Endpoint(Uri address, string apiPath)
    {
        var contextPath = address.AbsolutePath.TrimEnd('/');
        return new UriBuilder(address) { Path = (contextPath.Length == 0 ? DefaultContextPath : contextPath) + apiPath };
    }

    /// <summary>
    /// 服务端没有给出 MD5 时自己算的内容 MD5（小写十六进制）
    /// </summary>
    /// <remarks>
    /// 监听接口拿客户端报来的值与服务端存的内容 MD5（按 UTF-8 编码计算）逐字比较，换成别的摘要永远对不上，每个窗口都报告变化
    /// </remarks>
    /// <param name="content">配置内容</param>
    /// <returns>32 位小写十六进制</returns>
    [SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms", Justification = "Nacos 监听协议以配置内容的 MD5 标识版本，只用于与服务端比对是否变化，不用于任何安全目的。")]
    private static string Fingerprint(string content) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(content)));

    /// <summary>
    /// 一次取值的结果：未变化、不存在或内容与版本
    /// </summary>
    /// <param name="Unchanged">长轮询窗口内未变化</param>
    /// <param name="Text">内容；不存在为 <see langword="null"/></param>
    /// <param name="Version">内容的 MD5；不存在为 <see langword="null"/></param>
    private sealed record Fetched(bool Unchanged, string? Text, string? Version)
    {
        /// <summary>
        /// 未变化
        /// </summary>
        public static Fetched NotChanged { get; } = new(true, null, null);

        /// <summary>
        /// 不存在
        /// </summary>
        public static Fetched Missing { get; } = new(false, null, null);

        /// <summary>
        /// 取到的内容，服务端没给 MD5 时按内容算
        /// </summary>
        /// <param name="text">配置内容</param>
        /// <param name="md5">服务端给出的内容 MD5；没有给出时为 <see langword="null"/></param>
        /// <returns>带着内容与版本的结果</returns>
        public static Fetched Of(string text, string? md5) => new(false, text, string.IsNullOrWhiteSpace(md5) ? Fingerprint(text) : md5);
    }
}
