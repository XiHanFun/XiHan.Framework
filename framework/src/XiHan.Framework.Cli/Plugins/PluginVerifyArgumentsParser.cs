// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Json;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Parsing;
using XiHan.Framework.Plugins.Conformance.Verification;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Plugins;

/// <summary>
/// 把 <c>plugin verify</c> 的命令行选项换成核对的输入
/// </summary>
/// <remarks>
/// 选项不对一律是用法错误 <c>HOSTING_VALIDATION_001</c>，一个插件进程也不起
/// </remarks>
internal static class PluginVerifyArgumentsParser
{
    /// <summary>
    /// <c>--timeout</c> 的上限，秒
    /// </summary>
    private const int MaxTimeoutSeconds = 3600;

    /// <summary>
    /// 严格的 UTF-8 编码器：孤立的代理项编码不成即抛出，不换成 U+FFFD
    /// </summary>
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 解析
    /// </summary>
    /// <param name="commandLine">解析过记号的命令行</param>
    /// <returns>核对的输入；第一处不对的选项为用法错误</returns>
    public static Result<PluginVerifyArguments> Parse(ParsedCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        // 插件目录必填，不缺省成当前目录：核对会启动里面的程序
        if (!commandLine.Option("dir").TryGetValue(out var directory) || string.IsNullOrWhiteSpace(directory))
        {
            return Error.Validation(CommandLineErrors.UsageInvalid, CliMessages.PluginDirRequired);
        }

        var options = new PluginVerificationOptions { PluginDirectory = Path.GetFullPath(directory) };
        if (commandLine.Option("timeout").TryGetValue(out var timeout))
        {
            // 不是数字、不大于 0（含非数）或超过上限
            if (!double.TryParse(timeout, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !(seconds > 0 && seconds <= MaxTimeoutSeconds))
            {
                return Error.Validation(CommandLineErrors.UsageInvalid, CliMessages.PluginTimeoutInvalid, MessageArguments.Of(("max", MaxTimeoutSeconds), ("timeout", timeout)));
            }

            options = options with { Timeout = TimeSpan.FromSeconds(seconds) };
        }

        if (commandLine.Option("config").TryGetValue(out var configuration))
        {
            // 配置节不是对象时插件按协议就要拒绝，用例会整批失败，先在这里指出来
            if (FindJsonProblem(configuration, requireObject: true) is { } problem)
            {
                return Error.Validation(CommandLineErrors.UsageInvalid, CliMessages.PluginConfigInvalid, MessageArguments.Of(("reason", problem)));
            }

            options = options with { ConfigurationJson = configuration };
        }

        var samples = new Dictionary<string, string>(StringComparer.Ordinal);
        // 每个样例写成 <操作>=<json>，在第一个等号处分开；同一个操作给了几次时以最后一次为准
        foreach (var sample in commandLine.OptionValues("sample"))
        {
            var separator = sample.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                return Error.Validation(CommandLineErrors.UsageInvalid, CliMessages.PluginSampleInvalid, MessageArguments.Of(("sample", sample)));
            }

            var operation = sample[..separator];
            var payload = sample[(separator + 1)..];
            if (FindJsonProblem(payload, requireObject: false) is { } problem)
            {
                return Error.Validation(CommandLineErrors.UsageInvalid, CliMessages.PluginSampleJsonInvalid, MessageArguments.Of(("operation", operation), ("reason", problem)));
            }

            samples[operation] = payload;
        }

        // 点名了用例时只跑这些；有一个不认识就整条命令按用法错误退出
        var requested = commandLine.OptionValues("case");
        foreach (var name in requested)
        {
            if (!PluginVerificationCases.All.Any(c => string.Equals(c.Name, name, StringComparison.Ordinal)))
            {
                return Error.Validation(CommandLineErrors.UsageInvalid, CliMessages.PluginCaseUnknown, MessageArguments.Of(("case", name), ("known", string.Join(", ", PluginVerificationCases.All.Select(static c => c.Name)))));
            }
        }

        var cases = requested.Count == 0 ? PluginVerificationCases.All : [.. PluginVerificationCases.All.Where(c => requested.Contains(c.Name, StringComparer.Ordinal))];
        return new PluginVerifyArguments(
            options with
            {
                SampleRequests = samples,
                ExcludedOperations = commandLine.OptionValues("exclude").ToHashSet(StringComparer.Ordinal),
                EnvelopeOperation = commandLine.Option("envelopes").TryGetValue(out var envelopes) ? envelopes : null,
            },
            cases);
    }

    /// <summary>
    /// 找出一段 JSON 文本的问题
    /// </summary>
    /// <param name="text">命令行给的文本</param>
    /// <param name="requireObject">根是否必须是对象</param>
    /// <returns>英文的原因；没有问题为 <see langword="null"/></returns>
    private static string? FindJsonProblem(string text, bool requireObject)
    {
        try
        {
            using var document = JsonDocument.Parse(_strictUtf8.GetBytes(text));
            return requireObject && document.RootElement.ValueKind != JsonValueKind.Object ? "the root must be an object" : null;
        }
        catch (EncoderFallbackException)
        {
            // 文本里有孤立的代理项，编不成 UTF-8
            return "the text has a lone surrogate and cannot be encoded as UTF-8";
        }
        catch (JsonException exception)
        {
            // 不是合法的 JSON
            return exception.Message;
        }
    }
}
