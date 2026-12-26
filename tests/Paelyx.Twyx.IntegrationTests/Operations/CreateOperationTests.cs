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

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("main.cs")]
    [InlineData(".gitignore")]
    [InlineData("LICENSE")]
    public void CreateEmptyFile_CreatesZeroByteFileWithExactName(string name)
    {
        var result = _ops.CreateEmptyFile(_temp.RootPath, name, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.ReadAllBytes(Path.Combine(_temp.RootPath, name)).Should().BeEmpty();
    }

    [Fact]
    public void CreateEmptyFile_ExistingFileKeepsItsContents()
    {
        var existing = Path.Combine(_temp.RootPath, "notes.txt");
        File.WriteAllText(existing, "keep me");

        var result = _ops.CreateEmptyFile(_temp.RootPath, "notes.txt", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(existing).Should().Be("keep me");
    }

    [Fact]
    public void CreateDirectory_PreservesCyrillicNameWithSpaceAndDot()
    {
        const string name = "Релиз 1.2";

        var result = _ops.CreateDirectory(_temp.RootPath, name, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var directory = Directory.EnumerateDirectories(_temp.RootPath).Should().ContainSingle().Which;
        Path.GetFileName(directory).Should().Be(name);
        Directory.EnumerateFileSystemEntries(directory).Should().BeEmpty();
    }

    [Fact]
    public void CreateDirectory_RejectsSeparatorWithoutCreatingIntermediateFolder()
    {
        var result = _ops.CreateDirectory(_temp.RootPath, @"a\b", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.InvalidPath);
        Directory.Exists(Path.Combine(_temp.RootPath, "a")).Should().BeFalse();
    }

    [Fact]
    public void CreateDirectory_ExistingFolderKeepsItsContents()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "existing"));
        var file = Path.Combine(folder.FullName, "keep.txt");
        File.WriteAllText(file, "keep folder");

        var result = _ops.CreateDirectory(_temp.RootPath, folder.Name, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(file).Should().Be("keep folder");
    }

    [Fact]
    public void CreateDirectory_ConflictingFileKeepsItsContents()
    {
        var file = Path.Combine(_temp.RootPath, "same-name");
        File.WriteAllText(file, "keep file");

        var result = _ops.CreateDirectory(_temp.RootPath, "same-name", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(file).Should().Be("keep file");
    }

    [Theory]
    [InlineData(FileOperationKind.CreateFile)]
    [InlineData(FileOperationKind.CreateDirectory)]
    public void Create_MissingParentIsNotRecreated(FileOperationKind kind)
    {
        var parent = Path.Combine(_temp.RootPath, "missing");

        var result = kind == FileOperationKind.CreateFile
            ? _ops.CreateEmptyFile(parent, "child.txt", CancellationToken.None)
            : _ops.CreateDirectory(parent, "child", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.ParentNotFound);
        Directory.Exists(parent).Should().BeFalse();
    }

    public void Dispose() => _temp.Dispose();
}
