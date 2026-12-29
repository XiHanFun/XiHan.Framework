// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Remote;

/// <summary>
/// 经插件操作集实现的 <see cref="ICacheStore"/>（RFC-0019）
/// </summary>
/// <remarks>
/// 每个操作按 ID 取宿主登记表里的代理操作并直接执行，不经过管道；插件未加载、操作未登记、进程不可达或超时都映射为 <see cref="CachingErrors.StoreUnavailable"/>，不伪装成未命中。批量方法各对应一个批量操作，一次往返；响应数组与请求数组长度不符视为插件违反协议。键写进请求之前严格编码成 UTF-8，编不成（绕过了 <see cref="CacheKey"/> 的核对）按编程错误抛出 <see cref="ArgumentException"/>，不发请求（ADR-0316）
/// </remarks>
[ApiLevel(Stability.Experimental, "5.0")]
public sealed class RemoteCacheStore : ICacheStore
{
    /// <summary>
    /// 严格的 UTF-8 编码：编不成即抛出，不换成 U+FFFD
    /// </summary>
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 根容器：每次操作开一个作用域构造调用上下文
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly RemoteCachingOptions _options;

    /// <summary>
    /// 时钟，用于截止时间
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 创建存储
    /// </summary>
    /// <param name="services">根容器</param>
    /// <param name="options">选项</param>
    /// <param name="clock">时钟</param>
    public RemoteCacheStore(IServiceProvider services, RemoteCachingOptions options, TimeProvider clock)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public async ValueTask<Maybe<ReadOnlyMemory<byte>>> GetAsync(CacheKey key, CancellationToken cancellationToken)
    {
        var response = await ExecuteAsync(RemoteCacheOperations.Get, new RemoteCacheOperations.KeyRequest(KeyText(key)), RemoteCacheJsonContext.Default.KeyRequest, RemoteCacheJsonContext.Default.GetResponse, cancellationToken).ConfigureAwait(false);
        return response.Value is null
            ? Maybe.None<ReadOnlyMemory<byte>>()
            : Maybe.Some<ReadOnlyMemory<byte>>(Decode(response.Value, RemoteCacheOperations.Get));
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Maybe<ReadOnlyMemory<byte>>>> GetManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        // 没有要读的键：不调用插件
        if (keys.Count == 0)
        {
            return [];
        }

        var response = await ExecuteAsync(RemoteCacheOperations.GetMany, new RemoteCacheOperations.KeysRequest(Names(keys)), RemoteCacheJsonContext.Default.KeysRequest, RemoteCacheJsonContext.Default.GetManyResponse, cancellationToken).ConfigureAwait(false);
        var values = Sized(response.Values, keys.Count, RemoteCacheOperations.GetMany);
        var results = new Maybe<ReadOnlyMemory<byte>>[keys.Count];
        for (var index = 0; index < keys.Count; index++)
        {
            results[index] = values[index] is { } value ? Maybe.Some<ReadOnlyMemory<byte>>(Decode(value, RemoteCacheOperations.GetMany)) : default;
        }

        return results;
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        await ExecuteAsync(RemoteCacheOperations.Set, Write(key, value, options.Validated()), RemoteCacheJsonContext.Default.SetRequest, RemoteCacheJsonContext.Default.EmptyResponse, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask SetManyAsync(IReadOnlyList<CacheEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        // 先在 .NET 侧校验并编码全部项：任一项不合法在触及插件前就失败
        var items = new RemoteCacheOperations.SetRequest[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            ArgumentNullException.ThrowIfNull(entry);
            items[index] = Write(entry.Key, entry.Value, entry.Options.Validated());
        }

        // 空的一批：不调用插件
        if (items.Length == 0)
        {
            return;
        }

        await ExecuteAsync(RemoteCacheOperations.SetMany, new RemoteCacheOperations.SetManyRequest(items), RemoteCacheJsonContext.Default.SetManyRequest, RemoteCacheJsonContext.Default.EmptyResponse, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryAddAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var response = await ExecuteAsync(RemoteCacheOperations.TryAdd, Write(key, value, options.Validated()), RemoteCacheJsonContext.Default.SetRequest, RemoteCacheJsonContext.Default.AddedResponse, cancellationToken).ConfigureAwait(false);
        return response.Added;
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(CacheKey key, CancellationToken cancellationToken)
    {
        var response = await ExecuteAsync(RemoteCacheOperations.Remove, new RemoteCacheOperations.KeyRequest(KeyText(key)), RemoteCacheJsonContext.Default.KeyRequest, RemoteCacheJsonContext.Default.RemovedResponse, cancellationToken).ConfigureAwait(false);
        return response.Removed;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<bool>> RemoveManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        // 没有要删的键：不调用插件
        if (keys.Count == 0)
        {
            return [];
        }

        var response = await ExecuteAsync(RemoteCacheOperations.RemoveMany, new RemoteCacheOperations.KeysRequest(Names(keys)), RemoteCacheJsonContext.Default.KeysRequest, RemoteCacheJsonContext.Default.RemovedManyResponse, cancellationToken).ConfigureAwait(false);
        return Sized(response.Removed, keys.Count, RemoteCacheOperations.RemoveMany);
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRemoveAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, CancellationToken cancellationToken)
    {
        var request = new RemoteCacheOperations.TryRemoveRequest(KeyText(key), Convert.ToBase64String(expectedValue.Span));
        var response = await ExecuteAsync(RemoteCacheOperations.TryRemove, request, RemoteCacheJsonContext.Default.TryRemoveRequest, RemoteCacheJsonContext.Default.RemovedResponse, cancellationToken).ConfigureAwait(false);
        return response.Removed;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRefreshAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);
        var request = new RemoteCacheOperations.TryRefreshRequest(KeyText(key), Convert.ToBase64String(expectedValue.Span), Milliseconds(timeToLive));
        var response = await ExecuteAsync(RemoteCacheOperations.TryRefresh, request, RemoteCacheJsonContext.Default.TryRefreshRequest, RemoteCacheJsonContext.Default.RefreshedResponse, cancellationToken).ConfigureAwait(false);
        return response.Refreshed;
    }

    /// <summary>
    /// 组装写入请求：过期时间换算成毫秒，没有设置的字段不写出
    /// </summary>
    /// <param name="key">缓存键</param>
    /// <param name="value">值的字节</param>
    /// <param name="options">已校验过的过期选项</param>
    /// <returns>写入请求，值以 base64 表示</returns>
    private static RemoteCacheOperations.SetRequest Write(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options)
        => new(
            KeyText(key),
            Convert.ToBase64String(value.Span),
            options.TimeToLive is { } ttl ? Milliseconds(ttl) : null,
            options.SlidingExpiration is { } sliding ? Milliseconds(sliding) : null);

    /// <summary>
    /// 取键的字符串形式
    /// </summary>
    /// <param name="keys">缓存键</param>
    /// <returns>与 <paramref name="keys"/> 一一对应的文本</returns>
    private static string[] Names(IReadOnlyList<CacheKey> keys)
    {
        var names = new string[keys.Count];
        for (var index = 0; index < keys.Count; index++)
        {
            names[index] = KeyText(keys[index]);
        }

        return names;
    }

    /// <summary>
    /// 取写进请求的键文本，先核对它能严格编码成 UTF-8
    /// </summary>
    /// <remarks>
    /// System.Text.Json 把孤立的代理项写成转义的 U+FFFD、不报错，两个不同的键到了插件就是同一个条目。<see cref="CacheKey"/> 已经拒收孤立的代理项，这里是第二道防线（provider/caching-distributed.md §2，ADR-0316）
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <returns>键的文本</returns>
    /// <exception cref="ArgumentException">键编不成 UTF-8：它绕过了 <see cref="CacheKey"/> 的核对</exception>
    private static string KeyText(CacheKey key)
    {
        var text = key.Value;
        try
        {
            _strictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException exception)
        {
            // 合文法的键总编得成：编不成是绕过核对的编程错误，不发请求，也不当成后端不可用
            throw new ArgumentException($"Cache key '{text}' has a lone surrogate and cannot be encoded as UTF-8; it did not pass 'CacheKey' validation.", nameof(key), exception);
        }

        return text;
    }

    /// <summary>
    /// 校验批量响应的数组：缺失或长度与请求不符视为插件违反协议
    /// </summary>
    /// <typeparam name="T">数组项的类型</typeparam>
    /// <param name="values">插件返回的数组；缺失时为 <see langword="null"/></param>
    /// <param name="expected">请求里的键数</param>
    /// <param name="operation">操作 ID，写进异常</param>
    /// <returns>原样返回 <paramref name="values"/>；不符时抛出存储不可用</returns>
    private static IReadOnlyList<T> Sized<T>(IReadOnlyList<T>? values, int expected, string operation)
        => values is not null && values.Count == expected
            ? values
            : throw new FrameworkException(CachingErrors.StoreUnavailable, $"The remote cache operation '{operation}' returned {values?.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no"} values for {expected} keys.");

    /// <summary>
    /// 过期时间换算成至少 1 的毫秒整数（向上取整，亚毫秒的过期不会被截成 0）
    /// </summary>
    /// <param name="duration">过期时间，为正</param>
    /// <returns>毫秒数，至少为 1</returns>
    private static long Milliseconds(TimeSpan duration) => Math.Max(1, (long)Math.Ceiling(duration.TotalMilliseconds));

    /// <summary>
    /// 解码 base64 的值
    /// </summary>
    /// <remarks>
    /// 不合法视为插件违反协议
    /// </remarks>
    /// <param name="value">插件返回的 base64 文本</param>
    /// <param name="operation">操作 ID，写进异常</param>
    /// <returns>值的字节</returns>
    private static ReadOnlyMemory<byte> Decode(string value, string operation)
    {
        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException exception)
        {
            // 插件返回的不是 base64：违反协议，按存储不可用抛出
            throw new FrameworkException(CachingErrors.StoreUnavailable, $"The remote cache operation '{operation}' returned a value that is not base64.", exception);
        }
    }

    /// <summary>
    /// 在新作用域里构造带截止时间的上下文，直接执行代理操作并解码响应
    /// </summary>
    /// <typeparam name="TRequest">请求的类型</typeparam>
    /// <typeparam name="TResponse">响应的类型</typeparam>
    /// <param name="operation">操作 ID</param>
    /// <param name="request">请求</param>
    /// <param name="requestInfo">请求的序列化元数据</param>
    /// <param name="responseInfo">响应的序列化元数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>插件返回的响应；失败时抛出，不返回 <see langword="null"/></returns>
    private async ValueTask<TResponse> ExecuteAsync<TRequest, TResponse>(string operation, TRequest request, JsonTypeInfo<TRequest> requestInfo, JsonTypeInfo<TResponse> responseInfo, CancellationToken cancellationToken)
        where TResponse : class
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(request, requestInfo);
        await using var scope = _services.CreateAsyncScope();
        // 不走管道：存储本身会被幂等中间件在管道里使用，走管道会递归；截止时间由上下文带给插件调用
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Deadline = _clock.GetUtcNow() + _options.Timeout }, cancellationToken);
        var invoker = scope.ServiceProvider.GetRequiredService<IOperationInvoker>();
        var response = await invoker.ExecuteAsync(context, new OperationRequest(operation, payload)).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            throw Translate(response.Error!, operation);
        }

        // 插件没有返回载荷：只有本来就没有响应内容的操作可以这样，其他操作算违反协议
        if (response.Payload.IsEmpty)
        {
            return typeof(TResponse) == typeof(RemoteCacheOperations.EmptyResponse)
                ? (TResponse)(object)new RemoteCacheOperations.EmptyResponse()
                : throw new FrameworkException(CachingErrors.StoreUnavailable, $"The remote cache operation '{operation}' returned no payload.");
        }

        try
        {
            return JsonSerializer.Deserialize(response.Payload.Span, responseInfo)
                ?? throw new FrameworkException(CachingErrors.StoreUnavailable, $"The remote cache operation '{operation}' returned null.");
        }
        catch (JsonException exception)
        {
            // 载荷不是合法的 JSON：违反协议，按存储不可用抛出
            throw new FrameworkException(CachingErrors.StoreUnavailable, $"The remote cache operation '{operation}' returned a payload that is not valid JSON.", exception);
        }
    }

    /// <summary>
    /// 把失败翻译成异常
    /// </summary>
    /// <remarks>
    /// 缓存域的错误码原样（插件侧的键与选项校验），其余（插件未加载、未登记、不可达、超时）为存储不可用并带原错误码
    /// </remarks>
    /// <param name="error">操作返回的错误</param>
    /// <param name="operation">操作 ID，写进异常</param>
    /// <returns>由调用方抛出的异常</returns>
    private static FrameworkException Translate(Error error, string operation)
        => string.Equals(ErrorCode.DomainOf(error.Code), "CACHING", StringComparison.Ordinal)
            ? new FrameworkException(error.Code, $"The remote cache operation '{operation}' failed: {error.Message}")
            : new FrameworkException(CachingErrors.StoreUnavailable, $"The remote cache operation '{operation}' is unavailable ({error.Code}): {error.Message}");
}
