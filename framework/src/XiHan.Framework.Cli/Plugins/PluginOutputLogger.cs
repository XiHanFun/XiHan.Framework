// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;

namespace XiHan.Framework.Cli.Plugins;

/// <summary>
/// 把插件的输出逐行写到标准错误
/// </summary>
/// <remarks>
/// 插件进程的 stdout 与 stderr 各由一个后台任务读，两边会同时写；进程结束后还可能有一两行迟到。
/// 释放之后不再写：命令的失败 JSON 必须是标准错误的最后一行
/// </remarks>
/// <param name="error">标准错误的写入器，不归本类释放</param>
internal sealed class PluginOutputLogger(TextWriter error) : ILogger, IDisposable
{
    /// <summary>
    /// 保护写入与释放标记
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 是否已停止转发
    /// </summary>
    private bool _disposed;

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        var line = formatter(state, exception);
        lock (_gate)
        {
            // 迟到的行：命令已经在写结论，丢掉
            if (!_disposed)
            {
                error.WriteLine(line);
            }
        }
    }

    /// <summary>
    /// 停止转发
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}
