// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Globalization;
using System.Text;
using StackExchange.Redis;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Redis;

/// <summary>
/// 基于 StackExchange.Redis 的字节存储
/// </summary>
/// <remarks>
/// 连接与超时失败抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的 <see cref="FrameworkException"/>。批量读取用 <c>MGET</c>，批量写入与删除把全部命令放进一个批次、一次往返
/// 键管理按单个端点的 <c>SCAN</c> 分页；写入与删除后通知本实例的订阅者，并以发后不等的方式向频道 <c>&lt;KeyPrefix&gt;__changes</c> 发布给其他实例（ADR-0055）
/// </remarks>
/// <param name="connection">由能力包管理生命周期的 Redis 连接，本存储不关闭它</param>
/// <param name="options">键前缀、默认存活时间与是否发布变更</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class RedisCacheStore(IConnectionMultiplexer connection, RedisCachingOptions options) : ICacheStore, ICacheStoreInspector, ICacheChangeFeed, IDisposable
{
    /// <summary>
    /// 服务端比较删脚本：跳过编码头部后比较载荷，相同才删除，整段在 Redis 内原子执行
    /// </summary>
    private const string CompareAndDeleteScript = """
        local v = redis.call('GET', KEYS[1])
        if not v then return 0 end
        local off = 2
        if string.byte(v, 1) == 1 then off = 10 end
        if string.sub(v, off) == ARGV[1] then return redis.call('DEL', KEYS[1]) end
        return 0
        """;

    /// <summary>
    /// 服务端比较后重设到期的脚本
    /// </summary>
    /// <remarks>
    /// 跳过编码头部后比较载荷，相同才 PEXPIRE，整段在 Redis 内原子执行。只改到期时刻、不改值：滑动窗口在编码头部里，原样保留
    /// </remarks>
    private const string CompareAndExpireScript = """
        local v = redis.call('GET', KEYS[1])
        if not v then return 0 end
        local off = 2
        if string.byte(v, 1) == 1 then off = 10 end
        if string.sub(v, off) == ARGV[1] then return redis.call('PEXPIRE', KEYS[1], ARGV[2]) end
        return 0
        """;

    /// <summary>
    /// 由能力包管理生命周期的 Redis 连接
    /// </summary>
    private readonly IConnectionMultiplexer _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>
    /// 键前缀与默认存活时间
    /// </summary>
    private readonly RedisCachingOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// 本实例的标识
    /// </summary>
    /// <remarks>
    /// 写进发布的通知，收到自己发的通知时跳过（本实例的订阅者已在写入时同步收到）
    /// </remarks>
    private readonly string _origin = Guid.NewGuid().ToString("N");

    /// <summary>
    /// 保护订阅表
    /// </summary>
    private readonly Lock _subscriptions = new();

    /// <summary>
    /// 订阅者
    /// </summary>
    /// <remarks>
    /// 写时复制，通知时不加锁读
    /// </remarks>
    private Action<CacheChange>[] _handlers = [];

    /// <summary>
    /// 是否已订阅变更频道
    /// </summary>
    private bool _listening;

    /// <inheritdoc />
    public async ValueTask<Maybe<ReadOnlyMemory<byte>>> GetAsync(CacheKey key, CancellationToken cancellationToken)
    {
        try
        {
            var redisKey = Key(key);
            var raw = (byte[]?)await _connection.GetDatabase().StringGetAsync(redisKey).ConfigureAwait(false);
            // 键不存在或已过期：未命中
            if (raw is null)
            {
                return default;
            }

            // 滑动窗口随值一起存在头部里，读取时据此重设 TTL，不需要额外查询条目的选项
            var (payload, sliding) = RedisValueCodec.Decode(raw);
            if (sliding is { } window)
            {
                await _connection.GetDatabase().KeyExpireAsync(redisKey, window).ConfigureAwait(false);
            }

            return Maybe.Some(payload);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 连接断开、命令出错或超时：一律按存储不可用抛出，由调用方决定怎么办
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Maybe<ReadOnlyMemory<byte>>>> GetManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        // 没有要读的键：不发请求
        if (keys.Count == 0)
        {
            return [];
        }

        try
        {
            var redisKeys = Keys(keys);
            var database = _connection.GetDatabase();
            // MGET 一次往返取回全部值；命中的滑动过期条目再放进一个批次统一重设 TTL，第二次往返只在有滑动条目时发生
            var raw = await database.StringGetAsync(redisKeys).ConfigureAwait(false);
            var results = new Maybe<ReadOnlyMemory<byte>>[keys.Count];
            IBatch? batch = null;
            List<Task>? extensions = null;
            for (var index = 0; index < raw.Length; index++)
            {
                // 这个键未命中：它的位置保持无值
                if ((byte[]?)raw[index] is not { } bytes)
                {
                    continue;
                }

                var (payload, sliding) = RedisValueCodec.Decode(bytes);
                // 滑动过期的条目先排进批次，等全部解码完再一起延长
                if (sliding is { } window)
                {
                    batch ??= database.CreateBatch();
                    (extensions ??= []).Add(batch.KeyExpireAsync(redisKeys[index], window));
                }

                results[index] = Maybe.Some(payload);
            }

            // 命中的条目里有滑动过期的，才需要这第二次往返
            if (batch is not null)
            {
                batch.Execute();
                await Task.WhenAll(extensions!).ConfigureAwait(false);
            }

            return results;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 连接断开、命令出错或超时：按存储不可用抛出
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validated();
        try
        {
            await _connection.GetDatabase().StringSetAsync(Key(key), RedisValueCodec.Encode(value, options.SlidingExpiration), expiry: Expiry(options)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 没有确认写成功：按存储不可用抛出，也不发变更通知
            throw Unavailable(exception);
        }

        Notify(CacheChange.ForKeys([key]));
    }

    /// <inheritdoc />
    public async ValueTask SetManyAsync(IReadOnlyList<CacheEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        // 先校验全部选项：任一项不合法整批不写
        foreach (var entry in entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            entry.Options.Validated();
        }

        // 空的一批：不发请求，也不通知
        if (entries.Count == 0)
        {
            return;
        }

        try
        {
            // 每项的过期各不相同，MSET 带不了过期：把全部 SET 放进一个批次一次往返，按顺序执行，同一键后者覆盖
            var batch = _connection.GetDatabase().CreateBatch();
            var writes = new Task[entries.Count];
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                writes[index] = batch.StringSetAsync(Key(entry.Key), RedisValueCodec.Encode(entry.Value, entry.Options.SlidingExpiration), expiry: Expiry(entry.Options));
            }

            batch.Execute();
            await Task.WhenAll(writes).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 有一项没有确认写成功，整批就按存储不可用抛出，也不发变更通知
            throw Unavailable(exception);
        }

        Notify(CacheChange.ForKeys([.. entries.Select(static entry => entry.Key)]));
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryAddAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validated();
        bool added;
        try
        {
            added = await _connection.GetDatabase().StringSetAsync(Key(key), RedisValueCodec.Encode(value, options.SlidingExpiration), expiry: Expiry(options), when: When.NotExists).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 没有确认写成功：按存储不可用抛出，也不发变更通知
            throw Unavailable(exception);
        }

        // 真正写入了才通知；键已存在时什么都没变
        if (added)
        {
            Notify(CacheChange.ForKeys([key]));
        }

        return added;
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(CacheKey key, CancellationToken cancellationToken)
    {
        bool removed;
        try
        {
            removed = await _connection.GetDatabase().KeyDeleteAsync(Key(key)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 没有确认删除成功：按存储不可用抛出，也不发变更通知
            throw Unavailable(exception);
        }

        // 真正删掉了才通知；键本来就不存在时什么都没变
        if (removed)
        {
            Notify(CacheChange.ForKeys([key]));
        }

        return removed;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<bool>> RemoveManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        // 没有要删的键：不发请求
        if (keys.Count == 0)
        {
            return [];
        }

        bool[] removed;
        try
        {
            // 多键 DEL 只返回总数；要逐键结果就把每个 DEL 放进同一批次，一次往返、按顺序执行，同一键第二次自然为假
            var batch = _connection.GetDatabase().CreateBatch();
            var deletes = new Task<bool>[keys.Count];
            for (var index = 0; index < keys.Count; index++)
            {
                deletes[index] = batch.KeyDeleteAsync(Key(keys[index]));
            }

            batch.Execute();
            removed = await Task.WhenAll(deletes).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 有一项没有确认删除成功，整批就按存储不可用抛出，也不发变更通知
            throw Unavailable(exception);
        }

        var changed = keys.Where((_, index) => removed[index]).ToList();
        // 只通知真正删掉的那些键
        if (changed.Count > 0)
        {
            Notify(CacheChange.ForKeys(changed));
        }

        return removed;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRemoveAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, CancellationToken cancellationToken)
    {
        bool removed;
        try
        {
            // GET 与 DEL 分两次往返会有竞争窗口，所以交给 Lua 脚本在服务端原子完成
            var result = await _connection.GetDatabase().ScriptEvaluateAsync(CompareAndDeleteScript, [Key(key)], [expectedValue.ToArray()]).ConfigureAwait(false);
            removed = (long)result == 1;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 没有确认删除成功：按存储不可用抛出，也不发变更通知
            throw Unavailable(exception);
        }

        // 值相同并且删掉了才通知
        if (removed)
        {
            Notify(CacheChange.ForKeys([key]));
        }

        return removed;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRefreshAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);
        try
        {
            // GET 与 PEXPIRE 分两次往返会有竞争窗口：中间锁到期、被别人取得时会把别人的锁续上，所以交给 Lua 脚本原子完成
            var milliseconds = Math.Max(1, (long)Math.Ceiling(timeToLive.TotalMilliseconds));
            var result = await _connection.GetDatabase().ScriptEvaluateAsync(CompareAndExpireScript, [Key(key)], [expectedValue.ToArray(), milliseconds]).ConfigureAwait(false);
            return (long)result == 1;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 没有确认续上：按存储不可用抛出，调用方不能当作仍然持有
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// 按单个端点的 <c>SCAN</c> 分页：续页标记是 SCAN 游标，<see cref="CacheKeyQuery.PageSize"/> 是提示值，同一个键可能出现在两页；前缀里的 glob 字符转义。每页上限越界返回 <see cref="CachingErrors.ListPageSizeInvalid"/>，不访问 Redis
    /// </remarks>
    public async ValueTask<Result<CacheKeyPage>> ListKeysAsync(CacheKeyQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 先核对上限：越界是调用方的输入错误，不把它当作 SCAN 的提示值发出去
        if (query.Validate(CacheKeyQuery.Revision) is { IsFailure: true } invalid)
        {
            return Result.Failure<CacheKeyPage>(invalid.Error!);
        }

        // 续页标记就是 SCAN 的游标；没有给时从 0 开始，游标回到 0 表示扫完
        var cursor = query.ContinuationToken ?? "0";
        if (!ulong.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            throw new ArgumentException($"The continuation '{cursor}' is not a Redis SCAN cursor.", nameof(query));
        }

        try
        {
            var (next, keys) = await ScanAsync(cursor, query.Prefix, query.PageSize).ConfigureAwait(false);
            var page = keys.Select(StripPrefix).Where(static key => CacheKey.IsValid(key)).Select(static key => new CacheKey(key!)).ToList();
            return new CacheKeyPage { Items = page, ContinuationToken = next == "0" ? null : next };
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 连接断开、命令出错或超时：按存储不可用抛出
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<Maybe<CacheEntryInfo>> InspectAsync(CacheKey key, CancellationToken cancellationToken)
    {
        try
        {
            // 三条命令放进一个批次：剩余存活、编码后的长度、头部（判断滑动与头部长度）
            var batch = _connection.GetDatabase().CreateBatch();
            var ttl = batch.KeyTimeToLiveAsync(Key(key));
            var length = batch.StringLengthAsync(Key(key));
            var head = batch.StringGetRangeAsync(Key(key), 0, sizeof(long));
            batch.Execute();
            await Task.WhenAll(ttl, length, head).ConfigureAwait(false);
            if (await length.ConfigureAwait(false) == 0)
            {
                return Maybe.None<CacheEntryInfo>();
            }

            var (headerLength, sliding) = RedisValueCodec.Header((byte[])(await head.ConfigureAwait(false))!);
            return Maybe.Some(new CacheEntryInfo(key, await length.ConfigureAwait(false) - headerLength, await ttl.ConfigureAwait(false), sliding));
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 连接断开、命令出错或超时：按存储不可用抛出
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result<long>> RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        var valid = CacheKeyQuery.ValidateRemovalPrefix(prefix);
        // 前缀为空（等于删除全部）或不合法：不访问 Redis
        if (!valid.IsSuccess)
        {
            return Result.Failure<long>(valid.Error!);
        }

        long removed = 0;
        // 扫完了，或中途停下但已经删过键：这两种都要通知
        var notify = false;
        try
        {
            // 扫完整个游标：每一页的键当场删除（SCAN 允许遍历期间删除）
            var cursor = "0";
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                (cursor, var keys) = await ScanAsync(cursor, prefix, ScanBatchSize).ConfigureAwait(false);
                // 一页里可以一个匹配的键都没有，游标没回到 0 就继续扫
                if (keys.Count > 0)
                {
                    // 发出删除就算：超时的删除可能已经执行，多通知一次只是让副本重读
                    notify = true;
                    removed += await _connection.GetDatabase().KeyDeleteAsync([.. keys]).ConfigureAwait(false);
                }
            }
            while (cursor != "0");

            notify = true;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 中途失败：前面几页的键已经删掉，剩下的没有删
            throw Unavailable(exception);
        }
        finally
        {
            // 失败与取消也走到这里：不通知的话，其他实例的进程内副本会留着已经删掉的键直到过期
            if (notify)
            {
                Notify(CacheChange.ForPrefix(prefix));
            }
        }

        return removed;
    }

    /// <inheritdoc />
    public IDisposable Subscribe(Action<CacheChange> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        // 登记订阅者与首次订阅频道在同一把锁内，频道只会订阅一次
        lock (_subscriptions)
        {
            if (!_listening)
            {
                // 其他实例的变更经频道转发；订阅在第一次有人关心时才建
                _connection.GetSubscriber().Subscribe(Channel, (_, message) => OnMessage(message));
                _listening = true;
            }

            // 频道订阅成功才登记：失败时调用方拿不到订阅、没法退订，处理器不能留下
            _handlers = [.. _handlers, handler];
        }

        return new Subscription(this, handler);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // 翻标记与清空订阅者在同一把锁内，重复释放只有第一次起作用
        lock (_subscriptions)
        {
            // 从没订阅过频道，或已经释放过：没有要退订的
            if (!_listening)
            {
                return;
            }

            _listening = false;
            _handlers = [];
        }

        try
        {
            _connection.GetSubscriber().Unsubscribe(Channel);
        }
        catch (ObjectDisposedException)
        {
            // 连接先于存储释放：订阅已随连接结束
        }
    }

    /// <summary>
    /// Redis 能表示的最短过期时间
    /// </summary>
    private static readonly TimeSpan _minExpiry = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// SCAN 一页时的批大小提示
    /// </summary>
    private const int ScanBatchSize = 1000;

    /// <summary>
    /// 变更频道
    /// </summary>
    private RedisChannel Channel => RedisChannel.Literal(_options.KeyPrefix + "__changes");

    /// <summary>
    /// 按前缀扫一页，返回下一个游标与本页的 Redis 键
    /// </summary>
    /// <param name="cursor">SCAN 游标；从头开始为 <c>0</c></param>
    /// <param name="prefix">缓存键的前缀，不含配置的前缀；空字符串表示全部</param>
    /// <param name="count">每页条数的提示值，实际返回可多可少</param>
    /// <returns>下一个游标（<c>0</c> 表示扫完）与本页的 Redis 键，键带着配置的前缀</returns>
    private async Task<(string Next, List<RedisKey> Keys)> ScanAsync(string cursor, string prefix, int count)
    {
        var result = await _connection.GetDatabase().ExecuteAsync("SCAN", cursor, "MATCH", Glob(_options.KeyPrefix + prefix) + "*", "COUNT", count).ConfigureAwait(false);
        var parts = (RedisResult[])result!;
        var keys = ((RedisResult[])parts[1]!).Select(static item => (RedisKey)(string)item!).ToList();
        return ((string)parts[0]!, keys);
    }

    /// <summary>
    /// 去掉配置的前缀，得到缓存键
    /// </summary>
    /// <remarks>
    /// 不是本前缀下的为 <see langword="null"/>
    /// </remarks>
    /// <param name="key">Redis 里的键</param>
    /// <returns>缓存键的文本；不在配置的前缀下时为 <see langword="null"/></returns>
    private string? StripPrefix(RedisKey key)
    {
        var text = (string?)key;
        return text is not null && text.StartsWith(_options.KeyPrefix, StringComparison.Ordinal) ? text[_options.KeyPrefix.Length..] : null;
    }

    /// <summary>
    /// 转义 glob 的特殊字符
    /// </summary>
    /// <param name="literal">要按字面匹配的文本</param>
    /// <returns>转义后的模式片段</returns>
    private static string Glob(string literal)
    {
        var builder = new StringBuilder(literal.Length + 4);
        // 逐字符照抄，在 glob 里有特殊含义的前面加反斜杠
        foreach (var ch in literal)
        {
            if (ch is '*' or '?' or '[' or ']' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 通知本实例的订阅者，并向其他实例发布
    /// </summary>
    /// <param name="change">已经成功的变更</param>
    private void Notify(CacheChange change)
    {
        foreach (var handler in Volatile.Read(ref _handlers))
        {
            handler(change);
        }

        // 选项关掉了对外发布：只通知本实例
        if (!_options.PublishChanges)
        {
            return;
        }

        try
        {
            _connection.GetSubscriber().Publish(Channel, Encode(change), CommandFlags.FireAndForget);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 通知是尽力而为的（规范：可能丢失），写入本身已经成功，不因此报错
        }
    }

    /// <summary>
    /// 收到频道消息：不是本实例发的就交给订阅者
    /// </summary>
    /// <param name="message">频道上收到的消息</param>
    private void OnMessage(RedisValue message)
    {
        // 能解码出变更才交给订阅者；自己发的与格式不对的都忽略
        if (Decode(message, _origin) is { } change)
        {
            foreach (var handler in Volatile.Read(ref _handlers))
            {
                handler(change);
            }
        }
    }

    /// <summary>
    /// 编码通知：发出者、种类（<c>k</c> 键 / <c>p</c> 前缀）与各行内容
    /// </summary>
    /// <remarks>
    /// 键与前缀不含空白，换行即是可靠的分隔符
    /// </remarks>
    /// <param name="change">要发布的变更</param>
    /// <returns>消息文本，各部分以换行分隔</returns>
    private string Encode(CacheChange change)
        => change.Prefix is { } prefix
            ? _origin + "\np\n" + prefix
            : _origin + "\nk\n" + string.Join('\n', change.Keys.Select(static key => key.Value));

    /// <summary>
    /// 解码通知
    /// </summary>
    /// <remarks>
    /// 本实例发的或格式不对为 <see langword="null"/>
    /// </remarks>
    /// <param name="message">频道上收到的消息</param>
    /// <param name="origin">本实例的标识，用来认出自己发的消息</param>
    /// <returns>解码出的变更；要忽略的消息为 <see langword="null"/></returns>
    private static CacheChange? Decode(RedisValue message, string origin)
    {
        var lines = ((string?)message ?? string.Empty).Split('\n');
        // 行数不够说明格式不对；第一行是自己的标识说明是自己发的，写入时已经通知过
        if (lines.Length < 3 || string.Equals(lines[0], origin, StringComparison.Ordinal))
        {
            return null;
        }

        // 按种类还原；内容来自频道，键与前缀重新校验，不合法的丢掉
        return lines[1] switch
        {
            "p" when lines[2].Length > 0 && CacheKey.IsValidPrefix(lines[2]) => CacheChange.ForPrefix(lines[2]),
            "k" => CacheChange.ForKeys([.. lines.Skip(2).Where(static line => CacheKey.IsValid(line)).Select(static line => new CacheKey(line))]),
            _ => null,
        };
    }

    /// <summary>
    /// 一个订阅
    /// </summary>
    /// <remarks>
    /// 释放即退订
    /// </remarks>
    /// <param name="store">订阅所属的存储</param>
    /// <param name="handler">登记的处理函数，释放时据此退订</param>
    private sealed class Subscription(RedisCacheStore store, Action<CacheChange> handler) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose()
        {
            lock (store._subscriptions)
            {
                store._handlers = [.. store._handlers.Where(existing => existing != handler)];
            }
        }
    }

    /// <summary>
    /// 给缓存键加上配置的前缀，得到 Redis 键
    /// </summary>
    /// <param name="key">缓存键</param>
    /// <returns>带前缀的 Redis 键</returns>
    private RedisKey Key(CacheKey key) => _options.KeyPrefix + key.Value;

    /// <summary>
    /// 给每个缓存键加前缀
    /// </summary>
    /// <param name="keys">缓存键</param>
    /// <returns>与 <paramref name="keys"/> 一一对应的 Redis 键</returns>
    private RedisKey[] Keys(IReadOnlyList<CacheKey> keys)
    {
        var redisKeys = new RedisKey[keys.Count];
        for (var index = 0; index < keys.Count; index++)
        {
            redisKeys[index] = Key(keys[index]);
        }

        return redisKeys;
    }

    /// <summary>
    /// 条目的初始 TTL：依次取绝对存活、滑动窗口、默认存活中第一个有值的
    /// </summary>
    /// <remarks>
    /// Redis 的最小过期是 1 毫秒：更短的按 1 毫秒写，否则会变成 0 而被拒绝
    /// </remarks>
    /// <param name="options">条目的过期选项</param>
    /// <returns>写入时设置的 TTL</returns>
    private TimeSpan Expiry(CacheEntryOptions options)
    {
        var expiry = options.TimeToLive ?? options.SlidingExpiration ?? _options.DefaultTimeToLive;
        return expiry < _minExpiry ? _minExpiry : expiry;
    }

    /// <summary>
    /// 把连接或超时异常包装成携带 <see cref="CachingErrors.StoreUnavailable"/> 的框架异常
    /// </summary>
    /// <param name="exception">异常</param>
    /// <returns>带着原异常、由调用方抛出的异常</returns>
    private static FrameworkException Unavailable(Exception exception)
        => new(CachingErrors.StoreUnavailable, $"The Redis operation failed: {exception.Message}", exception);
}
