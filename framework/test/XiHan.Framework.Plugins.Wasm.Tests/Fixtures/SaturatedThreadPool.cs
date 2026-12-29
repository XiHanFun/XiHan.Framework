// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

/// <summary>
/// 占满线程池，直到释放
/// </summary>
/// <remarks>
/// 排进一批只等放行的工作项：空闲线程全被占住，线程池之后补出来的线程也接着被队列里剩下的占住。不改线程池的上下限
/// </remarks>
internal sealed class SaturatedThreadPool : IDisposable
{
    /// <summary>
    /// 排进多少个占位的工作项
    /// </summary>
    /// <remarks>
    /// 线程池没有空闲线程时约每半秒补一个，几秒内用不完
    /// </remarks>
    private const int Blockers = 512;

    /// <summary>
    /// 放行信号
    /// </summary>
    private readonly ManualResetEventSlim _released = new();

    /// <summary>
    /// 排在全部占位之后的工作项是否已经运行
    /// </summary>
    private volatile bool _probed;

    /// <summary>
    /// 从现在起占满线程池
    /// </summary>
    public SaturatedThreadPool()
    {
        for (var index = 0; index < Blockers; index++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static pool => pool._released.Wait(), this, preferLocal: false);
        }

        // 全局队列先进先出：它运行了就说明前面的占位都已出队，还有空闲线程
        ThreadPool.UnsafeQueueUserWorkItem(static pool => pool._probed = true, this, preferLocal: false);
    }

    /// <summary>
    /// 是否一直占满：普通工作项从那时起一个也没轮到
    /// </summary>
    public bool IsHeld => !_probed;

    /// <summary>
    /// 放行全部占位，线程池恢复
    /// </summary>
    /// <remarks>
    /// 不释放信号本身：占位的线程可能还没醒来
    /// </remarks>
    public void Dispose() => _released.Set();
}
