// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wasmtime;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.Hosting;
using XiHan.Framework.Plugins.Protocol.Mapping;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Plugins.Wasm.Instances;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Error = XiHan.Framework.Primitives.Error;
using ProtoStatus = XiHan.Framework.Plugins.Protocol.V1.Status;

namespace XiHan.Framework.Plugins.Wasm.Runtime;

/// <summary>
/// 宿主导入 <c>xihan.log</c> / <c>invoke</c> / <c>publish</c>（<c>spec/plugin/wasm.md</c> §4）
/// </summary>
/// <remarks>
/// 读客体内存里的请求，经 <c>xihan_alloc</c> 写回响应；权限要在清单里声明并且已被宿主授予，回调嵌套深度有上限。回调期间管道再次进入同一插件的调用经 <see cref="Pump"/> 回到执行线程上同步完成
/// </remarks>
/// <param name="manifest">插件清单</param>
/// <param name="permissions">宿主授予的权限</param>
/// <param name="host">各插件共用的宿主环境</param>
/// <param name="logger">取当前的日志</param>
internal sealed partial class WasmHostFunctions(Manifest manifest, PluginPermissions permissions, WasmHostContext host, Func<ILogger> logger)
{
    /// <summary>
    /// <c>xihan.log</c> 一条最多读取的字节数
    /// </summary>
    /// <remarks>
    /// 超过的部分不读、不记，另记一条告警（ADR-0186）
    /// </remarks>
    public const int MaxLogBytes = 16 * 1024;

    /// <summary>
    /// 本插件的调用泵：外层调用登记执行线程，回调引发的再入在这条线程上泵出
    /// </summary>
    public WasmCallPump Pump { get; } = new();

    /// <summary>
    /// 回调 <c>Host.Invoke</c> 需要的权限
    /// </summary>
    public const string PipelinePermission = PluginCallbackPermissions.Pipeline;

    /// <summary>
    /// 回调 <c>Host.Publish</c> 需要的权限
    /// </summary>
    public const string MessagingPermission = PluginCallbackPermissions.Messaging;

    /// <summary>
    /// 回调时宿主所用主体的认证方案
    /// </summary>
    public const string PluginScheme = PluginIdentity.Scheme;

    /// <summary>
    /// 回调嵌套深度上限
    /// </summary>
    public const int MaxDepth = 8;

    /// <summary>
    /// 当前回调嵌套深度
    /// </summary>
    /// <remarks>
    /// 调用串行，无需同步
    /// </remarks>
    private int _depth;

    /// <summary>
    /// 当前调用（宿主进入模块的那次导出调用）的截止时间
    /// </summary>
    /// <remarks>
    /// 由 <see cref="RunCall{T}"/> 设置，回调据此约束新调用与发布；没有当前调用（如实例化时的 <c>_initialize</c>）为空
    /// </remarks>
    private DateTimeOffset? _deadline;

    /// <summary>
    /// 当前调用的取消令牌
    /// </summary>
    private CancellationToken _cancellation;

    /// <summary>
    /// 宿主随当前调用交给插件的租户
    /// </summary>
    /// <remarks>
    /// 由 <see cref="RunCall{T}"/> 设置；回调与发布只能带它（ADR-0195）。没有当前调用或当前调用没有租户时为空，回调不能带租户
    /// </remarks>
    private string? _tenant;

    /// <summary>
    /// 当前调用的截止时间
    /// </summary>
    /// <remarks>
    /// 没有当前调用时为空；WASI 的睡眠以它为上限
    /// </remarks>
    public DateTimeOffset? CurrentDeadline => _deadline;

    /// <summary>
    /// 当前调用的取消令牌
    /// </summary>
    public CancellationToken CurrentCancellation => _cancellation;

