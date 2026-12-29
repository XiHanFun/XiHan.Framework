// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;

namespace XiHan.Framework.Security.OpenIdConnect;

/// <summary>
/// 签发者元数据的缓存
/// </summary>
/// <remarks>
/// 首次按需取发现文档与 JWKS，按 <see cref="OpenIdConnectOptions.RefreshInterval"/> 自动刷新，未知签名密钥时按需刷新但不快于 <see cref="OpenIdConnectOptions.MinimumRefreshInterval"/>；刷新失败沿用最后一份成功结果
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class OpenIdConnectMetadataCache : IDisposable
{
    /// <summary>
    /// 尚无任何元数据时，两次失败尝试之间的间隔
    /// </summary>
    /// <remarks>
    /// 避免签发者故障期间每次认证都发起请求
    /// </remarks>
    internal static readonly TimeSpan FailureRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 选项
    /// </summary>
    private readonly OpenIdConnectOptions _options;

    /// <summary>
    /// 取元数据的 HTTP 客户端
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 发现文档地址
    /// </summary>
    private readonly Uri _address;

    /// <summary>
    /// 同一时刻只允许一次取数
    /// </summary>
    /// <remarks>
    /// 并发的调用方等待同一次结果
    /// </remarks>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 保护按需刷新时间戳的锁
    /// </summary>
    private readonly Lock _refreshLock = new();

    /// <summary>
    /// 最后一份成功取得的元数据
    /// </summary>
    private volatile OpenIdConnectMetadata? _current;

    /// <summary>
    /// 此刻之后才再次自动取数
    /// </summary>
    private DateTimeOffset _syncAfter = DateTimeOffset.MinValue;

    /// <summary>
    /// 上一次按需刷新的时刻
    /// </summary>
    /// <remarks>
    /// 空表示还没有过
    /// </remarks>
    private DateTimeOffset? _lastRequestedRefresh;

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <paramref name="http"/> 的生命周期由调用方掌握
    /// </remarks>
    /// <param name="options">选项：签发者地址、刷新间隔与超时</param>
    /// <param name="http">取发现文档与密钥集用的 HTTP 客户端</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    public OpenIdConnectMetadataCache(OpenIdConnectOptions options, HttpClient http, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = loggerFactory.CreateLogger<OpenIdConnectMetadataCache>();
        _address = options.ResolveMetadataAddress();
    }

    /// <summary>
    /// 最后一份成功取得的元数据
    /// </summary>
    /// <remarks>
    /// 尚未取得为空
    /// </remarks>
    public OpenIdConnectMetadata? Current => _current;

    /// <summary>
    /// 取元数据
    /// </summary>
    /// <remarks>
    /// 缓存未到期直接返回；否则取数，失败时有缓存就沿用缓存，没有缓存返回 <c>SECURITY_UNAVAILABLE_003</c>
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>签发者元数据；取不到且没有缓存时为签发者不可用的错误</returns>
    public ValueTask<Result<OpenIdConnectMetadata>> GetAsync(CancellationToken cancellationToken)
    {
        var current = _current;
        // 还没到下次取数的时间就直接用缓存，不进门
        return current is not null && _clock.GetUtcNow() < _syncAfter
            ? ValueTask.FromResult(Result.Success(current))
            : new ValueTask<Result<OpenIdConnectMetadata>>(FetchAsync(force: false, cancellationToken));
    }

    /// <summary>
    /// 按需刷新（签名密钥未知时调用）
    /// </summary>
    /// <remarks>
    /// 距上次按需刷新不足 <see cref="OpenIdConnectOptions.MinimumRefreshInterval"/> 时不取数，直接返回当前结果。取数不随调用方取消而中止，调用方只是不再等它
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>刷新后的元数据；没有取数或取数失败时为缓存的一份，没有缓存时为签发者不可用的错误</returns>
    public ValueTask<Result<OpenIdConnectMetadata>> RefreshAsync(CancellationToken cancellationToken)
    {
        // 已经取消的调用不占刷新名额，也不访问签发者
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<Result<OpenIdConnectMetadata>>(cancellationToken);
        }

        var now = _clock.GetUtcNow();
        lock (_refreshLock)
        {
            // 未知 kid 可由任意调用方用伪造令牌触发；最短间隔把刷新频率限制在签发者可承受的范围
            if (_lastRequestedRefresh is { } last && now < last + _options.MinimumRefreshInterval)
            {
                var current = _current;
                return ValueTask.FromResult(current is not null ? Result.Success(current) : Unavailable());
            }

            _lastRequestedRefresh = now;
        }

        // 名额已经占用，取数就要做完：随调用方中止的话，最短间隔内谁都拿不到新密钥；取数时长由 HTTP 客户端的超时约束
        return new ValueTask<Result<OpenIdConnectMetadata>>(FetchAsync(force: true, CancellationToken.None).WaitAsync(cancellationToken));
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// 为选项创建默认 HTTP 客户端：连接池 5 分钟轮换，超时取 <see cref="OpenIdConnectOptions.BackchannelTimeout"/>
    /// </summary>
    /// <param name="options">选项，取其中的超时</param>
    /// <returns>由调用方负责释放的 HTTP 客户端</returns>
    internal static HttpClient CreateHttpClient(OpenIdConnectOptions options)
        => new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = options.BackchannelTimeout };

    /// <summary>
    /// 在门内取数
    /// </summary>
    /// <remarks>
    /// <paramref name="force"/> 为假时先复查别的调用方是否已经取好
    /// </remarks>
    /// <param name="force">是否不看缓存、一定取数；按需刷新时为真</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>元数据；失败时为缓存的一份，没有缓存时为签发者不可用的错误</returns>
    private async Task<Result<OpenIdConnectMetadata>> FetchAsync(bool force, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _current;
            var now = _clock.GetUtcNow();
            // 等门的时候别的调用方已经取好：直接用
            if (!force && current is not null && now < _syncAfter)
            {
                return Result.Success(current);
            }

            if (current is null && now < _syncAfter)
            {
                // 刚失败过且无缓存：退避期内直接报不可用，不再打签发者
                return Unavailable();
            }

            try
            {
                // 取到后换上新的一份，并推后下次自动取数的时间
                var metadata = await RetrieveAsync(cancellationToken).ConfigureAwait(false);
                _current = metadata;
                _syncAfter = _clock.GetUtcNow() + _options.RefreshInterval;
                LogLoaded(_logger, _address, metadata.Issuer, metadata.SigningKeys.Count);
                return Result.Success(metadata);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 调用方自己取消：原样抛出，不算签发者不可用
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException or ArgumentException or InvalidOperationException)
            {
                // 有缓存：沿用旧密钥，最短刷新间隔后再试；无缓存：短退避后再试
                if (current is not null)
                {
                    _syncAfter = _clock.GetUtcNow() + _options.MinimumRefreshInterval;
                    LogRefreshFailed(_logger, exception, _address, current.RetrievedAt);
                    return Result.Success(current);
                }

                _syncAfter = _clock.GetUtcNow() + FailureRetryDelay;
                LogLoadFailed(_logger, exception, _address);
                return Unavailable();
            }
        }
        finally
        {
            // 成功、失败、取消都要放行下一个等待的
            _gate.Release();
        }
    }

    /// <summary>
    /// 取发现文档，再取其 <c>jwks_uri</c> 指向的密钥集
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>取到的元数据；文档不合要求时抛出，由调用处转成失败</returns>
    private async Task<OpenIdConnectMetadata> RetrieveAsync(CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await _http.GetStringAsync(_address, cancellationToken).ConfigureAwait(false));
        // 签发者名必须是非空字符串，校验令牌的 iss 要用
        var issuer = document.RootElement.TryGetProperty("issuer", out var issuerElement) && issuerElement.ValueKind == JsonValueKind.String && issuerElement.GetString() is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"The discovery document at '{_address}' has no 'issuer'.");
        // 密钥集的地址必须是绝对 URI
        var jwksUri = document.RootElement.TryGetProperty("jwks_uri", out var jwksElement) && jwksElement.ValueKind == JsonValueKind.String && Uri.TryCreate(jwksElement.GetString(), UriKind.Absolute, out var uri)
            ? uri
            : throw new InvalidOperationException($"The discovery document at '{_address}' has no absolute 'jwks_uri'.");
        // 密钥集的地址由发现文档给出，同样要求 HTTPS，免得签名密钥走明文
        if (_options.RequireHttpsMetadata && jwksUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"The JWKS address '{jwksUri}' must use HTTPS.");
        }

        var keys = new JsonWebKeySet(await _http.GetStringAsync(jwksUri, cancellationToken).ConfigureAwait(false)).GetSigningKeys().ToArray<SecurityKey>();
        // 一把签名密钥都没有时按失败处理，不拿空集合换掉旧密钥
        return keys.Length > 0
            ? new OpenIdConnectMetadata(issuer, jwksUri, keys, _clock.GetUtcNow())
            : throw new InvalidOperationException($"The JWKS at '{jwksUri}' contains no signing keys.");
    }

    /// <summary>
    /// 签发者不可用的失败结果
    /// </summary>
    /// <returns>签发者不可用的失败结果</returns>
    private Result<OpenIdConnectMetadata> Unavailable()
        => Result.Failure<OpenIdConnectMetadata>(Error.Unavailable(SecurityErrors.IssuerUnavailable, SecurityMessages.IssuerUnavailable, MessageArguments.Of(("authority", _options.Authority))));

    /// <summary>
    /// 记录元数据装载成功
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="address">发现文档的地址</param>
    /// <param name="issuer">签发者名</param>
    /// <param name="keyCount">签名密钥的个数</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded OpenID Connect metadata from '{Address}': issuer '{Issuer}', {KeyCount} signing keys.")]
    private static partial void LogLoaded(ILogger logger, Uri address, string issuer, int keyCount);

    /// <summary>
    /// 记录刷新失败但沿用旧密钥
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="address">发现文档的地址</param>
    /// <param name="retrievedAt">沿用的那一份元数据取得的时刻</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to refresh OpenID Connect metadata from '{Address}'; keeping the signing keys retrieved at {RetrievedAt:O}.")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception, Uri address, DateTimeOffset retrievedAt);

    /// <summary>
    /// 记录首次装载失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="address">发现文档的地址</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to load OpenID Connect metadata from '{Address}'; tokens cannot be validated until the issuer is reachable.")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception, Uri address);
}
