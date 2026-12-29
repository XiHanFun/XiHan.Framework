// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Cli.Plugins;

/// <summary>
/// 一个用例的结果，<c>--json</c> 输出的一项
/// </summary>
/// <remarks>
/// 成员沿用规范仓库以前的运行器 <c>xihan-conformance plugin --json</c>，解析过它的脚本不用改（ADR-0403）
/// </remarks>
/// <param name="Case">用例名</param>
/// <param name="Passed">是否通过；跳过也为真</param>
/// <param name="Skipped">是否因不适用于这个插件而跳过</param>
/// <param name="Message">没过或跳过的原因（英文）；通过时为 <see langword="null"/>，不写进 JSON</param>
/// <param name="DurationMs">用时，毫秒</param>
internal sealed record PluginCaseResult(
    string Case,
    bool Passed,
    bool Skipped,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message,
    long DurationMs);
