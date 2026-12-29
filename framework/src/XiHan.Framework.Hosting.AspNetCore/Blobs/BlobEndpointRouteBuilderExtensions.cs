// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;
using XiHan.Framework.ObjectStorage.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.AspNetCore.Blobs;

/// <summary>
/// 宿主代收发预签名地址的端点
/// </summary>
/// <remarks>
/// <c>GET &lt;BasePath&gt;/{container}/{**key}</c> 下载（单个 <c>Range</c> 区间回 206 与 <c>Content-Range</c>，不可满足回 416），<c>PUT</c> 同一路径上传整个对象或分片上传的一片（回 200 与 <c>ETag</c>）。地址由 <see cref="HostedBlobUrlSigner"/> 签出，验签失败或过期回 403（<see cref="ObjectStorageErrors.SignatureInvalid"/>）。端点经内核管道（Observe 照常记录），不要求凭据：签名即授权。上传解除请求体大小上限，单对象上限由存储自己把关。地址带 <c>x-store</c> 时经 <see cref="BlobStores"/> 取命名实例，否则用缺省的 <see cref="IBlobStore"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class BlobEndpointRouteBuilderExtensions
{
    /// <summary>
    /// 写出内容时的内容安全策略
    /// </summary>
    /// <remarks>
    /// 端点常与应用同源，内容是用户上传的：放进沙箱，页面脚本拿不到应用的源。后面几项让浏览器能显示图片、媒体和它给这些内容生成的页面（ADR-0125）
    /// </remarks>
    private const string SandboxPolicy = "sandbox; default-src 'none'; img-src 'self' data:; media-src 'self'; style-src 'unsafe-inline'";

    /// <summary>
    /// HTTP 字段值首尾可能出现的空白
    /// </summary>
    /// <remarks>
    /// RFC 9110 的 OWS：只有空格与制表符（§5.6.3），别的空白不算
    /// </remarks>
    private static readonly char[] _fieldWhitespace = [' ', '\t'];

    /// <summary>
    /// 映射端点
    /// </summary>
    /// <remarks>
    /// 路由前缀取 <see cref="HostedBlobUrlOptions.BasePath"/>。要求已装配 <see cref="HostedBlobUrlFeature"/> 且 <c>UseXiHan()</c> 在路由之后。返回的约定构建器作用于上传与下载两个端点，不影响别的端点。
    /// 本节点没有 <see cref="NodeRoles.Http"/> 角色时不映射，返回不含端点的路由组（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <returns>作用于上传与下载两个端点的约定构建器</returns>
    public static IEndpointConventionBuilder MapXiHanBlobs(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var signer = endpoints.ServiceProvider.GetService<HostedBlobUrlSigner>()
            ?? throw new FrameworkException(KernelErrors.InvalidAppState, "MapXiHanBlobs() requires the hosted signed URL feature; add UseFeature<HostedBlobUrlFeature>() to the application.");
        // 装配错误在每个节点上都报出，之后才看角色：没有 http 角色的节点返回空的路由组，加在上面的约定照常可写
        if (!endpoints.ServiceProvider.GetRequiredService<NodeRoles>().Has(NodeRoles.Http))
        {
            return endpoints.MapGroup(string.Empty);
        }

        var pattern = signer.Options.BasePath + "/{container}/{**key}";
        // 两个端点映射进一个空前缀的路由组并返回它，与别的 MapXiHan* 一样能在返回值上加约定（ADR-0144）
        var group = endpoints.MapGroup(string.Empty);
        // RequestDelegate 重载不经参数绑定的动态代码生成，AOT 安全；路由值自己取
        group.MapGet(pattern, http => DownloadAsync(http, signer, RouteValue(http, "container"), RouteValue(http, "key"))).WithName("xihan.objectstorage.blob.download");
        group.MapPut(pattern, http => UploadAsync(http, signer, RouteValue(http, "container"), RouteValue(http, "key"))).WithName("xihan.objectstorage.blob.upload");
        return group;
    }

    /// <summary>
    /// 给写出的内容设内容安全策略
    /// </summary>
    /// <remarks>
    /// 应用在管道前面设了自己的策略时不覆盖。PDF 不进沙箱：浏览器内置的阅读器在沙箱里打不开，它本身跑不了页面脚本，有 nosniff 时标成 PDF 的 HTML 也不会按 HTML 解析
    /// </remarks>
    /// <param name="response">当前响应</param>
    /// <param name="contentType">写出内容的类型；为 <see langword="null"/> 或不合文法时按非 PDF 处理</param>
    private static void ApplyContentPolicy(HttpResponse response, string? contentType)
    {
        var isPdf = MediaTypeHeaderValue.TryParse(contentType, out var parsed) && parsed.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase);
        // 应用没有设自己的策略时加沙箱，上传的 HTML 打开后不能以本站身份执行脚本
        if (!isPdf && !response.Headers.ContainsKey(HeaderNames.ContentSecurityPolicy))
        {
            response.Headers.ContentSecurityPolicy = SandboxPolicy;
        }
    }

    /// <summary>
    /// 路由值的文本
    /// </summary>
    /// <remarks>
    /// 缺失为空串（随后按标识不合法处理）
    /// </remarks>
    /// <param name="http">当前请求</param>
    /// <param name="name">路由参数名</param>
    /// <returns>路由值；缺失时为空字符串</returns>
    private static string RouteValue(HttpContext http, string name) => http.Request.RouteValues[name] as string ?? string.Empty;

    /// <summary>
    /// 下载：验签，按 <c>Range</c> 头整读或范围读，写出内容与头
    /// </summary>
    /// <param name="http">当前请求</param>
    /// <param name="signer">预签名地址的签名器</param>
    /// <param name="container">路由里的容器名，还没有核对</param>
    /// <param name="key">路由里的对象键，还没有核对</param>
    private static async Task DownloadAsync(HttpContext http, HostedBlobUrlSigner signer, string container, string key)
    {
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var context = Context(http);
        // 容器名或键不合文法：这样的对象不可能存在，按未找到结束
        if (!ContainerName.IsValid(container) || !BlobKey.IsValid(key))
        {
            context.SetOutcome(Error.NotFound(ObjectStorageErrors.BlobNotFound, ObjectStorageMessages.BlobNotFound, MessageArguments.Of(("container", container), ("key", key))));
            return;
        }

        var containerName = new ContainerName(container);
        var blobKey = new BlobKey(key);
        var verified = signer.Verify(BlobUrlMethod.Get, containerName, blobKey, http.Request.Query);
        // 签名不符或已过期；失败写进调用上下文，由 UseXiHan() 写成 Problem Details
        if (!verified.TryGetValue(out var grant))
        {
            context.SetOutcome(verified.Error!);
            return;
        }

        var resolved = await StoreOf(http, grant, context.CancellationToken).ConfigureAwait(false);
        // 地址指定的命名实例不存在
        if (!resolved.TryGetValue(out var store))
        {
            context.SetOutcome(resolved.Error!);
            return;
        }

        var range = await RangeOf(http, store, containerName, blobKey, context.CancellationToken).ConfigureAwait(false);
        // 后缀区间要先取对象总长，取不到就以该错误结束
        if (!range.IsSuccess)
        {
            context.SetOutcome(range.Error!);
            return;
        }

        // 有合法的范围就按范围读，否则读整个对象
        var got = range.ValueOrThrow().TryGetValue(out var requested)
            ? await store.GetAsync(containerName, blobKey, requested, context.CancellationToken).ConfigureAwait(false)
            : await store.GetAsync(containerName, blobKey, context.CancellationToken).ConfigureAwait(false);
        // 对象不存在、范围越界或存储出错
        if (!got.TryGetValue(out var blob))
        {
            if (got.Error!.Code == ObjectStorageErrors.RangeNotSatisfiable)
            {
                // 416 自己写出并开始响应：错误仍记为调用结果（Observe 可见），但不再被改写成 Problem Details
                http.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                http.Response.Headers.ContentRange = $"bytes */{got.Error.Details?["length"]}";
                await http.Response.StartAsync(context.CancellationToken).ConfigureAwait(false);
            }

            context.SetOutcome(got.Error);
            return;
        }

        // 取到内容：先写响应头，再把内容流式拷给客户端
        await using (blob.ConfigureAwait(false))
        {
            var response = http.Response;
            var metadata = blob.Metadata;
            response.ContentType = metadata.ContentType;
            ApplyContentPolicy(response, metadata.ContentType);
            response.Headers.ETag = new EntityTagHeaderValue("\"" + metadata.ETag + "\"").ToString();
            response.Headers.LastModified = metadata.LastModified.ToString("R", CultureInfo.InvariantCulture);
            response.Headers.AcceptRanges = "bytes";
            response.Headers.CacheControl = "private, no-store";
            // 签名时限定了保存的文件名：让浏览器按附件下载
            if (grant.DownloadFileName is { } fileName)
            {
                response.Headers.ContentDisposition = BlobContentDisposition.Attachment(fileName);
            }

            // 按范围给出：206 与实际返回的区间，否则是整个对象的长度
            if (blob.Range is { } served)
            {
                response.StatusCode = StatusCodes.Status206PartialContent;
                response.Headers.ContentRange = $"bytes {served.Offset}-{served.Last}/{served.TotalLength}";
                response.ContentLength = served.Length;
            }
            else
            {
                response.ContentLength = metadata.Length;
            }

            await blob.Content.CopyToAsync(response.Body, context.CancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 上传
    /// </summary>
    /// <remarks>
    /// 验签（地址限定了内容类型时请求必须一致），整个对象经 <see cref="IBlobStore"/> 写入，分片经 <see cref="IBlobMultipartStore"/> 上传。读的请求头只有 <c>Content-Type</c>，先照 RFC 9110 §5.5 去掉首尾的空白再比较、核对与取用（ADR-0314）
    /// </remarks>
    /// <param name="http">当前请求</param>
    /// <param name="signer">预签名地址的签名器</param>
    /// <param name="container">路由里的容器名，还没有核对</param>
    /// <param name="key">路由里的对象键，还没有核对</param>
    private static async Task UploadAsync(HttpContext http, HostedBlobUrlSigner signer, string container, string key)
    {
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var context = Context(http);
        // 容器名或键不合文法：与下载一致，按未找到结束
        if (!ContainerName.IsValid(container) || !BlobKey.IsValid(key))
        {
            context.SetOutcome(Error.NotFound(ObjectStorageErrors.BlobNotFound, ObjectStorageMessages.BlobNotFound, MessageArguments.Of(("container", container), ("key", key))));
            return;
        }

        var containerName = new ContainerName(container);
        var blobKey = new BlobKey(key);
        var verified = signer.Verify(BlobUrlMethod.Put, containerName, blobKey, http.Request.Query);
        // 签名不符或已过期
        if (!verified.TryGetValue(out var grant))
        {
            context.SetOutcome(verified.Error!);
            return;
        }

        // 字段值不含首尾的空白，收的一方先去掉它（RFC 9110 §5.5）：Kestrel 交给应用之前已经去掉，别的宿主（进程内的测试服务器）原样转交，
        // 端点自己再去一次，各宿主结果一致；只去空格与制表符，去掉之后为空即当作没给（ADR-0314）
        var requestType = FieldValue(http.Request.ContentType);
        // 签名限定了内容类型，请求带的却不一样
        if (grant.ContentType is { } required && !string.Equals(required, requestType, StringComparison.OrdinalIgnoreCase))
        {
            context.SetOutcome(Error.Denied(ObjectStorageErrors.SignatureInvalid, ObjectStorageMessages.SignedUrlInvalid));
            return;
        }

        // 签名没限定内容类型时对象的内容类型取请求头，是客户端给的：不合文法以校验错误结束，不交给写入选项去抛异常（ADR-0214）
        if (grant.ContentType is null && requestType.Length > 0 && !BlobPutOptions.IsValidContentType(requestType))
        {
            context.SetOutcome(Error.Validation(ObjectStorageErrors.ContentTypeInvalid, ObjectStorageMessages.ContentTypeInvalid, MessageArguments.Of(("max", BlobPutOptions.MaxContentTypeLength))));
            return;
        }

        // 大文件直传：请求体上限交给存储（单对象上限、配额）而不是服务器的缺省值
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = null;
        }

        var resolved = await StoreOf(http, grant, context.CancellationToken).ConfigureAwait(false);
        // 地址指定的命名实例不存在
        if (!resolved.TryGetValue(out var store))
        {
            context.SetOutcome(resolved.Error!);
            return;
        }

        string etag;
        // 地址带上传标识：请求体是一个分片，否则是整个对象
        if (grant.UploadId is { } uploadId)
        {
            // 缺省实例的分片能力单独登记；命名实例看它自己有没有实现
            var multipart = grant.Store is null ? http.RequestServices.GetService<IBlobMultipartStore>() : store as IBlobMultipartStore;
            // 存储不支持分片上传
            if (multipart is null)
            {
                context.SetOutcome(Error.Unavailable(ObjectStorageErrors.StoreUnavailable, ObjectStorageMessages.StoreUnavailable, MessageArguments.Of(("reason", "the object storage does not support multipart uploads"))));
                return;
            }

            // 上传分片不看覆盖标志（只在完成时生效），签名里也不带它；这里写死不覆盖，不让句柄带着缺省的覆盖语义
            var part = await multipart.UploadPartAsync(new BlobMultipartUpload(containerName, blobKey, uploadId) { Overwrite = false }, grant.PartNumber!.Value, http.Request.Body, context.CancellationToken).ConfigureAwait(false);
            if (!part.TryGetValue(out var uploaded))
            {
                context.SetOutcome(part.Error!);
                return;
            }

            etag = uploaded.ETag;
        }
        else
        {
            // 内容类型依次取签名限定的、请求头给的、缺省的
            var options = new BlobPutOptions { ContentType = grant.ContentType ?? (requestType.Length == 0 ? BlobPutOptions.DefaultContentType : requestType) };
            var put = await store.PutAsync(containerName, blobKey, http.Request.Body, options, context.CancellationToken).ConfigureAwait(false);
            // 写入失败，如超过单对象上限或存储出错
            if (!put.TryGetValue(out var written))
            {
                context.SetOutcome(put.Error!);
                return;
            }

            etag = written.ETag;
        }

        // 两种写入都以 200 结束，并带上对象或分片的 ETag
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.Headers.ETag = new EntityTagHeaderValue("\"" + etag + "\"").ToString();
    }

    /// <summary>
    /// 请求头的字段值：去掉首尾的空格与制表符
    /// </summary>
    /// <remarks>
    /// 没有这个头为空串。别的空白（不换行空格、控制字符）不是 HTTP 的空白，留在值里交给核对（ADR-0314）
    /// </remarks>
    /// <param name="value">请求头的原始值；没有这个头时为 <see langword="null"/></param>
    /// <returns>去掉首尾空白的值</returns>
    private static string FieldValue(string? value) => value?.Trim(_fieldWhitespace) ?? string.Empty;

    /// <summary>
    /// 地址指向的存储
    /// </summary>
    /// <remarks>
    /// 带 <c>x-store</c> 的经 <see cref="BlobStores"/> 取命名实例（没装配注册表即不存在），否则取缺省实例
    /// </remarks>
    /// <param name="http">当前请求</param>
    /// <param name="grant">已验签的地址内容</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>对象存储；命名实例不存在时为失败</returns>
    private static async ValueTask<Result<IBlobStore>> StoreOf(HttpContext http, VerifiedBlobUrl grant, CancellationToken cancellationToken)
    {
        // 地址没有指定命名实例：用缺省实例
        if (grant.Store is not { } name)
        {
            return Result.Success(http.RequestServices.GetRequiredService<IBlobStore>());
        }

        return http.RequestServices.GetService<BlobStores>() is { } stores
            ? await stores.GetAsync(name, cancellationToken).ConfigureAwait(false)
            : Error.NotFound(ObjectStorageErrors.StoreNotFound, ObjectStorageMessages.StoreNotFound, MessageArguments.Of(("store", name)));
    }

    /// <summary>
    /// 请求的范围
    /// </summary>
    /// <remarks>
    /// 只认单个 <c>bytes</c> 区间（多区间与不合法的头按整读，RFC 9110 允许忽略）；后缀区间（<c>bytes=-n</c>）先 HEAD 取总长
    /// </remarks>
    /// <param name="http">当前请求</param>
    /// <param name="store">取对象总长用的存储</param>
    /// <param name="container">容器</param>
    /// <param name="key">对象键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>要读的范围；无值时读整个对象；取对象总长失败时为失败</returns>
    private static async ValueTask<Result<Maybe<BlobRange>>> RangeOf(HttpContext http, IBlobStore store, ContainerName container, BlobKey key, CancellationToken cancellationToken)
    {
        var header = http.Request.GetTypedHeaders().Range;
        // 没有范围头，或不是单个字节区间：按整读处理
        if (header is null || !string.Equals(header.Unit.Value, "bytes", StringComparison.OrdinalIgnoreCase) || header.Ranges.Count != 1)
        {
            return Result.Success(Maybe.None<BlobRange>());
        }

        var item = header.Ranges.First();
        // 给了起点：有终点是闭区间，没有终点读到末尾；终点在起点之前不合法，按整读
        if (item.From is { } from)
        {
            return item.To is { } to
                ? Result.Success(to >= from ? Maybe.Some(new BlobRange(from, to - from + 1)) : Maybe.None<BlobRange>())
                : Result.Success(Maybe.Some(new BlobRange(from)));
        }

        // 既没有起点，后缀长度又不为正：按整读处理
        if (item.To is not { } suffix || suffix <= 0)
        {
            return Result.Success(Maybe.None<BlobRange>());
        }

        var head = await store.HeadAsync(container, key, cancellationToken).ConfigureAwait(false);
        // 取不到总长，后缀区间算不出起点
        if (!head.TryGetValue(out var metadata))
        {
            return head.Error!;
        }

        // 后缀比整个对象还长时从头读起
        return Result.Success(Maybe.Some(new BlobRange(Math.Max(0, metadata.Length - suffix))));
    }

    /// <summary>
    /// 本次请求的调用上下文
    /// </summary>
    /// <remarks>
    /// 没有经过 <c>UseXiHan()</c> 是装配错误
    /// </remarks>
    /// <param name="http">当前请求</param>
    /// <returns><c>UseXiHan()</c> 为本次请求建的调用上下文</returns>
    private static InvocationContext Context(HttpContext http)
        => http.FindXiHanContext().TryGetValue(out var context)
            ? context
            : throw new FrameworkException(KernelErrors.InvalidAppState, "The blob endpoints require UseXiHan() to run after routing and before the endpoint executes; the invocation context is missing.");
}
