// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Json;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Tests.Fixtures;

namespace XiHan.Framework.Kernel.Tests.Operations;

/// <summary>
/// 类型化的响应写成载荷：整段文本要过 JSON 文本的共同检查
/// </summary>
/// <remarks>
/// RFC-0011 规则 10 的「编码」与 RFC-0001「写出与转交」（ADR-0319）：嵌套超过 64 层（层数从响应的根算起，原样嵌进去的文本也算）或任何一层有重复成员即写不出，XGI 入口以 <c>KERNEL_UNEXPECTED_001</c> + <c>kernel.invocation.unhandled_exception</c> 结束，不带 <c>inner</c>，没有载荷。
/// 修之前 System.Text.Json 写不出 64 层、最里层有值的响应，却照写序列化上下文放宽深度后的更多层，也不核对重复成员与原样嵌进去的文本
/// </remarks>
public sealed class ResponseTextCheckTests
{
    /// <summary>
    /// 写不出的形状
    /// </summary>
    /// <remarks>
    /// 超过 64 层、重复成员的六种写法与原样嵌进去的孤立代理项转义，见 <see cref="CheckedOperation.Render"/>
    /// </remarks>
    public static TheoryData<string> Unwritable => new() { "depth-65", "raw-depth", "extension", "dictionary-policy", "element", "node", "converter", "raw-duplicate", "raw-escape" };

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
        return await provider.GetRequiredService<IOperationInvoker>().InvokeAsync(Hosts.Context(scope.ServiceProvider), new OperationRequest(CheckedOperation.Id, payload));
    }

    /// <summary>
    /// 用给定选项的序列化上下文建描述
    /// </summary>
    private static OperationDescriptor<CheckedOperation, EchoRequest, CheckedResponse> DescriptorOf(JsonSerializerOptions options)
        => new(new(CheckedOperation.Id), "xihan.test.texts", EchoJsonContext.Default.EchoRequest, new CheckedJsonContext(options).CheckedResponse);

    /// <summary>
    /// 写出时是否失败
    /// </summary>
    /// <remarks>
    /// 写不出只抛 <see cref="ArgumentException"/>：超过写出深度时 System.Text.Json 的 <see cref="JsonException"/> 也包在里面（ADR-0320）
    /// </remarks>
    private static bool Fails(OperationDescriptor descriptor, CheckedResponse response)
        => Record.Exception(() => descriptor.EncodeResponse(response)) is { } exception && exception.GetType() == typeof(ArgumentException);

    [Theory]
    [MemberData(nameof(Unwritable))]
    public async Task InvokeAsync_AResponseTextFailingTheCheck_EndsAsUnhandledException_WithoutInner(string shape)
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
    public async Task InvokeAsync_SixtyFourLevelsWithAValueInside_AreWritten()
    {
        // 第 64 层的值照常写出，与读取一侧读得进的层数相同；写出的文本过检查，按描述解码回来仍是 64 层
        await using var provider = await StartAsync();

        var response = await InvokeAsync(provider, "depth-64");

        Assert.True(response.IsSuccess, response.Outcome.ToString());
        Assert.False(JsonText.FindProblem(response.Payload.Span).HasValue);
        var descriptor = provider.GetRequiredService<OperationRegistry>().Find(CheckedOperation.Id).ValueOrThrow();
        var levels = 1;
        for (var node = ((CheckedResponse)descriptor.DecodeResponse(response.Payload).ValueOrThrow()).Nest; node is not null; node = node.Next)
        {
            levels++;
        }

        Assert.Equal(64, levels);
    }

    [Fact]
    public async Task InvokeAsync_AValidResponse_IsWrittenAsTheSerializerWrites()
    {
        // 元素、节点、按命名策略改写的字典键、原样嵌进去的文本与扩展数据都合法时，字节与 System.Text.Json 写出的相同
        await using var provider = await StartAsync();

        var response = await InvokeAsync(provider, "valid");

        Assert.True(response.IsSuccess, response.Outcome.ToString());
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(CheckedOperation.Render("valid"), CheckedJsonContext.Default.CheckedResponse), response.Payload.ToArray());
    }

    [Fact]
    public void EncodeResponse_CountsLevelsFromTheRoot_WhenTheContextAllowsDeeper()
    {
        // 序列化上下文的深度上限放宽到 128，写出仍到 64 层为止；原样嵌进去的文本同样从响应的根算起
        var descriptor = DescriptorOf(new JsonSerializerOptions { MaxDepth = 128 });

        Assert.False(Fails(descriptor, CheckedOperation.Render("depth-64")));
        Assert.True(Fails(descriptor, CheckedOperation.Render("depth-65")));
        Assert.True(Fails(descriptor, new CheckedResponse { Nest = DepthNode.Make(100) }));
        Assert.True(Fails(descriptor, CheckedOperation.Render("raw-depth")));
    }

    [Fact]
    public void EncodeResponse_TooDeep_ThrowsOnlyArgumentException_WithTheSerializerExceptionInside()
    {
        // 修之前超过写出深度时抛的是 System.Text.Json 的 JsonException，其余写不出是 ArgumentException：直接调这个 Stable 方法的代码要接两种（ADR-0320）
        var descriptor = DescriptorOf(new JsonSerializerOptions());

        var deeper = Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(CheckedOperation.Render("depth-65")));
        var deepest = Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(new CheckedResponse { Nest = DepthNode.Make(100) }));

        Assert.True(deeper.InnerException is null or JsonException, deeper.InnerException?.GetType().Name);
        Assert.IsType<JsonException>(deepest.InnerException);
    }

    [Fact]
    public async Task InvokeAsync_OnTheSourceGeneratedFastPath_WritesSixtyFourLevelsWithANullableValueInside()
    {
        // 选项与生成时一致的上下文走源生成的快速路径（ADR-0329）：修之前它里面再调序列化器时按原选项的上限，原始调用读得进的 64 层回声回去写不出
        var (provider, app) = Hosts.BuildApp(static b => b.UseFeature(new MeasureFeature()));
        await app.StartAsync(CancellationToken.None);
        await using var _ = provider;
        await using var scope = provider.CreateAsyncScope();
        var payload = """{"nest":""" + string.Concat(Enumerable.Repeat("""{"next":""", 62)) + """{"value":1}""" + new string('}', 63);

        var response = await provider.GetRequiredService<IOperationInvoker>().InvokeAsync(Hosts.Context(scope.ServiceProvider), new OperationRequest(MeasureOperation.Id, Encoding.UTF8.GetBytes(payload)));

        Assert.True(response.IsSuccess, response.Outcome.ToString());
        Assert.Equal(payload, Encoding.UTF8.GetString(response.Payload.Span).Replace("\"ratio\":0,", string.Empty, StringComparison.Ordinal));
        await app.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void EncodeResponse_OnTheSourceGeneratedFastPath_WritesTheSameBytes_AndThrowsOnlyArgumentException()
    {
        // 写出不走快速路径，字节与 System.Text.Json 按原选项写出的相同；修之前更深的由写出器抛出 InvalidOperationException（ADR-0329）
        var descriptor = new OperationDescriptor<MeasureOperation, MeasureRequest, MeasureRequest>(new(MeasureOperation.Id), "xihan.test.measure", MeasureJsonContext.Default.MeasureRequest, MeasureJsonContext.Default.MeasureRequest);
        var text = new MeasureRequest(1.5, DepthNode.Make(3), "<a href='x'>&+\" \u00E9\u2028\u0001\uD83D\uDE00\uFFFD</a>");

        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(text, MeasureJsonContext.Default.MeasureRequest), descriptor.EncodeResponse(text).ToArray());
        Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(new MeasureRequest(Nest: DepthNode.Make(64))));
        Assert.IsType<JsonException>(Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(new MeasureRequest(Nest: DepthNode.Make(100)))).InnerException);
    }

    [Fact]
    public void EncodeResponse_KeepsAShallowerContextMaxDepth()
    {
        // 序列化上下文把深度上限设得比 64 小时照它：与按同一个上下文读请求时的层数相同
        var descriptor = DescriptorOf(new JsonSerializerOptions { MaxDepth = 8 });

        Assert.False(Fails(descriptor, new CheckedResponse { Nest = DepthNode.Make(7) }));
        Assert.True(Fails(descriptor, new CheckedResponse { Nest = DepthNode.Make(8) }));

        // 走快速路径的上下文同样照它：快速路径在第 8 层的可空值上写不出、第 9 层由写出器拒绝，按元数据再写一遍与上面相同（ADR-0342）
        var fast = new OperationDescriptor<MeasureOperation, MeasureRequest, MeasureRequest>(new(MeasureOperation.Id), "xihan.test.measure", MeasureJsonContext.Default.MeasureRequest, new MeasureJsonContext(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, MaxDepth = 8 }).MeasureRequest);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(new MeasureRequest(Nest: DepthNode.Make(7)), MeasureJsonContext.Default.MeasureRequest), fast.EncodeResponse(new MeasureRequest(Nest: DepthNode.Make(7))).ToArray());
        Assert.IsType<JsonException>(Assert.Throws<ArgumentException>(() => fast.EncodeResponse(new MeasureRequest(Nest: DepthNode.Make(8)))).InnerException);
    }

    [Fact]
    public void EncodeResponse_WithASerializationOnlyContext_WritesWhatTheFastPathWrites()
    {
        // 只生成快速路径的上下文先照快速路径写：修之前写出用的元数据向解析器为选项副本重新取，这样的上下文给不出，第一次写出即失败（ADR-0342）
        var descriptor = new OperationDescriptor<MeasureOperation, MeasureRequest, MeasureRequest>(new(MeasureOperation.Id), "xihan.test.measure", MeasureJsonContext.Default.MeasureRequest, SerializationOnlyJsonContext.Default.MeasureRequest);
        var text = new MeasureRequest(1.5, DepthNode.Make(3), "<a href='x'>&+\" \u00E9\u2028\u0001\uD83D\uDE00\uFFFD</a>");

        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(text, SerializationOnlyJsonContext.Default.MeasureRequest), descriptor.EncodeResponse(text).ToArray());
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(text, MeasureJsonContext.Default.MeasureRequest), descriptor.EncodeResponse(text).ToArray());

        // 写不出的照旧只抛 ArgumentException：孤立的代理项、NaN
        Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(new MeasureRequest(Label: "a\uD800")));
        Assert.Throws<ArgumentException>(() => descriptor.EncodeResponse(new MeasureRequest(double.NaN)));

        // 要按元数据再写一遍的（64 层、最里层是可空值，或超过 64 层）给不出元数据：抛出解析器的 InvalidOperationException，XGI 入口照旧以 KERNEL_UNEXPECTED_001 结束
        Assert.Throws<InvalidOperationException>(() => descriptor.EncodeResponse(new MeasureRequest(Nest: DepthNode.Make(63))));
        Assert.Throws<InvalidOperationException>(() => descriptor.EncodeResponse(new MeasureRequest(Nest: DepthNode.Make(100))));
    }
}
