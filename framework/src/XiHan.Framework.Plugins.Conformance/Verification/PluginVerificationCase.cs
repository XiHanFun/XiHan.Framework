// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 用例表里的一项
/// </summary>
/// <param name="Name">用例名，与 framework-spec 的运行器相同</param>
/// <param name="Run">在一个新的核对器上执行用例：不符抛 <see cref="PluginCheckException"/>，不适用抛 <see cref="PluginCheckSkippedException"/></param>
internal sealed record PluginVerificationCase(string Name, Func<PluginVerifier, Task> Run);
