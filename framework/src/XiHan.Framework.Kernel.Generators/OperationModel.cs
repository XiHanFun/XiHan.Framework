// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.CodeAnalysis;
using XiHan.Framework.Kernel.Generators.Json;

namespace XiHan.Framework.Kernel.Generators;

/// <summary>
/// 一个待生成的操作：类、契约字段、请求与响应类型及其序列化上下文属性
/// </summary>
internal sealed class OperationModel
{
    /// <summary>
    /// 创建模型
    /// </summary>
    /// <param name="operationType">操作实现类型</param>
    /// <param name="id">操作 ID</param>
    /// <param name="stability">稳定性的整数值</param>
    /// <param name="expose">暴露协议的整数值，按位组合</param>
    /// <param name="policy">策略名；没有声明时为 <see langword="null"/></param>
    /// <param name="permission">权限码；没有声明时为 <see langword="null"/></param>
    /// <param name="readOnly">是否声明为只读</param>
    /// <param name="stepUpMaxAge">二次验证的有效期（秒），0 表示没有要求</param>
    /// <param name="httpRoute">声明的 HTTP 路由；为 <see langword="null"/> 表示按操作 ID 推导</param>
    /// <param name="requestType">请求类型</param>
    /// <param name="responseType">响应类型</param>
    public OperationModel(INamedTypeSymbol operationType, string id, int stability, int expose, string? policy, string? permission, bool readOnly, int stepUpMaxAge, string? httpRoute, ITypeSymbol requestType, ITypeSymbol responseType)
    {
        OperationType = operationType;
        Id = id;
        Stability = stability;
        Expose = expose;
        Policy = policy;
        Permission = permission;
        ReadOnly = readOnly;
        StepUpMaxAge = stepUpMaxAge;
        HttpRoute = httpRoute;
        RequestType = requestType;
        ResponseType = responseType;
    }

    /// <summary>
    /// 是否声明为只读（非标准动词）
    /// </summary>
    public bool ReadOnly { get; }

    /// <summary>
    /// 二次验证的有效期（秒）
    /// </summary>
    /// <remarks>
    /// 0 表示没有要求
    /// </remarks>
    public int StepUpMaxAge { get; }

    /// <summary>
    /// 声明的 HTTP 路由
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 表示按操作 ID 推导
    /// </remarks>
    public string? HttpRoute { get; }

    /// <summary>
    /// 操作实现类型
    /// </summary>
    public INamedTypeSymbol OperationType { get; }

    /// <summary>
    /// 操作 ID
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// 稳定性（枚举整数值）
    /// </summary>
    public int Stability { get; }

    /// <summary>
    /// 暴露的协议（标志整数值）
    /// </summary>
    public int Expose { get; }

    /// <summary>
    /// 策略名
    /// </summary>
    public string? Policy { get; }

    /// <summary>
    /// 权限码
    /// </summary>
    public string? Permission { get; }

    /// <summary>
    /// 请求类型
    /// </summary>
    public ITypeSymbol RequestType { get; }

    /// <summary>
    /// 响应类型
    /// </summary>
    public ITypeSymbol ResponseType { get; }

    /// <summary>
    /// 请求类型所在的序列化上下文
    /// </summary>
    public JsonContextModel? RequestContext { get; set; }

    /// <summary>
    /// 请求类型在上下文 <c>Default</c> 上的属性名
    /// </summary>
    public string? RequestProperty { get; set; }

    /// <summary>
    /// 响应类型所在的序列化上下文
    /// </summary>
    public JsonContextModel? ResponseContext { get; set; }

    /// <summary>
    /// 响应类型在上下文 <c>Default</c> 上的属性名
    /// </summary>
    public string? ResponseProperty { get; set; }

    /// <summary>
    /// 请求 JSON Schema 文本
    /// </summary>
    public string? RequestSchema { get; set; }

    /// <summary>
    /// 响应 JSON Schema 文本
    /// </summary>
    public string? ResponseSchema { get; set; }
}
