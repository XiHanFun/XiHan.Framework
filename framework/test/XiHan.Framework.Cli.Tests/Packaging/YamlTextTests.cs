// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Cli.Packaging;

namespace XiHan.Framework.Cli.Tests.Packaging;

/// <summary>
/// 生成清单时标量的引号与转义
/// </summary>
public sealed class YamlTextTests
{
    [Theory]
    [InlineData("True")]
    [InlineData("FALSE")]
    [InlineData("YES")]
    [InlineData("No")]
    [InlineData("On")]
    [InlineData("y")]
    [InlineData("N")]
    [InlineData("Null")]
    [InlineData("1e5")]
    [InlineData("1234e56")]
    [InlineData("1.5E-3")]
    [InlineData("0x1F")]
    [InlineData("0o17")]
    [InlineData("1_000")]
    [InlineData(".5")]
    [InlineData(".inf")]
    [InlineData(".NaN")]
    [InlineData("8080:8080")]
    [InlineData("2026-12-19")]
    [InlineData("2026-12-19T08:00:00Z")]
    public void Scalar_QuotesTextThatYamlReadsAsAnotherType(string value)
        => Assert.Equal($"\"{value}\"", YamlText.Scalar(value));

    [Theory]
    [InlineData("orders")]
    [InlineData("Production")]
    [InlineData("250m")]
    [InlineData("256Mi")]
    [InlineData("10s")]
    [InlineData("ghcr.io/acme/orders:1.2.0")]
    [InlineData("/etc/xihan")]
    [InlineData("north")]
    public void Scalar_LeavesPlainTextUnquoted(string value)
        => Assert.Equal(value, YamlText.Scalar(value));

    [Theory]
    [InlineData("a:\n  b: 1\n", "  key: |\n    a:\n      b: 1\n")]
    [InlineData("\na\n", "  key: |\n    \n    a\n")]
    [InlineData("  a: 1\nb: 2\n", "  key: |2\n      a: 1\n    b: 2\n")]
    [InlineData("\n  {\n}\n", "  key: |2\n    \n      {\n    }\n")]
    public void Block_StatesTheIndentationWhenTheContentStartsWithASpace(string content, string expected)
        => Assert.Equal(expected, new YamlText().Block(2, "key", content).ToString());

    [Theory]
    [InlineData("a\nb", "\"a\\nb\"")]
    [InlineData("a\r\n\tb", "\"a\\r\\n\\tb\"")]
    [InlineData("a\0b", "\"a\\x00b\"")]
    [InlineData("a\u007f\u0085b", "\"a\\x7f\\x85b\"")]
    [InlineData("a\u2028b\ufeff", "\"a\\u2028b\\ufeff\"")]
    [InlineData("C:\\x \"y\"", "\"C:\\\\x \\\"y\\\"\"")]
    [InlineData("订单", "\"订单\"")]
    public void Scalar_EscapesCharactersThatCannotAppearAsIs(string value, string expected)
        => Assert.Equal(expected, YamlText.Scalar(value));
}
