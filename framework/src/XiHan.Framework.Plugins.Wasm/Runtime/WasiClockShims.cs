// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Wasmtime;

namespace XiHan.Framework.Plugins.Wasm.Runtime;

/// <summary>
/// 替换 WASI 的 <c>poll_oneoff</c> 与 <c>clock_time_get</c>
/// </summary>
/// <remarks>
/// epoch 中断只在客体执行 Wasm 代码时检查，阻塞在宿主函数里的调用中断不了；WASI 里唯一能无限阻塞的是 <c>poll_oneoff</c> 的时钟订阅（睡眠）。这里的实现最多睡到当前调用的截止时间，调用被取消时立即醒来；没睡到订阅的时刻就把 epoch 截止设为当下，客体回到 Wasm 代码即被中断，与计算超时同一个结果（ADR-0186）。
/// 时钟订阅的绝对时刻按本类的 <c>clock_time_get</c> 解释，所以两者一起替换：实时钟取系统时间，单调钟取 <see cref="Stopwatch"/>。文件描述符订阅（插件只有空的 stdin 与预开放的目录）一律立即就绪
/// </remarks>
/// <param name="functions">宿主导入函数，当前调用的截止时间与取消令牌由它给出</param>
/// <param name="host">宿主环境，取调用时限与时钟</param>
internal sealed class WasiClockShims(WasmHostFunctions functions, WasmHostContext host)
{
    /// <summary>
    /// WASI 模块名
    /// </summary>
    public const string Module = "wasi_snapshot_preview1";

    /// <summary>
    /// 订阅结构的字节数
    /// </summary>
    private const int SubscriptionSize = 48;

    /// <summary>
    /// 事件结构的字节数
    /// </summary>
    private const int EventSize = 32;

    /// <summary>
    /// errno：成功
    /// </summary>
    private const int Success = 0;

    /// <summary>
    /// errno：内存地址越界
    /// </summary>
    private const int Fault = 21;

    /// <summary>
    /// errno：参数不合法
    /// </summary>
    private const int Invalid = 28;

    /// <summary>
    /// 实时钟
    /// </summary>
    private const int RealtimeClock = 0;

    /// <summary>
    /// 单调钟
    /// </summary>
    private const int MonotonicClock = 1;

    /// <summary>
    /// <c>poll_oneoff(in, out, nsubscriptions, nevents) -> errno</c>
    /// </summary>
    /// <param name="caller">发起导入调用的客体</param>
    /// <param name="input">订阅数组的地址</param>
    /// <param name="output">写回事件数组的地址</param>
    /// <param name="count">订阅数</param>
    /// <param name="eventsPointer">写回事件数的地址</param>
    /// <returns>WASI 错误码，0 为成功</returns>
    public int PollOneoff(Caller caller, int input, int output, int count, int eventsPointer)
    {
        var memory = caller.GetMemory("memory");
        // 没有订阅的等待不合法
        if (count <= 0)
        {
            return Invalid;
        }

        // 地址都由客体给出：订阅、事件与事件数都要整个落在内存范围内
        if (memory is null || !Fits(memory, input, (long)count * SubscriptionSize) || !Fits(memory, output, (long)count * EventSize) || !Fits(memory, eventsPointer, 4))
        {
            return Fault;
        }

        // 先找立即就绪的：文件描述符订阅、时钟不认识的订阅（以错误事件交回），有就不睡
        var immediate = new List<(long UserData, short Error, byte Type)>();
        var clocks = new List<(long UserData, long WaitNanoseconds)>();
        for (var index = 0; index < count; index++)
        {
            var subscription = input + ((long)index * SubscriptionSize);
            var userData = memory.ReadInt64(subscription);
            var tag = memory.ReadByte(subscription + 8);
            // 不是时钟订阅：1、2 是文件描述符的读写，别的类型不认识
            if (tag != 0)
            {
                immediate.Add((userData, tag is 1 or 2 ? (short)Success : (short)Invalid, tag));
                continue;
            }

            var id = memory.ReadInt32(subscription + 16);
            // 只支持实时钟与单调钟
            if (id is not (RealtimeClock or MonotonicClock))
            {
                immediate.Add((userData, Invalid, 0));
                continue;
            }

            // 时长与时刻是无符号 64 位：超出有符号范围的（全 1 表示永远睡下去）取最大值，不能读成负数当成已经到点
            var timeout = (long)Math.Min(unchecked((ulong)memory.ReadInt64(subscription + 24)), long.MaxValue);
            // 标志最低位为 1 表示绝对时刻：换算成还要等多久，已经过了的不等
            var absolute = (memory.ReadInt16(subscription + 40) & 1) != 0;
            var wait = absolute ? timeout - Now(id) : timeout;
            clocks.Add((userData, wait < 0 ? 0 : wait));
        }

        // 有立即就绪的就不睡，只交回这些
        if (immediate.Count > 0)
        {
            return WriteEvents(memory, output, eventsPointer, immediate);
        }

        // 只有时钟订阅：睡到最早的那个，但不越过当前调用的截止时间
        var earliest = clocks.Min(static c => c.WaitNanoseconds);
        var cap = Cap();
        var fires = earliest <= cap.Ticks * 100;
        var woken = Sleep(fires ? TimeSpan.FromTicks(earliest / 100) : cap);
        if (!fires || woken)
        {
            // 截止时间到了或调用被取消：不报事件，epoch 截止设为当下，客体一回到 Wasm 代码就被中断；
            // 只靠刻度追上截止时间不可靠，计时器的粒度（Windows 上约 15.6 毫秒）会让刻度落后于墙钟
            caller.Store.SetEpochDeadline(0);
            memory.WriteInt32(eventsPointer, 0);
            return Success;
        }

        // 睡到了：同时到点的订阅一起交回
        return WriteEvents(memory, output, eventsPointer, [.. clocks.Where(c => c.WaitNanoseconds <= earliest).Select(static c => (c.UserData, (short)Success, (byte)0))]);
    }

