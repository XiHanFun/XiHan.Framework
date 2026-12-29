// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Plugins.Protocol.Mapping;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Error = XiHan.Framework.Primitives.Error;
using ProtoBinding = XiHan.Framework.Plugins.Protocol.V1.Binding;

namespace XiHan.Framework.Plugins.Protocol.Hosting;

/// <summary>
/// 组装 <c>Configure</c> 请求
/// </summary>
/// <remarks>
/// 进程外与 Wasm 宿主共用（<c>spec/plugin/lifecycle.md</c> §2，ADR-0260）。工作目录在组装时备好，备不出来按配置这一步失败处理。绑定与内核按同一套来源解析（ADR-0268），连同属性一起下发（ADR-0285），下发之前核对必需、类型与整个请求的大小（ADR-0292）
/// </remarks>
internal static partial class PluginConfigureRequests
{
    /// <summary>
    /// 整个请求按 protobuf 二进制编码的字节数上限
    /// </summary>
    /// <remarks>
    /// gRPC 缺省消息上限（4194304）的一半：余量留给 Wasm 载体，它写进客体内存的是同一个请求的 proto3 JSON 文本，比二进制编码长。两种载体都按二进制编码的大小核对，同一份配置与绑定在两种载体上结果相同（ADR-0292）
    /// </remarks>
    public const int MaxBytes = 2097152;

    /// <summary>
    /// 备好这个插件的工作目录，再组装请求
    /// </summary>
    /// <remarks>
    /// 工作目录建不出来，或缺省的根不是本用户私有的（ADR-0207），返回 <c>PLUGINS_UNEXPECTED_001</c>：原因只写异常类型，带路径的完整异常进日志。与绑定读不出来同样由调用方按配置这一步失败处理，别的插件与宿主照常启动
    /// </remarks>
    /// <param name="manifest">清单</param>
    /// <param name="configuration">宿主配置</param>
    /// <param name="serviceBindingRoot">应用指定的 Service Binding 根目录；<see langword="null"/> 时取环境变量</param>
    /// <param name="workRoot">工作目录根，每个插件一个子目录</param>
    /// <param name="defaultWorkRoot">没有配置工作目录根、用的是缺省的那个为真，这时要核对它是私有的</param>
    /// <param name="logger">载体的日志器</param>
    /// <returns>可以发出的配置请求；工作目录、配置节或绑定不合格时是说明原因的错误</returns>
    public static Result<ConfigureRequest> Build(Manifest manifest, IConfiguration configuration, string? serviceBindingRoot, string workRoot, bool defaultWorkRoot, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(logger);
        string workDirectory;
        try
        {
            workDirectory = PluginWorkDirectories.Prepare(workRoot, manifest.Id, defaultWorkRoot);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 位置上是文件、没有权限、磁盘满，或缺省的根不私有：只让这个插件失败，异常穿出去会连宿主一起启动不了
            LogWorkDirectoryUnavailable(logger, manifest.Id, exception);
            return Failed(manifest.Id, $"the work directory cannot be prepared ({exception.GetType().FullName})");
        }

        return Build(manifest, configuration, serviceBindingRoot, workDirectory, logger);
    }

