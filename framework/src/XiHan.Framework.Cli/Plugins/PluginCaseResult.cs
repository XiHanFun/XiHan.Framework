// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Cli.Plugins;

/// <summary>
/// 一个用例的结果，<c>--json</c> 输出的一项
/// </summary>
/// <remarks>
/// 成员与 framework-spec 的运行器 <c>xihan-conformance plugin --json</c> 相同（ADR-0403）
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
