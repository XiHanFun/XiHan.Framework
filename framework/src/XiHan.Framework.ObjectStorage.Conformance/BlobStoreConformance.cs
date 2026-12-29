// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using XiHan.Framework.ObjectStorage.Abstractions;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;
using XiHan.Framework.ObjectStorage.Abstractions.Listing;
using XiHan.Framework.ObjectStorage.Abstractions.Multipart;
using XiHan.Framework.Primitives;
using Xunit;

namespace XiHan.Framework.ObjectStorage.Conformance;

/// <summary>
/// <see cref="IBlobStore"/> 的一致性套件
/// </summary>
/// <remarks>
/// 继承并实现 <see cref="CreateStoreAsync"/> 与 <see cref="PlantOutsideContractAsync"/>，全部用例随之执行
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class BlobStoreConformance
{
    /// <summary>
    /// 用例使用的容器
    /// </summary>
    protected virtual ContainerName Container => new("conformance");

    /// <summary>
    /// 创建被测存储
    /// </summary>
    /// <remarks>
    /// 每个用例调用一次；返回的存储在 <see cref="Container"/> 里不应含有本套件使用的键
    /// </remarks>
    /// <returns>可以直接读写的被测存储</returns>
    protected abstract ValueTask<IBlobStore> CreateStoreAsync();

    /// <summary>
    /// 绕过契约直接在底层存储里放入一个对象
    /// </summary>
    /// <remarks>
    /// 键不必符合键文法（用例 13 放入保留前缀 <see cref="BlobKey.ReservedSegment"/> 下的对象，模拟框架自己写入的对象，如 S3 的条件写入探测键）；内容随意，元数据不必齐全。用例只经契约列举，核对这类对象被跳过（ADR-0090）
    /// </remarks>
    /// <param name="container">容器</param>
    /// <param name="key">键文本</param>
    /// <param name="content">内容</param>
    protected abstract Task PlantOutsideContractAsync(ContainerName container, string key, byte[] content);

    /// <summary>
    /// 用例 1：写入后能读到同样的字节、内容类型与自定义元数据
    /// </summary>
    /// <remarks>
    /// ETag 与长度正确；没写过的键是 NOTFOUND
    /// </remarks>
    [Fact]
    public async Task Put_ThenGet_RoundTripsContentAndMetadata()
    {
        // 准备：一个没用过的键，带内容类型与两项自定义元数据
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var key = Key("a/b/file.txt");
        var options = new BlobPutOptions { ContentType = "text/plain; charset=utf-8", Metadata = new Dictionary<string, string> { ["owner"] = "alice", ["x-trace"] = "t-1" } };

        // 写入的返回值就是对象的元数据：键、长度、内容类型与自定义元数据都要对上
        var written = (await store.PutAsync(Container, key, Bytes("hello"), options, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(key, written.Key);
        Assert.Equal(5, written.Length);
        Assert.Equal("text/plain; charset=utf-8", written.ContentType);
        Assert.False(string.IsNullOrWhiteSpace(written.ETag));
        Assert.Equal("alice", written.Metadata["owner"]);

        // 读回的内容与元数据同写入时一致；修改时刻允许不同，不参与比较
        var got = (await store.GetAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        await using (got)
        {
            Assert.Equal(written with { LastModified = got.Metadata.LastModified }, got.Metadata with { Metadata = written.Metadata });
            Assert.Equal("t-1", got.Metadata.Metadata["x-trace"]);
            Assert.Equal("hello", await Text(got.Content).ConfigureAwait(false));
        }

        // 只读元数据的结果与写入时一致
        var head = (await store.HeadAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((written.Length, written.ETag, written.ContentType), (head.Length, head.ETag, head.ContentType));

        // 没写过的键：读取与读元数据都是找不到，存在性查询是成功的假
        var missing = await store.GetAsync(Container, Key("missing"), CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(ObjectStorageErrors.BlobNotFound, missing.Error?.Code);
        Assert.Equal(ObjectStorageErrors.BlobNotFound, (await store.HeadAsync(Container, Key("missing"), CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        Assert.False((await store.ExistsAsync(Container, Key("missing"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());
    }

    /// <summary>
    /// 用例 2：允许覆盖时新内容替换旧内容且 ETag 变化
    /// </summary>
    /// <remarks>
    /// 不允许覆盖时返回 CONFLICT 且内容不变；键区分大小写
    /// </remarks>
    [Fact]
    public async Task Put_OverwritesOrConflicts_AndKeysAreCaseSensitive()
    {
        // 准备：两个只差大小写的键，证明它们是两个对象
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var root = Guid.NewGuid().ToString("N")[..8];
        var key = new BlobKey(root + "/case/File");
        var lower = new BlobKey(root + "/case/file");

        // 允许覆盖：第二次写入替换内容，ETag 随内容变化
        var first = (await store.PutAsync(Container, key, Bytes("v1"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var second = (await store.PutAsync(Container, key, Bytes("v2-longer"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.NotEqual(first.ETag, second.ETag);
        Assert.Equal("v2-longer", Text((await store.ReadAllBytesAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow()));

        // 不允许覆盖：已有对象时返回冲突，原内容一个字节都不动
        var refused = await store.PutAsync(Container, key, Bytes("v3"), new BlobPutOptions { Overwrite = false }, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(ObjectStorageErrors.BlobExists, refused.Error?.Code);
        Assert.Equal("v2-longer", Text((await store.ReadAllBytesAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow()));

        // 只差大小写的键算新对象：写得进去，也不影响原来那个
        Assert.Null((await store.PutAsync(Container, lower, Bytes("lower"), new BlobPutOptions { Overwrite = false }, CancellationToken.None).ConfigureAwait(false)).Error);
        Assert.Equal("lower", Text((await store.ReadAllBytesAsync(Container, lower, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow()));
        Assert.Equal("v2-longer", Text((await store.ReadAllBytesAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow()));
    }

    /// <summary>
    /// 用例 3：批量写入按顺序逐项返回结果，空列表返回空
    /// </summary>
    /// <remarks>
    /// 重复键按顺序各执行一次
    /// </remarks>
    [Fact]
    public async Task PutMany_ReturnsOneResultPerUpload_InOrder()
    {
        // 准备：三次写入里第一次与第三次是同一个键
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var key = Key("batch/dup");
        var other = Key("batch/other");
        using var a = Bytes("a");
        using var b = Bytes("b");
        using var c = Bytes("c");

        // 第三项不允许覆盖，它落在第一项刚写出的对象上：只有按顺序逐项执行才会冲突
        var results = await store.PutAsync(Container,
        [
            new BlobUpload(key, a, BlobPutOptions.Default),
            new BlobUpload(other, b, BlobPutOptions.Default),
            new BlobUpload(key, c, new BlobPutOptions { Overwrite = false }),
        ], CancellationToken.None).ConfigureAwait(false);

        // 结果与入参等长同序；第三项冲突不影响前两项，内容仍是第一项写的
        Assert.Equal(3, results.Count);
        Assert.Equal([key, other], results.Take(2).Select(static r => r.ValueOrThrow().Key));
        Assert.Null(results[0].Error);
        Assert.Null(results[1].Error);
        Assert.Equal(ObjectStorageErrors.BlobExists, results[2].Error?.Code);
        Assert.Equal("a", Text((await store.ReadAllBytesAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow()));
        // 空列表返回空结果，不算错误
        Assert.Empty(await store.PutAsync(Container, [], CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 4：批量删除逐项报告是否存在
    /// </summary>
    /// <remarks>
    /// 不存在是成功；重复键第二次报告不存在；删除后读不到
    /// </remarks>
    [Fact]
    public async Task DeleteMany_ReportsExistencePerKey()
    {
        // 准备：写两个对象，另有一个从没写过的键
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var one = Key("del/one");
        var two = Key("del/two");
        var missing = Key("del/missing");
        Assert.Null((await store.PutAsync(Container, one, Bytes("1"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);
        Assert.Null((await store.PutAsync(Container, two, Bytes("2"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);

        // 同一批里混着存在的、不存在的与重复的键：重复的第二次报告为不存在
        var results = await store.DeleteAsync(Container, [one, missing, one, two], CancellationToken.None).ConfigureAwait(false);
        Assert.Equal([true, false, false, true], results.Select(static r => r.ValueOrThrow()));
        // 删除后读不到，再删一次仍是成功的假；空列表返回空结果
        Assert.Equal(ObjectStorageErrors.BlobNotFound, (await store.HeadAsync(Container, one, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        Assert.False((await store.DeleteAsync(Container, two, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());
        Assert.Empty(await store.DeleteAsync(Container, [], CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 5：按前缀列举，键的序数顺序
    /// </summary>
    /// <remarks>
    /// 页大小生效，续页标记取完全部且不重复；无匹配为空页
    /// </remarks>
    [Fact]
    public async Task List_FiltersByPrefix_OrdersByKey_AndPaginates()
    {
        var store = await CreateStoreAsync().ConfigureAwait(false);
        // 准备：几个键加上随机根，其中一个在要列举的前缀之外；写入次序故意打乱
        var root = Guid.NewGuid().ToString("N")[..8];
        foreach (var key in new[] { "list/b", "list/a/2", "list/a/1", "list/c", "other/x" })
        {
            Assert.Null((await store.PutAsync(Container, new BlobKey(root + "/" + key), Bytes(key), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);
        }

        // 一页装得下：只有前缀下的键，按序数顺序排列，没有续页标记
        string[] expected = [root + "/list/a/1", root + "/list/a/2", root + "/list/b", root + "/list/c"];
        var all = (await store.ListAsync(Container, new BlobQuery { Prefix = root + "/list/" }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(expected, all.Items.Select(static m => m.Key.Value));
        Assert.Null(all.ContinuationToken);
        Assert.All(all.Items, static m => Assert.True(m.Length > 0 && m.ETag.Length > 0));

        // 每页 3 条逐页取完：4 个对象应当正好两页
        var collected = new List<string>();
        string? token = null;
        var pages = 0;
        // 没有续页标记就是取完了
        do
        {
            var page = (await store.ListAsync(Container, new BlobQuery { Prefix = root + "/list/", PageSize = 3, ContinuationToken = token }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            collected.AddRange(page.Items.Select(static m => m.Key.Value));
            token = page.ContinuationToken;
            pages++;
        }
        while (token is not null);

        // 各页拼起来与一次取全相同，不重复不遗漏；更窄的前缀与没有匹配的前缀也各自正确
        Assert.Equal(expected, collected);
        Assert.Equal(2, pages);
        Assert.Equal([root + "/list/a/1", root + "/list/a/2"], (await store.ListAsync(Container, new BlobQuery { Prefix = root + "/list/a/" }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Items.Select(static m => m.Key.Value));
        Assert.Empty((await store.ListAsync(Container, new BlobQuery { Prefix = root + "/nothing/" }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Items);
    }

    /// <summary>
    /// 用例 6：大对象流式写入与读出内容一致，不要求一次装进内存
    /// </summary>
    [Fact]
    public async Task LargeContent_StreamsThrough()
    {
        // 准备：3 MiB 多一点的随机内容，长度不是整块的倍数
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var key = Key("large/blob.bin");
        var payload = new byte[3 * 1024 * 1024 + 17];
        RandomNumberGenerator.Fill(payload);

        // 从流写入，报告的长度等于实际写入的字节数
        using (var source = new MemoryStream(payload, writable: false))
        {
            var written = (await store.PutAsync(Container, key, source, BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            Assert.Equal(payload.Length, written.Length);
        }

        // 从流读出，逐字节比较
        var got = (await store.GetAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        await using (got)
        {
            using var sink = new MemoryStream();
            await got.Content.CopyToAsync(sink, CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(payload, sink.ToArray());
        }
    }

    /// <summary>
    /// 用例 7：不合法的容器名、键、元数据名、元数据值与查询前缀在构造时拒绝
    /// </summary>
    /// <remarks>
    /// 页大小越界不在构造时拒绝，而是在列举时返回校验错误，见用例 11
    /// </remarks>
    [Fact]
    public void InvalidIdentifiers_AreRejectedEarly()
    {
        Assert.Throws<ArgumentException>(static () => new ContainerName("Upper"));
        Assert.Throws<ArgumentException>(static () => new ContainerName("ab"));
        Assert.Throws<ArgumentException>(static () => new ContainerName("-abc"));
        Assert.Throws<ArgumentException>(static () => new BlobKey(string.Empty));
        Assert.Throws<ArgumentException>(static () => new BlobKey("/leading"));
        Assert.Throws<ArgumentException>(static () => new BlobKey("trailing/"));
        Assert.Throws<ArgumentException>(static () => new BlobKey("a//b"));
        Assert.Throws<ArgumentException>(static () => new BlobKey("a/../b"));
        Assert.Throws<ArgumentException>(static () => new BlobKey("a\\b"));
        Assert.Throws<ArgumentException>(static () => new BlobKey("a b"));
        Assert.Throws<ArgumentException>(static () => new BlobPutOptions { Metadata = new Dictionary<string, string> { ["Bad Name"] = "x" } });
        // 元数据的值不能有孤立的代理项：存储里存成 U+FFFD，读回的不是写入的值（ADR-0322）
        Assert.Throws<ArgumentException>(static () => new BlobPutOptions { Metadata = new Dictionary<string, string> { ["note"] = new string(['a', (char)0xD800, 'b']) } });
        Assert.Throws<ArgumentException>(static () => new BlobPutOptions { ContentType = " " });
        Assert.Throws<ArgumentException>(static () => new BlobQuery { Prefix = "a b" });
        Assert.True(BlobKey.IsValid("a/b.c-d_e"));
        Assert.True(BlobKey.IsValidPrefix(string.Empty));
        Assert.True(BlobKey.IsValidPrefix("a/"));
    }

    /// <summary>
    /// 用例 8：范围读取——起点与长度、读到末尾、超出末尾截断
    /// </summary>
    /// <remarks>
    /// <see cref="BlobContent.Range"/> 给出实际范围，元数据长度仍是总长。起点不在对象内（含空对象）不可满足；不存在是 NOTFOUND
    /// </remarks>
    [Fact]
    public async Task GetRange_ReturnsTheRequestedBytes()
    {
        // 准备：内容为 10 个数字的对象，读出的片段一眼能看出对错
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var key = Key("range/digits");
        Assert.Null((await store.PutAsync(Container, key, Bytes("0123456789"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);

        // 依次是：中间一段、读到末尾、超出末尾被截断、从头读全部
        foreach (var (range, expected, offset, length) in new[] { (new BlobRange(2, 3), "234", 2L, 3L), (new BlobRange(7), "789", 7L, 3L), (new BlobRange(8, 100), "89", 8L, 2L), (new BlobRange(0), "0123456789", 0L, 10L) })
        {
            var got = (await store.GetAsync(Container, key, range, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            await using (got)
            {
                Assert.Equal(expected, await Text(got.Content).ConfigureAwait(false));
                Assert.Equal(new BlobContentRange(offset, length, 10), got.Range);
                Assert.Equal(10, got.Metadata.Length);
            }
        }

        // 起点正好在末尾之后一位：范围无法满足，错误里带上对象的实际长度
        var beyond = await store.GetAsync(Container, key, new BlobRange(10), CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(ObjectStorageErrors.RangeNotSatisfiable, beyond.Error?.Code);
        Assert.Equal(10L, Convert.ToInt64(beyond.Error!.Details!["length"], System.Globalization.CultureInfo.InvariantCulture));

        // 空对象没有任何可读的起点，从 0 读也无法满足；不存在的对象是找不到，而不是范围错误
        var empty = Key("range/empty");
        Assert.Null((await store.PutAsync(Container, empty, Bytes(string.Empty), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);
        Assert.Equal(ObjectStorageErrors.RangeNotSatisfiable, (await store.GetAsync(Container, empty, new BlobRange(0), CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(ObjectStorageErrors.BlobNotFound, (await store.GetAsync(Container, Key("range/missing"), new BlobRange(0), CancellationToken.None).ConfigureAwait(false)).Error?.Code);
    }

    /// <summary>
    /// 用例 9：分片上传——乱序上传、同一编号重传覆盖，列出分片升序
    /// </summary>
    /// <remarks>
    /// 完成前对象不可见，完成后是按编号拼接的内容，内容类型与自定义元数据来自发起时；完成后上传不存在。存储不支持分片时跳过
    /// </remarks>
    [Fact]
    public async Task Multipart_UploadsPartsInAnyOrder_AndCompletesAtomically()
    {
        // 发起上传：内容类型与自定义元数据在这时给定
        var (store, multipart) = await CreateMultipartStoreAsync().ConfigureAwait(false);
        var key = Key("multipart/video.bin");
        var options = new BlobPutOptions { ContentType = "application/x-conformance", Metadata = new Dictionary<string, string> { ["owner"] = "alice" } };
        var upload = (await multipart.StartAsync(Container, key, options, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((Container, key), (upload.Container, upload.Key));

        // 第一片要达到最小分片大小，末片不受限制；先传第 2 片再传第 1 片
        var head = new byte[BlobMultipart.MinPartBytes];
        RandomNumberGenerator.Fill(head);
        var second = (await multipart.UploadPartAsync(upload, 2, Bytes("tail"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var first = (await multipart.UploadPartAsync(upload, 1, new MemoryStream(head, writable: false), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        // 同一编号重传：新内容替换旧内容，ETag 随之变化
        var resent = (await multipart.UploadPartAsync(upload, 2, Bytes("tail-2"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.NotEqual(second.ETag, resent.ETag);

        // 已传分片按编号升序列出，重传的那片是新内容；完成之前读不到对象
        var listed = (await multipart.ListPartsAsync(upload, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal([(1, first.ETag, (long)head.Length), (2, resent.ETag, 6L)], listed.Select(static p => (p.PartNumber, p.ETag, p.Length)));
        Assert.Equal(ObjectStorageErrors.BlobNotFound, (await store.HeadAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).Error?.Code);

        // 完成后对象是按编号拼出来的内容，内容类型与元数据来自发起时
        var completed = (await multipart.CompleteAsync(upload, listed, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((head.Length + 6L, "application/x-conformance", "alice"), (completed.Length, completed.ContentType, completed.Metadata["owner"]));
        byte[] expected = [.. head, .. Encoding.UTF8.GetBytes("tail-2")];
        Assert.Equal(expected, (await store.ReadAllBytesAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());
        // 上传已经结束：再列分片或再传分片都是上传不存在
        Assert.Equal(ObjectStorageErrors.UploadNotFound, (await multipart.ListPartsAsync(upload, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(ObjectStorageErrors.UploadNotFound, (await multipart.UploadPartAsync(upload, 3, Bytes("late"), CancellationToken.None).ConfigureAwait(false)).Error?.Code);
    }

    /// <summary>
    /// 用例 10：分片清单不合法返回 PARTS_INVALID 且上传保留、之后仍可完成
    /// </summary>
    /// <remarks>
    /// 为空、乱序、ETag 不符、非末片过小。不覆盖时对象已存在拒绝发起与完成；放弃后上传不存在，再放弃也成功。存储不支持分片时跳过
    /// </remarks>
    [Fact]
    public async Task Multipart_RejectsInvalidPartLists_AndHonoursOverwriteAndAbort()
    {
        var (store, multipart) = await CreateMultipartStoreAsync().ConfigureAwait(false);
        var key = Key("multipart/checked.bin");
        var upload = (await multipart.StartAsync(Container, key, new BlobPutOptions { Overwrite = false }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var small = (await multipart.UploadPartAsync(upload, 1, Bytes("small"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var last = (await multipart.UploadPartAsync(upload, 2, Bytes("last"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();

        foreach (var parts in new IReadOnlyList<BlobPart>[] { [], [last, small], [new BlobPart(1, "0123456789abcdef0123456789abcdef"), last], [small, last] })
        {
            Assert.Equal(ObjectStorageErrors.PartsInvalid, (await multipart.CompleteAsync(upload, parts, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        }

        // 上传仍在：只用一片（末片可以小于最小分片）即可完成
        Assert.Equal(5, (await multipart.CompleteAsync(upload, [small], CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Length);

        // 不覆盖：已存在拒绝发起；发起后对象才出现，完成时拒绝
        Assert.Equal(ObjectStorageErrors.BlobExists, (await multipart.StartAsync(Container, key, new BlobPutOptions { Overwrite = false }, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        var other = Key("multipart/raced.bin");
        var raced = (await multipart.StartAsync(Container, other, new BlobPutOptions { Overwrite = false }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var only = (await multipart.UploadPartAsync(raced, 1, Bytes("mine"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Null((await store.PutAsync(Container, other, Bytes("theirs"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);
        Assert.Equal(ObjectStorageErrors.BlobExists, (await multipart.CompleteAsync(raced, [only], CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        Assert.Equal("theirs", Text((await store.ReadAllBytesAsync(Container, other, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow()));

        Assert.Null((await multipart.AbortAsync(raced, CancellationToken.None).ConfigureAwait(false)).Error);
        Assert.Equal(ObjectStorageErrors.UploadNotFound, (await multipart.ListPartsAsync(raced, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        Assert.Null((await multipart.AbortAsync(raced, CancellationToken.None).ConfigureAwait(false)).Error);
    }

    /// <summary>
    /// 用例 11：列举的页大小越界返回校验错误
    /// </summary>
    /// <remarks>
    /// 错误码 <see cref="ObjectStorageErrors.PageSizeInvalid"/>，不在构造时抛出、不访问存储；1 与上限两个边界照常列举
    /// </remarks>
    [Fact]
    public async Task List_RejectsOutOfRangePageSize_AsValidationError()
    {
        // 准备：前缀下放两个对象，够验证上下边界
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var root = Guid.NewGuid().ToString("N")[..8];
        Assert.Null((await store.PutAsync(Container, new BlobKey(root + "/page/a"), Bytes("a"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);
        Assert.Null((await store.PutAsync(Container, new BlobKey(root + "/page/b"), Bytes("b"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);

        // 0、负数与超过上限：返回校验错误，并带上传入的值与上限
        foreach (var pageSize in new[] { 0, -1, BlobQuery.MaxPageSize + 1 })
        {
            var rejected = await store.ListAsync(Container, new BlobQuery { Prefix = root + "/page/", PageSize = pageSize }, CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(ObjectStorageErrors.PageSizeInvalid, rejected.Error?.Code);
            Assert.Equal<object?>(pageSize, rejected.Error!.Details!["pageSize"]);
            Assert.Equal<object?>(BlobQuery.MaxPageSize, rejected.Error!.Details!["max"]);
        }

        // 下边界 1：只给一条并带续页标记；上边界：一页取全
        var smallest = (await store.ListAsync(Container, new BlobQuery { Prefix = root + "/page/", PageSize = 1 }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal([root + "/page/a"], smallest.Items.Select(static m => m.Key.Value));
        Assert.NotNull(smallest.ContinuationToken);
        var largest = (await store.ListAsync(Container, new BlobQuery { Prefix = root + "/page/", PageSize = BlobQuery.MaxPageSize }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal([root + "/page/a", root + "/page/b"], largest.Items.Select(static m => m.Key.Value));
    }

    /// <summary>
    /// 用例 12：并发的不覆盖写入只有一个成功
    /// </summary>
    /// <remarks>
    /// 多个写入方同时以 <c>Overwrite = false</c> 写同一个新键：恰好一个成功，其余都是 CONFLICT，对象内容是成功者写的。先查是否存在再写的实现在并发下会让后写的静默覆盖先写的，过不了本用例；原子的实现每次都过。
    /// 竞争窗口很窄，一轮未必撞上，所以跑多轮、每轮一个新键：.NET 在 Unix 上的不替换移动是先查目标再改名，单轮时偶尔才露出两个成功者（ADR-0168）；Windows 上先占位再替换的实现会让占到位的一方因目标被并发探测而失败，同样过不了「恰好一个成功」（ADR-0172）
    /// </remarks>
    [Fact]
    public async Task Put_WithoutOverwrite_IsAtomicUnderConcurrentWriters()
    {
        const int writers = 8;
        const int rounds = 16;
        var store = await CreateStoreAsync().ConfigureAwait(false);
        // 每轮换一个新键，各轮互不影响
        for (var round = 0; round < rounds; round++)
        {
            var key = Key("race/once-" + round);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = Enumerable.Range(0, writers).Select(index => Task.Run(async () =>
            {
                // 全部写入方就位后同时放行，尽量让"查是否存在"与"写入"在各写入方之间交错
                await start.Task.ConfigureAwait(false);
                using var content = Bytes("writer-" + index);
                return await store.PutAsync(Container, key, content, new BlobPutOptions { Overwrite = false }, CancellationToken.None).ConfigureAwait(false);
            })).ToArray();
            // 同时放行全部写入方，再等它们都有结果
            start.SetResult();
            var results = await Task.WhenAll(writes).ConfigureAwait(false);

            // 恰好一个成功，其余都是冲突，留下的内容是成功者写的
            var winners = Enumerable.Range(0, writers).Where(index => results[index].IsSuccess).ToList();
            var winner = Assert.Single(winners);
            Assert.All(results.Where(static r => r.IsFailure), static r => Assert.Equal(ObjectStorageErrors.BlobExists, r.Error?.Code));
            Assert.Equal("writer-" + winner, Text((await store.ReadAllBytesAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow()));
        }
    }

    /// <summary>
    /// 用例 13：保留前缀下的键构造时拒绝，存储里已有的这类对象列举时跳过
    /// </summary>
    /// <remarks>
    /// 首段是 <see cref="BlobKey.ReservedSegment"/> 的键留给框架自己的对象（ADR-0090）：不在键文法之内，只看首段且区分大小写。经 <see cref="PlantOutsideContractAsync"/> 放入这样的对象后，以保留前缀列举为空，按更短的前缀列举只有业务对象。放入的键固定、业务对象用完即删，反复运行不在共享存储里累积
    /// </remarks>
    [Fact]
    public async Task ReservedKeys_AreRejected_AndSkippedWhenListing()
    {
        // 键文法：首段是保留段的不合法；多一个字符、大小写不同或不在首段的都合法
        Assert.Throws<ArgumentException>(static () => new BlobKey(BlobKey.ReservedSegment));
        Assert.Throws<ArgumentException>(static () => new BlobKey(BlobKey.ReservedSegment + "/probe/conditional-write"));
        Assert.False(BlobKey.IsValid(BlobKey.ReservedSegment + "/a"));
        Assert.True(BlobKey.IsReserved(BlobKey.ReservedSegment + "/a"));
        Assert.True(BlobKey.IsValid(BlobKey.ReservedSegment + "x/a"));
        Assert.True(BlobKey.IsValid(".XiHan/a"));
        Assert.True(BlobKey.IsValid("a/" + BlobKey.ReservedSegment + "/b"));

        // 绕过契约直接放入一个保留前缀下的对象，再经契约写一个名字相近的业务对象
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var lookalike = new BlobKey(BlobKey.ReservedSegment + "x/" + Guid.NewGuid().ToString("N")[..8]);
        await PlantOutsideContractAsync(Container, BlobKey.ReservedSegment + "/conformance/planted", Encoding.UTF8.GetBytes("framework")).ConfigureAwait(false);
        Assert.Null((await store.PutAsync(Container, lookalike, Bytes("business"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).Error);
        try
        {
            // 保留前缀下列举为空；更短的前缀只列出业务对象，不露出框架自己的对象
            Assert.Empty((await store.ListAsync(Container, new BlobQuery { Prefix = BlobKey.ReservedSegment + "/" }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Items);
            var listed = (await store.ListAsync(Container, new BlobQuery { Prefix = BlobKey.ReservedSegment }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            Assert.DoesNotContain(listed.Items, static m => BlobKey.IsReserved(m.Key.Value));
            Assert.Contains(listed.Items, m => m.Key == lookalike);
        }
        finally
        {
            // 用完即删业务对象，失败也要删
            await store.DeleteAsync(Container, lookalike, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 用例 14：批量放弃逐项返回结果，与入参等长同序
    /// </summary>
    /// <remarks>
    /// 一次调用放弃多个上传：逐项成功，放弃后这些上传都不存在，没在入参里的上传原样保留；同一批里重复的上传与已经放弃过的上传同样成功（放弃是幂等的）。空集合返回空列表；集合里有 <see langword="null"/> 在放弃任何上传之前抛出；已取消的令牌抛出 <see cref="OperationCanceledException"/>，上传原样保留（ADR-0266）。用例结束时发起的上传都已放弃，反复运行不在共享存储里累积。存储不支持分片时跳过
    /// </remarks>
    [Fact]
    public async Task Multipart_AbortsInBatch_ReportingEachUpload()
    {
        // 准备：发起三个上传，前两个放弃，第三个留着验证不受牵连
        var (_, multipart) = await CreateMultipartStoreAsync().ConfigureAwait(false);
        var first = (await multipart.StartAsync(Container, Key("multipart/batch-a.bin"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var second = (await multipart.StartAsync(Container, Key("multipart/batch-b.bin"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var kept = (await multipart.StartAsync(Container, Key("multipart/batch-kept.bin"), BlobPutOptions.Default, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        try
        {
            Assert.Null((await multipart.UploadPartAsync(first, 1, Bytes("staged"), CancellationToken.None).ConfigureAwait(false)).Error);
            Assert.Empty(await multipart.AbortAsync([], CancellationToken.None).ConfigureAwait(false));

            // 集合里有 null 是编程错误：排在它前面的上传也不放弃
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await multipart.AbortAsync([first, null!], CancellationToken.None).ConfigureAwait(false)).ConfigureAwait(false);
            Assert.Null((await multipart.ListPartsAsync(first, CancellationToken.None).ConfigureAwait(false)).Error);

            // 令牌已取消：一个都不放弃，两个上传都还在
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync().ConfigureAwait(false);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await multipart.AbortAsync([first, second], cancelled.Token).ConfigureAwait(false)).ConfigureAwait(false);
            Assert.Null((await multipart.ListPartsAsync(first, CancellationToken.None).ConfigureAwait(false)).Error);
            Assert.Null((await multipart.ListPartsAsync(second, CancellationToken.None).ConfigureAwait(false)).Error);

            // 重复的那一项落在已经放弃的上传上，同样成功
            var aborted = await multipart.AbortAsync([first, second, first], CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(3, aborted.Count);
            Assert.All(aborted, static result => Assert.True(result.IsSuccess, result.Error?.ToString()));
            Assert.Equal(ObjectStorageErrors.UploadNotFound, (await multipart.ListPartsAsync(first, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
            Assert.Equal(ObjectStorageErrors.UploadNotFound, (await multipart.ListPartsAsync(second, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
            Assert.Null((await multipart.ListPartsAsync(kept, CancellationToken.None).ConfigureAwait(false)).Error);

            // 已经放弃过的与还在的混在一批里，互不影响
            var again = await multipart.AbortAsync([second, kept], CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(2, again.Count);
            Assert.All(again, static result => Assert.True(result.IsSuccess, result.Error?.ToString()));
            Assert.Equal(ObjectStorageErrors.UploadNotFound, (await multipart.ListPartsAsync(kept, CancellationToken.None).ConfigureAwait(false)).Error?.Code);
        }
        finally
        {
            // 兜底清理：放弃是幂等的，已经放弃过的再放弃也成功
            await multipart.AbortAsync([first, second, kept], CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 用例 15：内容类型原样存取，写不出原值的在写入之前拒绝
    /// </summary>
    /// <remarks>
    /// 写入、读出与把读出的值写回都不规范化：不去掉空参数，不改 <c>;</c> 两侧的空格。存储客户端写不出原值的，写入与分片上传的发起返回 VALIDATION_007（参数 <c>contentType</c>）且不写入（RFC-0012「契约」，ADR-0295）。以空格结尾的不合文法、进不了存储；空格之后还有字符的（<c>text/plain ;</c>、参数之后跟着 <c>;</c>）照样原样存取（ADR-0308）
    /// </remarks>
    [Fact]
    public async Task ContentTypes_AreKeptAsGiven_OrRefusedBeforeWriting()
    {
        // 准备：合乎文法的各种写法，含空参数、引号与分号两侧的空格
        var store = await CreateStoreAsync().ConfigureAwait(false);
        string[] contentTypes = ["text/plain", "text/plain; charset=utf-8", "multipart/mixed; boundary=\"a;b\"", "text/plain;", "text/plain; charset=utf-8;", "text/plain;;charset=utf-8", "text/plain;charset=utf-8", "text/plain ; charset=utf-8", "text/plain ;", "text/plain; charset=utf-8 ;"];
        // 每种写法各用一个键：要么原样存下，要么在写入前拒绝
        for (var index = 0; index < contentTypes.Length; index++)
        {
            var contentType = contentTypes[index];
            var key = Key($"content-types/{index}.txt");
            var written = await store.PutAsync(Container, key, Bytes("x"), new BlobPutOptions { ContentType = contentType }, CancellationToken.None).ConfigureAwait(false);
            if (written.Error?.Code == ObjectStorageErrors.ContentTypeUnsupported)
            {
                // 拒绝就是没有写：不改写之后照写，也不留下半个对象
                Assert.Equal(contentType, written.Error.Details?["contentType"]);
                Assert.False((await store.ExistsAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow(), contentType);
                continue;
            }

            // 写入结果、读元数据与读内容三处看到的都是原值
            Assert.Equal(contentType, written.ValueOrThrow().ContentType);
            var head = (await store.HeadAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            Assert.Equal(contentType, head.ContentType);
            var got = (await store.GetAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            await using (got)
            {
                Assert.Equal(contentType, got.Metadata.ContentType);
            }

            // 读出的元数据原样写回（复制对象之类）得到同一个内容类型
            var copy = Key($"content-types/{index}-copy.txt");
            var copied = await store.PutAsync(Container, copy, Bytes("x"), new BlobPutOptions { ContentType = head.ContentType }, CancellationToken.None).ConfigureAwait(false);
            Assert.True(copied.IsSuccess, copied.Error?.ToString());
            Assert.Equal(contentType, (await store.HeadAsync(Container, copy, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().ContentType);
        }

        // 存储没有实现分片上传：后半段不适用，到此为止
        if (store is not IBlobMultipartStore multipart)
        {
            return;
        }

        // 分片上传的发起同样原样带上内容类型，完成后的对象就是这个值
        foreach (var contentType in contentTypes)
        {
            var key = Key("content-types/multipart.bin");
            var started = await multipart.StartAsync(Container, key, new BlobPutOptions { ContentType = contentType }, CancellationToken.None).ConfigureAwait(false);
            // 写不出原值的在发起时就拒绝，没有上传需要清理
            if (started.Error?.Code == ObjectStorageErrors.ContentTypeUnsupported)
            {
                Assert.Equal(contentType, started.Error.Details?["contentType"]);
                continue;
            }

            var upload = started.ValueOrThrow();
            try
            {
                var part = (await multipart.UploadPartAsync(upload, 1, Bytes("x"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
                var completed = (await multipart.CompleteAsync(upload, [part], CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
                Assert.Equal(contentType, completed.ContentType);
                Assert.Equal(contentType, (await store.HeadAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().ContentType);
            }
            finally
            {
                // 完成后的上传再放弃也成功；中途失败时不留下没结束的上传
                await multipart.AbortAsync([upload], CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 用例 16：非 ASCII 的自定义元数据值原样往返
    /// </summary>
    /// <remarks>
    /// 中文、平面以外的字符、带变音符号的拉丁字母与西里尔字母、超过 45 个 UTF-8 字节的长值，以及非 ASCII 的文字里夹着 encoded-word 的值：写入结果、读取、<c>Head</c> 与把读出的元数据写回都不变；实现了分片上传的再走一遍发起与完成（RFC-0012「一致性」，ADR-0344）。S3 照 RFC 2047 编解码这些值（ADR-0333），以前套件里的值只有 ASCII
    /// </remarks>
    [Fact]
    public async Task Metadata_WithNonAsciiValues_RoundTrips()
    {
        // 准备：中文、表情符号、带变音符号的字母、长值，以及夹着 encoded-word 形状的文字
        var store = await CreateStoreAsync().ConfigureAwait(false);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["title"] = "2026 年度报告",
            ["emoji"] = "\U0001F600 smile",
            ["latin"] = "café Ünïcödé",
            ["cyrillic"] = "Привет",
            ["long"] = string.Concat(Enumerable.Repeat("中", 100)),
            ["mixed"] = "说明 =?UTF-8?B?5Lit?=",
        };
        var key = Key("metadata/non-ascii.txt");

        // 写入结果、读取与只读元数据三处看到的值都不变
        var written = (await store.PutAsync(Container, key, Bytes("x"), new BlobPutOptions { Metadata = metadata }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(metadata, written.Metadata);
        var got = (await store.GetAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        await using (got)
        {
            Assert.Equal(metadata, got.Metadata.Metadata);
        }

        var head = (await store.HeadAsync(Container, key, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(metadata, head.Metadata);

        // 读出的元数据原样写回（复制对象之类）得到同一组值
        var copy = Key("metadata/non-ascii-copy.txt");
        var copied = await store.PutAsync(Container, copy, Bytes("x"), new BlobPutOptions { Metadata = head.Metadata }, CancellationToken.None).ConfigureAwait(false);
        Assert.True(copied.IsSuccess, copied.Error?.ToString());
        Assert.Equal(metadata, (await store.HeadAsync(Container, copy, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Metadata);

        // 存储没有实现分片上传：后半段不适用，到此为止
        if (store is not IBlobMultipartStore multipart)
        {
            return;
        }

        // 分片上传的元数据来自发起时，完成之后的对象同样是这组值
        var parted = Key("metadata/non-ascii.bin");
        var upload = (await multipart.StartAsync(Container, parted, new BlobPutOptions { Metadata = metadata }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        try
        {
            var part = (await multipart.UploadPartAsync(upload, 1, Bytes("x"), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            var completed = (await multipart.CompleteAsync(upload, [part], CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            Assert.Equal(metadata, completed.Metadata);
            Assert.Equal(metadata, (await store.HeadAsync(Container, parted, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Metadata);
        }
        finally
        {
            // 完成后的上传再放弃也成功；中途失败时不留下没结束的上传
            await multipart.AbortAsync([upload], CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 被测存储与其分片上传
    /// </summary>
    /// <remarks>
    /// 存储没有实现 <see cref="IBlobMultipartStore"/> 时跳过用例
    /// </remarks>
    /// <returns>同一个实例的两种视图：对象存储与分片上传</returns>
    private async ValueTask<(IBlobStore Store, IBlobMultipartStore Multipart)> CreateMultipartStoreAsync()
    {
        var store = await CreateStoreAsync().ConfigureAwait(false);
        Assert.SkipWhen(store is not IBlobMultipartStore, $"{store.GetType().Name} does not implement IBlobMultipartStore.");
        return (store, (IBlobMultipartStore)store);
    }

    /// <summary>
    /// 套件内唯一的键：加随机后缀，避免共享存储时用例互相污染
    /// </summary>
    /// <param name="suffix">键的后半段，说明它在用例里的用途</param>
    /// <returns>带随机首段的键</returns>
    private static BlobKey Key(string suffix) => new(Guid.NewGuid().ToString("N")[..8] + "/" + suffix);

    /// <summary>
    /// UTF-8 字节流
    /// </summary>
    /// <param name="text">文本</param>
    /// <returns>只读的内存流，位置在开头</returns>
    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text), writable: false);

    /// <summary>
    /// 读流为文本
    /// </summary>
    /// <param name="stream">内容流；读完不关闭</param>
    /// <returns>从当前位置到末尾的文本</returns>
    private static async Task<string> Text(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 字节为文本
    /// </summary>
    /// <param name="bytes">UTF-8 编码的字节</param>
    /// <returns>解码后的文本</returns>
    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
