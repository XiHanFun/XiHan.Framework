// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Tests.Fixtures;

namespace XiHan.Framework.Kernel.Tests.Operations;

/// <summary>
/// 类型化的响应写成载荷：写不成合法的 JSON 文本即写不出
/// </summary>
/// <remarks>
/// RFC-0011 规则 10 的「编码」与 RFC-0001「写出与转交」（ADR-0318）：响应里的字符串有孤立的代理项时，XGI 入口以 <c>KERNEL_UNEXPECTED_001</c> + <c>kernel.invocation.unhandled_exception</c> 结束，不带 <c>inner</c>，没有载荷；
/// 修之前 System.Text.Json 把它写成转义的 U+FFFD，调用照常成功，调用方拿到的是另一个值。合法的响应写出的字节与以前相同
/// </remarks>
public sealed class ResponseEncodingTests
{
    /// <summary>
    /// 写不出的形状：孤立的代理项在值、键、数组元素与节点里，或字节不是合法的 UTF-8
    /// </summary>
    public static TheoryData<string> Unwritable => new() { "value-high", "value-low", "reversed", "key", "item", "node-value", "node-key", "utf8" };

    /// <summary>
    /// 序列化上下文可用的内置编码器
    /// </summary>
    /// <remarks>
    /// 缺省的只转义 ASCII 以外的字符，宽松的与放开全部区段的把本来就是 U+FFFD 的字符原样写出，放开部分区段的介于两者之间
    /// </remarks>
    public static TheoryData<string> BuiltInEncoders => new() { "default", "relaxed", "all-ranges", "cjk-ranges" };

    /// <summary>
    /// 按名字取内置编码器
    /// </summary>
    private static JavaScriptEncoder? EncoderOf(string name) => name switch
    {
        "relaxed" => JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        "all-ranges" => JavaScriptEncoder.Create(UnicodeRanges.All),
        "cjk-ranges" => JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.CjkUnifiedIdeographs),
        _ => null,
    };

    /// <summary>
    /// 用给定的响应序列化元数据建描述
    /// </summary>
    private static OperationDescriptor<TextsOperation, EchoRequest, TextsResponse> DescriptorOf(TextsJsonContext context)
        => new(new(TextsOperation.Id), "xihan.test.texts", EchoJsonContext.Default.EchoRequest, context.TextsResponse);

    /// <summary>
    /// 启动只装配 <see cref="TextsFeature"/> 的应用
    /// </summary>
    private static async Task<ServiceProvider> StartAsync()
    {
        var (provider, app) = Hosts.BuildApp(static b => b.UseFeature(new TextsFeature()));
        await app.StartAsync(CancellationToken.None);
        return provider;
    }

    /// <summary>
    /// 经 XGI 入口按形状调用
    /// </summary>
    private static async Task<OperationResponse> InvokeAsync(ServiceProvider provider, string shape)
    {
        await using var scope = provider.CreateAsyncScope();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new EchoRequest(shape), EchoJsonContext.Default.EchoRequest);
        return await provider.GetRequiredService<IOperationInvoker>().InvokeAsync(Hosts.Context(scope.ServiceProvider), new OperationRequest(TextsOperation.Id, payload));
    }

    [Theory]
    [MemberData(nameof(Unwritable))]
    public async Task InvokeAsync_AResponseStringWithALoneSurrogate_EndsAsUnhandledException_WithoutInner(string shape)
    {
        await using var provider = await StartAsync();

        var response = await InvokeAsync(provider, shape);

        Assert.True(response.Outcome.IsFailure, shape);
        var error = response.Outcome.Error!;
        Assert.Equal((KernelErrors.Unexpected, KernelMessages.UnhandledException), (error.Code, error.MessageKey));
        Assert.Null(error.Inner);
        Assert.True(error.Details is null || error.Details.Count == 0);
        Assert.True(response.Payload.IsEmpty);
    }

    [Fact]
    public async Task InvokeAsync_AValidResponse_IsWrittenAsBefore()
    {
        // 代理对、本来就是 U+FFFD 的字符、HTML 敏感字符、引号、反斜杠与控制字符照常写出，字节与 System.Text.Json 缺省写出的相同
        await using var provider = await StartAsync();

        var response = await InvokeAsync(provider, "valid");

        Assert.True(response.IsSuccess, response.Outcome.ToString());
        var expected = JsonSerializer.SerializeToUtf8Bytes(TextsOperation.Render("valid"), TextsJsonContext.Default.TextsResponse);
        Assert.Equal(Encoding.UTF8.GetString(expected), Encoding.UTF8.GetString(response.Payload.Span));
        Assert.Equal(expected, response.Payload.ToArray());
        Assert.Equal(TextsOperation.Render("valid").Text, JsonSerializer.Deserialize(response.Payload.Span, TextsJsonContext.Default.TextsResponse)!.Text);
    }

    [Theory]
    [MemberData(nameof(Unwritable))]
    public void EncodeResponse_RefusesALoneSurrogate_AndFollowsTheSerializerOptions(string shape)
    {
        // 序列化上下文的选项（这里是缩进）照旧生效：严格的写出只多一道核对
        var indented = new TextsJsonContext(new JsonSerializerOptions { WriteIndented = true });
        var descriptor = DescriptorOf(indented);
        var valid = TextsOperation.Render("valid");

        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(valid, indented.TextsResponse), descriptor.EncodeResponse(valid).ToArray());
        Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(TextsOperation.Render(shape)));
    }

    [Theory]
    [MemberData(nameof(BuiltInEncoders))]
    public void EncodeResponse_WithABuiltInEncoder_WritesTheSerializerBytes_AndRefusesEveryUnwritableShape(string encoder)
    {
        // 合法的响应（每一处都有本来就是 U+FFFD 的字符，以及完全没有它的）写出的字节与 SerializeToUtf8Bytes 逐字节相同；编码器是哪一个，写不出的形状都拦得下
        var context = new TextsJsonContext(new JsonSerializerOptions { Encoder = EncoderOf(encoder) });
        var descriptor = DescriptorOf(context);
        var plain = new TextsResponse("订单 <a> \"q\"", new Dictionary<string, string>(StringComparer.Ordinal) { ["键"] = "值" }, ["a"], new JsonObject { ["k"] = "v" }, new Utf8Text("ok"u8.ToArray()));

        foreach (var valid in new[] { TextsOperation.Render("valid"), plain })
        {
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(valid, context.TextsResponse), descriptor.EncodeResponse(valid).ToArray());
        }

        foreach (var shape in Unwritable)
        {
            Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(TextsOperation.Render(shape.Data)));
        }
    }

    [Fact]
    public async Task TypedInvokeAsync_DoesNotWriteJson_AndHandsTheResponseOverAsIs()
    {
        // 类型化入口不经 JSON，交出的是处理器返回的对象：这一条只管写成载荷的那一处
        await using var provider = await StartAsync();
        await using var scope = provider.CreateAsyncScope();

        var result = await provider.GetRequiredService<IOperationInvoker>().InvokeAsync<EchoRequest, TextsResponse>(Hosts.Context(scope.ServiceProvider), TextsOperation.Id, new EchoRequest("value-high"));

        Assert.Equal("a" + TextsOperation.HighSurrogate, result.ValueOrThrow().Text);
    }
}
