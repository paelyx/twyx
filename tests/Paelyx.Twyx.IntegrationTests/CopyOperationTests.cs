using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public class CopyOperationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"twyx-copy-{Guid.NewGuid():N}");
    private readonly FileSystemOperations _ops = new();

    public CopyOperationTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Copy_SingleLargeFileReportsProgressAndMatchesByteForByte()
    {
        var src = Path.Combine(_root, "source.bin");
        var dstDir = Path.Combine(_root, "dest");
        Directory.CreateDirectory(dstDir);
        var dst = Path.Combine(dstDir, "source.bin");

        var data = new byte[2 * 1024 * 1024];
        Random.Shared.NextBytes(data);
        File.WriteAllBytes(src, data);

        var progressReports = new List<FileOperationProgress>();
        var result = _ops.Copy(src, dst, progressReports.Add, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Detail);
        File.ReadAllBytes(dst).Should().Equal(data);
        File.Exists(src).Should().BeTrue();
        progressReports.Should().Contain(p => p.Phase == FileOperationPhase.Copying && p.TotalBytes == data.Length);
        Directory.EnumerateFileSystemEntries(dstDir).Should().ContainSingle(p => Path.GetFileName(p) == "source.bin");
    }

    [Fact]
    public void Copy_DirectoryTreePreservesEmptyFoldersAndRejectsSelfContainment()
    {
        var srcDir = Path.Combine(_root, "tree");
        var emptySub = Path.Combine(srcDir, "empty-folder");
        var nestedDir = Path.Combine(srcDir, "nested", "deep");
        Directory.CreateDirectory(emptySub);
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText(Path.Combine(nestedDir, "notes.txt"), "hello world");

        var dstDir = Path.Combine(_root, "tree-copy");
        var result = _ops.Copy(srcDir, dstDir, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Detail);
        Directory.Exists(Path.Combine(dstDir, "empty-folder")).Should().BeTrue();
        File.ReadAllText(Path.Combine(dstDir, "nested", "deep", "notes.txt")).Should().Be("hello world");

        // Reject copying a directory inside itself
        var insideResult = _ops.Copy(srcDir, Path.Combine(srcDir, "nested", "self"), _ => { }, CancellationToken.None);
        insideResult.Succeeded.Should().BeFalse();
        insideResult.ErrorCode.Should().Be(FileOperationErrorCode.DestinationInsideSource);
    }

    [Fact]
    public void Copy_LongPathExceeding260CharsSucceedsWithoutWin32PrefixLeak()
    {
        var deepSrcDir = Path.Combine(_root, new string('a', 120), new string('b', 120));
        var deepDstDir = Path.Combine(_root, new string('c', 120), new string('d', 120));
        Directory.CreateDirectory(@"\\?\" + deepSrcDir);
        Directory.CreateDirectory(@"\\?\" + deepDstDir);

        var srcFile = Path.Combine(deepSrcDir, "long-file-name-test.txt");
        var dstFile = Path.Combine(deepDstDir, "long-file-name-test.txt");
        srcFile.Length.Should().BeGreaterThan(260);
        dstFile.Length.Should().BeGreaterThan(260);

        File.WriteAllText(@"\\?\" + srcFile, "long path payload");

        var result = _ops.Copy(srcFile, dstFile, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Detail);
        result.SourcePath.Should().NotStartWith(@"\\?\");
        result.TargetPath.Should().NotStartWith(@"\\?\");
        File.ReadAllText(@"\\?\" + dstFile).Should().Be("long path payload");
    }

    [Fact]
    public void Copy_CancellationCleansUpOwnReadOnlyStagingDataWithoutAffectingSource()
    {
        var srcDir = Path.Combine(_root, "ro-src");
        Directory.CreateDirectory(srcDir);
        var roFile1 = Path.Combine(srcDir, "01-readonly.bin");
        var roFile2 = Path.Combine(srcDir, "02-readonly.bin");
        File.WriteAllBytes(roFile1, new byte[256 * 1024]);
        File.WriteAllBytes(roFile2, new byte[2 * 1024 * 1024]);
        File.SetAttributes(roFile1, FileAttributes.ReadOnly);
        File.SetAttributes(roFile2, FileAttributes.ReadOnly);

        var dstParent = Path.Combine(_root, "dst-parent");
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
        // Original read-only attributes are untouched!
        (File.GetAttributes(roFile1) & FileAttributes.ReadOnly).Should().Be(FileAttributes.ReadOnly);
        (File.GetAttributes(roFile2) & FileAttributes.ReadOnly).Should().Be(FileAttributes.ReadOnly);

        // Cleanup our test fixtures
        File.SetAttributes(roFile1, FileAttributes.Normal);
        File.SetAttributes(roFile2, FileAttributes.Normal);
    }

    [Fact]
    public void Copy_DestinationConflictPreservesExistingFile()
    {
        var src = Path.Combine(_root, "src.txt");
        var dst = Path.Combine(_root, "dst.txt");
        File.WriteAllText(src, "new content");
        File.WriteAllText(dst, "existing precious content");

        var result = _ops.Copy(src, dst, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(dst).Should().Be("existing precious content");
    }

    public void Dispose()
    {
        if (Directory.Exists(@"\\?\" + _root))
        {
            foreach (var file in Directory.EnumerateFiles(@"\\?\" + _root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(@"\\?\" + _root, recursive: true);
        }
    }
}
