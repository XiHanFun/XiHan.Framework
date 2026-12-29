// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Remote;

/// <summary>
/// <c>caching.distributed@1</c> 远程 Provider 的操作集
/// </summary>
/// <remarks>
/// <c>spec/provider/caching-distributed.md</c>。操作 ID 与请求、响应的 JSON 形态。值与期望值是标准 base64；<c>ttlMs</c> 与 <c>slidingMs</c> 二选一，都不给用插件的默认存活时间。批量操作的响应数组与请求数组等长、顺序一致
/// </remarks>
[ApiLevel(Stability.Experimental, "5.0")]
public static class RemoteCacheOperations
{
    /// <summary>
    /// 读取：不存在或已过期为 <see langword="null"/>，滑动过期在读取时延长
    /// </summary>
    public const string Get = "cache-entries.get";

    /// <summary>
    /// 写入或覆盖
    /// </summary>
    public const string Set = "cache-entries.set";

    /// <summary>
    /// 不存在（或已过期）才写入，原子
    /// </summary>
    public const string TryAdd = "cache-entries.try-add";

    /// <summary>
    /// 删除并报告是否存在
    /// </summary>
    public const string Remove = "cache-entries.remove";

    /// <summary>
    /// 当前值等于期望值才删除，原子
    /// </summary>
    public const string TryRemove = "cache-entries.try-remove";

    /// <summary>
    /// 当前值等于期望值才重设到期时间，原子
    /// </summary>
    /// <remarks>
    /// 分布式锁的续约用它（ADR-0215）
    /// </remarks>
    public const string TryRefresh = "cache-entries.try-refresh";

    /// <summary>
    /// 批量读取：逐键同 <see cref="Get"/>，一次往返
    /// </summary>
    public const string GetMany = "cache-entries.get-many";

    /// <summary>
    /// 批量写入：逐项同 <see cref="Set"/>，一次往返，同一键后者覆盖
    /// </summary>
    public const string SetMany = "cache-entries.set-many";

    /// <summary>
    /// 批量删除：逐键同 <see cref="Remove"/>，一次往返
    /// </summary>
    public const string RemoveMany = "cache-entries.remove-many";

    /// <summary>
    /// 操作集的全部操作，按规范顺序
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [Get, Set, TryAdd, Remove, TryRemove, TryRefresh, GetMany, SetMany, RemoveMany];

    /// <summary>
    /// <c>cache-entries.get</c> 与 <c>cache-entries.remove</c> 的请求
    /// </summary>
    /// <param name="Key">缓存键的文本</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record KeyRequest(string Key);

    /// <summary>
    /// <c>cache-entries.get</c> 的响应：值的 base64，不存在为 <see langword="null"/>
    /// </summary>
    /// <param name="Value">值的 base64；不存在为 <see langword="null"/></param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record GetResponse(string? Value);

    /// <summary>
    /// <c>cache-entries.set</c> 与 <c>cache-entries.try-add</c> 的请求
    /// </summary>
    /// <remarks>
    /// 也是 <c>cache-entries.set-many</c> 的一项
    /// </remarks>
    /// <param name="Key">缓存键的文本</param>
    /// <param name="Value">值的 base64</param>
    /// <param name="TtlMs">绝对存活时间，单位毫秒；没有设置为 <see langword="null"/></param>
    /// <param name="SlidingMs">滑动窗口，单位毫秒；没有设置为 <see langword="null"/></param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record SetRequest(string Key, string Value, long? TtlMs, long? SlidingMs);

    /// <summary>
    /// 没有字段的响应
    /// </summary>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record EmptyResponse;

    /// <summary>
    /// <c>cache-entries.try-add</c> 的响应
    /// </summary>
    /// <param name="Added">由这次请求写入为真；键已存在为假</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record AddedResponse(bool Added);

    /// <summary>
    /// <c>cache-entries.remove</c> 与 <c>cache-entries.try-remove</c> 的响应
    /// </summary>
    /// <param name="Removed">删除了条目为真</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record RemovedResponse(bool Removed);

    /// <summary>
    /// <c>cache-entries.try-remove</c> 的请求
    /// </summary>
    /// <param name="Key">缓存键的文本</param>
    /// <param name="Expected">期望的当前值的 base64，相同才删除</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record TryRemoveRequest(string Key, string Expected);

    /// <summary>
    /// <c>cache-entries.try-refresh</c> 的请求
    /// </summary>
    /// <param name="Key">缓存键的文本</param>
    /// <param name="Expected">期望的当前值的 base64，相同才重设到期</param>
    /// <param name="TtlMs">从现在起重新计算的存活时间，单位毫秒</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record TryRefreshRequest(string Key, string Expected, long TtlMs);

    /// <summary>
    /// <c>cache-entries.try-refresh</c> 的响应
    /// </summary>
    /// <param name="Refreshed">值相同并已重设到期为真</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record RefreshedResponse(bool Refreshed);

    /// <summary>
    /// <c>cache-entries.get-many</c> 与 <c>cache-entries.remove-many</c> 的请求
    /// </summary>
    /// <param name="Keys">缓存键的文本</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record KeysRequest(IReadOnlyList<string> Keys);

    /// <summary>
    /// <c>cache-entries.get-many</c> 的响应：与请求的键等长，每项是值的 base64 或 <see langword="null"/>
    /// </summary>
    /// <param name="Values">与请求的键一一对应的值；不存在的为 <see langword="null"/></param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record GetManyResponse(IReadOnlyList<string?> Values);

    /// <summary>
    /// <c>cache-entries.set-many</c> 的请求
    /// </summary>
    /// <param name="Entries">要写入的条目</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record SetManyRequest(IReadOnlyList<SetRequest> Entries);

    /// <summary>
    /// <c>cache-entries.remove-many</c> 的响应：与请求的键等长的布尔数组
    /// </summary>
    /// <param name="Removed">与请求的键一一对应；删除了条目的位置为真</param>
    [ApiLevel(Stability.Experimental, "5.0")]
    public sealed record RemovedManyResponse(IReadOnlyList<bool> Removed);
}
