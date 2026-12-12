using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Extensions.Stream.Tests;

internal sealed class RecordingStream(byte[] data) : MemoryStream(data)
{
    public int LargestRequest { get; private set; }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        LargestRequest = Math.Max(LargestRequest, buffer.Length);
        return base.ReadAsync(buffer, cancellationToken);
    }
}
