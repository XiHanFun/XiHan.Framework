// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;
using XiHan.Framework.ObjectStorage.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.AspNetCore.Blobs;

/// <summary>
/// 宿主代收发的预签名地址
/// </summary>
/// <remarks>
/// 给没有原生签名的存储（文件系统）签出指向 <c>MapXiHanBlobs()</c> 端点的地址，端点验签后经 <c>IBlobStore</c> / <c>IBlobMultipartStore</c> 收发内容。地址为 <c>&lt;BaseUrl&gt;/&lt;container&gt;/&lt;key&gt;?x-method=…&amp;x-expires=…[&amp;x-store=…][&amp;x-content-type=…][&amp;x-filename=…][&amp;x-upload=…&amp;x-part=…]&amp;x-signature=…</c>，签名是对方法、命名实例、容器、键、过期时刻（Unix 秒）与各限定项的 HMAC-SHA256（Base64Url）；无状态，同一密钥的多个实例互认，密钥轮换即令旧地址失效。规范串严格编码成 UTF-8，编不成（有孤立的代理项，只有绕过文法核对的值才会这样）按编程错误抛出 <see cref="ArgumentException"/>，不换成 U+FFFD 再签（ADR-0316）。容器里的这个签名器对缺省的 <c>IBlobStore</c> 签名；<see cref="ForStore"/> 取得对命名实例（<see cref="BlobStores"/>）签名的签名器，端点按地址里的 <c>x-store</c> 取实例
/// </remarks>
/// <param name="options">选项</param>
/// <param name="clock">时钟；过期时刻按它计算与判定</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class HostedBlobUrlSigner(HostedBlobUrlOptions options, TimeProvider clock) : IBlobUrlSigner
{
    /// <summary>
    /// 方法参数
    /// </summary>
    internal const string MethodParameter = "x-method";

    /// <summary>
    /// 过期时刻参数（Unix 秒）
    /// </summary>
    internal const string ExpiresParameter = "x-expires";

    /// <summary>
    /// 上传限定的内容类型参数
    /// </summary>
    internal const string ContentTypeParameter = "x-content-type";

    /// <summary>
    /// 下载保存的文件名参数
    /// </summary>
    internal const string FileNameParameter = "x-filename";

    /// <summary>
    /// 分片上传标识参数
    /// </summary>
    internal const string UploadParameter = "x-upload";

    /// <summary>
    /// 分片编号参数
    /// </summary>
    internal const string PartParameter = "x-part";

    /// <summary>
    /// 签名参数
    /// </summary>
    internal const string SignatureParameter = "x-signature";

    /// <summary>
    /// 命名实例参数
    /// </summary>
    internal const string StoreParameter = "x-store";

    /// <summary>
    /// 严格的 UTF-8 编码：编不成即抛出，不换成 U+FFFD
    /// </summary>
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 选项
    /// </summary>
    private readonly HostedBlobUrlOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>
    /// 绑定的命名实例
    /// </summary>
    /// <remarks>
    /// 缺省实例为 <see langword="null"/>
    /// </remarks>
    private readonly string? _store;

    /// <summary>
    /// 创建绑定命名实例的签名器
    /// </summary>
    /// <param name="options">选项</param>
    /// <param name="clock">时钟</param>
    /// <param name="store">命名实例的名字</param>
    private HostedBlobUrlSigner(HostedBlobUrlOptions options, TimeProvider clock, string store)
        : this(options, clock)
    {
        _store = store;
    }

    /// <summary>
    /// 选项
    /// </summary>
    public HostedBlobUrlOptions Options => _options;

    /// <summary>
    /// 绑定的命名实例
    /// </summary>
    /// <remarks>
    /// 对缺省实例签名时为 <see langword="null"/>
    /// </remarks>
    public string? Store => _store;

    /// <summary>
    /// 对命名实例签名的签名器（同一密钥、同一端点）
    /// </summary>
    /// <remarks>
    /// 签出的地址带 <c>x-store</c>，端点经 <see cref="BlobStores.GetAsync"/> 取实例收发。实例名不合法时抛出 <see cref="ArgumentException"/>；实例是否存在在端点收到请求时判定
    /// </remarks>
    /// <param name="name">命名实例的名字</param>
    /// <returns>绑定到该实例的签名器</returns>
    public HostedBlobUrlSigner ForStore(string name)
        => BlobStoreDefinition.IsValidName(name)
            ? new HostedBlobUrlSigner(_options, _clock, name)
            : throw new ArgumentException($"Blob store name '{name}' is invalid.", nameof(name));

    /// <inheritdoc />
    public ValueTask<Result<BlobSignedUrl>> SignAsync(ContainerName container, BlobKey key, BlobUrlRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 分片上传的句柄与要签名的对象不是同一个，是调用方用错
        if (request.Upload is { } upload && (upload.Container != container || upload.Key != key))
        {
            throw new ArgumentException("The multipart upload belongs to another blob.", nameof(request));
        }

        // 过期时刻按秒截断后再签，地址里的值与签名、返回的时刻三者一致
        var expires = (_clock.GetUtcNow() + request.ExpiresIn).ToUnixTimeSeconds();
        var method = MethodName(request.Method);
        var part = request.PartNumber?.ToString(CultureInfo.InvariantCulture);
        // 查询串先放方法与过期时刻，其余限定项给了才写
        var query = new List<(string Name, string Value)> { (MethodParameter, method), (ExpiresParameter, expires.ToString(CultureInfo.InvariantCulture)) };
        if (_store is { } store)
        {
            query.Add((StoreParameter, store));
        }

        // 限定内容类型：上传时请求头必须与它一致
        if (request.ContentType is { } contentType)
        {
            query.Add((ContentTypeParameter, contentType));
        }

        // 限定下载保存的文件名
        if (request.DownloadFileName is { } fileName)
        {
            query.Add((FileNameParameter, fileName));
        }

        // 限定分片：上传标识与分片编号一起写
        if (request.Upload is { } multipart)
        {
            query.Add((UploadParameter, multipart.UploadId));
            query.Add((PartParameter, part!));
        }

        // 签名放在最后，覆盖前面的全部限定项
        query.Add((SignatureParameter, Sign(method, _store, container.Value, key.Value, expires, request.ContentType, request.DownloadFileName, request.Upload?.UploadId, part)));
        // 键按斜杠分段转义，地址里仍保留路径的层次
        var path = string.Join('/', key.Value.Split('/').Select(Uri.EscapeDataString));
        var url = $"{_options.BaseUrl}/{container.Value}/{path}?{string.Join('&', query.Select(static q => q.Name + "=" + Uri.EscapeDataString(q.Value)))}";
        // 限定了内容类型时把上传必须带的头一并告诉调用方
        var headers = request.ContentType is { } required
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = required }
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return ValueTask.FromResult(Result.Success(new BlobSignedUrl
        {
            Url = new Uri(url, UriKind.RelativeOrAbsolute),
            Method = request.Method,
            ExpiresAt = DateTimeOffset.FromUnixTimeSeconds(expires),
            Headers = headers,
        }));
    }

    /// <summary>
    /// 验签
    /// </summary>
    /// <remarks>
    /// 方法相符、参数齐全、签名一致（定时比较），再看是否过期；签名不符先于过期判定，篡改过期时刻即签名不符
    /// </remarks>
    /// <param name="method">当前请求对应的方法</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="query">当前请求的查询串</param>
    /// <returns>签名里带的限定项；签名不符或已过期时为拒绝</returns>
    internal Result<VerifiedBlobUrl> Verify(BlobUrlMethod method, ContainerName container, BlobKey key, IQueryCollection query)
    {
        var expected = MethodName(method);
        // 同名参数出现多次视为没给，不猜该用哪一个
        string? Single(string name) => query.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
        var expiresText = Single(ExpiresParameter);
        var signature = Single(SignatureParameter);
        // 方法对不上、没有签名，或过期时刻读不出
        if (!string.Equals(Single(MethodParameter), expected, StringComparison.Ordinal)
            || signature is null
            || !long.TryParse(expiresText, NumberStyles.None, CultureInfo.InvariantCulture, out var expires))
        {
            return Error.Denied(ObjectStorageErrors.SignatureInvalid, ObjectStorageMessages.SignedUrlInvalid);
        }

        var store = Single(StoreParameter);
        var contentType = Single(ContentTypeParameter);
        var fileName = Single(FileNameParameter);
        var upload = Single(UploadParameter);
        var partText = Single(PartParameter);
        int? part = null;
        // 上传标识与分片编号只给了一个
        if ((upload is null) != (partText is null))
        {
            return Error.Denied(ObjectStorageErrors.SignatureInvalid, ObjectStorageMessages.SignedUrlInvalid);
        }

        if (partText is not null)
        {
            // 分片编号不是整数
            if (!int.TryParse(partText, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return Error.Denied(ObjectStorageErrors.SignatureInvalid, ObjectStorageMessages.SignedUrlInvalid);
            }

            part = number;
        }

        // 用收到的参数按签名时的规则重算一遍，任何一项被改过结果都不同
        var computed = Encoding.ASCII.GetBytes(Sign(expected, store, container.Value, key.Value, expires, contentType, fileName, upload, partText));
        // 用定时比较，不让比较耗时泄露签名对了多少
        if (!CryptographicOperations.FixedTimeEquals(computed, Encoding.ASCII.GetBytes(signature)))
        {
            return Error.Denied(ObjectStorageErrors.SignatureInvalid, ObjectStorageMessages.SignedUrlInvalid);
        }

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expires);
        // 签名可信之后才看过期时刻
        if (_clock.GetUtcNow() > expiresAt)
        {
            return Error.Denied(ObjectStorageErrors.SignatureInvalid, ObjectStorageMessages.SignedUrlExpired, MessageArguments.Of(("expiresAt", expiresAt)));
        }

        return Result.Success(new VerifiedBlobUrl(store, contentType, fileName, upload, part));
    }

    /// <summary>
    /// HMAC-SHA256（Base64Url，无填充）
    /// </summary>
    /// <remarks>
    /// 规范串按行连接版本、方法、命名实例、容器、键、过期时刻与各限定项（缺省为空行），严格编码成 UTF-8 再计算（RFC-0012「范围读取、分片上传与预签名」，ADR-0316）
    /// </remarks>
    /// <param name="method">方法名，大写</param>
    /// <param name="store">命名实例的名字；缺省实例为 <see langword="null"/></param>
    /// <param name="container">容器名</param>
    /// <param name="key">对象键</param>
    /// <param name="expires">过期时刻，Unix 秒</param>
    /// <param name="contentType">限定的内容类型；没有限定时为 <see langword="null"/></param>
    /// <param name="fileName">限定的下载文件名；没有限定时为 <see langword="null"/></param>
    /// <param name="upload">分片上传标识；不是分片时为 <see langword="null"/></param>
    /// <param name="part">分片编号的文本；不是分片时为 <see langword="null"/></param>
    /// <returns>签名文本</returns>
    /// <exception cref="ArgumentException">规范串里有孤立的代理项，编不成 UTF-8</exception>
    private string Sign(string method, string? store, string container, string key, long expires, string? contentType, string? fileName, string? upload, string? part)
    {
        // 各项以换行分隔，缺省的项留空行，位置固定不会互相顶替
        var canonical = string.Join('\n', "xihan-blob-v1", method, store ?? string.Empty, container, key, expires.ToString(CultureInfo.InvariantCulture), contentType ?? string.Empty, fileName ?? string.Empty, upload ?? string.Empty, part ?? string.Empty);
        byte[] bytes;
        try
        {
            bytes = _strictUtf8.GetBytes(canonical);
        }
        catch (EncoderFallbackException exception)
        {
            // 第二道防线：签进去的各项要么是合文法的标识（键、文件名、上传标识都拒收孤立的代理项），要么是宿主从 UTF-8 字节解码出的路径与查询串，
            // 编码不成说明有值绕过了文法的核对，是编程错误。宽松编码会把孤立的代理项换成 U+FFFD 再签，签出的地址就打开了另一个对象
            throw new ArgumentException("The signed URL cannot be computed: a signed value has a lone surrogate and cannot be encoded as UTF-8.", exception);
        }

        var mac = HMACSHA256.HashData(_options.Secret.Span, bytes);
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>
    /// 方法名
    /// </summary>
    /// <param name="method">预签名的方法</param>
    /// <returns>大写的 HTTP 方法名</returns>
    private static string MethodName(BlobUrlMethod method) => method == BlobUrlMethod.Get ? "GET" : "PUT";
}
