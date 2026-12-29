// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Signing;

/// <summary>
/// 下载时的 <c>Content-Disposition</c>
/// </summary>
/// <remarks>
/// 各签名实现用同一写法，非 ASCII 文件名按 RFC 6266 / RFC 5987 带 <c>filename*</c>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class BlobContentDisposition
{
    /// <summary>
    /// <c>attachment; filename="&lt;ASCII 回退&gt;"; filename*=UTF-8''&lt;百分号编码&gt;</c>
    /// </summary>
    /// <remarks>
    /// ASCII 回退把非 ASCII、引号、反斜杠与控制字符换成下划线
    /// </remarks>
    /// <param name="fileName">浏览器保存时用的文件名，不能为空白</param>
    /// <returns>完整的头值</returns>
    public static string Attachment(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        // 先算 ASCII 回退名给不认 filename* 的旧客户端用：头里放不下或会破坏引号的字符都换成下划线
        var fallback = new StringBuilder(fileName.Length);
        foreach (var ch in fileName)
        {
            fallback.Append(ch is < ' ' or > '~' or '"' or '\\' ? '_' : ch);
        }

        // 原文件名以 UTF-8 百分号编码放进 filename*，认得它的客户端优先取它
        return $"attachment; filename=\"{fallback}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }
}
