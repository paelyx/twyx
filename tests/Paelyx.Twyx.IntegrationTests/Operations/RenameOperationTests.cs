using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Operations;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class RenameOperationTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Theory]
    [InlineData("file.txt", "File.txt")]
    [InlineData("File.txt", "отчёт.txt")]
    public void Rename_FilePreservesContentsAndUsesExactNewName(string originalName, string newName)
    {
        var source = Path.Combine(_temp.RootPath, originalName);
        File.WriteAllText(source, "content");

        var result = _ops.Rename(source, newName, isDirectory: false, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        GetActualEntryName(_temp.RootPath, newName).Should().Be(newName);
        File.ReadAllText(Path.Combine(_temp.RootPath, newName)).Should().Be("content");
    }

    [Fact]
    public void Rename_CaseOnlyDirectoryRenamePreservesContents()
    {
        var dir = Path.Combine(_temp.RootPath, "release.1.0");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "inside.txt"), "ok");

        var result = _ops.Rename(dir, "Release.1.0", isDirectory: true, CancellationToken.None);
        result.Succeeded.Should().BeTrue();
        GetActualEntryName(_temp.RootPath, "Release.1.0").Should().Be("Release.1.0");
        File.ReadAllText(Path.Combine(_temp.RootPath, "Release.1.0", "inside.txt")).Should().Be("ok");
    }

    [Fact]
    public void Rename_NameConflictPreservesBothObjects()
    {
        var first = Path.Combine(_temp.RootPath, "first.txt");
        var second = Path.Combine(_temp.RootPath, "second.txt");
        File.WriteAllText(first, "one");
        File.WriteAllText(second, "two");

        var result = _ops.Rename(first, "second.txt", isDirectory: false, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(first).Should().Be("one");
        File.ReadAllText(second).Should().Be("two");
    }

    [Fact]
    public void Rename_DoubleFailureDuringTwoStepRollbackReportsPartialCompletionWithTempPath()
    {
        var src = Path.Combine(_temp.RootPath, "file.txt");
        var dst = Path.Combine(_temp.RootPath, "File.txt");
        var calls = 0;

        var result = RenameEngine.TryTwoStepCaseRename(
            _temp.RootPath,
            src,
            dst,
            "File.txt",
            _ =>
            {
                calls++;
                return calls == 1 ? 0 : 183; // Step 1 moves to temp; step 2 & rollback both fail.
            });

        result.Should().NotBeNull();
        result!.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.CleanupFailedPath.Should().NotBeNullOrEmpty();
        result.CleanupFailedPath.Should().Contain("~twyx-");
        result.RefreshPlan.Should().NotBeNull();
        result.RefreshPlan!.AffectedDirectories.Should().Contain(_temp.RootPath);
    }

    private static string GetActualEntryName(string parent, string expected) =>
        Directory.EnumerateFileSystemEntries(parent)
            .Select(Path.GetFileName)
            .Single(name => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase))!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rename_RejectsStaleEntryTypeAndRefreshesParent(bool wasDirectory)
    {
        var source = Path.Combine(_temp.RootPath, "old");
        var file = wasDirectory ? source : Path.Combine(Directory.CreateDirectory(source).FullName, "child");
        File.WriteAllText(file, "keep");

        var result = _ops.Rename(source, "new", wasDirectory, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        result.RefreshPlan!.AffectedDirectories.Should().Equal(_temp.RootPath);
        File.ReadAllText(file).Should().Be("keep");
        Path.Exists(Path.Combine(_temp.RootPath, "new")).Should().BeFalse();
    }

    public void Dispose() => _temp.Dispose();
}
