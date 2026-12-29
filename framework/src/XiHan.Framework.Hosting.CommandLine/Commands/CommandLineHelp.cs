// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.CommandLine.Commands;

/// <summary>
/// 帮助文本：用法行、命令列表（按名字排序）与操作简写的说明，文案按当前区域渲染
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class CommandLineHelp
{
    /// <summary>
    /// 写帮助
    /// </summary>
    /// <param name="writer">帮助写到的写入器</param>
    /// <param name="commands">已登记的全部命令</param>
    public static async Task WriteAsync(TextWriter writer, IEnumerable<ICommand> commands)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(commands);
        await writer.WriteLineAsync(CommandLineMessages.Usage.L(("program", ProgramName()))).ConfigureAwait(false);
        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync(CommandLineMessages.Commands.L()).ConfigureAwait(false);
        foreach (var command in commands.OrderBy(static c => c.Name, StringComparer.Ordinal))
        {
            await writer.WriteLineAsync($"  {command.Name,-14}{command.DescriptionKey.L()}").ConfigureAwait(false);
        }

        await writer.WriteLineAsync("  " + CommandLineMessages.OperationShorthand.L()).ConfigureAwait(false);
    }

    /// <summary>
    /// 用法行里的程序名：可执行文件名，取不到时用进程友好名
    /// </summary>
    /// <returns>程序名，不含扩展名</returns>
    private static string ProgramName()
    {
        var path = Environment.ProcessPath;
        return string.IsNullOrEmpty(path) ? AppDomain.CurrentDomain.FriendlyName : Path.GetFileNameWithoutExtension(path);
    }
}
