// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 测试用计量请求
/// </summary>
/// <remarks>
/// 双精度、单精度与十进制字段，验证查询串里的小数按属性类型绑定
/// </remarks>
/// <param name="Ratio">查询串双精度</param>
/// <param name="Weight">查询串单精度</param>
/// <param name="Price">查询串十进制</param>
internal sealed record OrderMeasureRequest(double Ratio = 0, float Weight = 0, decimal Price = 0);