    /// <summary>
    /// 以一次导出调用的截止时间与取消运行它
    /// </summary>
    /// <remarks>
    /// 期间的导入回调都受这两者约束（<c>spec/plugin/wasm.md</c> §4），只能带 <paramref name="tenant"/> 这个租户（ADR-0195）。调用串行：执行线程上同一时刻只有一次外层调用，再入不经过这里、沿用外层的约束
    /// </remarks>
    /// <typeparam name="T">调用的结果类型</typeparam>
    /// <param name="call">要运行的导出调用</param>
    /// <param name="deadline">这次调用的截止时间</param>
    /// <param name="tenant">宿主随这次调用交给插件的租户；没有时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>调用的结果</returns>
    public T RunCall<T>(Func<T> call, DateTimeOffset deadline, string? tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var (previousDeadline, previousCancellation, previousTenant) = (_deadline, _cancellation, _tenant);
        (_deadline, _cancellation, _tenant) = (deadline, cancellationToken, tenant);
        try
        {
            return call();
        }
        finally
        {
            // 成败都恢复原来的约束，不带到下一次调用
            (_deadline, _cancellation, _tenant) = (previousDeadline, previousCancellation, previousTenant);
        }
    }

    /// <summary>
    /// <c>xihan.log(level, ptr, len)</c>
    /// </summary>
    /// <param name="caller">发起导入调用的客体</param>
    /// <param name="level">级别编号，0 到 5 依次为 Trace 到 Critical</param>
    /// <param name="pointer">文本的地址</param>
    /// <param name="length">文本的字节数</param>
    public void Log(Caller caller, int level, int pointer, int length)
    {
        // 长度由客体给出：越界照旧不记；超过上限只读前面的部分，宿主不为一条日志复制客体的整块内存
        if (length < 0 || pointer < 0 || !TryRead(caller, pointer, Math.Min(length, MaxLogBytes), out var bytes) || pointer + (long)length > (caller.GetMemory("memory")?.GetLength() ?? 0))
        {
            return;
        }

        var current = logger();
        // 超长的照记前面的部分，另外提醒一次
        if (length > MaxLogBytes)
        {
            LogGuestTruncated(current, manifest.Id, length, MaxLogBytes);
        }

        var text = System.Text.Encoding.UTF8.GetString(bytes);
        // 不认识的编号按 Information 记
        LogGuest(current, level switch
        {
            0 => LogLevel.Trace,
            1 => LogLevel.Debug,
            3 => LogLevel.Warning,
            4 => LogLevel.Error,
            5 => LogLevel.Critical,
            _ => LogLevel.Information,
        }, manifest.Id, text);
    }

    /// <summary>
    /// <c>xihan.invoke(ptr, len) -> i64</c>：以插件身份经宿主完整管道调用操作
    /// </summary>
    /// <param name="caller">发起导入调用的客体</param>
    /// <param name="pointer">请求的地址</param>
    /// <param name="length">请求的字节数</param>
    /// <returns>响应的地址与长度；读不到请求或写不出响应时为 0</returns>
    public long Invoke(Caller caller, int pointer, int length)
    {
        // 请求不在内存范围内：没有可处理的内容
        if (!TryRead(caller, pointer, length, out var bytes))
        {
            return 0;
        }

        var request = PluginJsonCodec.Decode<InvokeRequest>(bytes);
        var response = request is null
            ? new InvokeResponse { Status = PluginErrorMapper.ToStatus(Error.Validation(PluginErrors.InvalidModule, PluginMessages.ModuleInvalid, MessageArguments.Of(("id", manifest.Id), ("reason", "xihan.invoke received an invalid InvokeRequest")))) }
            : InvokeCore(request);
        return Write(caller, PluginJsonCodec.Encode(response));
    }

