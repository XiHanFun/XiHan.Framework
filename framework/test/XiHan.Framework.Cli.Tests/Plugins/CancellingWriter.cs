// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Tests.Plugins;

/// <summary>
/// 收到第一行输出就取消命令的写入器
/// </summary>
/// <remarks>
/// 用作标准错误：插件进程写出第一行时必然已经启动，此时取消能确定核对正在进行
/// </remarks>
/// <param name="cancellation">要取消的来源</param>
internal sealed class CancellingWriter(CancellationTokenSource cancellation) : StringWriter
{
    /// <inheritdoc />
    public override void WriteLine(string? value)
    {
        base.WriteLine(value);
        cancellation.Cancel();
    }
}
