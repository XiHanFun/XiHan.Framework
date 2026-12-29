// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Plugins.Conformance.Verification;

namespace XiHan.Framework.Cli.Plugins;

/// <summary>
/// <c>plugin verify</c> 解析好的选项
/// </summary>
/// <param name="Options">被测插件与核对的输入</param>
/// <param name="Cases">要跑的用例，按用例表的顺序，不为空</param>
internal sealed record PluginVerifyArguments(PluginVerificationOptions Options, IReadOnlyList<PluginVerificationCase> Cases);