    /// <summary>
    /// 配置节 JSON、已授予权限、清单声明的绑定与工作目录
    /// </summary>
    /// <remarks>
    /// <para>清单没有声明配置节时配置为 <c>{}</c>；配置节的键或值里有孤立的代理项时不发、返回 <c>PLUGINS_UNEXPECTED_001</c>，排在绑定之前（RFC-0001「写出与转交」，ADR-0315）。已授予权限等于清单的 <c>permissions</c>（缺一项就过不了预检）。</para>
    /// <para>绑定在每次组装时经内核的 <see cref="BindingResolver"/> 解析一遍：先读 Service Binding 目录、再读配置节 <c>XiHan:Bindings</c>，同名时配置整体覆盖目录。只读、只下发清单声明的绑定（能不能声明由预检的 <c>binding:&lt;名&gt;</c> 授予把关，ADR-0177）；类型是清单声明的（来源声明了别的类型即失败）；属性取内核解析结果的 <see cref="BindingValue.Properties"/>，原样写进 <c>Binding.properties</c>，只有属性、没有主值的绑定照常下发、主值为空；可选的绑定主值与属性都没有时不下发并记警告（ADR-0285）。</para>
    /// <para>按清单的顺序逐个核对：<see cref="BindingRules.FindViolation"/>（必需的绑定没有能下发的内容、来源声明的类型与清单不同），再 <see cref="PluginBindingProperties.FindViolation"/>（属性名不合文法、属性多于 <see cref="PluginBindingProperties.MaxCount"/> 个或合计超过 <see cref="PluginBindingProperties.MaxBytes"/> 字节），最后是主值与属性值里的孤立代理项（ADR-0321）；全部合格之后整个请求按二进制编码超过 <see cref="MaxBytes"/> 字节也不发。不合时返回 <c>PLUGINS_UNEXPECTED_001</c>，不少发、不截断；错误与日志只带绑定名、类型名与上限的数字，不带属性名与任何值（ADR-0292）。</para>
    /// <para>清单声明的绑定读失败返回 <c>PLUGINS_UNEXPECTED_001</c>（原因只写异常类型，完整异常进日志），绑定目录超过内核的大小或文件数上限同样返回它（原因是带绑定名与上限的固定文本，ADR-0292、ADR-0301），不当成「没有绑定」少给：由调用方按配置这一步失败处理。根目录不存在不是失败。</para>
    /// </remarks>
    /// <param name="manifest">清单</param>
    /// <param name="configuration">宿主配置</param>
    /// <param name="serviceBindingRoot">应用指定的 Service Binding 根目录（<see cref="FeatureContext.ServiceBindingRoot"/>）；<see langword="null"/> 时取环境变量 <c>SERVICE_BINDING_ROOT</c></param>
    /// <param name="workDirectory">宿主为这个插件准备的工作目录</param>
    /// <param name="logger">载体的日志器</param>
    /// <returns>可以发出的配置请求；不合格时是说明原因的错误</returns>
    public static Result<ConfigureRequest> Build(Manifest manifest, IConfiguration configuration, string? serviceBindingRoot, string workDirectory, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(workDirectory);
        ArgumentNullException.ThrowIfNull(logger);
        // 没有声明配置节就下发空对象
        string? section = "{}";
        if (manifest.Contributes.Config is { } config && !PluginJson.TrySerializeSection(configuration.GetSection(config.Section), out section))
        {
            // 配置节先于绑定核对：写不出就不发，与绑定读不出同一条失败路径；原因是固定文本，不带键与值（配置里常有密钥）
            return Rejected(manifest.Id, "the configuration has a lone surrogate and cannot be encoded as UTF-8", logger);
        }

        var request = new ConfigureRequest
        {
            Configuration = section,
            WorkDirectory = workDirectory,
        };
        request.GrantedPermissions.AddRange(manifest.Permissions);
        // 声明了绑定才去读绑定的来源
        if (manifest.Bindings.Count > 0)
        {
            var bindings = BuildBindings(manifest, configuration, serviceBindingRoot, logger);
            // 有一个绑定不合格，整个请求都不发
            if (!bindings.TryGetValue(out var delivered))
            {
                return bindings.Error!;
            }

            request.Bindings.AddRange(delivered);
        }

        // 逐个绑定都合格之后核对整个请求：每个绑定都在上限之内，加起来仍可能超过 gRPC 的消息上限；配置节本身也可能很大
        if (request.CalculateSize() > MaxBytes)
        {
            return Rejected(manifest.Id, string.Create(CultureInfo.InvariantCulture, $"the configure request exceeds {MaxBytes} bytes"), logger);
        }

        return request;
    }

