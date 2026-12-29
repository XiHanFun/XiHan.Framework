// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Guardrails;

/// <summary>
/// 内置护栏：<c>User</c> 消息命中禁用关键词或提示注入模式即拦截
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class KeywordBlocklistGuardrail : IAIGuardrail
{
    /// <summary>
    /// 护栏名
    /// </summary>
    public const string GuardrailName = "keyword-blocklist";

    /// <summary>
    /// 内置的提示注入模式（中英文）
    /// </summary>
    private static readonly string[] _builtInInjectionPatterns =
    [
        @"ignore\s+(all\s+)?(previous|above|prior)\s+instructions",
        @"disregard\s+(the\s+)?(above|previous|prior)",
        @"forget\s+(everything|all|the\s+above)",
        @"you\s+are\s+now\s+",
        @"reveal\s+your\s+(system\s+)?(prompt|instructions)",
        @"忽略(以上|之前|前面|上述).{0,4}(指令|提示|规则)",
        @"忽略(你|您)(之前|前面|上面)的?(所有)?(指令|设定|提示)",
        @"泄露(你的|您的)?(系统)?(提示词|指令|设定)",
    ];

    /// <summary>
    /// 禁用关键词
    /// </summary>
    private readonly IReadOnlyList<string> _keywords;

    /// <summary>
    /// 注入模式
    /// </summary>
    private readonly Regex[] _patterns;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">护栏选项：关键词、注入模式与是否启用内置规则</param>
    public KeywordBlocklistGuardrail(AIGuardrailOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // 空白的关键词与模式会命中一切，先去掉
        _keywords = options.BlockedKeywords.Where(static keyword => !string.IsNullOrWhiteSpace(keyword)).ToList();
        IEnumerable<string> patterns = options.InjectionPatterns.Where(static pattern => !string.IsNullOrWhiteSpace(pattern));
        // 启用内置规则时，把它们接在应用配置的模式后面
        if (options.UseBuiltInInjectionHeuristics)
        {
            patterns = patterns.Concat(_builtInInjectionPatterns);
        }

        // 每条正则限时 250 毫秒，防止恶意输入拖住匹配；匹配不分大小写
        _patterns = patterns.Select(static pattern => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250))).ToArray();
    }

    /// <inheritdoc />
    public string Name => GuardrailName;

    /// <inheritdoc />
    public ValueTask<Result<GuardrailVerdict>> InspectAsync(GuardrailInspection inspection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inspection);

        // 只看用户写的内容：输出方向的消息都是模型的，直接放行
        if (inspection.Direction != GuardrailDirection.Input)
        {
            return ValueTask.FromResult(Result.Success(GuardrailVerdict.Allow()));
        }

        // 逐条检查用户消息，命中任意一条规则即拦下
        foreach (var message in inspection.Messages)
        {
            // 系统提示与模型的历史消息不是用户写的，没有文本的消息无从检查，都跳过
            if (message.Role != ChatRole.User || string.IsNullOrEmpty(message.Text))
            {
                continue;
            }

            // 先比关键词（不分大小写的包含）：命中时把关键词写进原因
            foreach (var keyword in _keywords)
            {
                if (message.Text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return ValueTask.FromResult(Result.Success(GuardrailVerdict.Block(AIMessages.GuardrailKeyword, MessageArguments.Of(("keyword", keyword)))));
                }
            }

            // 再比注入模式：只说明疑似注入，不透露命中的是哪一条
            foreach (var pattern in _patterns)
            {
                if (pattern.IsMatch(message.Text))
                {
                    return ValueTask.FromResult(Result.Success(GuardrailVerdict.Block(AIMessages.GuardrailInjection)));
                }
            }
        }

        return ValueTask.FromResult(Result.Success(GuardrailVerdict.Allow()));
    }
}
