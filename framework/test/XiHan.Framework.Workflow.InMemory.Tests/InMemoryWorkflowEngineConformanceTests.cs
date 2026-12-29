// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Conformance.Engine;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 内存工作流特性通过引擎套件
/// </summary>
/// <remarks>
/// 轮询周期设得很长，由用例主动 <c>PollAsync</c>
/// </remarks>
public sealed class InMemoryWorkflowEngineConformanceTests : WorkflowEngineConformance
{
    /// <inheritdoc />
    /// <remarks>
    /// 内存实现没有事务：写入立即生效，调用方回滚不撤销
    /// </remarks>
    protected override bool JoinsCallerTransaction => false;

    /// <inheritdoc />
    protected override async Task<WorkflowEngineHost> StartAsync(Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null)
    {
        var settings = new List<KeyValuePair<string, string?>>
        {
            new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600"),
            new($"{WorkflowOptions.ConfigurationSection}:LockTimeoutSeconds", "2"),
        };
        if (configuration is not null)
        {
            settings.AddRange(configuration);
        }

        var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryWorkflowFeature>(), settings, configure);
        var poller = host.Services.GetRequiredService<DueBookmarkPoller>();
        return new WorkflowEngineHost(host.Services, ct => poller.PollOnceAsync(100, ct), host);
    }
}
