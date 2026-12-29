// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 什么都不做的作业
/// </summary>
/// <remarks>
/// 只用来让调度在套件宿主里发布作业事件；触发器一年到期一次，用例期间不运行
/// </remarks>
internal sealed class NoopJob : IJob
{
    /// <inheritdoc />
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context) => ValueTask.FromResult(Result.Success());
}
