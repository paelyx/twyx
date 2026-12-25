using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public class RenameAndCreateFileTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Fact]
    public void Rename_SupportsRegularAndCaseOnlyRenameForFilesAndFolders()
    {
        var file = Path.Combine(_temp.RootPath, "file.txt");
        File.WriteAllText(file, "content");

        var caseFileResult = _ops.Rename(file, "File.txt", isDirectory: false, CancellationToken.None);
        caseFileResult.Succeeded.Should().BeTrue();
        GetActualEntryName(_temp.RootPath, "File.txt").Should().Be("File.txt");
        File.ReadAllText(Path.Combine(_temp.RootPath, "File.txt")).Should().Be("content");

        var unicodeResult = _ops.Rename(Path.Combine(_temp.RootPath, "File.txt"), "отчёт.txt", isDirectory: false, CancellationToken.None);
        unicodeResult.Succeeded.Should().BeTrue();
        GetActualEntryName(_temp.RootPath, "отчёт.txt").Should().Be("отчёт.txt");

        var dir = Path.Combine(_temp.RootPath, "release.1.0");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "inside.txt"), "ok");

        var caseDirResult = _ops.Rename(dir, "Release.1.0", isDirectory: true, CancellationToken.None);
        caseDirResult.Succeeded.Should().BeTrue();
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

        var result = FileSystemOperations.TryTwoStepCaseRename(
            _temp.RootPath,
            src,
            dst,
            Win32PathHelper.ToExtendedPath(src),
            Win32PathHelper.ToExtendedPath(dst),
            "File.txt",
            (_, _) =>
            {
                calls++;
                return calls == 1 ? 0 : 183; // Step 1 moves to temp; step 2 & rollback both fail!
            });

        result.Should().NotBeNull();
        result!.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.CleanupFailedPath.Should().NotBeNullOrEmpty();
        result.CleanupFailedPath.Should().Contain("~twyx-");
        result.RefreshPlan.Should().NotBeNull();
        result.RefreshPlan!.AffectedDirectories.Should().Contain(_temp.RootPath);
    }

    [Fact]
    public void CreateEmptyFile_CreatesZeroByteFileWithExactNameAndProtectsExistingFile()
    {
        foreach (var name in new[] { "notes.txt", "main.cs", ".gitignore", "LICENSE" })
        {
            var result = _ops.CreateEmptyFile(_temp.RootPath, name, CancellationToken.None);
            result.Succeeded.Should().BeTrue();

            var path = Path.Combine(_temp.RootPath, name);
            File.Exists(path).Should().BeTrue();
            File.ReadAllBytes(path).Should().BeEmpty();
        }

        var existing = Path.Combine(_temp.RootPath, "notes.txt");
        File.WriteAllText(existing, "keep me");

        var conflict = _ops.CreateEmptyFile(_temp.RootPath, "notes.txt", CancellationToken.None);
        conflict.Succeeded.Should().BeFalse();
        conflict.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(existing).Should().Be("keep me");

        var missingParent = Path.Combine(_temp.RootPath, "missing");
        var missing = _ops.CreateEmptyFile(missingParent, "a.txt", CancellationToken.None);
        missing.Succeeded.Should().BeFalse();
        missing.ErrorCode.Should().Be(FileOperationErrorCode.ParentNotFound);
        Directory.Exists(missingParent).Should().BeFalse();
    }

    [Fact]
    public void CreateDirectory_CreatesSingleEmptyFolderProtectsExistingAndRejectsNestedSeparators()
    {
        // Cyrillic + spaces + dot preserved verbatim
        var created = _ops.CreateDirectory(_temp.RootPath, "Релиз 1.2", CancellationToken.None);
        created.Succeeded.Should().BeTrue();
        var folderPath = Path.Combine(_temp.RootPath, "Релиз 1.2");
        Directory.Exists(folderPath).Should().BeTrue();
        Directory.EnumerateFileSystemEntries(folderPath).Should().BeEmpty();

        // Reject nested separator without creating intermediate folder
        var nested = _ops.CreateDirectory(_temp.RootPath, @"a\b", CancellationToken.None);
        nested.Succeeded.Should().BeFalse();
        nested.ErrorCode.Should().Be(FileOperationErrorCode.InvalidPath);
        Directory.Exists(Path.Combine(_temp.RootPath, "a")).Should().BeFalse();

        // Conflict with existing folder preserves its contents
        var insideExistingDir = Path.Combine(folderPath, "keep.txt");
        File.WriteAllText(insideExistingDir, "keep folder");
        var dirConflict = _ops.CreateDirectory(_temp.RootPath, "Релиз 1.2", CancellationToken.None);
        dirConflict.Succeeded.Should().BeFalse();
        dirConflict.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(insideExistingDir).Should().Be("keep folder");

        // Conflict with existing file preserves the file
        var existingFile = Path.Combine(_temp.RootPath, "same-name");
        File.WriteAllText(existingFile, "keep file");
        var fileConflict = _ops.CreateDirectory(_temp.RootPath, "same-name", CancellationToken.None);
        fileConflict.Succeeded.Should().BeFalse();
        fileConflict.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(existingFile).Should().Be("keep file");

        // Missing parent fails without recreating parent
        var vanishedParent = Path.Combine(_temp.RootPath, "vanished");
        var missingParent = _ops.CreateDirectory(vanishedParent, "child", CancellationToken.None);
        missingParent.Succeeded.Should().BeFalse();
        missingParent.ErrorCode.Should().Be(FileOperationErrorCode.ParentNotFound);
        Directory.Exists(vanishedParent).Should().BeFalse();
    }

    private static string GetActualEntryName(string parent, string expected) =>
        Directory.EnumerateFileSystemEntries(parent)
            .Select(Path.GetFileName)
            .Single(name => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase))!;

    public void Dispose() => _temp.Dispose();
}