    /// <summary>
    /// 解析、核对并组装清单声明的绑定
    /// </summary>
    /// <remarks>
    /// 按清单的顺序；不合时为 <c>PLUGINS_UNEXPECTED_001</c>
    /// </remarks>
    /// <param name="manifest">插件清单</param>
    /// <param name="configuration">宿主配置</param>
    /// <param name="serviceBindingRoot">Service Binding 根目录；<see langword="null"/> 时取环境变量</param>
    /// <param name="logger">日志</param>
    /// <returns>要下发的绑定；不合格时是说明原因的错误</returns>
    private static Result<List<ProtoBinding>> BuildBindings(Manifest manifest, IConfiguration configuration, string? serviceBindingRoot, ILogger logger)
    {
        IReadOnlyDictionary<string, BindingValue> resolved;
        try
        {
            // 与内核同一个解析器、同一个根：配置插件的这一刻解析，重启或运行期加载的插件拿到的是此刻的值（配置节也是此刻读的）
            // 只读清单声明的那几个：别的绑定读不出来不关这个插件的事，宿主也不为它去读别人的凭据
            resolved = BindingResolver.Resolve(configuration, serviceBindingRoot, manifest.Bindings.Select(static binding => binding.Name).ToArray());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 目录在、却读不出来（权限、轮换到一半的挂载）：少给一个绑定会让插件带着缺的连接启动，所以让这一步失败
            // 错误里只写异常类型：异常消息带着挂载路径，完整异常只进日志
            LogBindingsUnreadable(logger, manifest.Id, exception);
            return Failed(manifest.Id, exception.GetType().FullName!);
        }
        catch (BindingTooLargeException exception)
        {
            // 绑定目录超过内核的大小或文件数上限：与读失败同样处理；原因只带绑定名与上限，文件名就是属性名，这时还没核对它的文法，不写出来
            // 根目录下的绑定数不会超：只读点了名的绑定时内核不数它（RFC-0016 第 10 条）
            var reason = exception.Limit switch
            {
                BindingLimit.FileBytes => string.Create(CultureInfo.InvariantCulture, $"a file of binding '{exception.Binding}' exceeds {BindingResolver.MaxFileBytes} bytes"),
                BindingLimit.TotalBytes => string.Create(CultureInfo.InvariantCulture, $"the files of binding '{exception.Binding}' exceed {BindingResolver.MaxBindingBytes} bytes"),
                BindingLimit.FileCount => string.Create(CultureInfo.InvariantCulture, $"binding '{exception.Binding}' has more than {BindingResolver.MaxBindingFiles} files"),
                _ => throw new InvalidOperationException("The binding limit is not known.", exception),
            };
            return Rejected(manifest.Id, reason, logger);
        }

        var delivered = new List<ProtoBinding>(manifest.Bindings.Count);
        // 按清单顺序逐个核对，合格一个组装一个
        foreach (var binding in manifest.Bindings)
        {
            var value = resolved.TryGetValue(binding.Name, out var found) ? found : null;

            // 一个绑定核对完再核对下一个：先有没有与类型（必需的没有内容、来源声明了别的类型），再属性；报清单顺序里的第一处
            if (BindingRules.FindViolation(binding, value).TryGetValue(out var violation))
            {
                return Rejected(manifest.Id, violation, logger);
            }

            if (value is null)
            {
                // 可选的绑定两种来源都没给：不下发，插件自己决定没有它怎么办
                continue;
            }

            if (!BindingRules.HasContent(value))
            {
                // 可选的绑定来源里只有类型（或一个空目录）：没有任何能交给插件的内容，这个绑定对插件等于没有
                LogBindingWithoutContent(logger, binding.Name, manifest.Id);
                continue;
            }

            // 属性名不合文法或超过上限：让配置这一步失败，不少发也不截断——插件带着缺的凭据启动比启动失败更难查
            // 原因只带绑定名与上限的数字，属性名与值都不进错误和日志
            if (PluginBindingProperties.FindViolation(binding.Name, value.Properties).TryGetValue(out var reason))
            {
                return Rejected(manifest.Id, reason, logger);
            }

            // 主值与属性值有孤立的代理项：gRPC 载体的 protobuf 编码把它换成 U+FFFD，插件拿到的是另一个凭据；排在字节数之后（ADR-0321）。
            // 属性名的文法只有 ASCII，不用另判
            if ((value.Value is { } main && UnicodeText.HasLoneSurrogate(main)) || value.Properties.Values.Any(static property => UnicodeText.HasLoneSurrogate(property)))
            {
                return Rejected(manifest.Id, $"binding '{binding.Name}' has a lone surrogate and cannot be encoded as UTF-8", logger);
            }

            // 类型已核对过：来源声明的与清单相同，或来源没声明，下发的都是清单的类型；只有属性、没有主值的绑定主值写空
            var proto = new ProtoBinding { Name = binding.Name, Type = binding.Type, Value = value.Value ?? string.Empty };
            foreach (var (name, property) in value.Properties)
            {
                // 与内核交给特性的是同一份：属性名区分大小写、原样下发，目录来源的 uri 既是主值也在属性里
                proto.Properties.Add(name, property);
            }

            delivered.Add(proto);
        }

        return delivered;
    }

