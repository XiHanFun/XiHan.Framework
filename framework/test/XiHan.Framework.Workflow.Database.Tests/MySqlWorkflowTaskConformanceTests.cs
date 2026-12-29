// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Conformance.Engine;

namespace XiHan.Framework.Workflow.Database.Tests;

/// <summary>
/// 数据库工作流特性对 MySQL 通过用户任务与外部任务套件
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_MYSQL</c>，未设置即跳过（<see cref="MySqlDatabase"/>），由 CI 的 database 分片运行。时间列是 <c>datetime(6)</c>，持久化按 UTC 存取，到微秒。后台轮询周期设得很长，由用例主动 <c>PollAsync</c>
/// </remarks>
public sealed class MySqlWorkflowTaskConformanceTests : WorkflowTaskConformance
{
    /// <inheritdoc />
    protected override async Task<WorkflowEngineHost> StartAsync(Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null)
    {
        var database = MySqlDatabase.Create();
        var host = await database.StartHostAsync(configuration, configure);
        var poller = host.Services.GetRequiredService<DueBookmarkPoller>();
        return new WorkflowEngineHost(host.Services, ct => poller.PollOnceAsync(100, ct), database);
    }
}
