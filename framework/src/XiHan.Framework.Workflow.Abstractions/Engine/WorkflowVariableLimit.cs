// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Engine;

/// <summary>
/// 实例变量的大小上限（ADR-0182）
/// </summary>
/// <remarks>
/// 大小是变量对象按存储的写法（缺省转义）序列化成 UTF-8 的字节数，只计数、不留副本
/// </remarks>
internal static class WorkflowVariableLimit
{
    /// <summary>
    /// 序列化成 UTF-8 JSON 的字节数
    /// </summary>
    /// <param name="value">要量的值；<see langword="null"/> 按 JSON 的 <c>null</c> 算</param>
    /// <returns>字节数</returns>
    public static long Measure(JsonNode? value)
    {
        // JSON 文本 null 正好 4 个字节
        if (value is null)
        {
            return 4;
        }

        // 写进只计数的缓冲：得到字节数而不留下整份文本
        var counter = new CountingBufferWriter();
        using (var writer = new Utf8JsonWriter(counter))
        {
            value.WriteTo(writer);
        }

        return counter.Count;
    }

    /// <summary>
    /// 变量超过上限时的错误
    /// </summary>
    /// <remarks>
    /// <paramref name="input"/> 为真时是调用方给的变量（启动、改变量、跳转），返回校验错误；否则是节点写出的，返回节点故障。没超过为空
    /// </remarks>
    /// <param name="variables">实例的全部变量</param>
    /// <param name="options">工作流选项，上限取自 <c>MaxVariablesBytes</c></param>
    /// <param name="input">是否由调用方给出</param>
    /// <returns>超过上限的错误；没超过为 <see langword="null"/></returns>
    public static Error? Check(JsonObject variables, WorkflowOptions options, bool input)
    {
        var size = Measure(variables);
        // 没超过上限
        if (size <= options.MaxVariablesBytes)
        {
            return null;
        }

        var details = MessageArguments.Of(("size", size), ("max", options.MaxVariablesBytes));
        return input
            ? Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.VariablesTooLarge, details)
            : Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.VariablesTooLarge, details: details);
    }

    /// <summary>
    /// 只计数的缓冲写入器
    /// </summary>
    /// <remarks>
    /// 每次交出同一块暂存区，写进去的内容不保留
    /// </remarks>
    private sealed class CountingBufferWriter : IBufferWriter<byte>
    {
        /// <summary>
        /// 暂存区
        /// </summary>
        private byte[] _scratch = new byte[4096];

        /// <summary>
        /// 已写入的字节数
        /// </summary>
        public long Count { get; private set; }

        /// <inheritdoc />
        public void Advance(int count) => Count += count;

        /// <inheritdoc />
        public Memory<byte> GetMemory(int sizeHint = 0) => Scratch(sizeHint);

        /// <inheritdoc />
        public Span<byte> GetSpan(int sizeHint = 0) => Scratch(sizeHint);

        /// <summary>
        /// 不小于 <paramref name="sizeHint"/> 的暂存区
        /// </summary>
        /// <param name="sizeHint">写入方要求的最小长度</param>
        /// <returns>暂存区，每次都从头交出</returns>
        private byte[] Scratch(int sizeHint)
        {
            // 现有的不够大：换一块刚好够的，旧内容不必保留
            if (sizeHint > _scratch.Length)
            {
                _scratch = new byte[sizeHint];
            }

            return _scratch;
        }
    }
}
