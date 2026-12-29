// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace KubernetesApp.Endpoints;

/// <summary>
/// 首页：横幅与应答的 Pod
/// </summary>
/// <param name="Banner">横幅文本</param>
/// <param name="Pod">主机名（Pod 名）</param>
public sealed record BannerView(string Banner, string Pod);
