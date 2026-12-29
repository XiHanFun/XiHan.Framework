// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Protocols.Http.OpenApi;
using XiHan.Framework.Protocols.Http.Routing;
using XiHan.Framework.Protocols.Http.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Http.Tests;

/// <summary>
/// 按节点角色映射端点
/// </summary>
/// <remarks>
/// 没有 http 角色的节点不映射操作与 OpenAPI，探针照常（RFC-0002「节点角色」，ADR-0370）
/// </remarks>
public sealed class NodeRoleMappingTests
{
    [Fact]
    public async Task WorkerOnlyNode_MapsNoOperationEndpoints_ButKeepsTheProbes()
    {
        var (app, client) = await StartAsync(NodeRoles.Worker);
        await using var _ = app;

        // 映射方法返回空的路由组：加在上面的约定照常可写，路由表里没有任何操作端点
        Assert.Equal(0, OperationEndpoints(app));
        using var body = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(new Uri("/orders", UriKind.Relative), body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/openapi.json", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/health/ready", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task HttpNode_MapsTheOperationsAsBefore()
    {
        var (app, client) = await StartAsync(NodeRoles.Http);
        await using var _ = app;

        Assert.True(OperationEndpoints(app) > 0);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/openapi.json", UriKind.Relative))).StatusCode);
    }

    /// <summary>
    /// 启动只承担给定角色的测试宿主，映射操作、OpenAPI 与探针
    /// </summary>
    /// <param name="role">本节点唯一的角色</param>
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(string role)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>("XiHan:Hosting:Roles:0", role)]);
        builder.AddXiHan(static xihan => xihan.UseFeature<HttpProtocolFeature>().UseFeature<OrdersFeature>());

        var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanOperations().WithMetadata(new object());
        app.MapXiHanOpenApi();
        app.MapXiHanHealth();
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    /// <summary>
    /// 路由表里带操作描述的端点数
    /// </summary>
    private static int OperationEndpoints(WebApplication app)
        => ((IEndpointRouteBuilder)app).DataSources.SelectMany(static source => source.Endpoints).Count(static endpoint => endpoint.Metadata.GetMetadata<OperationDescriptor>() is not null);
}
