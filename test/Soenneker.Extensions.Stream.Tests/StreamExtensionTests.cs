using System.IO;
using System.Text;
using AwesomeAssertions;
using Soenneker.Extensions.Task;
using System.Threading;

namespace Soenneker.Extensions.Stream.Tests;

public class StreamExtensionTests
{
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async System.Threading.Tasks.Task UnknownLengthPreviewCarriesSplitScalarsAndFlushesPartialInput(int split, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(new string('x', 32768 - split) + "\U0001F642" + new string('y', 65536) + "\U0001F642");
        foreach (int cap in new[] { 32769, 65537, bytes.Length - 1, bytes.Length + 1 })
        {
            using var stream = new RecordingStream(bytes, seekable: false);
            var result = await stream.ReadTextUpTo(cap, cancellationToken);
            result.text.Should().Be(Encoding.UTF8.GetString(bytes, 0, System.Math.Min(bytes.Length, cap)));
            result.totalLength.Should().BeNull();
            stream.LargestRequest.Should().BeLessThanOrEqualTo(32768);
        }
    }

    [Test]
    public async System.Threading.Tasks.Task UnknownLengthPreviewReplacesMalformedAndTruncatedSequences(CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[65538];
        bytes[32767] = 0xf0;
        bytes[32768] = 0x90;
        bytes[32769] = 0x41;
        bytes[65535] = 0xf0;
        bytes[65536] = 0x9f;
        bytes[65537] = 0x99;
        using var stream = new RecordingStream(bytes, seekable: false);
        var result = await stream.ReadTextUpTo(int.MaxValue, cancellationToken);
        result.text.Should().Be(Encoding.UTF8.GetString(bytes));
    }

    [Test]
    [Arguments(32769)]
    [Arguments(49152)]
    [Arguments(65536)]
    [Arguments(65537)]
    [Arguments(131072)]
    [Arguments(262144)]
    public async System.Threading.Tasks.Task PreviewRespectsByteCapAcrossUtf8Boundaries(int cap, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(new string('a', cap - 2) + "\U0001F642tail");
        using var stream = new RecordingStream(bytes);
        var result = await stream.ReadTextUpTo(cap, cancellationToken);
        result.text.Should().Be(Encoding.UTF8.GetString(bytes, 0, cap));
        stream.Position.Should().Be(cap);
        stream.LargestRequest.Should().BeLessThanOrEqualTo(32768);
    }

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

    [Test]
    public async System.Threading.Tasks.Task Preview_honors_segment_origin_bom_and_byte_cap()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("xx\uFEFFab\u00e9z!");
        foreach (bool visible in new[] { true, false })
        {
            using var stream = new MemoryStream(bytes, 2, bytes.Length - 3, false, visible);
            var preview = await stream.ReadTextUpTo(6);
            preview.text.Should().Be("ab\uFFFD");
            preview.totalLength.Should().Be(8);
            stream.Position.Should().Be(6);

            stream.Position = 12;
            (await stream.ReadTextUpTo(int.MaxValue)).text.Should().BeEmpty();
            stream.Position.Should().Be(12);
        }
    }

    [Test]
    public async System.Threading.Tasks.Task Canceled_preview_does_not_advance_or_dispose_memory()
    {
        using var stream = new MemoryStream(new byte[8192]);
        var canceled = new CancellationToken(true);
        (await stream.ReadTextUpTo(0, canceled)).text.Should().BeEmpty();
        stream.ReadTextUpTo(1, canceled).IsCanceled.Should().BeTrue();
        stream.Position.Should().Be(0);
        (await stream.ToStr(leaveOpen: true)).Length.Should().Be(8192);
        stream.Position.Should().Be(8192);
    }
}
