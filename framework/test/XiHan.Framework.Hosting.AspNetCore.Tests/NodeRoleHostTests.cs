// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Hosting.AspNetCore.Tests;

/// <summary>
/// Web 宿主上的节点角色
/// </summary>
/// <remarks>
/// 只有 worker 角色的节点照常被探活，按角色休眠特性、由特性决定登记宿主服务（RFC-0002「节点角色」，ADR-0370）
/// </remarks>
public sealed class NodeRoleHostTests
{
    [Fact]
    public async Task WorkerOnlyNode_ServesTheProbes_AndRunsOnlyTheWorkerFeatures()
    {
        using var output = new StringWriter();
        var web = new StubFeature(TestManifests.Create("xihan.test.web") with { NodeRoles = [NodeRoles.Http] });
        var jobs = new StubFeature(TestManifests.Create("xihan.test.jobs") with { NodeRoles = [NodeRoles.Worker] })
        {
            // 应用自己的宿主服务由特性按本节点角色决定登记与否：内核不管宿主服务的启停
            OnConfigure = context =>
            {
                if (context.NodeRoles.Has(NodeRoles.Worker))
                {
                    context.Services.AddHostedService(_ => new MarkerHostedService(output, "worker-loop"));
                }
            },
        };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>("XiHan:Hosting:Roles:0", NodeRoles.Worker)]);
        builder.AddXiHan(xihan => xihan.UseFeature(web).UseFeature(jobs));
        await using var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanHealth();
        await app.StartAsync();

        var xihan = app.Services.GetRequiredService<App>();
        Assert.Equal([NodeRoles.Worker], xihan.NodeRoles.Roles);
        Assert.Equal(["configure"], web.Events);
        Assert.Equal(["configure", "start"], jobs.Events);
        Assert.True(xihan.Features.Single(static f => f.Manifest.Id == "xihan.test.web").IsDormant);
        Assert.Contains("worker-loop", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await app.GetTestClient().GetAsync(new Uri("/health/ready", UriKind.Relative))).StatusCode);

        await app.StopAsync();

        Assert.Equal(["configure"], web.Events);
        Assert.Equal(["configure", "start", "stop"], jobs.Events);
    }
}
