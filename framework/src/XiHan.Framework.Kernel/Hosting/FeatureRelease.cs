// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 释放内核装配过的特性
/// </summary>
/// <remarks>
/// 构建失败与应用释放共用（ADR-0396）：特性在 <see cref="IFeature.Configure"/> 里就可能占住资源，没启动成功的不会走到 <see cref="IHostedFeature.StopAsync"/>
/// </remarks>
internal static class FeatureRelease
{
    /// <summary>
    /// 按装配的相反顺序逐个释放特性
    /// </summary>
    /// <remarks>
    /// 实现 <see cref="IAsyncDisposable"/> 的调用它，否则调用 <see cref="IDisposable"/>，两个都没实现的跳过。一个特性抛出不影响其余的
    /// </remarks>
    /// <param name="features">配置过的特性，按装配顺序</param>
    /// <returns>释放时抛出的异常与对应的清单 ID；全部正常时为空</returns>
    public static async Task<IReadOnlyList<(string FeatureId, Exception Exception)>> RunAsync(IReadOnlyList<IFeature> features)
    {
        var failures = new List<(string FeatureId, Exception Exception)>();
        // 逆装配顺序：依赖者先释放，被依赖者后释放，与停止的次序一致
        for (var i = features.Count - 1; i >= 0; i--)
        {
            var feature = features[i];
            try
            {
                if (feature is IAsyncDisposable asyncDisposable)
                {
                    // 两个接口都实现时用异步的：它能等后台的工作收尾
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else if (feature is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            catch (Exception exception)
            {
                // 记下来交给调用方报告，接着释放其余的特性
                failures.Add((feature.Manifest.Id, exception));
            }
        }

        return failures;
    }
}
