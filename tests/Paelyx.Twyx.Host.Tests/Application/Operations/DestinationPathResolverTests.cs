using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Application.Paths;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Application.Operations;

public class DestinationPathResolverTests
{
    private static PathProbeKind StubProbe(string path)
    {
        var norm = PathComparison.Normalize(path);
        return norm.ToUpperInvariant() switch
        {
            @"D:\WORK" => PathProbeKind.Directory,
            @"D:\WORK\PROJECTS" => PathProbeKind.Directory,
            @"D:\WORK\PROJECTS\ARCHIVE.ZIP" => PathProbeKind.File,
            @"D:\WORK\PROJECTS\FOLDER" => PathProbeKind.Directory,
            @"D:\WORK\PROJECTS\FOLDER\SUB" => PathProbeKind.Directory,
            @"E:\BACKUP" => PathProbeKind.Directory,
            @"E:\BACKUP\LOCKED" => PathProbeKind.Inaccessible,
            @"E:\BACKUP\2026" => PathProbeKind.Directory,
            @"E:\BACKUP\EXISTING.ZIP" => PathProbeKind.File,
            _ => PathProbeKind.Missing
        };
    }

    [Theory]
    [InlineData(@"E:\Backup\archive.zip", @"E:\Backup\archive.zip")]
    [InlineData("copy.zip", @"E:\Backup\copy.zip")]
    [InlineData(@"2026\copy.zip", @"E:\Backup\2026\copy.zip")]
    [InlineData("2026", @"E:\Backup\2026\archive.zip")]
    [InlineData(@"2026\", @"E:\Backup\2026\archive.zip")]
    [InlineData(@"E:\Backup\2026", @"E:\Backup\2026\archive.zip")]
    public void Resolve_UsesExplicitFileNameOrAppendsSourceNameToDirectory(string input, string expected)
    {
        var result = DestinationPathResolver.Resolve(
            @"D:\Work\Projects\archive.zip",
            @"E:\Backup",
            input,
            StubProbe);

        result.IsValid.Should().BeTrue();
        result.ResolvedPath.Should().Be(expected);
    }

    [Theory]
    [InlineData("", FileOperationErrorCode.InvalidPath)]
    [InlineData("bad\0path", FileOperationErrorCode.InvalidPath)]
    [InlineData("file. ", FileOperationErrorCode.InvalidPath)]
    [InlineData("C:name.zip", FileOperationErrorCode.InvalidPath)]
    [InlineData(@"\name.zip", FileOperationErrorCode.InvalidPath)]
    [InlineData(@"missing\", FileOperationErrorCode.ParentNotFound)]
    [InlineData(@"missing\copy.zip", FileOperationErrorCode.ParentNotFound)]
    [InlineData(@"locked\copy.zip", FileOperationErrorCode.AccessDenied)]
    [InlineData(@"locked\", FileOperationErrorCode.AccessDenied)]
    [InlineData("existing.zip", FileOperationErrorCode.NameAlreadyExists)]
    [InlineData(@"D:\Work\Projects\archive.zip", FileOperationErrorCode.SameObject)]
    public void Resolve_RejectsInvalidAmbiguousMissingAndConflictingPaths(
        string input,
        FileOperationErrorCode expectedError)
    {
        var result = DestinationPathResolver.Resolve(
            @"D:\Work\Projects\archive.zip",
            @"E:\Backup",
            input,
            StubProbe);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be(expectedError);
    }

    [Theory]
    [InlineData(@"item", @"E:\dir.\item")]
    [InlineData(@"sub\..\item", @"E:\dir.\item")]
    [InlineData(@"..\dir \item", @"E:\dir \item")]
    [InlineData(@"E:\dir.\.\item", @"E:\dir.\item")]
    [InlineData(@"\\server\share\dir.\item", @"\\server\share\dir.\item")]
    public void Resolve_PreservesExistingNames(string input, string expected)
    {
        var result = DestinationPathResolver.Resolve(@"D:\src", @"E:\dir.", input,
            path => path == Path.GetDirectoryName(expected) ? PathProbeKind.Directory : PathProbeKind.Missing);

        result.ResolvedPath.Should().Be(expected);
    }

    [Fact]
    public void Resolve_CancellationDuringProbeSkipsAllRemainingLookups()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = new List<string>();
        var resolve = () => DestinationPathResolver.Resolve(@"D:\src", @"E:\dir", "item", path =>
        {
            calls.Add(path);
            cancellation.Cancel();
            return PathProbeKind.Missing;
        }, cancellation.Token);

        resolve.Should().Throw<OperationCanceledException>();
        calls.Should().Equal(@"E:\dir\item");
    }

    [Fact]
    public void Resolve_RejectsFolderInsideItself()
    {
        var result = DestinationPathResolver.Resolve(
            @"D:\Work\Projects\Folder",
            @"D:\Work\Projects\Folder\Sub",
            @"D:\Work\Projects\Folder\Sub\Copy",
            StubProbe);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.DestinationInsideSource);
    }
}
