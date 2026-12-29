// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;

namespace XiHan.Framework.Scheduling.Kubernetes.Leases;

/// <summary>
/// 按 Lease 名记录 API Server 请求失败与恢复的日志
/// </summary>
/// <remarks>
/// 获取、续约与释放的结果都报到这里：被占用（<see cref="SchedulingErrors.LeaseHeld"/>）说明 API Server 照常作答，其余失败按 <c>reason</c> 去重，同一原因第一次记 Warning、持续时记 Debug，原因变了再记 Warning，重新作答时记一条 Information（ADR-0378）。只记正在失败的 Lease，最多 <see cref="Capacity"/> 个
/// </remarks>
internal sealed partial class LeaseFailureLog
{
    /// <summary>
    /// 同时记着失败原因的 Lease 个数上限
    /// </summary>
    internal const int Capacity = 64;

    /// <summary>
    /// 操作：获取
    /// </summary>
    internal const string Acquire = "acquire";

    /// <summary>
    /// 操作：续约
    /// </summary>
    internal const string Renew = "renew";

    /// <summary>
    /// 操作：释放
    /// </summary>
    internal const string Release = "release";

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 保护 <see cref="_failing"/> 的锁
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 正在失败的 Lease 名 → 上一次记下的原因
    /// </summary>
    private readonly Dictionary<string, string> _failing = new(StringComparer.Ordinal);

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="logger">日志</param>
    public LeaseFailureLog(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// 报告一次请求的结果
    /// </summary>
    /// <param name="lease">Lease 名</param>
    /// <param name="operation">操作：<see cref="Acquire"/>、<see cref="Renew"/> 或 <see cref="Release"/></param>
    /// <param name="error">失败时的错误，成功为 <see langword="null"/></param>
    public void Report(string lease, string operation, Error? error)
    {
        // 被占用是 API Server 照常作答后的正常竞争，与成功一样结束这个 Lease 的故障
        if (error is null || string.Equals(error.Code, SchedulingErrors.LeaseHeld, StringComparison.Ordinal))
        {
            bool recovered;
            lock (_lock)
            {
                // 从失败表里移除：移除成功说明之前在失败
                recovered = _failing.Remove(lease);
            }

            // 从失败转为恢复：记一条，原本就正常的不记
            if (recovered)
            {
                LogRecovered(_logger, lease);
            }

            return;
        }

        // 原因里是状态码与 Status 消息或连接异常的消息，令牌只在请求头里，不会出现在这里
        var reason = error.Details is { } details && details.TryGetValue("reason", out var value) && value is string text ? text : error.Message;
        bool repeated;
        lock (_lock)
        {
            // 同一原因只在第一次记 Warning：每个轮询周期一条 Warning 会淹没日志。表满时新 Lease 不记原因，每次都记 Warning，内存仍有界
            repeated = _failing.TryGetValue(lease, out var previous) && string.Equals(previous, reason, StringComparison.Ordinal);
            if (!repeated && (_failing.ContainsKey(lease) || _failing.Count < Capacity))
            {
                _failing[lease] = reason;
            }
        }

        // 同一原因持续失败降为 Debug；第一次或换了原因才记 Warning
        if (repeated)
        {
            LogStillFailing(_logger, operation, lease, error.Code, reason);
        }
        else
        {
            LogFailed(_logger, operation, lease, error.Code, reason);
        }
    }

    /// <summary>
    /// API Server 请求失败（这一种原因第一次）
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="operation">操作：获取、续约或释放</param>
    /// <param name="lease">Lease 名</param>
    /// <param name="errorCode">错误码</param>
    /// <param name="reason">失败的原因</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The API Server request to {Operation} Kubernetes lease '{Lease}' failed with '{ErrorCode}' ({Reason}); repeats of this failure are logged at Debug level until the API Server answers again.")]
    private static partial void LogFailed(ILogger logger, string operation, string lease, string errorCode, string reason);

    /// <summary>
    /// API Server 请求持续以同一原因失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="operation">操作：获取、续约或释放</param>
    /// <param name="lease">Lease 名</param>
    /// <param name="errorCode">错误码</param>
    /// <param name="reason">失败的原因</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "The API Server request to {Operation} Kubernetes lease '{Lease}' still fails with '{ErrorCode}' ({Reason}).")]
    private static partial void LogStillFailing(ILogger logger, string operation, string lease, string errorCode, string reason);

    /// <summary>
    /// API Server 重新作答
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="lease">Lease 名</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "The API Server answers requests for Kubernetes lease '{Lease}' again.")]
    private static partial void LogRecovered(ILogger logger, string lease);
}
