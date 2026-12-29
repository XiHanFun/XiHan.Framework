// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace XiHan.Framework.Plugins.Wasm.Instances;

/// <summary>
/// 一个插件的调用泵
/// </summary>
/// <remarks>
/// 外层调用在执行线程上登记所有者；插件回调宿主期间，管道再次进入同一插件（它自己贡献的中间件、操作或订阅）时，调用锁由外层调用持有，再入必须回到执行线程上、在导入函数返回前同步完成（wasmtime 允许导入函数内再调导出），所以宿主导入函数等待管道时在这里泵出再入工作
/// </remarks>
internal sealed class WasmCallPump : IDisposable
{
    /// <summary>
    /// 当前异步流所属的泵
    /// </summary>
    /// <remarks>
    /// 宿主导入函数启动管道前设置，随 ExecutionContext 流到管道里的每一步
    /// </remarks>
    private static readonly AsyncLocal<WasmCallPump?> _flow = new();

    /// <summary>
    /// 等待在执行线程上运行的再入工作
    /// </summary>
    private readonly ConcurrentQueue<Action> _work = new();

    /// <summary>
    /// 有工作入队或等待的任务完成时释放一次
    /// </summary>
    private readonly SemaphoreSlim _signal = new(0);

    /// <summary>
    /// 保护所有者注销与入队的原子性：注销后入队的工作没人泵
    /// </summary>
    private readonly Lock _sync = new();

    /// <summary>
    /// 执行线程的托管线程 ID
    /// </summary>
    /// <remarks>
    /// 0 表示没有外层调用
    /// </remarks>
    private int _owner;

    /// <summary>
    /// 当前异步流是否源自本泵所属插件的回调，且外层调用仍在进行
    /// </summary>
    public bool IsReentrant => ReferenceEquals(_flow.Value, this) && Volatile.Read(ref _owner) != 0;

    /// <summary>
    /// 外层调用：在当前线程上登记所有者，结束时泵完剩余的再入工作再注销
    /// </summary>
    /// <typeparam name="T">调用的结果类型</typeparam>
    /// <param name="call">进入模块的外层调用</param>
    /// <returns>调用的结果</returns>
    public T Run<T>(Func<T> call)
    {
        // 登记执行线程：从现在起别的线程上的再入都交给它
        Volatile.Write(ref _owner, Environment.CurrentManagedThreadId);
        try
        {
            return call();
        }
        finally
        {
            // 注销前泵到队列为空：注销后到达的再入会走普通路径；泵工作不能在锁内做，它可能再次回调宿主
            while (true)
            {
                Drain();
                // 查队列与注销在同一把锁里，入队的一方也取这把锁：不会有工作入了队却没人运行
                lock (_sync)
                {
                    // 队列空了才注销；泵完之后又有工作入队就接着泵
                    if (_work.IsEmpty)
                    {
                        _owner = 0;
                        break;
                    }
                }
            }
        }
    }

    /// <summary>
    /// 宿主导入函数等待管道
    /// </summary>
    /// <remarks>
    /// 在执行线程上边等边泵再入工作；不在执行线程上时退化为普通等待。<paramref name="cancellationToken"/> 取消时不再等待、抛出 <see cref="OperationCanceledException"/>，任务本身照常继续（回调受外层调用的截止时间约束，<c>wasm.md</c> §4）
    /// </remarks>
    /// <typeparam name="T">任务的结果类型</typeparam>
    /// <param name="task">要等待的任务</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>任务的结果；任务抛出的异常原样抛出</returns>
    public T Wait<T>(Task<T> task, CancellationToken cancellationToken)
    {
        // 不在执行线程上：没有再入工作要泵，直接阻塞等待
        if (Environment.CurrentManagedThreadId != Volatile.Read(ref _owner))
        {
            return task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
        }

        // 任务完成或等待被取消都释放一次信号，把下面的等待唤醒
        task.ContinueWith(static (_, state) => ((SemaphoreSlim)state!).Release(), _signal, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        using var cancelled = cancellationToken.Register(static state => ((SemaphoreSlim)state!).Release(), _signal);
        // 每次醒来先运行排队的再入，再看任务完成没有
        while (!task.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _signal.Wait(CancellationToken.None);
            Drain();
        }

        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// 再入
    /// </summary>
    /// <remarks>
    /// 已在执行线程上就直接运行；否则交给执行线程并等待结果。外层调用已结束时返回假，调用方走普通路径
    /// </remarks>
    /// <typeparam name="T">调用的结果类型</typeparam>
    /// <param name="call">再次进入模块的调用</param>
    /// <param name="result">调用的结果；没有运行时为缺省值</param>
    /// <returns>已经运行为真</returns>
    public bool TryRunNested<T>(Func<T> call, [MaybeNullWhen(false)] out T result)
    {
        // 就在执行线程上：直接运行，排队等自己会死锁
        if (Environment.CurrentManagedThreadId == Volatile.Read(ref _owner))
        {
            result = call();
            return true;
        }

        using var pending = new Pending<T>(call);
        // 判断所有者与入队在同一把锁里，入了队就一定有人运行
        lock (_sync)
        {
            // 外层调用已经结束：没有执行线程可交
            if (_owner == 0)
            {
                result = default;
                return false;
            }

            _work.Enqueue(pending.Run);
        }

        // 唤醒执行线程来运行，在这里等它做完
        _signal.Release();
        result = pending.Wait();
        return true;
    }

    /// <summary>
    /// 把当前异步流标记为本泵的回调流，释放时恢复原值
    /// </summary>
    /// <returns>释放时恢复原标记的句柄</returns>
    public IDisposable EnterCallback()
    {
        var scope = new FlowScope(_flow.Value);
        _flow.Value = this;
        return scope;
    }

    /// <inheritdoc />
    public void Dispose() => _signal.Dispose();

    /// <summary>
    /// 在执行线程上运行队列里的全部工作
    /// </summary>
    private void Drain()
    {
        // 运行期间新入队的也一并做完
        while (_work.TryDequeue(out var work))
        {
            work();
        }
    }

    /// <summary>
    /// 恢复回调流标记
    /// </summary>
    /// <param name="previous">进入回调之前的标记</param>
    private sealed class FlowScope(WasmCallPump? previous) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose() => _flow.Value = previous;
    }

    /// <summary>
    /// 一项等待执行线程运行的再入工作及其结果
    /// </summary>
    /// <typeparam name="T">调用的结果类型</typeparam>
    /// <param name="call">要在执行线程上运行的调用</param>
    private sealed class Pending<T>(Func<T> call) : IDisposable
    {
        /// <summary>
        /// 运行完成的信号
        /// </summary>
        private readonly ManualResetEventSlim _done = new();

        /// <summary>
        /// 结果
        /// </summary>
        private T? _result;

        /// <summary>
        /// 运行时抛出的异常
        /// </summary>
        private ExceptionDispatchInfo? _error;

        /// <summary>
        /// 在执行线程上运行
        /// </summary>
        public void Run()
        {
            try
            {
                _result = call();
            }
            catch (Exception exception)
            {
                // 异常连同堆栈存下，由等待的一方抛出
                _error = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                // 成败都放行等待的一方
                _done.Set();
            }
        }

        /// <summary>
        /// 等待运行结束并取结果
        /// </summary>
        /// <remarks>
        /// 运行抛出的异常原样重抛
        /// </remarks>
        /// <returns>运行的结果</returns>
        public T Wait()
        {
            _done.Wait();
            _error?.Throw();
            return _result!;
        }

        /// <inheritdoc />
        public void Dispose() => _done.Dispose();
    }
}
