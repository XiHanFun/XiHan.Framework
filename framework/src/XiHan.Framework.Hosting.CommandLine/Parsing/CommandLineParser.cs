// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.CommandLine.Parsing;

/// <summary>
/// 命令行记号的解析
/// </summary>
/// <remarks>
/// 第一个非选项记号是命令名，其余非选项记号是位置参数；<c>--name value</c>、<c>--name=value</c> 是选项，后面不跟值的 <c>--flag</c> 记为 <c>true</c>；<c>--</c> 之后全是位置参数。不做类型转换，值一律是字符串
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class CommandLineParser
{
    /// <summary>
    /// 选项前缀
    /// </summary>
    private const string OptionPrefix = "--";

    /// <summary>
    /// 解析
    /// </summary>
    /// <param name="args">命令行参数</param>
    /// <returns>命令名、位置参数与选项；没有命令名时为 <see langword="null"/></returns>
    public static ParsedCommandLine Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? command = null;
        var arguments = new List<string>();
        var options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var optionsEnded = false;
        // 逐个记号处理：选项连同它的值收进选项表，其余是命令名与位置参数
        for (var index = 0; index < args.Count; index++)
        {
            var token = args[index];
            // 单独的 --：之后的记号全部当作位置参数，哪怕以 -- 开头
            if (!optionsEnded && string.Equals(token, OptionPrefix, StringComparison.Ordinal))
            {
                optionsEnded = true;
                continue;
            }

            // 选项：取出名字与值
            if (!optionsEnded && IsOption(token))
            {
                var body = token[OptionPrefix.Length..];
                var separator = body.IndexOf('=', StringComparison.Ordinal);
                string name;
                string value;
                // 写成 --name=value，值里可以再含等号
                if (separator > 0)
                {
                    name = body[..separator];
                    value = body[(separator + 1)..];
                }
                else if (index + 1 < args.Count && !IsOption(args[index + 1]) && !string.Equals(args[index + 1], OptionPrefix, StringComparison.Ordinal))
                {
                    // 下一个记号不是选项就是本选项的值：标志后面要放位置参数时用 --flag=true 或把标志放到最后
                    name = body;
                    value = args[++index];
                }
                else
                {
                    // 后面没有值：当作标志，记成 true
                    name = body;
                    value = "true";
                }

                // 同名选项可以给多次，值按出现的顺序留着
                if (!options.TryGetValue(name, out var values))
                {
                    values = [];
                    options[name] = values;
                }

                values.Add(value);
                continue;
            }

            // 第一个不是选项的记号是命令名
            if (command is null)
            {
                command = token;
            }
            else
            {
                arguments.Add(token);
            }
        }

        return new ParsedCommandLine
        {
            Command = command,
            Arguments = arguments,
            Options = options.ToDictionary(static o => o.Key, static o => (IReadOnlyList<string>)o.Value, StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// 是否为选项记号（<c>--</c> 加至少一个字符）
    /// </summary>
    /// <param name="token">命令行记号</param>
    /// <returns>是选项时为真；单独的 <c>--</c> 不算</returns>
    private static bool IsOption(string token) => token.StartsWith(OptionPrefix, StringComparison.Ordinal) && token.Length > OptionPrefix.Length;
}
