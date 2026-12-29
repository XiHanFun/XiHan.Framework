// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.ObjectStorage.FileSystem;

/// <summary>
/// 只读、只向前的有界流
/// </summary>
/// <remarks>
/// 从内层流的当前位置起最多读 <c>length</c> 个字节，释放时一并释放内层流。范围读取用它截出对象的一段
/// </remarks>
/// <param name="inner">内层流，位置已在要读的起点；归本对象所有，随之释放</param>
/// <param name="length">最多读出的字节数</param>
internal sealed class BoundedReadStream(Stream inner, long length) : Stream
{
    /// <summary>
    /// 截出的总长度
    /// </summary>
    private readonly long _length = length;

    /// <summary>
    /// 还能读的字节数
    /// </summary>
    private long _remaining = length;

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _length;

    /// <inheritdoc />
    public override long Position
    {
        get => _length - _remaining;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        // 这一段已经读完：对读取方来说就是流的末尾，哪怕内层流还有内容
        if (_remaining <= 0)
        {
            return 0;
        }

        // 一次最多要剩余的字节数，不会读过界；内层流可能少给，按实际读到的扣减
        var read = inner.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
        _remaining -= read;
        return read;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        // 这一段已经读完：对读取方来说就是流的末尾，哪怕内层流还有内容
        if (_remaining <= 0)
        {
            return 0;
        }

        // 一次最多要剩余的字节数，不会读过界；内层流可能少给，按实际读到的扣减
        var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false);
        _remaining -= read;
        return read;
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        // 显式释放时把内层流一起关掉；由终结器触发时不碰别的托管对象
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
