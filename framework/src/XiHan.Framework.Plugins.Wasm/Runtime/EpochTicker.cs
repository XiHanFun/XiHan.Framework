// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Wasmtime;

namespace XiHan.Framework.Plugins.Wasm.Runtime;

/// <summary>
/// epoch 计时器：在自己的线程上按间隔递增引擎 epoch，让各实例的截止时间生效
/// </summary>
/// <remarks>
/// 不用线程池：插件的调用同步占着线程池线程，线程池被占满时，靠它计时就中断不了占着它的客体（ADR-0400）。
/// 按真实时间计时，不用注入的时钟：截止时间由引擎按 epoch 判定，假时钟不推进时调用就永远不超时。
/// 刻度按排定的时刻走，迟到的部分从下一次等待里扣掉；整格错过的不补，补上会让刚开始的调用提前超时
/// </remarks>
internal sealed class EpochTicker : IDisposable
{
    /// <summary>
    /// 要递增 epoch 的引擎
    /// </summary>
    private readonly Engine _engine;

    /// <summary>
    /// 递增间隔
    /// </summary>
    private readonly TimeSpan _interval;

    /// <summary>
    /// 停止信号
    /// </summary>
    private readonly ManualResetEvent _stopping = new(false);

    /// <summary>
    /// 计时线程
    /// </summary>
    private readonly Thread _thread;

    /// <summary>
    /// 创建并开始计时
    /// </summary>
    /// <param name="engine">要递增 epoch 的引擎；归调用方，须在本计时器释放之后才释放</param>
    /// <param name="interval">递增间隔；1 毫秒到 2147483647 毫秒</param>
    /// <exception cref="ArgumentOutOfRangeException">间隔超出范围</exception>
    public EpochTicker(Engine engine, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(engine);
        // 等待以整毫秒计：不足 1 毫秒会变成不停空转
        if ((long)interval.TotalMilliseconds is < 1 or > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), interval, "The epoch interval must be between 1 millisecond and 2147483647 milliseconds.");
        }

        _engine = engine;
        _interval = interval;
        // 后台线程：宿主没释放时也不拦着进程退出
        _thread = new Thread(Run) { IsBackground = true, Name = "xihan-wasm-epoch" };
        // 不带调用方的 ExecutionContext：线程与宿主同寿命，带着就一直留住创建时的异步局部值
        _thread.UnsafeStart();
    }

    /// <summary>
    /// 停止计时并等线程退出
    /// </summary>
    /// <remarks>
    /// 返回之后不再访问引擎。线程收到信号立即醒来，不等完当前间隔；可以重复调用
    /// </remarks>
    public void Dispose()
    {
        // 重复释放：线程早已退出
        if (!_thread.IsAlive)
        {
            return;
        }

        _stopping.Set();
        _thread.Join();
        _stopping.Dispose();
    }

    /// <summary>
    /// 计时线程的主体：每到一个刻度递增一次，直到收到停止信号
    /// </summary>
    private void Run()
    {
        var watch = Stopwatch.StartNew();
        var next = _interval;
        var wait = _interval;
        // 等到下一个刻度；等待期间收到停止信号就退出
        while (!_stopping.WaitOne(wait))
        {
            _engine.IncrementEpoch();
            var now = watch.Elapsed;
            next += _interval;
            // 下一个刻度的时刻也过了：错过的不补，从现在重新排
            if (next <= now)
            {
                next = now + _interval;
            }

            wait = next - now;
        }
    }
}
