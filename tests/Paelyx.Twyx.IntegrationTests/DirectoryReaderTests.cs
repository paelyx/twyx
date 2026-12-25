using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public sealed class DirectoryReaderTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void Read_ListsOnlyImmediateChildrenAndDistinguishesDirectories()
    {
        var testData = new Builder()
            .WithDirectory("folder", nestedFile: "nested.txt")
            .WithFile("file.txt");
        Prepare(testData);

        var listing = DirectoryReader.Read(_directory.FullName, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().BeNull();

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
    }

    [Fact]
    public void Read_IncludesHiddenAndSystemEntriesInFileSystemOrder()
    {
        var testData = new Builder()
            .WithDirectory("hidden", FileAttributes.Hidden)
            .WithFile("system.txt", FileAttributes.System);
        Prepare(testData);
        var expectedEntries = _directory.EnumerateFileSystemInfos()
            .Select(item => new DirectoryEntry(item.Name, item is DirectoryInfo))
            .ToArray();

        var listing = DirectoryReader.Read(_directory.FullName, CancellationToken.None);

        expectedEntries.Should().HaveCount(2);
        var actualEntries = listing.Entries;
        actualEntries.Should().Equal(expectedEntries);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Read_DeniedDirectoryReturnsAccessDenied()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var restricted = _directory.GetAccessControl();
        var deny = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        restricted.AddAccessRule(deny);
        try
        {
            _directory.SetAccessControl(restricted);
            var listing = DirectoryReader.Read(_directory.FullName, CancellationToken.None);

            var actualError = listing.Error;
            actualError.Should().Be(DirectoryReadError.AccessDenied);

            var actualEntries = listing.Entries;
            actualEntries.Should().BeEmpty();
        }
        finally
        {
            restricted.RemoveAccessRuleSpecific(deny);
            _directory.SetAccessControl(restricted);
        }
    }

    [Fact]
    public void Read_InvalidPathReturnsReadFailed()
    {
        var listing = DirectoryReader.Read("invalid\0path", CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(DirectoryReadError.ReadFailed);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEmpty();
    }

    [Fact]
    public void Read_EmptyDirectoryReturnsNoEntriesOrError()
    {
        var listing = DirectoryReader.Read(_directory.FullName, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().BeNull();

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEmpty();
    }

    [Fact]
    public void Read_MissingDirectoryReturnsAnErrorAndNoEntries()
    {
        var path = Path.Combine(_directory.FullName, "missing");

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(DirectoryReadError.ReadFailed);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_CanceledTokenStopsEnumeration(bool empty)
    {
        var testData = new Builder();
        if (!empty)
            testData.WithDirectory("folder");
        Prepare(testData);
        var token = new CancellationToken(canceled: true);

        FluentActions.Invoking(() => DirectoryReader.Read(_directory.FullName, token))
            .Should().Throw<OperationCanceledException>();
    }

    private void Prepare(Builder testData)
    {
        foreach (var dir in testData.Directories)
        {
            var created = _directory.CreateSubdirectory(dir.Name);
            if (dir.Attributes != FileAttributes.Normal)
                created.Attributes |= dir.Attributes;
            if (dir.NestedFile is not null)
                File.WriteAllText(Path.Combine(created.FullName, dir.NestedFile), "");
        }

        foreach (var file in testData.Files)
        {
            var path = Path.Combine(_directory.FullName, file.Name);
            File.WriteAllText(path, "");
            if (file.Attributes != FileAttributes.Normal)
                File.SetAttributes(path, file.Attributes);
        }
    }

    private sealed class Builder
    {
        public List<(string Name, FileAttributes Attributes, string? NestedFile)> Directories { get; } = [];
        public List<(string Name, FileAttributes Attributes)> Files { get; } = [];
        public List<DirectoryEntry> ExpectedEntries { get; } = [];

        public Builder WithDirectory(string name, FileAttributes attributes = FileAttributes.Normal, string? nestedFile = null)
        {
            Directories.Add((name, attributes, nestedFile));
            ExpectedEntries.Add(new DirectoryEntry(name, true));
            return this;
        }

        public Builder WithFile(string name, FileAttributes attributes = FileAttributes.Normal)
        {
            Files.Add((name, attributes));
            ExpectedEntries.Add(new DirectoryEntry(name, false));
            return this;
        }
    }
}
