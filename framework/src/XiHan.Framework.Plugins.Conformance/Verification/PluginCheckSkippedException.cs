// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 用例不适用于这个插件
/// </summary>
/// <remarks>
/// 例如插件没有声明订阅。跳过不算失败
/// </remarks>
/// <param name="reason">不适用的原因（英文）</param>
internal sealed class PluginCheckSkippedException(string reason) : Exception(reason);
