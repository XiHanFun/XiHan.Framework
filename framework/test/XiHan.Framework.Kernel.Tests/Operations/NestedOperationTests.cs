// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Tests.Fixtures;

namespace XiHan.Framework.Kernel.Tests.Operations;

/// <summary>
/// 同一个调用上下文上先后或嵌套执行几个操作
/// </summary>
/// <remarks>
/// 操作的描述、载荷、请求与响应都放在上下文里：后一个操作不能拿到前一个的，嵌套执行完之后外层的要还在
/// </remarks>
public sealed class NestedOperationTests
{
    /// <summary>
    /// 回声请求的 Schema：重复次数 1 到 5
    /// </summary>
    private static readonly OperationSchema _schema = new(
        """{"$schema":"https://json-schema.org/draft/2020-12/schema","title":"EchoRequest","type":"object","properties":{"text":{"type":["string","null"]},"repeat":{"type":"integer","minimum":1,"maximum":5}}}""",
        """{"$schema":"https://json-schema.org/draft/2020-12/schema","title":"EchoResponse","type":"object"}""");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Execute_InsideAnotherOperation_RunsItsOwnRequest_AndKeepsTheOuterState(bool typed)
    {
        var (provider, app) = await StartAsync();
        await using var _ = provider;
        await using var scope = provider.CreateAsyncScope();
        var context = Hosts.Context(scope.ServiceProvider);
        var invoker = provider.GetRequiredService<IOperationInvoker>();

        string echo;
        if (typed)
        {
            echo = (await invoker.InvokeAsync<EchoRequest, EchoResponse>(context, RelayOperation.Id, new EchoRequest("outer"))).ValueOrThrow().Echo;
        }
        else
        {
            var response = await invoker.InvokeAsync(context, new OperationRequest(RelayOperation.Id, Utf8("""{"text":"outer"}""")));
            Assert.True(response.IsSuccess, response.Error?.ToString());
            echo = ((EchoResponse)context.FindOperationResponse().ValueOrThrow()).Echo;
        }

        Assert.StartsWith("""outer|{"echo":"raw",""", echo, StringComparison.Ordinal);
        Assert.EndsWith("|typed", echo, StringComparison.Ordinal);
        // 外层的中间件在处理器之后还要用：审计的动作、幂等记录的操作
        Assert.Equal(RelayOperation.Id, context.FindOperation().ValueOrThrow().Id);
        Assert.Equal("outer", ((EchoRequest)context.FindOperationRequest().ValueOrThrow()).Text);
        Assert.Equal(!typed, context.FindOperationPayload().HasValue);
        await app.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Invoke_OnAContextUsedBefore_DoesNotSeeThePreviousRequestOrPayload()
    {
        var (provider, app) = await StartAsync();
        await using var _ = provider;
        await using var scope = provider.CreateAsyncScope();
        var context = Hosts.Context(scope.ServiceProvider);
        var invoker = provider.GetRequiredService<IOperationInvoker>();

        // 先类型化、再以载荷：执行的是载荷里的请求，不是前一次的对象
        Assert.Equal("first", (await invoker.InvokeAsync<EchoRequest, EchoResponse>(context, EchoOperation.Id, new EchoRequest("first"))).ValueOrThrow().Echo);
        var second = await invoker.InvokeAsync(context, new OperationRequest(EchoOperation.Id, Utf8("""{"text":"second"}""")));
        Assert.Equal("second", ((EchoResponse)context.FindOperationResponse().ValueOrThrow()).Echo);
        Assert.Contains("\"second\"", Encoding.UTF8.GetString(second.Payload.Span), StringComparison.Ordinal);

        // 先以载荷、再类型化：校验的是这次的请求对象，不是前一次的载荷
        var third = await invoker.InvokeAsync<EchoRequest, EchoResponse>(context, EchoOperation.Id, new EchoRequest("third", Repeat: 9));
        Assert.Equal(KernelErrors.SchemaViolation, third.Error?.Code);
        // 没有执行的这次不留下前一次的响应
        Assert.False(context.FindOperationResponse().HasValue);
        await app.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// 构建并启动装配了回声与转发两个操作的应用
    /// </summary>
    /// <returns>服务提供者与已启动的应用，提供者由用例释放</returns>
    private static async Task<(ServiceProvider Provider, App App)> StartAsync()
    {
        var (provider, app) = Hosts.BuildApp(static b => b.UseFeature(new EchoFeature(schema: _schema, relay: true)));
        await app.StartAsync(CancellationToken.None);
        return (provider, app);
    }

    /// <summary>
    /// UTF-8 字节
    /// </summary>
    /// <param name="json">JSON 文本</param>
    /// <returns>文本的 UTF-8 字节</returns>
    private static ReadOnlyMemory<byte> Utf8(string json) => Encoding.UTF8.GetBytes(json);
}
