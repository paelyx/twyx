using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class CreateOperationTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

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

    public void Dispose() => _temp.Dispose();
}
