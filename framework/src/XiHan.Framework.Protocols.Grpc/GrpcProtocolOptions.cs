// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Grpc.Methods;

namespace XiHan.Framework.Protocols.Grpc;

/// <summary>
/// gRPC 协议适配器选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Protocols:Grpc</c> 显式读取：<c>Package</c>（protobuf 包名，也是服务路径前缀），<c>Methods:&lt;操作 ID&gt;</c> = <c>Service/Method</c> 显式覆盖推导的方法名
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial record GrpcProtocolOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Protocols:Grpc";

    /// <summary>
    /// protobuf 包名（如 <c>acme.orders</c>）
    /// </summary>
    /// <remarks>
    /// 写进 <c>.proto</c> 的 <c>package</c>，服务路径为 <c>/{package}.{Service}/{Method}</c>；空表示没有包
    /// </remarks>
    public string? Package
    {
        get => field;
        init
        {
            if (value is not null && !PackageName().IsMatch(value))
            {
                throw new ArgumentException($"protobuf package '{value}' must be lower-case identifiers separated by dots.", nameof(value));
            }

            field = value;
        }
    }

    /// <summary>
    /// 显式覆盖
    /// </summary>
    /// <remarks>
    /// 操作 ID → 方法名；未覆盖的操作按 <see cref="GrpcMethodConvention"/> 推导
    /// </remarks>
    public IReadOnlyDictionary<string, GrpcMethodName> Methods
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach (var id in value.Keys)
            {
                OperationId.Validate(id);
            }

            field = value;
        }
    } = new Dictionary<string, GrpcMethodName>(StringComparer.Ordinal);

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <param name="configuration">应用的根配置</param>
    /// <returns>配置里的包名与方法名覆盖；没写的用默认值</returns>
    public static GrpcProtocolOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var methods = new Dictionary<string, GrpcMethodName>(StringComparer.Ordinal);
        // 逐个读显式指定的方法名：键是操作 ID，值是 Service/Method
        foreach (var child in section.GetSection("Methods").GetChildren())
        {
            // 没有值的键（只有子节点）不是覆盖项；写法不对由 Parse 抛出
            if (child.Value is { } text)
            {
                methods[child.Key] = GrpcMethodName.Parse(text);
            }
        }

        return new GrpcProtocolOptions
        {
            Package = string.IsNullOrWhiteSpace(section["Package"]) ? null : section["Package"],
            Methods = methods,
        };
    }

    /// <summary>
    /// 操作最终的方法名：显式覆盖优先，否则按约定推导
    /// </summary>
    /// <param name="contract">操作契约</param>
    /// <returns>覆盖的或按约定推导的方法名</returns>
    public GrpcMethodName MethodFor(OperationContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return Methods.TryGetValue(contract.Id, out var overridden) ? overridden : GrpcMethodConvention.Derive(contract);
    }

    /// <summary>
    /// protobuf 包名的匹配
    /// </summary>
    /// <returns>匹配 protobuf 包名的正则：小写字母、数字与下划线，用点分段</returns>
    [GeneratedRegex(@"^[a-z_][a-z0-9_]*(\.[a-z_][a-z0-9_]*)*\z")]
    private static partial Regex PackageName();
}
