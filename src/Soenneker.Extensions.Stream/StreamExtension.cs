using Soenneker.Extensions.Task;
using Soenneker.Extensions.ValueTask;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Extensions.Stream;

/// <summary>
/// A collection of helpful Stream extension methods.
/// </summary>
public static class StreamExtension
{
    private static readonly Encoding _utf8WithoutPreamble = new UTF8Encoding(false);
    private const int _defaultByteChunk = 32 * 1024; // 32KB

    private const int _singleDecodeThreshold = 1024 * 1024; // 1MB

    /// <summary>
    /// Sets a seekable stream's position to zero and returns the same stream.
    /// </summary>
    /// <param name="stream">The stream to reposition or inspect.</param>
    /// <returns>The same stream instance, positioned at zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static System.IO.Stream ToStart(this System.IO.Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream.CanSeek && stream.Position != 0)
            stream.Position = 0;

        return stream;
    }

    /// <summary>
    /// Reads the remaining stream contents as UTF-8.
    /// </summary>
    /// <returns>Reads the remaining stream contents as UTF-8.</returns>
    public static string ToStrSync(this System.IO.Stream stream, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> segment))
        {
            try
            {
                return ReadMemoryStreamUtf8(ms, segment);
            }
            finally
            {
                if (!leaveOpen)
                    ms.Dispose();
            }
        }

        if (TryGetRemaining(stream, out long position, out long remaining))
        {
            try
            {
                if (remaining <= 0)
                    return string.Empty;

                if (remaining <= _singleDecodeThreshold)
                    return ReadSmallSeekableUtf8Sync(stream, checked((int)remaining), stripBom: position == 0);

                using var largeReader = new StreamReader(stream, encoding: position == 0 ? Encoding.UTF8 : _utf8WithoutPreamble, detectEncodingFromByteOrderMarks: position == 0,
                    bufferSize: _defaultByteChunk, leaveOpen: true);
                return largeReader.ReadToEnd();
            }
            finally
            {
                if (!leaveOpen)
                    stream.Dispose();
            }
        }

        using var reader = new StreamReader(stream, encoding: Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
            bufferSize: _defaultByteChunk, leaveOpen: leaveOpen);

        return reader.ReadToEnd();
    }

    /// <summary>
    /// Reads the remaining stream contents as UTF-8.
    /// </summary>
    /// <returns>Reads the remaining stream contents as UTF-8.</returns>
    public static ValueTask<string> ToStr(this System.IO.Stream stream, bool leaveOpen = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        if (stream is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> segment))
        {
            try
            {
                return System.Threading.Tasks.ValueTask.FromResult(ReadMemoryStreamUtf8(ms, segment));
            }
            finally
            {
                if (!leaveOpen)
                    ms.Dispose();
            }
        }

        return ReadWithoutBufferAccess(stream, leaveOpen, cancellationToken);
    }

    private static ValueTask<string> ReadWithoutBufferAccess(System.IO.Stream stream, bool leaveOpen, CancellationToken cancellationToken)
    {
        // Plain MemoryStream reads complete synchronously. Keep subclasses on their async path.
        if (stream.GetType() == typeof(MemoryStream) && stream.CanRead && stream.Length - stream.Position <= 8192)
            return new ValueTask<string>(stream.ToStrSync(leaveOpen));

        return ToStrCore(stream, leaveOpen, cancellationToken);
    }

    private static async ValueTask<string> ToStrCore(System.IO.Stream stream, bool leaveOpen,
        CancellationToken cancellationToken)
    {
        if (TryGetRemaining(stream, out long position, out long remaining))
        {
            try
            {
                if (remaining <= 0)
                    return string.Empty;

                if (remaining <= _singleDecodeThreshold)
                {
                    return await ReadSmallSeekableUtf8Async(stream, checked((int)remaining), stripBom: position == 0,
                        cancellationToken).NoSync();
                }

                using var largeReader = new StreamReader(stream, encoding: position == 0 ? Encoding.UTF8 : _utf8WithoutPreamble, detectEncodingFromByteOrderMarks: position == 0,
                    bufferSize: _defaultByteChunk, leaveOpen: true);
                return await largeReader.ReadToEndAsync(cancellationToken).NoSync();
            }
            finally
            {
                if (!leaveOpen)
                    await stream.DisposeAsync().NoSync();
            }
        }

        using var reader = new StreamReader(stream, encoding: Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
            bufferSize: _defaultByteChunk, leaveOpen: leaveOpen);

        return await reader.ReadToEndAsync(cancellationToken).NoSync();
    }

    private static string ReadMemoryStreamUtf8(MemoryStream ms, ArraySegment<byte> segment)
    {
        long positionLong = ms.Position;
        long remainingLong = ms.Length - positionLong;

        if (remainingLong <= 0)
            return string.Empty;

        var position = checked((int)positionLong);
        var remaining = checked((int)remainingLong);

        ReadOnlySpan<byte> span = segment.AsSpan(position, remaining);

        if (position == 0 && HasUtf8Bom(span))
            span = span[3..];

        string result = Encoding.UTF8.GetString(span);

        // Match normal stream-consumption behavior.
        ms.Position = ms.Length;

        return result;
    }

    private static string ReadSmallSeekableUtf8Sync(System.IO.Stream stream, int count, bool stripBom)
    {
        byte[]? rented = null;
        Span<byte> buffer = count <= 512
            ? stackalloc byte[count]
            : (rented = ArrayPool<byte>.Shared.Rent(count)).AsSpan(0, count);

        try
        {
            int read = stream.ReadAtLeast(buffer, count, throwOnEndOfStream: false);

            if (read <= 0)
                return string.Empty;

            ReadOnlySpan<byte> span = buffer[..read];

            if (stripBom && HasUtf8Bom(span))
                span = span[3..];

            return Encoding.UTF8.GetString(span);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static async ValueTask<string> ReadSmallSeekableUtf8Async(System.IO.Stream stream, int count, bool stripBom,
        CancellationToken cancellationToken)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(count);

        try
        {
            int read = await stream.ReadAtLeastAsync(
                rented.AsMemory(0, count), count, throwOnEndOfStream: false, cancellationToken).NoSync();

            if (read <= 0)
                return string.Empty;

            ReadOnlySpan<byte> span = rented.AsSpan(0, read);

            if (stripBom && HasUtf8Bom(span))
                span = span[3..];

            return Encoding.UTF8.GetString(span);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, count));
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Reads up to <paramref name="cap"/> bytes from <paramref name="stream"/> and decodes them as UTF-8.
    /// Returns the decoded text and total stream length if available; otherwise null.
    /// </summary>
    /// <returns>Reads up to <paramref name="cap"/> bytes from <paramref name="stream"/> and decodes them as UTF-8. Returns the decoded text and total stream length if available; otherwise null.</returns>
    public static ValueTask<(string text, long? totalLength)> ReadTextUpTo(this System.IO.Stream stream, int cap,
        CancellationToken cancellationToken = default)
    {
        if (stream is MemoryStream memory && memory.GetType() == typeof(MemoryStream) && memory.CanRead &&
            !cancellationToken.IsCancellationRequested)
        {
            long length = memory.Length;
            long position = memory.Position;
            int count = (int)Math.Min(cap, length - position);
            if (count <= 0)
                return new((string.Empty, length));

            if (memory.TryGetBuffer(out ArraySegment<byte> segment))
            {
                ReadOnlySpan<byte> bytes = segment.AsSpan((int)position, count);
                memory.Position = position + count;
                if (position == 0 && HasUtf8Bom(bytes))
                    bytes = bytes[3..];

                return new((Encoding.UTF8.GetString(bytes), length));
            }

            if (count <= _singleDecodeThreshold)
                return new((ReadSmallSeekableUtf8Sync(memory, count, position == 0), length));

            cap = count;
        }

        return ReadTextUpToCore(stream, cap, cancellationToken);
    }

    private static async ValueTask<(string text, long? totalLength)> ReadTextUpToCore(System.IO.Stream stream, int cap,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        long? totalLength = TryGetTotalLength(stream);
        if (cap <= 0)
            return (string.Empty, totalLength);

        long startPosition = 0;
        bool canSeek = stream.CanSeek;
        if (canSeek)
        {
            try
            {
                startPosition = stream.Position;
            }
            catch
            {
                canSeek = false;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        int chunk = Math.Min(cap, _defaultByteChunk);
        // For bounded previews, collect the bytes and decode once. Keep individual reads
        // small and avoid reserving a large cap up front on streams of unknown length.
        int capacity = cap is > _defaultByteChunk and <= _singleDecodeThreshold &&
                       totalLength.HasValue && totalLength.Value - startPosition >= cap ? cap : chunk;
        byte[] rented = ArrayPool<byte>.Shared.Rent(capacity);
        char[]? chars = null;
        List<(char[] Buffer, int Count)>? blocks = null;

        try
        {
            int read = await stream.ReadAtLeastAsync(rented.AsMemory(0, chunk), chunk, throwOnEndOfStream: false, cancellationToken).NoSync();
            int skip = (!canSeek || startPosition == 0) && HasUtf8Bom(rented.AsSpan(0, read)) ? 3 : 0;
            if (read < chunk || read == cap)
                return (Encoding.UTF8.GetString(rented, skip, read - skip), totalLength);

            if (capacity == cap)
            {
                while (read < cap)
                {
                    int size = Math.Min(chunk, cap - read);
                    int received = await stream.ReadAsync(rented.AsMemory(read, size), cancellationToken).NoSync();
                    if (received == 0)
                        break;
                    read += received;
                }

                ReadOnlySpan<byte> bytes = rented.AsSpan(skip, read - skip);
                if (cap <= 2 * _defaultByteChunk && !Ascii.IsValid(bytes))
                {
                    // UTF-8 needs at most one UTF-16 code unit per input byte, including replacements.
                    chars = ArrayPool<char>.Shared.Rent(bytes.Length);
                    Utf8.ToUtf16(bytes, chars, out _, out int length);
                    return (new string(chars, 0, length), totalLength);
                }

                return (Encoding.UTF8.GetString(rented, skip, read - skip), totalLength);
            }

            // Keep partial UTF-8 sequences across chunks and flush at the byte limit or EOF.
            int carried = 0;
            chars = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(chunk));
            int used = 0;
            int totalChars = 0;
            int remaining = cap;
            int requested = chunk;
            while (true)
            {
                remaining -= read;
                bool done = remaining == 0 || read < requested;
                ReadOnlySpan<byte> input = rented.AsSpan(skip, carried + read - skip);
                carried = 0;
                while (!input.IsEmpty)
                {
                    // Leave enough space to make progress even when the next scalar is a surrogate pair.
                    if (chars.Length - used >= 2)
                    {
                        OperationStatus status = Utf8.ToUtf16(input, chars.AsSpan(used), out int consumed, out int written, isFinalBlock: done);
                        used += written;
                        if (status == OperationStatus.Done)
                            break;

                        input = input[consumed..];
                        if (status == OperationStatus.NeedMoreData)
                        {
                            // At most three bytes belong to the next scalar. Count only fresh bytes against the cap.
                            carried = input.Length;
                            input.CopyTo(rented);
                            break;
                        }
                    }

                    (blocks ??= []).Add((chars, used));
                    totalChars += used;
                    chars = null;
                    chars = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(chunk));
                    used = 0;
                }

                if (done)
                {
                    if (blocks == null)
                        return (new string(chars, 0, used), totalLength);

                    blocks.Add((chars, used));
                    chars = null;
                    return (string.Create(totalChars + used, blocks, static (destination, parts) =>
                    {
                        foreach ((char[] buffer, int count) in parts)
                        {
                            buffer.AsSpan(0, count).CopyTo(destination);
                            destination = destination[count..];
                        }
                    }), totalLength);
                }

                skip = 0;
                requested = Math.Min(remaining, chunk - carried);
                read = await stream.ReadAtLeastAsync(rented.AsMemory(carried, requested), requested, throwOnEndOfStream: false, cancellationToken).NoSync();
            }
        }
        finally
        {
            if (blocks is not null)
                foreach (var block in blocks)
                    ArrayPool<char>.Shared.Return(block.Buffer, clearArray: true);
            if (chars is not null)
                ArrayPool<char>.Shared.Return(chars, clearArray: true);
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, capacity));
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Returns a stream's length when it is available without consuming the stream.
    /// </summary>
    /// <param name="stream">The stream to reposition or inspect.</param>
    /// <returns>The stream length, or null when unavailable.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long? TryGetTotalLength(System.IO.Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (!stream.CanSeek)
            return null;

        try
        {
            return stream.Length;
        }
        catch
        {
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetRemaining(System.IO.Stream stream, out long position, out long remaining)
    {
        position = 0;
        remaining = 0;

        if (!stream.CanSeek)
            return false;

        try
        {
            position = stream.Position;
            remaining = stream.Length - position;
            return true;
        }
        catch
        {
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasUtf8Bom(ReadOnlySpan<byte> span)
    {
        return span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF;
    }
}
