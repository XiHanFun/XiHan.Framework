// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Operations;

/// <summary>
/// 一个操作
/// </summary>
/// <remarks>
/// 接收请求，在 Handle 阶段执行，返回结果。类型即契约，请求与响应类型由源生成器产出 Schema；可恢复失败走 <see cref="Result{T}"/>，不抛异常。实现按作用域从服务容器解析
/// </remarks>
/// <typeparam name="TRequest">请求类型</typeparam>
/// <typeparam name="TResponse">响应类型；成功值不能为 <see langword="null"/></typeparam>
[ApiLevel(Stability.Stable, "5.0")]
public interface IOperation<TRequest, TResponse>
{
    /// <summary>
    /// 执行操作
    /// </summary>
    /// <param name="request">请求对象，内置中间件启用时已通过校验</param>
    /// <param name="context">调用上下文</param>
    /// <returns>成功时为响应对象；可预期的失败返回错误，不抛异常</returns>
    ValueTask<Result<TResponse>> HandleAsync(TRequest request, InvocationContext context);
}
