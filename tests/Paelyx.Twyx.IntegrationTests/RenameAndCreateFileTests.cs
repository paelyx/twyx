using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public class RenameAndCreateFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"twyx-ops-{Guid.NewGuid():N}");
    private readonly FileSystemOperations _ops = new();

    public RenameAndCreateFileTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Rename_SupportsRegularAndCaseOnlyRenameForFilesAndFolders()
    {
        var file = Path.Combine(_root, "file.txt");
        File.WriteAllText(file, "content");

        var caseFileResult = _ops.Rename(file, "File.txt", isDirectory: false, CancellationToken.None);
        caseFileResult.Succeeded.Should().BeTrue();
        GetActualEntryName(_root, "File.txt").Should().Be("File.txt");
        File.ReadAllText(Path.Combine(_root, "File.txt")).Should().Be("content");

        var unicodeResult = _ops.Rename(Path.Combine(_root, "File.txt"), "отчёт.txt", isDirectory: false, CancellationToken.None);
        unicodeResult.Succeeded.Should().BeTrue();
        GetActualEntryName(_root, "отчёт.txt").Should().Be("отчёт.txt");

        var dir = Path.Combine(_root, "release.1.0");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "inside.txt"), "ok");

        var caseDirResult = _ops.Rename(dir, "Release.1.0", isDirectory: true, CancellationToken.None);
        caseDirResult.Succeeded.Should().BeTrue();
        GetActualEntryName(_root, "Release.1.0").Should().Be("Release.1.0");
        File.ReadAllText(Path.Combine(_root, "Release.1.0", "inside.txt")).Should().Be("ok");
    }

    [Fact]
    public void Rename_NameConflictPreservesBothObjects()
    {
        var first = Path.Combine(_root, "first.txt");
        var second = Path.Combine(_root, "second.txt");
        File.WriteAllText(first, "one");
        File.WriteAllText(second, "two");

        var result = _ops.Rename(first, "second.txt", isDirectory: false, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(first).Should().Be("one");
        File.ReadAllText(second).Should().Be("two");
    }

    [Fact]
    public void CreateEmptyFile_CreatesZeroByteFileWithExactNameAndProtectsExistingFile()
    {
        foreach (var name in new[] { "notes.txt", "main.cs", ".gitignore", "LICENSE" })
        {
            var result = _ops.CreateEmptyFile(_root, name, CancellationToken.None);
            result.Succeeded.Should().BeTrue();

            var path = Path.Combine(_root, name);
            File.Exists(path).Should().BeTrue();
            File.ReadAllBytes(path).Should().BeEmpty();
        }

        // Conflict preserves existing file's content
        var existing = Path.Combine(_root, "notes.txt");
        File.WriteAllText(existing, "keep me");

        var conflict = _ops.CreateEmptyFile(_root, "notes.txt", CancellationToken.None);
        conflict.Succeeded.Should().BeFalse();
        conflict.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(existing).Should().Be("keep me");

        // Missing parent fails without creating parent
        var missingParent = Path.Combine(_root, "missing");
        var missing = _ops.CreateEmptyFile(missingParent, "a.txt", CancellationToken.None);
        missing.Succeeded.Should().BeFalse();
        missing.ErrorCode.Should().Be(FileOperationErrorCode.ParentNotFound);
        Directory.Exists(missingParent).Should().BeFalse();
    }

    private static string GetActualEntryName(string parent, string expected) =>
        Directory.EnumerateFileSystemEntries(parent)
            .Select(Path.GetFileName)
            .Single(name => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase))!;

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
