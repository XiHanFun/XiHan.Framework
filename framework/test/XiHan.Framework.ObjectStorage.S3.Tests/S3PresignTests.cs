// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;

namespace XiHan.Framework.ObjectStorage.S3.Tests;

/// <summary>
/// S3 原生预签名
/// </summary>
/// <remarks>
/// 签出的地址不带凭据直连真实的 S3 兼容服务——下载（带保存文件名、可带 <c>Range</c>）、限定内容类型的上传、分片上传的每一片；未设置 <c>XIHAN_TEST_S3</c> 时跳过。签出的结果本身（地址、方法、失效时刻、必带的头）是本地计算的，不连服务也核对
/// </remarks>
public sealed class S3PresignTests
{
    /// <summary>
    /// 用例的桶
    /// </summary>
    private const string Bucket = "presign";

    /// <summary>
    /// 直连存储的客户端：不带任何凭据
    /// </summary>
    private static readonly HttpClient _http = new();

    [Fact]
    public async Task Signing_IsLocal_AndTheResultCarriesUrlMethodExpiryAndRequiredHeaders()
    {
        // 签名是本地计算，不连服务：指向不存在的端点、用假密钥，核对签出的地址、方法、失效时刻与必带的头
        var options = new S3ObjectStorageOptions { ServiceUrl = "http://s3.invalid:9000", AccessKey = "offline-access", SecretKey = "offline-secret", ForcePathStyle = true };
        using var client = S3ObjectStorageFeature.CreateClient(options);
        var store = new S3BlobStore(client, options, TimeProvider.System, NullLoggerFactory.Instance);
        var before = DateTimeOffset.UtcNow;

        var download = (await store.SignAsync(new ContainerName("docs"), new BlobKey("a/report.txt"), BlobUrlRequest.ForDownload(), CancellationToken.None)).ValueOrThrow();
        var upload = (await store.SignAsync(new ContainerName("docs"), new BlobKey("a/upload.md"), BlobUrlRequest.ForUpload(TimeSpan.FromMinutes(5), "text/markdown"), CancellationToken.None)).ValueOrThrow();
        var after = DateTimeOffset.UtcNow;

        Assert.Equal(("http", "s3.invalid", "/docs/a/report.txt"), (download.Url.Scheme, download.Url.Host, download.Url.AbsolutePath));
        Assert.Contains("X-Amz-Signature=", download.Url.Query, StringComparison.Ordinal);
        Assert.Equal(BlobUrlMethod.Get, download.Method);
        Assert.InRange(download.ExpiresAt, before + BlobUrlRequest.DefaultExpiresIn, after + BlobUrlRequest.DefaultExpiresIn);
        Assert.Empty(download.Headers);

        Assert.Equal("/docs/a/upload.md", upload.Url.AbsolutePath);
        Assert.Equal(BlobUrlMethod.Put, upload.Method);
        Assert.InRange(upload.ExpiresAt, before + TimeSpan.FromMinutes(5), after + TimeSpan.FromMinutes(5));
        Assert.Equal(new KeyValuePair<string, string>("Content-Type", "text/markdown"), Assert.Single(upload.Headers));
    }

    [Fact]
    public async Task SignedUrls_DownloadAndUpload_WithoutCredentials()
    {
        var store = S3TestServer.CreateStore(Bucket);
        var key = Guid.NewGuid().ToString("N")[..8] + "/report.txt";
        Assert.True((await store.PutAsync(new ContainerName(Bucket), new BlobKey(key), Encoding.UTF8.GetBytes("0123456789"), new BlobPutOptions { ContentType = "text/plain" }, CancellationToken.None)).IsSuccess);

        // 下载：整读带保存文件名，范围请求 206
        var download = (await store.SignAsync(new ContainerName(Bucket), new BlobKey(key), BlobUrlRequest.ForDownload(expiresIn: null, downloadFileName: "报告.txt"), CancellationToken.None)).ValueOrThrow();
        Assert.True(download.Url.IsAbsoluteUri);
        using (var whole = await _http.GetAsync(download.Url))
        {
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal("0123456789", await whole.Content.ReadAsStringAsync());
            Assert.Contains("filename*=UTF-8''%E6%8A%A5%E5%91%8A.txt", whole.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, download.Url) { Headers = { Range = new RangeHeaderValue(2, 4) } })
        using (var ranged = await _http.SendAsync(request))
        {
            Assert.Equal((HttpStatusCode.PartialContent, "234"), (ranged.StatusCode, await ranged.Content.ReadAsStringAsync()));
        }

        // 上传：限定内容类型，请求带上签出的头即成功，存进去的内容类型就是它
        var target = Guid.NewGuid().ToString("N")[..8] + "/upload.md";
        var upload = (await store.SignAsync(new ContainerName(Bucket), new BlobKey(target), BlobUrlRequest.ForUpload(expiresIn: null, contentType: "text/markdown"), CancellationToken.None)).ValueOrThrow();
        using (var put = await _http.PutAsync(upload.Url, new ByteArrayContent(Encoding.UTF8.GetBytes("# hi")) { Headers = { ContentType = new MediaTypeHeaderValue(upload.Headers["Content-Type"]) } }))
        {
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        }

        Assert.Equal("text/markdown", (await store.HeadAsync(new ContainerName(Bucket), new BlobKey(target), CancellationToken.None)).ValueOrThrow().ContentType);
    }

    [Fact]
    public async Task SignedPartUrls_UploadPartsDirectly_ThenTheServerCompletes()
    {
        var store = S3TestServer.CreateStore(Bucket);
        var key = Guid.NewGuid().ToString("N")[..8] + "/video.bin";
        var upload = (await store.StartAsync(new ContainerName(Bucket), new BlobKey(key), new BlobPutOptions { ContentType = "video/mp4" }, CancellationToken.None)).ValueOrThrow();
        var first = new byte[BlobMultipart.MinPartBytes];
        Random.Shared.NextBytes(first);

        var parts = new List<BlobPart>();
        foreach (var (number, body) in new[] { (1, first), (2, Encoding.UTF8.GetBytes("end")) })
        {
            var url = (await store.SignAsync(new ContainerName(Bucket), new BlobKey(key), BlobUrlRequest.ForPart(upload, number), CancellationToken.None)).ValueOrThrow();
            using var put = await _http.PutAsync(url.Url, new ByteArrayContent(body));
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            parts.Add(new BlobPart(number, put.Headers.ETag!.Tag.Trim('"')));
        }

        var completed = (await store.CompleteAsync(upload, parts, CancellationToken.None)).ValueOrThrow();
        Assert.Equal((first.Length + 3L, "video/mp4"), (completed.Length, completed.ContentType));
        byte[] expected = [.. first, .. Encoding.UTF8.GetBytes("end")];
        Assert.Equal(expected, (await store.ReadAllBytesAsync(new ContainerName(Bucket), new BlobKey(key), CancellationToken.None)).ValueOrThrow());
    }
}
