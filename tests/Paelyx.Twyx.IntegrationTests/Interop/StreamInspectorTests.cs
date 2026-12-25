using FluentAssertions;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Operations.Move;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Interop;

public class StreamInspectorTests
{
    [Theory]
    [InlineData(87, false, true)]
    [InlineData(87, true, false)]
    [InlineData(87, null, false)]
    [InlineData(5, false, false)]
    [InlineData(1, null, true)]
    [InlineData(50, null, true)]
    public void ClassifyFailure_DistinguishesUnsupportedVolumeFromInvalidCall(int code, bool? streams, bool unsupported)
    {
        StreamInspector.ClassifyFailure(code, streams).Should().Be(unsupported
            ? StreamEnumerationStatus.UnsupportedByFileSystem
            : StreamEnumerationStatus.Error);
    }

    [Fact]
    public void CompareStreamSets_NeverAllowsDeletionOnEnumerationError()
    {
        var empty = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var err = new StreamEnumerationResult(StreamEnumerationStatus.Error, empty, Win32Error: 5);
        var unsupported = new StreamEnumerationResult(StreamEnumerationStatus.UnsupportedByFileSystem, empty, Win32Error: 1);
        var okEmpty = new StreamEnumerationResult(StreamEnumerationStatus.Ok, empty);

        VerifiedFileRemover.CompareStreamSets(err, unsupported, out var code1).Should().Be(StreamCompareOutcome.Different);
        code1.Should().Be(5);
        VerifiedFileRemover.CompareStreamSets(err, err, out _).Should().Be(StreamCompareOutcome.Different);
        VerifiedFileRemover.CompareStreamSets(okEmpty, err, out _).Should().Be(StreamCompareOutcome.Different);
        VerifiedFileRemover.CompareStreamSets(unsupported, unsupported, out _).Should().Be(StreamCompareOutcome.Equal);
        VerifiedFileRemover.CompareStreamSets(okEmpty, unsupported, out _).Should().Be(StreamCompareOutcome.Equal);
    }
}
