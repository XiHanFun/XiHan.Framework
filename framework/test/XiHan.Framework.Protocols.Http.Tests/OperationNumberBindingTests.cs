// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Protocols.Http.Routing;
using XiHan.Framework.Protocols.Http.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Http.Tests;

/// <summary>
/// 查询串里的小数按目标属性的类型写进载荷
/// </summary>
public sealed class OperationNumberBindingTests
{
    /// <summary>
    /// 以给定查询串绑定计量请求，返回载荷里的一个字段
    /// </summary>
    /// <param name="query">查询串，以 <c>?</c> 开头</param>
    /// <param name="property">要看的字段名</param>
    /// <returns>该字段的 JSON 值</returns>
    private static async Task<JsonElement> BindAsync(string query, string property)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = services };
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.QueryString = new QueryString(query);
        var descriptor = new OperationDescriptor<OrderMeasureOperation, OrderMeasureRequest, OrderMeasureRequest>(new OperationContract("orders.measure") { Expose = Expose.Http }, "xihan.test.orders", OrdersJsonContext.Default.OrderMeasureRequest, OrdersJsonContext.Default.OrderMeasureRequest);

        var bound = await OperationRequestBinder.BindAsync(httpContext, descriptor, CancellationToken.None);

        Assert.True(bound.TryGetValue(out var payload));
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.GetProperty(property).Clone();
    }

    [Theory]
    [InlineData("1e-30", 1e-30)]
    [InlineData("1e300", 1e300)]
    [InlineData("-2.5", -2.5)]
    [InlineData("0.1", 0.1)]
    public async Task Double_KeepsValuesOutsideTheDecimalRange(string text, double expected)
    {
        var value = await BindAsync($"?ratio={text}", "ratio");

        Assert.Equal(JsonValueKind.Number, value.ValueKind);
        Assert.Equal(expected, value.GetDouble());
    }

    [Theory]
    [InlineData("1e-35", 1e-35f)]
    [InlineData("3e38", 3e38f)]
    [InlineData("0.1", 0.1f)]
    public async Task Single_KeepsValuesOutsideTheDecimalRange(string text, float expected)
    {
        var value = await BindAsync($"?weight={text}", "weight");

        Assert.Equal(JsonValueKind.Number, value.ValueKind);
        Assert.Equal(expected, value.GetSingle());
    }

    [Fact]
    public async Task Decimal_KeepsEveryDigit()
        => Assert.Equal("12345678901234567890.123456789", (await BindAsync("?price=12345678901234567890.123456789", "price")).GetRawText());

    [Theory]
    [InlineData("ratio", "NaN")]
    [InlineData("ratio", "1e999")]
    [InlineData("weight", "1e300")]
    [InlineData("price", "1e300")]
    public async Task NumbersJsonCannotCarry_StayText(string property, string text)
    {
        // 留成文本交给反序列化判断，不写出非法的 JSON 数值
        var value = await BindAsync($"?{property}={text}", property);

        Assert.Equal(JsonValueKind.String, value.ValueKind);
        Assert.Equal(text, value.GetString());
    }
}
