// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Conformance;

/// <summary>
/// 套件作业：按 <see cref="RecordingJobLog"/> 的开关记录、停留、失败或抛出
/// </summary>
/// <remarks>
/// 运行数据里的 <c>failBeforeAttempt</c>（第几次尝试之前都失败）与 <c>delayMilliseconds</c>（停留多久，响应取消）只作用于这次运行。停留按注入的 <see cref="TimeProvider"/> 计时：套件用手动时钟，作业停在那里直到用例推进时钟或取消
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class RecordingJob : IJob
{
    /// <summary>
    /// 记录
    /// </summary>
    private readonly RecordingJobLog _log;

    /// <summary>
    /// 停留计时用的时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="log">记录与行为开关</param>
    /// <param name="clock">时钟</param>
    public RecordingJob(RecordingJobLog log, TimeProvider clock)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public async ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(context);
        // 停留时长：先取套件的开关，再加上这次运行的数据里要求的
        var stay = _log.Delay;
        if (run.Data["delayMilliseconds"] is JsonValue delay && delay.TryGetValue<int>(out var milliseconds))
        {
            stay += TimeSpan.FromMilliseconds(milliseconds);
        }

        // 先挂上计时器再记录：用例看到记录就推进时钟，计时器若在推进之后才创建，就从推进后的时刻起算、错过这次推进
        var staying = stay > TimeSpan.Zero ? Task.Delay(stay, _clock, context.CancellationToken) : Task.CompletedTask;
        _log.Record(run, context.TryGetBaggage(BaggageKeys.Correlation, out var correlation) ? correlation : null, context.FindOrigin().TryGetValue(out var origin) ? origin : null);
        await staying.ConfigureAwait(false);

        // 数据要求前几次尝试失败：次数没到就返回失败，用来验证重试
        if (run.Data["failBeforeAttempt"] is JsonValue fail && fail.TryGetValue<int>(out var attempt) && run.Attempt < attempt)
        {
            return Error.Conflict("CONFORMANCE_CONFLICT_002", "conformance.job.attempt_failed");
        }

        // 套件要求抛出：验证作业抛出异常时记为失败
        if (_log.Throw)
        {
            throw new InvalidOperationException("The conformance job was asked to throw.");
        }

        return _log.FailWith is { } error ? error : Result.Success();
    }
}
