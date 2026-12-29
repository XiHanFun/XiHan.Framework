// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;

namespace XiHan.Framework.Scheduling.Kubernetes.Leases;

/// <summary>
/// 对 API Server 的 Lease 读写
/// </summary>
/// <remarks>
/// GET / POST / PUT <c>/apis/coordination.k8s.io/v1/namespaces/{ns}/leases[/{name}]</c>，带 ServiceAccount 的 Bearer 令牌。409 翻译为 <see cref="SchedulingErrors.LeaseHeld"/>，其他失败翻译为 <see cref="SchedulingErrors.LeaseUnavailable"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class KubernetesLeaseClient
{
    /// <summary>
    /// HTTP 客户端（已指向 API Server）
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly KubernetesSchedulingOptions _options;

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <paramref name="http"/> 的 <see cref="HttpClient.BaseAddress"/> 为 API Server
    /// </remarks>
    /// <param name="http">HTTP 客户端，已指向 API Server</param>
    /// <param name="options">Kubernetes 选项，取其中的命名空间与令牌</param>
    public KubernetesLeaseClient(HttpClient http, KubernetesSchedulingOptions options)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Namespace = options.ResolveNamespace();
    }

    /// <summary>
    /// 命名空间
    /// </summary>
    public string Namespace { get; }

    /// <summary>
    /// 扩展密钥用途「服务端认证」的 OID
    /// </summary>
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    /// <summary>
    /// 按 Pod 内约定创建
    /// </summary>
    /// <remarks>
    /// API Server 地址、ServiceAccount 的 CA（存在时作为唯一信任根）与令牌。证书照常校验主机名，链要通到这个 CA、叶证书要有服务端认证用途（ADR-0201）
    /// </remarks>
    /// <param name="options">Kubernetes 选项</param>
    /// <returns>指向 API Server 的客户端</returns>
    public static KubernetesLeaseClient CreateInCluster(KubernetesSchedulingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        if (File.Exists(options.CertificateAuthorityPath))
        {
            // 集群 CA 不在系统信任里：只信任 ServiceAccount 挂载的 CA。换的是链策略而不是证书回调：
            // 平台照常校验主机名，只是信任根换成这个 CA；自己写回调只建链会丢掉主机名校验，集群 CA 签发的任何证书都能冒充 API Server
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
            };
            policy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificateFromFile(options.CertificateAuthorityPath));
            // 叶证书要能用于服务端认证：同一个 CA 签发的客户端证书（kubelet 等）不能当 API Server 的证书
            policy.ApplicationPolicy.Add(new Oid(ServerAuthentication));
            handler.SslOptions.CertificateChainPolicy = policy;
        }

        return new KubernetesLeaseClient(new HttpClient(handler) { BaseAddress = options.ResolveApiServer(), Timeout = TimeSpan.FromSeconds(10) }, options);
    }

    /// <summary>
    /// 读取
    /// </summary>
    /// <remarks>
    /// 不存在为无值
    /// </remarks>
    /// <param name="name">Lease 名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>Lease；不存在为无值，API Server 不可达时为失败</returns>
    internal async ValueTask<Result<Maybe<LeaseDocument>>> GetAsync(string name, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Path(name));
        var response = await SendAsync(request, name, cancellationToken).ConfigureAwait(false);
        // 请求没有得到应答：不可达
        if (!response.TryGetValue(out var message))
        {
            return response.Error!;
        }

        using (message)
        {
            // 还没有这个 Lease：是正常结果，不算失败
            if (message.StatusCode == HttpStatusCode.NotFound)
            {
                return Result.Success<Maybe<LeaseDocument>>(default);
            }

            var document = await ReadAsync(message, name, cancellationToken).ConfigureAwait(false);
            return document.TryGetValue(out var lease) ? Result.Success(Maybe.Some(lease)) : document.Error!;
        }
    }

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// 已存在 → <see cref="SchedulingErrors.LeaseHeld"/>
    /// </remarks>
    /// <param name="lease">要创建的 Lease</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>创建后的 Lease，带服务端给的版本；已存在时为被占用，其余失败为不可达</returns>
    internal async ValueTask<Result<LeaseDocument>> CreateAsync(LeaseDocument lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        using var request = new HttpRequestMessage(HttpMethod.Post, Path(null)) { Content = JsonContent.Create(lease, KubernetesJsonContext.Default.LeaseDocument) };
        var response = await SendAsync(request, lease.Metadata.Name, cancellationToken).ConfigureAwait(false);
        // 请求没有得到应答：不可达
        if (!response.TryGetValue(out var message))
        {
            return response.Error!;
        }

        using (message)
        {
            return await ReadAsync(message, lease.Metadata.Name, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 整体替换（带 resourceVersion）
    /// </summary>
    /// <remarks>
    /// 版本过期或不存在 → <see cref="SchedulingErrors.LeaseHeld"/>
    /// </remarks>
    /// <param name="lease">要写入的 Lease，带上次读到的版本</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入后的 Lease，带新的版本；版本过期或不存在时为被占用，其余失败为不可达</returns>
    internal async ValueTask<Result<LeaseDocument>> ReplaceAsync(LeaseDocument lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        using var request = new HttpRequestMessage(HttpMethod.Put, Path(lease.Metadata.Name)) { Content = JsonContent.Create(lease, KubernetesJsonContext.Default.LeaseDocument) };
        var response = await SendAsync(request, lease.Metadata.Name, cancellationToken).ConfigureAwait(false);
        // 请求没有得到应答：不可达
        if (!response.TryGetValue(out var message))
        {
            return response.Error!;
        }

        using (message)
        {
            // 对象已被删掉：租约不再是自己的，归为被占用
            if (message.StatusCode == HttpStatusCode.NotFound)
            {
                return Held(lease.Metadata.Name);
            }

            return await ReadAsync(message, lease.Metadata.Name, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 资源路径
    /// </summary>
    /// <param name="name">Lease 名；为 <see langword="null"/> 时是创建用的集合路径</param>
    /// <returns>请求路径</returns>
    private string Path(string? name) => $"/apis/coordination.k8s.io/v1/namespaces/{Uri.EscapeDataString(Namespace)}/leases" + (name is null ? string.Empty : "/" + Uri.EscapeDataString(name));

    /// <summary>
    /// 发送：加上令牌，连不上或超时翻译为不可达
    /// </summary>
    /// <param name="request">请求</param>
    /// <param name="name">Lease 名，写进错误</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>收到的应答，状态码由调用方判断；连不上或超时为不可达</returns>
    private async ValueTask<Result<HttpResponseMessage>> SendAsync(HttpRequestMessage request, string name, CancellationToken cancellationToken)
    {
        // 有令牌才带授权头；没有时交给 API Server 拒绝
        if (Token() is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            // 连不上 API Server
            return Unavailable(name, exception.Message);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // 不是调用方取消，而是客户端自己的超时：归为不可达
            return Unavailable(name, exception.Message);
        }
    }

    /// <summary>
    /// 读取应答
    /// </summary>
    /// <remarks>
    /// 成功解析 Lease；409 为被占用；其余为不可达并带上 Status 的消息
    /// </remarks>
    /// <param name="message">应答</param>
    /// <param name="name">Lease 名，写进错误</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>Lease；失败的应答为对应的错误</returns>
    private static async ValueTask<Result<LeaseDocument>> ReadAsync(HttpResponseMessage message, string name, CancellationToken cancellationToken)
    {
        // 版本过期或已经存在：别人抢先了，归为被占用
        if (message.StatusCode == HttpStatusCode.Conflict)
        {
            return Held(name);
        }

        // 其余失败的状态码：归为不可达，原因先写状态码
        if (!message.IsSuccessStatusCode)
        {
            string reason = $"HTTP {(int)message.StatusCode}";
            try
            {
                // 应答体是 Status 对象时，把它的消息接在状态码后面
                if (await message.Content.ReadFromJsonAsync(KubernetesJsonContext.Default.StatusDocument, cancellationToken).ConfigureAwait(false) is { Message: { Length: > 0 } detail })
                {
                    reason += ": " + detail;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // 不是 Status 对象也无妨，状态码已经说明问题
            }

            return Unavailable(name, reason);
        }

        try
        {
            var lease = await message.Content.ReadFromJsonAsync(KubernetesJsonContext.Default.LeaseDocument, cancellationToken).ConfigureAwait(false);
            // 成功的应答却没有内容：同样归为不可达
            return lease is null ? Unavailable(name, "empty response") : Result.Success(lease);
        }
        catch (System.Text.Json.JsonException)
        {
            // 成功的应答却不是 Lease（如中间的代理答了登录页）：对面不是能用的 API Server，归为不可达
            return Unavailable(name, $"HTTP {(int)message.StatusCode}: the response is not a Lease");
        }
    }

    /// <summary>
    /// 当前令牌：显式给定的，否则每次从文件读（投射令牌会轮换）
    /// </summary>
    /// <returns>令牌；没有给出也没有文件时为 <see langword="null"/></returns>
    private string? Token()
    {
        // 直接给出了令牌：不读文件
        if (_options.Token is not null)
        {
            return _options.Token;
        }

        return File.Exists(_options.TokenPath) ? File.ReadAllText(_options.TokenPath).Trim() : null;
    }

    /// <summary>
    /// 被占用
    /// </summary>
    /// <param name="name">Lease 名</param>
    /// <returns>租约被占用的冲突错误</returns>
    private static Error Held(string name) => Error.Conflict(SchedulingErrors.LeaseHeld, SchedulingMessages.LeaseHeld, MessageArguments.Of(("resource", name)));

    /// <summary>
    /// 不可达
    /// </summary>
    /// <param name="name">Lease 名</param>
    /// <param name="reason">不可达的原因：状态码与消息，或连接异常的消息</param>
    /// <returns>租约不可达的错误</returns>
    private static Error Unavailable(string name, string reason) => Error.Unavailable(SchedulingErrors.LeaseUnavailable, SchedulingMessages.LeaseUnavailable, MessageArguments.Of(("resource", name), ("reason", reason)));
}
