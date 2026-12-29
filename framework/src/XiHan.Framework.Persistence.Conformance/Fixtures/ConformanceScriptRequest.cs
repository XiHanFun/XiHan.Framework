// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 套件操作的请求
/// </summary>
/// <param name="Script"><see cref="ConformanceScripts.Add"/> 返回的键</param>
internal sealed record ConformanceScriptRequest(string Script);
