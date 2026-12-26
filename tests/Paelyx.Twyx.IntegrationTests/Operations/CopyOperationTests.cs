using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Operations.Copy;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class CopyOperationTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Copy_ZeroByteTreeReportsEveryCompletedItemIncludingRoot(int count)
    {
        var source = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "source")).FullName;
        if (count >= 2)
            Directory.CreateDirectory(Path.Combine(source, "empty"));
        if (count == 3)
            File.WriteAllBytes(Path.Combine(source, "file"), []);
        var progress = new List<FileOperationProgress>();

        var result = _ops.Copy(source, Path.Combine(_temp.RootPath, "copy"), progress.Add, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var copying = progress.Where(p => p.Phase == FileOperationPhase.Copying).ToArray();
        copying.Select(p => p.ItemsProcessed).Should().Equal(Enumerable.Range(1, count));
        copying.Should().OnlyContain(p => p.TotalItems == count);
    }

    [Fact]
    public void Copy_SingleLargeFileReportsProgressAndMatchesByteForByte()
    {
        var src = Path.Combine(_temp.RootPath, "source.bin");
        var dstDir = Path.Combine(_temp.RootPath, "dest");
        Directory.CreateDirectory(dstDir);
        var dst = Path.Combine(dstDir, "source.bin");

        var data = new byte[2 * 1024 * 1024];
        Random.Shared.NextBytes(data);
        File.WriteAllBytes(src, data);

        var progressReports = new List<FileOperationProgress>();
        var result = _ops.Copy(src, dst, progressReports.Add, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.ReadAllBytes(dst).Should().Equal(data);
        File.Exists(src).Should().BeTrue();
        progressReports.Should().Contain(p => p.Phase == FileOperationPhase.Copying && p.TotalBytes == data.Length);
        Directory.EnumerateFileSystemEntries(dstDir).Should().ContainSingle(p => Path.GetFileName(p) == "source.bin");
    }

    [Fact]
    public void Copy_DirectoryTreePreservesEmptyFoldersAndRejectsSelfContainment()
    {
        var srcDir = Path.Combine(_temp.RootPath, "tree");
        var emptySub = Path.Combine(srcDir, "empty-folder");
        var nestedDir = Path.Combine(srcDir, "nested", "deep");
        Directory.CreateDirectory(emptySub);
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText(Path.Combine(nestedDir, "notes.txt"), "hello world");

        var dstDir = Path.Combine(_temp.RootPath, "tree-copy");
        var result = _ops.Copy(srcDir, dstDir, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        Directory.Exists(Path.Combine(dstDir, "empty-folder")).Should().BeTrue();
        File.ReadAllText(Path.Combine(dstDir, "nested", "deep", "notes.txt")).Should().Be("hello world");

        var insideResult = _ops.Copy(srcDir, Path.Combine(srcDir, "nested", "self"), _ => { }, CancellationToken.None);
        insideResult.Succeeded.Should().BeFalse();
        insideResult.ErrorCode.Should().Be(FileOperationErrorCode.DestinationInsideSource);
    }

    [Fact]
    public void Copy_LongPathExceeding260CharsSucceedsWithoutWin32PrefixLeak()
    {
        var deepSrcDir = Path.Combine(_temp.RootPath, new string('a', 120), new string('b', 120));
        var deepDstDir = Path.Combine(_temp.RootPath, new string('c', 120), new string('d', 120));
        Directory.CreateDirectory(@"\\?\" + deepSrcDir);
        Directory.CreateDirectory(@"\\?\" + deepDstDir);

        var srcFile = Path.Combine(deepSrcDir, "long-file-name-test.txt");
        var dstFile = Path.Combine(deepDstDir, "long-file-name-test.txt");
        srcFile.Length.Should().BeGreaterThan(260);
        dstFile.Length.Should().BeGreaterThan(260);

        File.WriteAllText(@"\\?\" + srcFile, "long path payload");

        var result = _ops.Copy(srcFile, dstFile, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.SourcePath.Should().NotStartWith(@"\\?\");
        result.TargetPath.Should().NotStartWith(@"\\?\");
        File.ReadAllText(@"\\?\" + dstFile).Should().Be("long path payload");
    }

    [Fact]
    public void Copy_CancellationCleansUpOwnReadOnlyStagingDataWithoutAffectingSource()
    {
        var srcDir = Path.Combine(_temp.RootPath, "ro-src");
        Directory.CreateDirectory(srcDir);
        var roFile1 = Path.Combine(srcDir, "01-readonly.bin");
        var roFile2 = Path.Combine(srcDir, "02-readonly.bin");
        File.WriteAllBytes(roFile1, new byte[256 * 1024]);
        File.WriteAllBytes(roFile2, new byte[2 * 1024 * 1024]);
        File.SetAttributes(roFile1, FileAttributes.ReadOnly);
        File.SetAttributes(roFile2, FileAttributes.ReadOnly);
        _temp.TrackReadOnlyFile(roFile1);
        _temp.TrackReadOnlyFile(roFile2);

        var dstParent = Path.Combine(_temp.RootPath, "dst-parent");
        Directory.CreateDirectory(dstParent);
        var dstDir = Path.Combine(dstParent, "ro-copy");

        using var cts = new CancellationTokenSource();
        var result = _ops.Copy(srcDir, dstDir, p =>
        {
            if (p.Phase == FileOperationPhase.Copying && p.CurrentItemName == "02-readonly.bin")
                cts.Cancel();
        }, cts.Token);

        result.Cancelled.Should().BeTrue();
        result.CleanupFailedPath.Should().BeNull();
        Directory.Exists(dstDir).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(dstParent).Should().BeEmpty();
        (File.GetAttributes(roFile1) & FileAttributes.ReadOnly).Should().Be(FileAttributes.ReadOnly);
        (File.GetAttributes(roFile2) & FileAttributes.ReadOnly).Should().Be(FileAttributes.ReadOnly);
    }

    [Fact]
    public void Copy_CleanupNeverDeletesForeignReadOnlyFilesOrFollowsJunctionPlacedInsideStaging()
    {
        var srcDir = Path.Combine(_temp.RootPath, "src-foreign");
        Directory.CreateDirectory(srcDir);
        File.WriteAllBytes(Path.Combine(srcDir, "owned.bin"), new byte[1024 * 1024]);

        var outsideTarget = Path.Combine(_temp.RootPath, "outside-target");
        Directory.CreateDirectory(outsideTarget);
        var outsideFile = Path.Combine(outsideTarget, "precious.txt");
        File.WriteAllText(outsideFile, "never delete");

        var dstParent = Path.Combine(_temp.RootPath, "dst-foreign");
        Directory.CreateDirectory(dstParent);
        var dstDir = Path.Combine(dstParent, "copied");

        string? foreignFilePath = null;

        using var cts = new CancellationTokenSource();
        var exec = CopyEngine.ExecuteCopy(
            FileOperationKind.Copy,
            srcDir,
            dstDir,
            p =>
            {
                if (p.Phase == FileOperationPhase.Copying)
                    cts.Cancel();
            },
            cts.Token,
            beforeCleanupHookForTest: staging =>
            {
                foreignFilePath = Path.Combine(staging, "foreign-user-file.txt");
                File.WriteAllText(foreignFilePath, "foreign data");
                File.SetAttributes(foreignFilePath, FileAttributes.ReadOnly);
                _temp.TrackReadOnlyFile(foreignFilePath);

                _temp.CreateJunction(Path.Combine(staging, "foreign-link"), outsideTarget);
            });

        exec.Result.Cancelled.Should().BeTrue();
        exec.Result.CleanupFailedPath.Should().NotBeNullOrEmpty();

        // Foreign file AND its ReadOnly attribute AND junction target MUST remain 100% untouched.
        File.ReadAllText(foreignFilePath!).Should().Be("foreign data");
        (File.GetAttributes(foreignFilePath!) & FileAttributes.ReadOnly).Should().Be(FileAttributes.ReadOnly);
        File.ReadAllText(outsideFile).Should().Be("never delete");
    }

    [Fact]
    public void Copy_DestinationConflictPreservesExistingFile()
    {
        var src = Path.Combine(_temp.RootPath, "src.txt");
        var dst = Path.Combine(_temp.RootPath, "dst.txt");
        File.WriteAllText(src, "new content");
        File.WriteAllText(dst, "existing precious content");

        var result = _ops.Copy(src, dst, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(dst).Should().Be("existing precious content");
    }

    [Theory]
    [InlineData("")]
    [InlineData("nested")]
    public void Copy_RejectsDirectoryStreamsBeforeStaging(string relative)
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var dir = Directory.CreateDirectory(Path.Combine(src, relative)).FullName;
        File.WriteAllText(dir + ":data", "metadata");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;

        var result = _ops.Copy(src, Path.Combine(dest, "copy"), _ => { }, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedDirectoryStreams);
        result.SourcePath.Should().Be(dir);
        File.ReadAllText(dir + ":data").Should().Be("metadata");
        Directory.EnumerateFileSystemEntries(dest).Should().BeEmpty();
    }

    [Fact]
    public void Copy_CleanupDoesNotReachOwnedFileThroughReplacedParent()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        var outside = Path.Combine(_temp.RootPath, "moved");
        File.WriteAllText(Path.Combine(sub, "first"), "original");
        File.WriteAllText(Path.Combine(sub, "second"), "cancel here");
        using var cts = new CancellationTokenSource();

        var copy = CopyEngine.ExecuteCopy(FileOperationKind.Copy, src, Path.Combine(_temp.RootPath, "copy"),
            progress =>
            {
                if (progress.Phase == FileOperationPhase.Copying && progress.CurrentItemName == "second")
                    cts.Cancel();
            }, cts.Token, beforeCleanupHookForTest: staging =>
            {
                var stagedSub = Path.Combine(staging, "sub");
                Directory.Move(stagedSub, outside);
                _temp.CreateJunction(stagedSub, outside);
            });

        copy.Result.Cancelled.Should().BeTrue();
        copy.Result.CleanupFailedPath.Should().NotBeNull();
        File.ReadAllText(Path.Combine(outside, "first")).Should().Be("original");
    }

    [Fact]
    public void Copy_PublicationNeverOverwritesDestinationCreatedDuringTransfer()
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var dst = Path.Combine(_temp.RootPath, "dst");
        File.WriteAllText(src, "original");

        var result = _ops.Copy(src, dst, progress =>
        {
            if (progress.Phase == FileOperationPhase.Copying && !File.Exists(dst))
                File.WriteAllText(dst, "foreign");
        }, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(dst).Should().Be("foreign");
        Directory.EnumerateFileSystemEntries(_temp.RootPath, "~twyx-*.tmp").Should().BeEmpty();
    }

    public void Dispose() => _temp.Dispose();
}
