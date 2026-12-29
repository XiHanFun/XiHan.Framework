// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 能力包入口
/// </summary>
/// <remarks>
/// 一个实例对应一份清单；通过 <see cref="AppBuilder.UseFeature{TFeature}()"/> 显式加入，内核不扫描、不推断。
/// 在 <see cref="Configure"/> 里就占住资源的特性实现 <see cref="IAsyncDisposable"/> 或 <see cref="IDisposable"/>（两个都实现时只调前者）：配置过的特性由内核释放一次，构建失败时随构建释放，否则随 <see cref="App"/> 释放，启动失败、没有停止过的也一样；正常停止时排在停止之后，要能接在 <see cref="IHostedFeature.StopAsync"/> 后面调用（ADR-0396）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IFeature
{
    /// <summary>
    /// 清单
    /// </summary>
    /// <remarks>
    /// 当前由特性手写；生成此属性的源生成器顺延（RFC-0002），<c>[Capability]</c> 特性随生成器一起提供（ADR-0135）
    /// </remarks>
    Manifest Manifest { get; }

    /// <summary>
    /// 注册服务、贡献中间件、读取绑定
    /// </summary>
    /// <remarks>
    /// 在依赖解析完成后、按拓扑顺序调用
    /// </remarks>
    /// <param name="context">装配上下文：服务集合、配置、管道与已解析的绑定</param>
    void Configure(FeatureContext context);
}