    /// <summary>
    /// 配置这一步失败：<c>PLUGINS_UNEXPECTED_001</c>，阶段 <c>configure</c>
    /// </summary>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="reason">失败的原因，不带键、值与路径</param>
    /// <returns>配置这一步失败的错误</returns>
    private static Error Failed(string pluginId, string reason)
        => Error.Unexpected(PluginErrors.Unexpected, PluginMessages.ProcessFailed, MessageArguments.Of(("id", pluginId), ("phase", "configure"), ("reason", reason)));

    /// <summary>
    /// 请求不能发出：记一条 Error，按配置这一步失败处理
    /// </summary>
    /// <remarks>
    /// <paramref name="reason"/> 是固定的英文文本，只带绑定名、类型名与上限的数字
    /// </remarks>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="reason">请求为什么不能发出</param>
    /// <param name="logger">日志</param>
    /// <returns>配置这一步失败的错误</returns>
    private static Error Rejected(string pluginId, string reason, ILogger logger)
    {
        LogConfigureRejected(logger, pluginId, reason);
        return Failed(pluginId, reason);
    }

    /// <summary>
    /// 记录工作目录备不出来
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exception">异常，带着路径</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Preparing the work directory of plugin {PluginId} failed; the plugin is not configured.")]
    private static partial void LogWorkDirectoryUnavailable(ILogger logger, string pluginId, Exception exception);

    /// <summary>
    /// 记录绑定读不出来
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Resolving the bindings of plugin {PluginId} failed; the plugin is not configured.")]
    private static partial void LogBindingsUnreadable(ILogger logger, string pluginId, Exception exception);

    /// <summary>
    /// 记录一个主值与属性都没有、因此不下发的绑定
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="binding">绑定名</param>
    /// <param name="pluginId">插件 ID</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Binding '{Binding}' declared by plugin {PluginId} has neither a main value (the 'uri' file of a mounted binding, or the 'value' key in configuration) nor any property, and is not delivered.")]
    private static partial void LogBindingWithoutContent(ILogger logger, string binding, string pluginId);

    /// <summary>
    /// 记录配置请求不能发出
    /// </summary>
    /// <remarks>
    /// <c>reason</c> 是固定文本，只带绑定名、类型名与上限的数字
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="pluginId">插件 ID</param>
    /// <param name="reason">请求为什么不能发出</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The configure request of plugin {PluginId} is not sent: {Reason}; the plugin is not configured.")]
    private static partial void LogConfigureRejected(ILogger logger, string pluginId, string reason);
}
