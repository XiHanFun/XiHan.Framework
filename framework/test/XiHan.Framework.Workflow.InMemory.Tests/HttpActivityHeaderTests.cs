// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// <c>Http</c> 活动 <c>Headers</c> 里描述正文的头随正文发出
/// </summary>
public sealed class HttpActivityHeaderTests
{
    [Fact]
    public async Task ContentHeaders_AreSentWithTheBody()
    {
        var sent = await SendAsync(
            new JsonObject { ["Content-Language"] = "zh-CN", ["Content-Type"] = "application/vnd.orders+json", ["Content-Length"] = "999", ["X-Trace"] = "t1" },
            static node => node.WithProperty(HttpActivity.BodyProperty, new JsonObject { ["id"] = 7 }));

        Assert.Equal("zh-CN", sent["Content-Language"]);
        Assert.Equal("application/vnd.orders+json; charset=utf-8", sent["Content-Type"]);
        Assert.Equal("t1", sent["X-Trace"]);
        Assert.NotEqual("999", sent.GetValueOrDefault("Content-Length"));
    }

    [Fact]
    public async Task ContentTypeProperty_WinsOverTheHeader()
    {
        var sent = await SendAsync(
            new JsonObject { ["content-type"] = "text/plain" },
            static node => node.WithProperty(HttpActivity.BodyProperty, "<a/>").WithProperty(HttpActivity.ContentTypeProperty, "application/xml"));

        Assert.Equal("application/xml; charset=utf-8", sent["Content-Type"]);
    }

    [Fact]
    public async Task ContentHeaders_WithoutABody_AreNotSent()
    {
        var sent = await SendAsync(new JsonObject { ["Content-Type"] = "application/json" }, static _ => { });

        Assert.DoesNotContain("Content-Type", sent.Keys, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 跑一个带这些请求头的 <c>Http</c> 节点，返回实际发出的请求头与正文头
    /// </summary>
    /// <param name="headers"><c>Headers</c> 属性</param>
    /// <param name="configure">追加的节点属性</param>
    /// <returns>头名到头值</returns>
    private static async Task<Dictionary<string, string>> SendAsync(JsonObject headers, Action<WorkflowNodeBuilder> configure)
    {
        var handler = new RecordingHandler();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryWorkflowFeature>(),
            [new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600")],
            services => services.AddSingleton(new WorkflowHttpClient(new HttpClient(handler))));
        var definition = WorkflowDefinitionBuilder.Create(new WorkflowName("http-headers"))
            .AddStart()
            .AddNode("call", new ActivityType(ActivityTypes.Http), configure: node => configure(node
                .WithProperty(HttpActivity.UrlProperty, "https://api.test/orders")
                .WithProperty(HttpActivity.MethodProperty, "POST")
                .WithProperty(HttpActivity.HeadersProperty, headers)))
            .AddEnd()
            .AddTransition("start", "call").AddTransition("call", "end")
            .Build();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>();
            var created = (await catalog.CreateAsync(definition, CancellationToken.None)).ValueOrThrow();
            (await catalog.PublishAsync(created.Id, CancellationToken.None)).ValueOrThrow();
        }

        await using var run = host.Services.CreateAsyncScope();
        var instance = (await run.ServiceProvider.GetRequiredService<IWorkflowEngine>().StartAsync(new WorkflowStartRequest { Name = new WorkflowName("http-headers") }, CancellationToken.None)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Completed, instance.Status);
        return handler.Headers;
    }

    /// <summary>
    /// 记下请求头并答 200 的处理器
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        /// <summary>
        /// 收到的请求头与正文头
        /// </summary>
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            foreach (var (name, values) in request.Headers.NonValidated.Concat(request.Content?.Headers.NonValidated ?? default))
            {
                Headers[name] = values.ToString();
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
