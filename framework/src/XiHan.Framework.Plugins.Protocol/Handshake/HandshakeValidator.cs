// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Plugins.Protocol.Proxies;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using Error = XiHan.Framework.Primitives.Error;
using MessageCatalog = XiHan.Framework.Localization.Abstractions.Messages.MessageCatalog;

namespace XiHan.Framework.Plugins.Protocol.Handshake;

/// <summary>
/// 核对握手响应与目录里的清单（<c>spec/plugin/handshake.md</c> §3）
/// </summary>
internal static class HandshakeValidator
{
    /// <summary>
    /// 校验并整理握手结果
    /// </summary>
    /// <param name="manifest">插件目录里的清单</param>
    /// <param name="response">插件的握手响应</param>
    /// <param name="primitives">宿主的原语层版本</param>
    /// <param name="isolation">宿主承载的隔离方式</param>
    /// <returns>整理好的握手结果；不合格时是说明原因的错误</returns>
    public static Result<HandshakeInfo> Validate(Manifest manifest, HandshakeResponse response, int primitives, PluginIsolation isolation)
    {
        // 插件选的协议版本不在宿主支持的范围内
        if (!PluginProtocol.SupportedVersions.Contains(response.ProtocolVersion))
        {
            return Invalid(manifest.Id, $"protocol version {response.ProtocolVersion} is not supported by the host");
        }

        // 原语层版本必须与宿主相同
        if (response.Primitives != primitives)
        {
            return Mismatch(manifest.Id, $"primitives version {response.Primitives} does not match the host's {primitives}");
        }

        var read = ManifestReader.Read(response.Manifest);
        // 插件交来的清单自己就读不出
        if (!read.TryGetValue(out var declared))
        {
            return Mismatch(manifest.Id, $"the manifest in the handshake is invalid: {read.Error!.Message}");
        }

        // 交来的清单不是插件，或隔离方式与宿主不同
        if (declared.Kind != ManifestKind.Plugin || declared.Isolation != isolation)
        {
            return Mismatch(manifest.Id, $"the manifest in the handshake does not describe a plugin with isolation '{isolation}'");
        }

        // 两份清单都写成规范文本再比，排除空白与成员顺序的差别
        var canonical = ManifestReader.Write(manifest);
        if (!string.Equals(ManifestReader.Write(declared), canonical, StringComparison.Ordinal))
        {
            return Mismatch(manifest.Id, "the manifest in the handshake differs from the manifest file");
        }

        var operations = new List<ProxyOperation>(response.Operations.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ignored = new List<string>();
        // 逐个核对操作：清单里声明过、不重复、契约合法
        foreach (var declaration in response.Operations)
        {
            if (!manifest.Contributes.Operations.Contains(declaration.Id, StringComparer.Ordinal))
            {
                return Mismatch(manifest.Id, $"operation '{declaration.Id}' is not declared in contributes.operations");
            }

            if (!seen.Add(declaration.Id))
            {
                return Mismatch(manifest.Id, $"operation '{declaration.Id}' is declared more than once");
            }

            var operation = ToOperation(declaration);
            // ID、稳定性或 Schema 不合法
            if (!operation.TryGetValue(out var proxy))
            {
                return Mismatch(manifest.Id, operation.Error!.Message);
            }

            operations.Add(proxy);
            // 不认识的暴露面不影响握手，记下来交给载体提醒
            ignored.AddRange(declaration.Expose.Where(static protocol => ToExpose(protocol) == Expose.None).Select(protocol => $"{declaration.Id}: {protocol}"));
        }

        var subscriptions = new List<PluginSubscription>(response.Subscriptions.Count);
        // 逐个核对订阅：主题与方式合法、不重复
        foreach (var subscription in response.Subscriptions)
        {
            if (!TopicName.IsValid(subscription.Topic))
            {
                return Mismatch(manifest.Id, $"subscription topic '{subscription.Topic}' is not valid");
            }

            // 订阅方式：空即竞争消费（协议 v1 加这个字段之前的插件照旧），其他值是声明错误
            if (!PluginSubscriptionModes.TryParse(subscription.Mode, out var mode))
            {
                return Mismatch(manifest.Id, $"subscription '{subscription.Topic}' has an unknown mode '{subscription.Mode}'");
            }

            var item = new PluginSubscription(subscription.Topic, string.IsNullOrEmpty(subscription.MessageType) ? null : subscription.MessageType, mode);
            // 同一（主题，类型）只能声明一次，两种方式各声明一次同样算重复（handshake.md §3 第 5 条）
            if (subscriptions.Any(s => s.Topic == item.Topic && s.MessageType == item.MessageType))
            {
                return Mismatch(manifest.Id, $"subscription '{subscription.Topic}' is declared more than once");
            }

            subscriptions.Add(item);
        }

        var catalogs = new List<MessageCatalog>(response.Catalogs.Count);
        // 整理插件自带的消息目录；没写目录名时用清单 ID 的第二段
        foreach (var catalog in response.Catalogs)
        {
            try
            {
                var name = string.IsNullOrWhiteSpace(catalog.Name) ? manifest.Id.Split('.')[1] : catalog.Name;
                catalogs.Add(new MessageCatalog(name, catalog.Locales.ToDictionary(static l => l.Locale, static l => (IReadOnlyDictionary<string, string>)l.Templates.ToDictionary(static t => t.Key, static t => t.Value, StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase)));
            }
            catch (Exception exception) when (exception is ArgumentException or FrameworkException)
            {
                // 目录名、区域或模板不合法：整次握手失败
                return Mismatch(manifest.Id, $"message catalog '{catalog.Name}' is invalid: {exception.Message}");
            }
        }

        var sdk = response.Sdk is { } info ? $"{info.Name} {info.Version} ({info.Language})".Trim() : string.Empty;
        return new HandshakeInfo(response.ProtocolVersion, canonical, operations, subscriptions, catalogs, sdk) { IgnoredExposures = ignored };
    }

    /// <summary>
    /// 声明 → 契约与 Schema
    /// </summary>
    /// <remarks>
    /// ID、稳定性、暴露面或 Schema 不合法即失败
    /// </remarks>
    /// <param name="declaration">插件声明的操作</param>
    /// <returns>代理操作；不合法时是说明原因的错误</returns>
    private static Result<ProxyOperation> ToOperation(OperationDeclaration declaration)
    {
        // 操作 ID 不合文法
        if (!OperationId.IsValid(declaration.Id))
        {
            return Error.Validation(PluginErrors.HandshakeMismatch, PluginMessages.HandshakeMismatch, MessageArguments.Of(("id", declaration.Id), ("reason", $"operation ID '{declaration.Id}' is not valid")));
        }

        // 没写稳定性按 Stable；写了就必须是协议列出的名字，不接受枚举的数值
        Stability? named = declaration.Stability.ToLowerInvariant() switch
        {
            "" or "stable" => Stability.Stable,
            "preview" => Stability.Preview,
            "experimental" => Stability.Experimental,
            "internal" => Stability.Internal,
            "deprecated" => Stability.Deprecated,
            _ => null,
        };
        if (named is not { } stability)
        {
            return Error.Validation(PluginErrors.HandshakeMismatch, PluginMessages.HandshakeMismatch, MessageArguments.Of(("id", declaration.Id), ("reason", $"stability '{declaration.Stability}' is not valid")));
        }

        var expose = Expose.None;
        // 各暴露面合并成标志位，不认识的名字不起作用
        foreach (var protocol in declaration.Expose)
        {
            expose |= ToExpose(protocol);
        }

        try
        {
            var contract = new OperationContract(declaration.Id)
            {
                Stability = stability,
                Expose = expose,
                Policy = string.IsNullOrEmpty(declaration.Policy) ? null : declaration.Policy,
                Permission = string.IsNullOrEmpty(declaration.Permission) ? null : declaration.Permission,
            };
            // 两份 Schema 都没写就当没有；只写了一份时另一份按 {}
            var schema = string.IsNullOrEmpty(declaration.RequestSchema) && string.IsNullOrEmpty(declaration.ResponseSchema)
                ? null
                : new OperationSchema(
                    string.IsNullOrEmpty(declaration.RequestSchema) ? "{}" : declaration.RequestSchema,
                    string.IsNullOrEmpty(declaration.ResponseSchema) ? "{}" : declaration.ResponseSchema);
            return new ProxyOperation(contract, schema, declaration.Streaming);
        }
        catch (Exception exception) when (exception is ArgumentException or FrameworkException)
        {
            // 契约或 Schema 的构造函数拒绝了声明的值
            return Error.Validation(PluginErrors.HandshakeMismatch, PluginMessages.HandshakeMismatch, MessageArguments.Of(("id", declaration.Id), ("reason", exception.Message)));
        }
    }

    /// <summary>
    /// 暴露面的名字 → 标志位
    /// </summary>
    /// <param name="protocol">协议里的名字，不分大小写</param>
    /// <returns>对应的暴露面；不认识为 <see cref="Expose.None"/></returns>
    private static Expose ToExpose(string protocol) => protocol.ToLowerInvariant() switch
    {
        "http" => Expose.Http,
        "grpc" => Expose.Grpc,
        "mcp" => Expose.Mcp,
        "commandline" => Expose.CommandLine,
        "ai" => Expose.Ai,
        _ => Expose.None,
    };

    /// <summary>
    /// 协议层面的握手失败
    /// </summary>
    /// <param name="id">插件的清单 ID</param>
    /// <param name="reason">哪里不合格，写进错误</param>
    /// <returns>握手不合法的错误</returns>
    private static Error Invalid(string id, string reason)
        => new(PluginErrors.InvalidHandshake, PluginMessages.HandshakeInvalid, MessageArguments.Of(("id", id), ("reason", reason)));

    /// <summary>
    /// 与清单不一致
    /// </summary>
    /// <param name="id">插件的清单 ID</param>
    /// <param name="reason">哪里不一致，写进错误</param>
    /// <returns>握手与清单不一致的错误</returns>
    private static Error Mismatch(string id, string reason)
        => new(PluginErrors.HandshakeMismatch, PluginMessages.HandshakeMismatch, MessageArguments.Of(("id", id), ("reason", reason)));
}
