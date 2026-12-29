// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Formats.Cbor;

namespace XiHan.Framework.Security.WebAuthn;

/// <summary>
/// 解出的证明对象
/// </summary>
/// <param name="Format">证明格式（<c>fmt</c>）</param>
/// <param name="StatementEmpty">证明声明（<c>attStmt</c>）是否为空映射</param>
/// <param name="AuthenticatorData">认证器数据（<c>authData</c>）</param>
internal sealed record AttestationObject(string Format, bool StatementEmpty, byte[] AuthenticatorData)
{
    /// <summary>
    /// 从 CBOR 解出
    /// </summary>
    /// <param name="encoded">证明对象的字节</param>
    /// <param name="result">解出的对象</param>
    /// <returns>不是 CBOR 映射、缺 <c>fmt</c> / <c>attStmt</c> / <c>authData</c> 或有多余字节时为假</returns>
    public static bool TryParse(byte[] encoded, out AttestationObject? result)
    {
        result = null;
        string? format = null;
        bool? statementEmpty = null;
        byte[]? authenticatorData = null;
        try
        {
            var reader = new CborReader(encoded, CborConformanceMode.Strict);
            reader.ReadStartMap();
            while (reader.PeekState() != CborReaderState.EndMap)
            {
                // 键都是文本；不认识的键跳过它的值
                // 三个键各取所需，顺序不限
                switch (reader.ReadTextString())
                {
                    case "fmt":
                        format = reader.ReadTextString();
                        break;
                    case "attStmt":
                        // 只关心是否为空：证明声明不校验，none 格式要求为空映射
                        if (reader.PeekState() != CborReaderState.StartMap)
                        {
                            return false;
                        }

                        var count = reader.ReadStartMap();
                        // 不定长映射读不出项数，再看下一个是不是结尾
                        var empty = count == 0 || reader.PeekState() == CborReaderState.EndMap;
                        // 逐项跳过，走到映射结尾才能继续读后面的键
                        while (reader.PeekState() != CborReaderState.EndMap)
                        {
                            reader.SkipValue();
                        }

                        reader.ReadEndMap();
                        statementEmpty = empty;
                        break;
                    case "authData":
                        authenticatorData = reader.ReadByteString();
                        break;
                    default:
                        reader.SkipValue();
                        break;
                }
            }

            reader.ReadEndMap();
            // 映射后面还有多余字节
            if (reader.BytesRemaining != 0)
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is CborContentException or InvalidOperationException)
        {
            // 不是合法的 CBOR，或值的类型不对
            return false;
        }

        // 三个键缺了任何一个
        if (string.IsNullOrEmpty(format) || statementEmpty is not { } isEmpty || authenticatorData is null)
        {
            return false;
        }

        result = new AttestationObject(format, isEmpty, authenticatorData);
        return true;
    }
}
