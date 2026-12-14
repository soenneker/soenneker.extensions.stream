using System.IO;
using System.Text;
using AwesomeAssertions;
using Soenneker.Extensions.Task;
using System.Threading;

namespace Soenneker.Extensions.Stream.Tests;

public class StreamExtensionTests
{
    [Test]
    [Arguments(65535)]
    [Arguments(65536)]
    [Arguments(131071)]
    public async System.Threading.Tasks.Task MultiBlockPreviewHandlesSurrogatePairs(int count, CancellationToken cancellationToken)
    {
        string expected = new string('a', count) + "\U0001F642" + new string('b', 65536);
        byte[] bytes = Encoding.UTF8.GetBytes(expected);
        using var stream = new RecordingStream(bytes);
        var result = await stream.ReadTextUpTo(bytes.Length, cancellationToken);
        result.text.Should().Be(expected);
        stream.LargestRequest.Should().BeLessThanOrEqualTo(32768);
    }

    [Test]
    public async System.Threading.Tasks.Task PrivateMemoryBufferHonorsByteCapAndNonInitialBom(CancellationToken cancellationToken)
    {
        byte[] input = Encoding.UTF8.GetBytes("!\uFEFF" + new string('x', 32765) + "\U0001F642");
        using var stream = new MemoryStream(input);
        stream.Position = 1;
        var result = await stream.ReadTextUpTo(32769, cancellationToken);
        result.text.Should().Be(Encoding.UTF8.GetString(input, 1, 32769));
        stream.Position.Should().Be(32770);
        result.totalLength.Should().Be(input.Length);
    }

    [Test]
    public async System.Threading.Tasks.Task NonInitialBomIsPreservedForLargeSeekableStreams(CancellationToken cancellationToken)
    {
        string expected = "\uFEFF" + new string('a', 1024 * 1024);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("!" + expected));
        stream.Position = 1;
        (await stream.ToStr(leaveOpen: true, cancellationToken: cancellationToken)).Length.Should().Be(expected.Length);
        stream.Position = 1;
        stream.ToStrSync(leaveOpen: true).Length.Should().Be(expected.Length);
    }

    [Test]
    public async System.Threading.Tasks.Task CappedReadUsesBoundedBuffersAndPreservesSplitUtf8(CancellationToken cancellationToken)
    {
        string expected = new string('a', 32767) + "\U0001F642";
        byte[] input = Encoding.UTF8.GetBytes(expected);
        using var stream = new RecordingStream(input);
        var result = await stream.ReadTextUpTo(8 * 1024 * 1024, cancellationToken);
        result.text.Should().Be(expected);
        stream.LargestRequest.Should().BeLessThanOrEqualTo(32768);
        stream.Position = 0;
        var split = await stream.ReadTextUpTo(32769, cancellationToken);
        split.text.Should().Be(Encoding.UTF8.GetString(input, 0, 32769));
        stream.Position.Should().Be(32769);
    }

    [Test]
    public async System.Threading.Tasks.ValueTask ToStr_should_all_be_equivalent(CancellationToken cancellationToken)
    {
        var data = Encoding.UTF8.GetBytes("234234234");

        using var stream1 = new MemoryStream(data);
        using var reader1 = new StreamReader(stream1);
        var result1 = await reader1.ReadToEndAsync(cancellationToken: cancellationToken).NoSync();

        using var stream2 = new MemoryStream(data);
        using var reader2 = new StreamReader(stream2);
        var result2 = reader2.ReadToEnd();

        using var stream3 = new MemoryStream(data);
        var result3 = await stream3.ToStr(cancellationToken: cancellationToken);

        using var stream4 = new MemoryStream(data);
        var result4 = stream4.ToStrSync();

        result1.Should().Be(result2).And.Be(result3).And.Be(result4);
    }
}
