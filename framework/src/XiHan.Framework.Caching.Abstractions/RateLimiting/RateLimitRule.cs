// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Buffers.Text;
using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 一条限流规则
/// </summary>
/// <remarks>
/// 规则把它作用的调用按 <see cref="PartitionBy"/> 分到分区，每个分区一份 <see cref="Limit"/>（RFC-0006「限流」）。只作用于带操作描述、来源协议在 <see cref="Protocols"/> 里的调用；某个维度在这次调用里没有值（匿名、没有租户、没有对端地址）时不作用。配置里的规则由限流中间件判定，应用也可以自己建规则，经 <see cref="PartitionFor"/> 求分区、在 <see cref="IRateLimitStore"/> 上取许可
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record RateLimitRule
{
    /// <summary>
    /// 规则名的最大长度
    /// </summary>
    public const int MaxNameLength = 64;

    /// <summary>
    /// 分区键的前缀
    /// </summary>
    private const string PartitionPrefix = "ratelimit:";

    /// <summary>
    /// 全部维度
    /// </summary>
    private const RateLimitDimensions AllDimensions = RateLimitDimensions.Operation | RateLimitDimensions.Address | RateLimitDimensions.Tenant | RateLimitDimensions.Principal;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="name">规则名：小写字母开头，由小写字母、数字与单个连字符组成，最多 <see cref="MaxNameLength"/> 个字符</param>
    /// <param name="limit">每个分区的额度</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> 不合文法</exception>
    public RateLimitRule(string name, RateLimit limit)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException($"Rate limit rule name '{name}' is invalid: it must start with a lowercase letter, contain only lowercase letters, digits and single hyphens, and be at most {MaxNameLength} characters long.", nameof(name));
        }

        Name = name;
        Limit = limit ?? throw new ArgumentNullException(nameof(limit));
    }

    /// <summary>
    /// 缺省的协议：从网络进来的调用
    /// </summary>
    public static IReadOnlySet<string> DefaultProtocols { get; } = new[] { InvocationProtocols.Http, InvocationProtocols.Grpc, InvocationProtocols.Mcp }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// 规则名
    /// </summary>
    /// <remarks>
    /// 写进分区键，同一位置的规则按它的序数次序判定
    /// </remarks>
    public string Name { get; }

    /// <summary>
    /// 每个分区的额度
    /// </summary>
    public RateLimit Limit { get; }

    /// <summary>
    /// 分区维度
    /// </summary>
    /// <remarks>
    /// 默认 <see cref="RateLimitDimensions.None"/>：规则下的调用共用一个分区
    /// </remarks>
    public RateLimitDimensions PartitionBy
    {
        get => field;
        init => field = (value & ~AllDimensions) == 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The partition dimensions contain an undefined value.");
    }

    /// <summary>
    /// 只作用于这些操作 ID
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 作用于全部操作；给出时不能为空，每个都要合操作 ID 的文法
    /// </remarks>
    public IReadOnlySet<string>? Operations
    {
        get => field;
        init => field = value is null || (value.Count > 0 && value.All(OperationId.IsValid))
            ? value
            : throw new ArgumentException("The operations of a rate limit rule must be non-empty and contain valid operation IDs.", nameof(value));
    }

    /// <summary>
    /// 只作用于从这些协议进来的调用
    /// </summary>
    /// <remarks>
    /// 默认 <see cref="DefaultProtocols"/>；不能为空，每个都要像规则名一样由小写字母、数字与连字符组成
    /// </remarks>
    public IReadOnlySet<string> Protocols
    {
        get => field;
        init => field = value is { Count: > 0 } && value.All(IsValidName)
            ? value
            : throw new ArgumentException("The protocols of a rate limit rule must be non-empty and contain lowercase protocol names.", nameof(value));
    } = DefaultProtocols;

    /// <summary>
    /// 是否用到租户或主体
    /// </summary>
    /// <remarks>
    /// 用到的规则要等 Tenant 阶段之后才能判定
    /// </remarks>
    public bool UsesIdentity => (PartitionBy & (RateLimitDimensions.Tenant | RateLimitDimensions.Principal)) != 0;

    /// <summary>
    /// 规则名是否合文法
    /// </summary>
    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || name[0] is < 'a' or > 'z' || name[^1] == '-')
        {
            return false;
        }

        for (var index = 1; index < name.Length; index++)
        {
            var current = name[index];
            var valid = current is (>= 'a' and <= 'z') or (>= '0' and <= '9') || (current == '-' && name[index - 1] != '-');
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 这次调用落在本规则的哪个分区
    /// </summary>
    /// <remarks>
    /// 规则不作用于这次调用时无值：没有操作描述、操作不在 <see cref="Operations"/> 里、没有来源或协议不在 <see cref="Protocols"/> 里，或某个分区维度没有值
    /// </remarks>
    public Maybe<CacheKey> PartitionFor(InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.FindOperation().TryGetValue(out var descriptor) || (Operations is not null && !Operations.Contains(descriptor.Id)))
        {
            return default;
        }

        if (!context.FindOrigin().TryGetValue(out var origin) || !Protocols.Contains(origin.Protocol))
        {
            return default;
        }

        string? address = null;
        if ((PartitionBy & RateLimitDimensions.Address) != 0)
        {
            if (string.IsNullOrEmpty(origin.RemoteAddress))
            {
                return default;
            }

            address = NormalizeAddress(origin.RemoteAddress);
        }

        var security = context.GetSecurity();
        string? tenant = null;
        if ((PartitionBy & RateLimitDimensions.Tenant) != 0)
        {
            if (security.Tenant is null)
            {
                return default;
            }

            tenant = security.Tenant.Id;
        }

        string? scheme = null;
        string? principal = null;
        if ((PartitionBy & RateLimitDimensions.Principal) != 0)
        {
            if (security.Principal.Id is not { } id || security.Principal.AuthenticationScheme is not { } authenticationScheme)
            {
                return default;
            }

            scheme = authenticationScheme;
            principal = id;
        }

        var operation = (PartitionBy & RateLimitDimensions.Operation) != 0 ? descriptor.Id : null;
        return Maybe.Some(PartitionKey(Name, Canonical(operation, address, tenant, scheme, principal)));
    }

    /// <summary>
    /// 来源地址写进规范串的值
    /// </summary>
    /// <remarks>
    /// IPv4 与映射到 IPv6 的 IPv4 取整个地址；IPv6 取前 64 位写成 RFC 5952 文本加 <c>/64</c>（一个客户端通常拿到整个 /64，按单个地址分区挡不住它）；解析不了的照原文
    /// </remarks>
    internal static string NormalizeAddress(string address)
    {
        if (!IPAddress.TryParse(address, out var parsed))
        {
            return address;
        }

        if (parsed.IsIPv4MappedToIPv6)
        {
            parsed = parsed.MapToIPv4();
        }

        if (parsed.AddressFamily == AddressFamily.InterNetwork)
        {
            return parsed.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        _ = parsed.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }

    /// <summary>
    /// 规范串
    /// </summary>
    /// <remarks>
    /// 按 operation、address、tenant、principal 的固定次序，对给出的维度写维度名、每个字段 <c>:&lt;UTF-8 字节数&gt;.&lt;值&gt;</c>、<c>;</c>；principal 有认证方案与 ID 两个字段。字段带长度，含冒号或分号的值也不会与别的组合混淆
    /// </remarks>
    internal static string Canonical(string? operation, string? address, string? tenant, string? scheme, string? principal)
    {
        var builder = new StringBuilder();
        Append(builder, "operation", operation);
        Append(builder, "address", address);
        Append(builder, "tenant", tenant);
        if (scheme is not null && principal is not null)
        {
            builder.Append("principal");
            Field(builder, scheme);
            Field(builder, principal);
            builder.Append(';');
        }

        return builder.ToString();
    }

    /// <summary>
    /// 分区键：<c>ratelimit:&lt;规则名&gt;:&lt;规范串的 SHA-256，不带填充的 base64url&gt;</c>
    /// </summary>
    /// <remarks>
    /// 散列让键定长：主体 ID 再长、含空白也不会越过缓存键的文法与长度
    /// </remarks>
    internal static CacheKey PartitionKey(string rule, string canonical)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(canonical), digest);
        return new CacheKey(PartitionPrefix + rule + ":" + Base64Url.EncodeToString(digest));
    }

    /// <summary>
    /// 写一个单字段的维度
    /// </summary>
    private static void Append(StringBuilder builder, string dimension, string? value)
    {
        if (value is null)
        {
            return;
        }

        builder.Append(dimension);
        Field(builder, value);
        builder.Append(';');
    }

    /// <summary>
    /// 写一个字段：<c>:&lt;UTF-8 字节数&gt;.&lt;值&gt;</c>
    /// </summary>
    private static void Field(StringBuilder builder, string value)
        => builder.Append(':').Append(Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture)).Append('.').Append(value);
}
