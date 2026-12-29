// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Workflow.Conformance.Storage;

namespace XiHan.Framework.Workflow.Database.Tests;

/// <summary>
/// 数据库存储与租约锁对 MySQL 通过存储套件
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_MYSQL</c>，未设置即跳过（<see cref="MySqlDatabase"/>），由 CI 的 database 分片运行
/// </remarks>
public sealed class MySqlWorkflowStoreConformanceTests : WorkflowStoreConformance
{
    /// <inheritdoc />
    protected override async Task<WorkflowStoreHost> StartAsync()
    {
        var database = MySqlDatabase.Create();
        var host = await database.StartHostAsync();
        return new WorkflowStoreHost(host.Services, database);
    }
}
