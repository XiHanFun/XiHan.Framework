// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Kernel.Diagnostics;

/// <summary>
/// 丢弃所有审计事件的接收器
/// </summary>
internal sealed class NullAuditSink : IAuditSink
{
    /// <summary>
    /// 共享实例
    /// </summary>
    public static NullAuditSink Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
