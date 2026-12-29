// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 用例表里的一项
/// </summary>
/// <param name="Name">用例名，与规范的用例表相同</param>
/// <param name="Run">在一个新的核对器上执行用例：不符抛 <see cref="PluginCheckException"/>，不适用抛 <see cref="PluginCheckSkippedException"/></param>
internal sealed record PluginVerificationCase(string Name, Func<PluginVerifier, Task> Run);
