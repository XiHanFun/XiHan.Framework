// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 接收方类型的文法
/// </summary>
/// <remarks>
/// <c>^[a-z][a-z0-9]*(-[a-z0-9]+)*$</c>，最多 <see cref="MaxLength"/> 个字符：小写字母开头，小写字母、数字与单个连字符，不以连字符结尾（<c>spec/protocol/webhooks.md</c>「接收方」）。类型是路由段，也是服务主体的 ID
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class WebhookKind
{
    /// <summary>
    /// 类型的最大长度
    /// </summary>
    public const int MaxLength = 64;

    /// <summary>
    /// 是否合文法
    /// </summary>
    /// <param name="kind">要判定的类型；可以为 <see langword="null"/></param>
    /// <returns>合文法为真</returns>
    public static bool IsValid(string? kind)
    {
        // 先判整体：非空、不超长、小写字母开头、不以连字符结尾
        if (string.IsNullOrEmpty(kind) || kind.Length > MaxLength || kind[0] is < 'a' or > 'z' || kind[^1] == '-')
        {
            return false;
        }

        // 再逐字符判：小写字母、数字，或者前面不是连字符的单个连字符
        for (var index = 1; index < kind.Length; index++)
        {
            var current = kind[index];
            var valid = current is (>= 'a' and <= 'z') or (>= '0' and <= '9') || (current == '-' && kind[index - 1] != '-');
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 核对文法并原样返回
    /// </summary>
    /// <param name="kind">要核对的类型</param>
    /// <returns>原样返回合文法的类型</returns>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 不合文法</exception>
    public static string Validate(string kind)
        => IsValid(kind)
            ? kind
            : throw new ArgumentException($"Webhook kind '{kind}' is invalid: it must start with a lowercase letter, contain only lowercase letters, digits and single hyphens, not end with a hyphen, and be at most {MaxLength} characters long.", nameof(kind));
}
