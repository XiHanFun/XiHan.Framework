// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.AI.Mcp.Tests;

/// <summary>
/// 连接配置与密钥的核对
/// </summary>
public sealed class McpEndpointTests
{
    [Theory]
    [InlineData("mcp")]
    [InlineData("ftp://weather.test/mcp")]
    [InlineData("file:///c:/mcp")]
    [InlineData("https://user:pass@weather.test/mcp")]
    [InlineData("https://user@weather.test/mcp")]
    public void Address_MustBeAbsoluteHttpWithoutUserInformation(string address)
    {
        var failure = Assert.Throws<ArgumentException>(() => new McpEndpoint("weather", new Uri(address, UriKind.RelativeOrAbsolute)));

        Assert.Equal("address", failure.ParamName);
        Assert.DoesNotContain("pass", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Timeout_DefaultsTo30Seconds_AndMustBePositiveAndUsableByTimers()
    {
        var endpoint = new McpEndpoint("weather", new Uri("http://weather.test"));

        Assert.Equal(TimeSpan.FromSeconds(30), endpoint.Timeout);
        Assert.Equal(TimeSpan.FromMilliseconds(int.MaxValue), (endpoint with { Timeout = TimeSpan.FromMilliseconds(int.MaxValue) }).Timeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => endpoint with { Timeout = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(() => endpoint with { Timeout = Timeout.InfiniteTimeSpan });
        Assert.Throws<ArgumentOutOfRangeException>(() => endpoint with { Timeout = TimeSpan.FromDays(30) });
        Assert.ThrowsAny<ArgumentException>(static () => new McpEndpoint(" ", new Uri("http://weather.test")));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("k\r\nX-Injected: 1")]
    [InlineData("密钥")]
    public void HeaderSecret_ThatCannotBeSent_IsRejected_WithoutLeakingIt(string secret)
    {
        var bearer = Assert.ThrowsAny<ArgumentException>(() => McpCredential.Bearer(secret));
        var header = Assert.ThrowsAny<ArgumentException>(() => McpCredential.Header("X-Key", secret));

        Assert.All([bearer, header], static failure => Assert.DoesNotContain("Injected", failure.Message, StringComparison.Ordinal));
        // 放在地址参数里的会转义，什么字符都行
        if (!string.IsNullOrWhiteSpace(secret))
        {
            Assert.NotNull(McpCredential.Query("ak", secret));
        }
    }

    [Theory]
    [InlineData("X Key")]
    [InlineData("X-Key:")]
    [InlineData("Content-Type")]
    [InlineData("")]
    public void HeaderName_ThatCannotBeSent_IsRejected(string name)
        => Assert.ThrowsAny<ArgumentException>(() => McpCredential.Header(name, "secret"));

    [Fact]
    public void Secret_IsNotPrinted()
    {
        var endpoint = new McpEndpoint("weather", new Uri("http://weather.test")) { Credential = McpCredential.Header("X-Key", "sk-secret") };

        Assert.Contains("weather", endpoint.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("sk-secret", endpoint.ToString(), StringComparison.Ordinal);
        Assert.Contains("Credential = ***", endpoint.ToString(), StringComparison.Ordinal);
        Assert.Equal("***", endpoint.Credential.ToString());
    }
}