    /// <summary>
    /// <c>clock_time_get(id, precision, time) -> errno</c>
    /// </summary>
    /// <param name="caller">发起导入调用的客体</param>
    /// <param name="id">时钟 ID</param>
    /// <param name="precision">客体要求的精度，不使用</param>
    /// <param name="result">写回读数的地址</param>
    /// <returns>WASI 错误码，0 为成功</returns>
    public static int ClockTimeGet(Caller caller, int id, long precision, int result)
    {
        var memory = caller.GetMemory("memory");
        // 只支持实时钟与单调钟
        if (id is not (RealtimeClock or MonotonicClock))
        {
            return Invalid;
        }

        // 写回的 8 个字节要落在内存范围内
        if (memory is null || !Fits(memory, result, 8))
        {
            return Fault;
        }

        memory.WriteInt64(result, Now(id));
        return Success;
    }

    /// <summary>
    /// 时钟的当前读数（纳秒）
    /// </summary>
    /// <param name="id">时钟 ID：实时钟或单调钟</param>
    /// <returns>纳秒读数</returns>
    private static long Now(int id)
    {
        // 实时钟：1970 年 1 月 1 日（UTC）起的系统时间
        if (id == RealtimeClock)
        {
            return (DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).Ticks * 100;
        }

        // 分两段换算，免得时间戳乘以 10^9 溢出
        var timestamp = Stopwatch.GetTimestamp();
        return (timestamp / Stopwatch.Frequency * 1_000_000_000) + (timestamp % Stopwatch.Frequency * 1_000_000_000 / Stopwatch.Frequency);
    }

    /// <summary>
    /// 这一次最多睡多久
    /// </summary>
    /// <remarks>
    /// 到当前调用的截止时间，没有调用（如实例化时的 <c>_initialize</c>）或截止时间更远时取调用时限
    /// </remarks>
    /// <returns>睡眠的上限，不为负</returns>
    private TimeSpan Cap()
    {
        var callTimeout = host.Options.CallTimeout;
        var remaining = functions.CurrentDeadline is { } deadline ? deadline - host.Clock.GetUtcNow() : callTimeout;
        // 最多睡一个调用时限
        if (remaining > callTimeout)
        {
            remaining = callTimeout;
        }

        return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
    }

    /// <summary>
    /// 在执行线程上睡眠，调用被取消时立即醒来
    /// </summary>
    /// <remarks>
    /// 返回是否因取消而提前醒来
    /// </remarks>
    /// <param name="duration">要睡的时长</param>
    /// <returns>因取消而醒来为真；睡满为假</returns>
    private bool Sleep(TimeSpan duration)
    {
        var cancellation = functions.CurrentCancellation;
        // 进来时就已经取消：不睡
        if (cancellation.IsCancellationRequested)
        {
            return true;
        }

        // 不用等
        if (duration <= TimeSpan.Zero)
        {
            return false;
        }

        // 能取消就等在取消信号上：等到信号即被取消，等到时限即睡满
        if (cancellation.CanBeCanceled)
        {
            return cancellation.WaitHandle.WaitOne(duration);
        }

        Thread.Sleep(duration);
        return false;
    }

    /// <summary>
    /// 写事件与事件数
    /// </summary>
    /// <param name="memory">客体的线性内存</param>
    /// <param name="output">事件数组的地址</param>
    /// <param name="eventsPointer">写回事件数的地址</param>
    /// <param name="events">要交回的事件</param>
    /// <returns>WASI 错误码，总是成功</returns>
    private static int WriteEvents(Memory memory, int output, int eventsPointer, List<(long UserData, short Error, byte Type)> events)
    {
        // 按 WASI 的事件布局逐个写：先清零，再写用户数据、错误码与类型
        for (var index = 0; index < events.Count; index++)
        {
            var target = output + ((long)index * EventSize);
            var (userData, error, type) = events[index];
            memory.GetSpan(target, EventSize).Clear();
            memory.WriteInt64(target, userData);
            memory.WriteInt16(target + 8, error);
            memory.WriteByte(target + 10, type);
        }

        memory.WriteInt32(eventsPointer, events.Count);
        return Success;
    }

    /// <summary>
    /// <paramref name="pointer"/> 起的 <paramref name="length"/> 个字节是否都在线性内存里
    /// </summary>
    /// <param name="memory">客体的线性内存</param>
    /// <param name="pointer">起始地址</param>
    /// <param name="length">字节数</param>
    /// <returns>整段都在内存范围内为真</returns>
    private static bool Fits(Memory memory, long pointer, long length) => pointer >= 0 && pointer + length <= memory.GetLength();
}