    /// <summary>
    /// <c>xihan.publish(ptr, len) -> i64</c>：经宿主消息发布器发布
    /// </summary>
    /// <param name="caller">发起导入调用的客体</param>
    /// <param name="pointer">请求的地址</param>
    /// <param name="length">请求的字节数</param>
    /// <returns>响应的地址与长度；读不到请求或写不出响应时为 0</returns>
    public long Publish(Caller caller, int pointer, int length)
    {
        // 请求不在内存范围内：没有可处理的内容
        if (!TryRead(caller, pointer, length, out var bytes))
        {
            return 0;
        }

        var request = PluginJsonCodec.Decode<PublishRequest>(bytes);
        var response = new PublishResponse();
        // 请求解析不出：不知道有几项，只交回一个错误
        if (request is null)
        {
            response.Results.Add(PluginErrorMapper.ToStatus(Error.Validation(PluginErrors.InvalidModule, PluginMessages.ModuleInvalid, MessageArguments.Of(("id", manifest.Id), ("reason", "xihan.publish received an invalid PublishRequest")))));
        }
        else
        {
            PublishCore(request, response);
        }

        return Write(caller, PluginJsonCodec.Encode(response));
    }

    /// <summary>
    /// 回调的核心
    /// </summary>
    /// <remarks>
    /// 权限、嵌套深度、宿主容器，然后在当前线程同步等待管道（Wasm 调用本身是同步的）。新调用的截止时间取请求元数据与当前调用中较早者、取消随当前调用；到期不再等待，返回超时（<c>spec/plugin/wasm.md</c> §4）
    /// </remarks>
    /// <param name="request">插件发来的调用请求</param>
    /// <returns>调用的应答；各种拒绝与失败都写在状态里</returns>
    private InvokeResponse InvokeCore(InvokeRequest request)
    {
        // 清单没声明或宿主没授予，缺一样就拒绝
        if (!PluginCallbackPermissions.IsAllowed(manifest, permissions, PipelinePermission))
        {
            return new InvokeResponse { Status = PluginErrorMapper.ToStatus(Error.Denied(PluginErrors.CallbackDenied, PluginMessages.CallbackDenied, MessageArguments.Of(("id", manifest.Id), ("permission", PipelinePermission)))) };
        }

        // 权限之后判租户：插件身份没有租户声明，Tenant 阶段会照单采用元数据里的租户，只能在这里限定为当前调用的租户
        if (PluginCallbackTenants.Check(request.Metadata, manifest.Id, IsCurrentTenant) is { } outside)
        {
            return new InvokeResponse { Status = PluginErrorMapper.ToStatus(outside) };
        }

        // 宿主还没附着到容器：没有管道可用
        if (host.Services is not { } services)
        {
            return new InvokeResponse { Status = PluginErrorMapper.ToStatus(Error.Unavailable(PluginErrors.Unavailable, PluginMessages.ProcessUnavailable, MessageArguments.Of(("id", manifest.Id), ("state", "Resolved")))) };
        }

        // 回调里又回调，层数到上限：不再往下走
        if (_depth >= MaxDepth)
        {
            return new InvokeResponse { Status = PluginErrorMapper.ToStatus(Error.Unavailable(PluginErrors.ResourceExhausted, PluginMessages.SandboxExhausted, MessageArguments.Of(("id", manifest.Id), ("reason", $"callback nesting exceeds {MaxDepth}")))) };
        }

        var (deadline, remaining) = Budget();
        // 当前调用已经到期：不再发起新的调用
        if (remaining <= TimeSpan.Zero)
        {
            return new InvokeResponse { Status = PluginErrorMapper.ToStatus(new Error(KernelErrors.DeadlineExceeded, KernelMessages.DeadlineExceeded)) };
        }

        // 占用一层嵌套；新调用在当前调用到期或被取消时一起取消
        _depth++;
        var timer = new CancellationTokenSource(remaining, host.Clock);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancellation, timer.Token);
        var scope = services.CreateScope();
        Task<OperationResponse>? pending = null;
        try
        {
            // 标记回调流：管道里再次进入本插件的调用据此识别再入，并在本线程等待期间被泵出
            using var flow = Pump.EnterCallback();
            // 宿主以插件身份执行：主体 ID 为清单 ID、方案 Plugin、无声明
            var context = PluginIdentity.CreateContext(scope.ServiceProvider, request.Metadata, manifest.Id, deadline, linked.Token);
            pending = scope.ServiceProvider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, new OperationRequest(request.Operation, request.Payload.Memory)).AsTask();
            var result = Pump.Wait(pending, linked.Token);
            // 外层调用的令牌也带着它的截止时间：截止时间已到时新调用报出的取消按超时交给插件，与不再等待那条路径同一判断
            var outcome = result.Outcome.Error?.Code == KernelErrors.Cancelled && DeadlineReached(timer, deadline)
                ? Result.Failure(new Error(KernelErrors.DeadlineExceeded, KernelMessages.DeadlineExceeded))
                : result.Outcome;
            return new InvokeResponse
            {
                Status = PluginErrorMapper.ToStatus(outcome),
                Payload = result.Outcome.IsSuccess ? ByteString.CopyFrom(result.Payload.Span) : ByteString.Empty,
            };
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // 当前调用到期或被取消：不再等待，新调用按同一令牌自行收尾
            return new InvokeResponse { Status = PluginErrorMapper.ToStatus(Abandoned(timer, deadline)) };
        }
        finally
        {
            // 成败都退出一层；新调用还在后台时等它结束再释放资源
            _depth--;
            ReleaseWhenDone(pending, scope, linked, timer);
        }
    }

    /// <summary>
    /// 发布的核心：权限、元数据的租户、宿主容器、按主题分组批量发布
    /// </summary>
    /// <remarks>
    /// 发布受当前调用的截止时间与取消约束，到期不再等待，尚未完成的各项为超时（<c>spec/plugin/wasm.md</c> §4）。语义同 <c>Host.Publish</c>（<c>invocation.md</c> §5，ADR-0237）：元数据的租户越界即整批不发布，在按元数据建的回调上下文里发布，发布器从上下文补齐信封缺的扩展
    /// </remarks>
    /// <param name="request">插件发来的发布请求</param>
    /// <param name="response">要写入逐项结果的应答</param>
    private void PublishCore(PublishRequest request, PublishResponse response)
    {
        var statuses = new ProtoStatus[request.Envelopes.Count];
        // 清单没声明或宿主没授予：每一项都是这个错误
        if (!PluginCallbackPermissions.IsAllowed(manifest, permissions, MessagingPermission))
        {
            Array.Fill(statuses, PluginErrorMapper.ToStatus(Error.Denied(PluginErrors.CallbackDenied, PluginMessages.CallbackDenied, MessageArguments.Of(("id", manifest.Id), ("permission", MessagingPermission)))));
            response.Results.AddRange(statuses);
            return;
        }

        // 元数据的租户是整批的：越界即一项也不发布，每一项都是这个错误
        if (PluginCallbackTenants.Check(request.Metadata, manifest.Id, IsCurrentTenant) is { } outside)
        {
            Array.Fill(statuses, PluginErrorMapper.ToStatus(outside));
            response.Results.AddRange(statuses);
            return;
        }

        var (deadline, remaining) = Budget();
        // 当前调用已经到期：一项也不发布
        if (remaining <= TimeSpan.Zero)
        {
            Array.Fill(statuses, PluginErrorMapper.ToStatus(new Error(KernelErrors.DeadlineExceeded, KernelMessages.DeadlineExceeded)));
            response.Results.AddRange(statuses);
            return;
        }

        var timer = new CancellationTokenSource(remaining, host.Clock);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancellation, timer.Token);
        var scope = host.Services?.CreateScope();
        Task<IReadOnlyList<Result>>? pending = null;
        try
        {
            // 标记回调流：订阅了该主题的本插件会在发布期间被再次进入
            using var flow = Pump.EnterCallback();
            // 在回调上下文里发布：主体是插件自己，截止时间不晚于当前调用
            using var current = scope is null ? null : PluginMetadata.Enter(PublishContext(scope.ServiceProvider, request.Metadata, deadline, linked.Token));
            var publisher = scope?.ServiceProvider.GetService<IMessagePublisher>();
            // 逐项校验主题与信封，通过的按主题分组、每组一次批量发布；结果按原始位置回填
            var batches = PluginPublishBatches.Collect(request.Envelopes, statuses, publisher is null ? Error.Unavailable(PluginErrors.Unavailable, PluginMessages.MessagingUnavailable, MessageArguments.Of(("id", manifest.Id))) : null, envelope => PluginCallbackTenants.Check(envelope, manifest.Id, IsCurrentTenant));
            foreach (var (topic, indexes, messages) in batches)
            {
                pending = publisher!.PublishManyAsync(topic, messages, linked.Token).AsTask();
                PluginPublishBatches.Scatter(statuses, indexes, Pump.Wait(pending, linked.Token));
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // 到期或被取消：已有结果的保留，还没完成的各项写上原因
            var abandoned = PluginErrorMapper.ToStatus(Abandoned(timer, deadline));
            for (var index = 0; index < statuses.Length; index++)
            {
                statuses[index] ??= abandoned;
            }
        }
        finally
        {
            // 发布还在后台时等它结束再释放资源
            ReleaseWhenDone(pending, scope, linked, timer);
        }

        response.Results.AddRange(statuses);
    }

    /// <summary>
    /// 发布的回调上下文
    /// </summary>
    /// <remarks>
    /// 与 <c>invoke</c> 同一取法：按元数据还原，主体覆盖为插件的清单 ID、方案 Plugin
    /// </remarks>
    /// <param name="scopedServices">回调所在作用域的容器</param>
    /// <param name="metadata">插件随请求带来的元数据；没有时为 <see langword="null"/></param>
    /// <param name="deadline">当前调用的截止时间，发布不晚于它</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>以插件身份发布的调用上下文</returns>
    private InvocationContext PublishContext(IServiceProvider scopedServices, InvocationMetadata? metadata, DateTimeOffset deadline, CancellationToken cancellationToken)
        => PluginIdentity.CreateContext(scopedServices, metadata, manifest.Id, deadline, cancellationToken);

    /// <summary>
    /// 是不是宿主随当前调用交给插件的租户
    /// </summary>
    /// <param name="tenant">租户 ID</param>
    /// <returns>是为真；当前调用没有租户时总为假</returns>
    private bool IsCurrentTenant(string tenant) => _tenant is not null && string.Equals(tenant, _tenant, StringComparison.Ordinal);

    /// <summary>
    /// 当前调用的截止时间与剩余时间
    /// </summary>
    /// <remarks>
    /// 没有当前调用时（实例化期间的 <c>_initialize</c>）按调用时限从现在算
    /// </remarks>
    /// <returns>截止时间与剩余时间；剩余为零或负表示已经到期</returns>
    private (DateTimeOffset Deadline, TimeSpan Remaining) Budget()
    {
        var now = host.Clock.GetUtcNow();
        var deadline = _deadline ?? now + host.Options.CallTimeout;
        return (deadline, deadline - now);
    }

    /// <summary>
    /// 不再等待的回调对应的错误：截止时间到了为超时，否则为外层取消
    /// </summary>
    /// <param name="timer">回调的计时器</param>
    /// <param name="deadline">当前调用的截止时间</param>
    /// <returns>超时或取消的错误</returns>
    private Error Abandoned(CancellationTokenSource timer, DateTimeOffset deadline)
        => DeadlineReached(timer, deadline) ? new Error(KernelErrors.DeadlineExceeded, KernelMessages.DeadlineExceeded) : new Error(KernelErrors.Cancelled, KernelMessages.Cancelled);

    /// <summary>
    /// 回调的截止时间是否已到：回调的计时器已触发，或时钟已过截止时间
    /// </summary>
    /// <remarks>
    /// 不再等待与回调已返回两条路径都用它，外层调用同时被取消也按超时报告（RFC-0004、<c>plugin/wasm.md</c> §4，ADR-0092）。计时器已触发时不再看时钟：定时器可能早于时钟读数到达截止时间
    /// 外层调用的令牌在它的截止时间也会取消，可能先于本地计时器触发：那一刻宿主分不出是外层的截止时间还是外层调用方取消，只能看时钟；回调交给插件的结果不再经过任何中间件归因，这是宿主唯一能判断的地方
    /// </remarks>
    /// <param name="timer">回调的计时器</param>
    /// <param name="deadline">当前调用的截止时间</param>
    /// <returns>已到为真</returns>
    private bool DeadlineReached(CancellationTokenSource timer, DateTimeOffset deadline)
        => timer.IsCancellationRequested || host.Clock.GetUtcNow() >= deadline;

    /// <summary>
    /// 回调用到的作用域与令牌源在它的任务结束后释放
    /// </summary>
    /// <remarks>
    /// 不再等待的回调仍在后台收尾，不能先于它释放；没有任务或任务已结束则立即释放
    /// </remarks>
    /// <param name="pending">回调的任务；还没发起时为 <see langword="null"/></param>
    /// <param name="resources">要释放的作用域与令牌源</param>
    private static void ReleaseWhenDone(Task? pending, params IDisposable?[] resources)
    {
        // 没有任务在用它们：立即释放
        if (pending is null || pending.IsCompleted)
        {
            Release(resources);
            return;
        }

        pending.ContinueWith(static (_, state) => Release((IDisposable?[])state!), resources, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>
    /// 依次释放
    /// </summary>
    /// <param name="resources">要释放的资源，空项跳过</param>
    private static void Release(IDisposable?[] resources)
    {
        foreach (var resource in resources)
        {
            resource?.Dispose();
        }
    }

    /// <summary>
    /// 读客体内存里的一段字节
    /// </summary>
    /// <remarks>
    /// 越界返回假
    /// </remarks>
    /// <param name="caller">发起导入调用的客体</param>
    /// <param name="pointer">起始地址</param>
    /// <param name="length">字节数</param>
    /// <param name="bytes">读出的副本；越界时为空</param>
    /// <returns>读到为真</returns>
    private static bool TryRead(Caller caller, int pointer, int length, out byte[] bytes)
    {
        var memory = caller.GetMemory("memory");
        // 地址与长度由客体给出，先核对在内存范围内
        if (memory is null || pointer < 0 || length < 0 || pointer + (long)length > memory.GetLength())
        {
            bytes = [];
            return false;
        }

        bytes = memory.GetSpan(pointer, length).ToArray();
        return true;
    }

    /// <summary>
    /// 经客体的 <c>xihan_alloc</c> 写回响应，返回 <c>(ptr &lt;&lt; 32) | len</c>
    /// </summary>
    /// <remarks>
    /// 分配失败返回 0
    /// </remarks>
    /// <param name="caller">发起导入调用的客体</param>
    /// <param name="bytes">响应的 UTF-8 JSON 字节</param>
    /// <returns>响应的地址与长度；写不出时为 0</returns>
    private static long Write(Caller caller, byte[] bytes)
    {
        var alloc = caller.GetFunction("xihan_alloc")?.WrapFunc<int, int>();
        var memory = caller.GetMemory("memory");
        // 客体没有导出分配函数或内存：响应没处写
        if (alloc is null || memory is null)
        {
            return 0;
        }

        var pointer = alloc(bytes.Length);
        // 客体没分到内存，或给出的地址越界
        if (pointer <= 0 || pointer + (long)bytes.Length > memory.GetLength())
        {
            return 0;
        }

        bytes.CopyTo(memory.GetSpan(pointer, bytes.Length));
        return ((long)pointer << 32) | (uint)bytes.Length;
    }

    /// <summary>
    /// 记录客体经 <c>xihan.log</c> 写出的一行
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="level">日志级别</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="line">客体写的文本</param>
    [LoggerMessage(Message = "[plugins.{PluginId}] {Line}")]
    private static partial void LogGuest(ILogger logger, LogLevel level, string pluginId, string line);

    /// <summary>
    /// 插件写了超长的一条日志
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="length">原文的字节数</param>
    /// <param name="maxBytes">一条日志最多保留的字节数</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Plugin '{PluginId}' wrote a log entry of {Length} bytes; only the first {MaxBytes} bytes were kept.")]
    private static partial void LogGuestTruncated(ILogger logger, string pluginId, int length, int maxBytes);
}
