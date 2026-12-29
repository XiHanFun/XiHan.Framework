// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Signing;

namespace XiHan.Framework.ObjectStorage.FileSystem.Tests;

/// <summary>
/// 写入选项的内容类型与自定义元数据有文法与上限（ADR-0214）
/// </summary>
/// <remarks>
/// 内容类型与元数据会进 S3 的请求头与文件系统的元数据文件：换行能拆出别的头，不限大小的元数据能把一个对象的元数据撑到任意大
/// </remarks>
public sealed class BlobPutOptionsTests
{
    [Fact]
    public void ContentType_MustBeAMediaTypeOfAtMost255Characters()
    {
        foreach (var valid in new[] { "text/plain", "image/svg+xml", "application/vnd.ms-excel", "text/plain; charset=utf-8", "multipart/form-data;boundary=\"a b\"", "*/*" })
        {
            Assert.True(BlobPutOptions.IsValidContentType(valid), valid);
            Assert.Equal(valid, new BlobPutOptions { ContentType = valid }.ContentType);
        }

        foreach (var invalid in new[] { "text/plain\r\nX-Injected: 1", "text/plain\n", "plain", "/plain", "text/", "text plain/x", "text/plain\t; a=b", "文本/plain", "text/" + new string('x', 251) })
        {
            Assert.False(BlobPutOptions.IsValidContentType(invalid), invalid);
            Assert.Throws<ArgumentException>(() => new BlobPutOptions { ContentType = invalid });
        }

        Assert.True(BlobPutOptions.IsValidContentType("text/" + new string('x', 250)));
        Assert.Equal(255, BlobPutOptions.MaxContentTypeLength);
    }

    [Fact]
    public void ContentType_AllowsEmptyParameters_AndSpacesAroundASemicolon()
    {
        // ; 两侧的空格是 RFC 9110 的 OWS，照收（ADR-0282）
        foreach (var valid in new[] { "text/plain;charset=utf-8", "text/plain ; charset=utf-8", "text/plain; charset=utf-8; format=flowed", "text/plain  ;  charset=utf-8  ;  format=flowed" })
        {
            Assert.True(BlobPutOptions.IsValidContentType(valid), valid);
        }

        // RFC 9110 的参数可以为空（ADR-0295）：ADR-0282 曾拒绝这几种写法，宿主代收的上传回 400，野外的客户端确有这样发的；照收且原样保存
        foreach (var valid in new[] { "text/plain;", "text/plain ;", "text/plain; charset=utf-8;", "text/plain;;charset=utf-8", "text/plain; ;charset=utf-8" })
        {
            Assert.True(BlobPutOptions.IsValidContentType(valid), valid);
            Assert.Equal(valid, new BlobPutOptions { ContentType = valid }.ContentType);
        }

        // 制表符不是 OWS（内容类型不含控制字符，ADR-0214），参数为空时也一样；媒体类型之后只有空格的不收
        foreach (var invalid in new[] { "text/plain;\t", "text/plain\t;", "text/plain; charset=utf-8;\t", "text/plain " })
        {
            Assert.False(BlobPutOptions.IsValidContentType(invalid), invalid);
            Assert.Throws<ArgumentException>(() => new BlobPutOptions { ContentType = invalid });
        }
    }

    [Fact]
    public void ContentType_MustNotEndWithASpace()
    {
        // HTTP 的字段值不含首尾空白，靠 HTTP 头存内容类型的存储存不住结尾的空格（ADR-0308）：以空格结尾的哪种写法都不收
        foreach (var invalid in new[] { "text/plain; ", "text/plain;  ", "text/plain ; ", "text/plain; charset=utf-8 ", "text/plain; charset=utf-8; ", "text/plain;; ", "text/plain; charset=\"a\" " })
        {
            Assert.False(BlobPutOptions.IsValidContentType(invalid), invalid);
            var thrown = Assert.Throws<ArgumentException>(() => new BlobPutOptions { ContentType = invalid });
            Assert.Contains("not ending with a space", thrown.Message, StringComparison.Ordinal);
            Assert.Throws<ArgumentException>(() => BlobUrlRequest.ForUpload(null, invalid));
        }

        // 空格之后还有字符就照收，原样保存
        foreach (var valid in new[] { "text/plain ;", "text/plain; charset=utf-8 ;", "text/plain;  ;", "text/plain; charset=\"a \"", "text/plain; charset=utf-8 ; format=flowed" })
        {
            Assert.True(BlobPutOptions.IsValidContentType(valid), valid);
            Assert.Equal(valid, new BlobPutOptions { ContentType = valid }.ContentType);
            Assert.Equal(valid, BlobUrlRequest.ForUpload(null, valid).ContentType);
        }
    }

    [Fact]
    public void MetadataValues_HaveNoControlCharacters_AndTheTotalIsBounded()
    {
        Assert.Throws<ArgumentException>(static () => new BlobPutOptions { Metadata = new Dictionary<string, string> { ["owner"] = "alice\r\nx-amz-acl: public-read" } });
        Assert.Throws<ArgumentException>(static () => new BlobPutOptions { Metadata = new Dictionary<string, string> { ["owner"] = "a\u0000b" } });

        // 名与值按 UTF-8 字节合计：恰好 2048 可以，多一个字节不行；非 ASCII 的值照常可写
        Assert.Equal(2048, BlobPutOptions.MaxMetadataBytes);
        var full = new BlobPutOptions { Metadata = new Dictionary<string, string> { ["a"] = new string('x', 1000), ["b"] = new string('y', 1046) } };
        Assert.Equal(2, full.Metadata.Count);
        Assert.Throws<ArgumentException>(static () => new BlobPutOptions { Metadata = new Dictionary<string, string> { ["a"] = new string('x', 1000), ["b"] = new string('y', 1047) } });
        Assert.Throws<ArgumentException>(static () => new BlobPutOptions { Metadata = new Dictionary<string, string> { ["title"] = new string('中', 683) } });
        Assert.Equal("报告", new BlobPutOptions { Metadata = new Dictionary<string, string> { ["title"] = "报告" } }.Metadata["title"]);
    }

    [Fact]
    public void MetadataValues_HaveNoLoneSurrogates_ButSurrogatePairsAreFine()
    {
        // 孤立的代理项编不成 UTF-8：文件系统的元数据文件与 S3 的请求头里存成 U+FFFD，读回的不是写入的值（ADR-0322）
        const char high = (char)0xD83D;
        const char low = (char)0xDE00;
        foreach (var value in new[] { new string(['a', high, 'b']), new string(['a', low, 'b']), new string(['a', low, high, 'b']), new string(['a', high]), new string([low]), new string(['a', high, high, low]) })
        {
            var thrown = Assert.Throws<ArgumentException>(() => new BlobPutOptions { Metadata = new Dictionary<string, string> { ["note"] = value } });
            Assert.Contains("lone surrogates", thrown.Message, StringComparison.Ordinal);
        }

        // 成对的代理项是平面以外的一个字符，照常合法、原样保存
        var pair = new string(['a', high, low, 'b']);
        Assert.Equal(pair, new BlobPutOptions { Metadata = new Dictionary<string, string> { ["note"] = pair } }.Metadata["note"]);
    }
}
