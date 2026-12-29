// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Protocols.Http.Routing;
using XiHan.Framework.Protocols.Http.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Http.Tests;

/// <summary>
/// 操作端点的成功响应在内核管道结束之后写出（ADR-0375）
/// </summary>
/// <remarks>
/// Transaction 阶段在处理器之后才派发与提交：提交失败时调用方拿到的是失败，成功响应不先于提交写出
/// </remarks>
public sealed class ResponseAfterTransactionTests
{
    [Fact]
    public async Task CommitFailing_AfterTheHandlerSucceeded_AnswersTheFailure()
    {
        var (app, client) = await StartAsync(static b => b.UseFeature(FailingCommit.Feature()));
        await using var _ = app;

        using var response = await client.PostAsync("/orders", Json("""{"page":1,"name":"first"}"""));

        // 修之前端点在 Handle 阶段就写出了 201，提交失败的结果写不进已经开始的响应
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(FailingCommit.Code, problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Success_IsWrittenAfterTheTransactionStage_WithTheConventionalStatus()
    {
        var (app, client) = await StartAsync(static b => b.UseFeature(HeaderAfterHandle.Feature()));
        await using var _ = app;

        using var created = await client.PostAsync("/orders", Json("""{"page":1,"name":"first"}"""));
        using var read = await client.GetAsync("/orders/42?page=1");

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("application/json; charset=utf-8", created.Content.Headers.ContentType?.ToString());
        // Transaction 阶段在处理器之后写的响应头还写得进去：响应在它结束之后才开始写出
        Assert.True(created.Headers.Contains(HeaderAfterHandle.Header));
        Assert.True(read.Headers.Contains(HeaderAfterHandle.Header));
        var reply = JsonSerializer.Deserialize(await created.Content.ReadAsByteArrayAsync(), OrdersJsonContext.Default.OrderReply)!;
        Assert.Equal("orders.create", reply.Operation);
        Assert.Equal("first", reply.Name);
    }

    /// <summary>
    /// 启动装配了 HTTP 协议、订单操作与给定特性的测试宿主
    /// </summary>
    /// <param name="configure">追加特性</param>
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(Action<AppBuilder> configure)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpContextAccessor();
        builder.AddXiHan(xihan => configure(xihan.UseFeature<HttpProtocolFeature>().UseFeature<OrdersFeature>()));
        var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanOperations();
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    /// <summary>
    /// JSON 请求体
    /// </summary>
    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
}
