// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 插件的行为与协议不符
/// </summary>
/// <param name="message">哪一步不符、期望什么、得到什么（英文）</param>
internal sealed class PluginCheckException(string message) : Exception(message);
