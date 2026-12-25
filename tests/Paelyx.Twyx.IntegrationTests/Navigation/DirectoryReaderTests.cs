using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Navigation;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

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
        var path = Prepare(testData);

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
    }

    [Fact]
    public void Read_IncludesHiddenAndSystemEntriesInFileSystemOrder()
    {
        var testData = new Builder()
            .WithDirectory("hidden", FileAttributes.Hidden)
            .WithFile("system.txt", FileAttributes.System);
        var path = Prepare(testData);
        var expectedEntries = _directory.EnumerateFileSystemInfos()
            .Select(item => new DirectoryEntry(item.Name, item is DirectoryInfo))
            .ToArray();

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        expectedEntries.Should().HaveCount(2);
        var actualEntries = listing.Entries;
        actualEntries.Should().Equal(expectedEntries);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Read_DeniedDirectoryReturnsAccessDenied()
    {
        var testData = new Builder()
            .WithDirectory("secret")
            .WithExpectedError(DirectoryReadError.AccessDenied);
        var path = Prepare(testData);
        using var access = DenyListDirectory(_directory);

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
    }

    [Fact]
    public void Read_InvalidPathReturnsReadFailed()
    {
        var testData = new Builder()
            .WithTargetPath("invalid\0path")
            .WithExpectedError(DirectoryReadError.ReadFailed);
        var path = Prepare(testData);

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
    }

    [Fact]
    public void Read_EmptyDirectoryReturnsNoEntriesOrError()
    {
        var testData = new Builder();
        var path = Prepare(testData);

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
    }

    [Fact]
    public void Read_MissingDirectoryReturnsAnErrorAndNoEntries()
    {
        var testData = new Builder()
            .WithMissingDirectory("missing")
            .WithExpectedError(DirectoryReadError.ReadFailed);
        var path = Prepare(testData);

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_CanceledTokenStopsEnumeration(bool empty)
    {
        var testData = new Builder();
        if (!empty)
            testData.WithDirectory("folder");
        var path = Prepare(testData);
        var token = new CancellationToken(canceled: true);

        FluentActions.Invoking(() => DirectoryReader.Read(path, token))
            .Should().Throw<OperationCanceledException>();
    }

    private string Prepare(Builder testData)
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
            var filePath = Path.Combine(_directory.FullName, file.Name);
            File.WriteAllText(filePath, "");
            if (file.Attributes != FileAttributes.Normal)
                File.SetAttributes(filePath, file.Attributes);
        }

        if (testData.TargetPath is not null)
            return testData.TargetPath;

        if (testData.MissingDirectoryName is not null)
            return Path.Combine(_directory.FullName, testData.MissingDirectoryName);

        return _directory.FullName;
    }

    [SupportedOSPlatform("windows")]
    private static IDisposable DenyListDirectory(DirectoryInfo directory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var restricted = directory.GetAccessControl();
        var deny = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        restricted.AddAccessRule(deny);
        directory.SetAccessControl(restricted);
        return new AccessRuleCleanup(directory, restricted, deny);
    }

    [SupportedOSPlatform("windows")]
    private sealed class AccessRuleCleanup(
        DirectoryInfo directory,
        DirectorySecurity security,
        FileSystemAccessRule rule) : IDisposable
    {
        public void Dispose()
        {
            security.RemoveAccessRuleSpecific(rule);
            directory.SetAccessControl(security);
        }
    }

    private sealed class Builder
    {
        public List<(string Name, FileAttributes Attributes, string? NestedFile)> Directories { get; } = [];
        public List<(string Name, FileAttributes Attributes)> Files { get; } = [];
        public string? TargetPath { get; private set; }
        public string? MissingDirectoryName { get; private set; }
        public DirectoryReadError? ExpectedError { get; private set; }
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

        public Builder WithTargetPath(string path)
        {
            TargetPath = path;
            ExpectedEntries.Clear();
            return this;
        }

        public Builder WithMissingDirectory(string name)
        {
            MissingDirectoryName = name;
            ExpectedEntries.Clear();
            return this;
        }

        public Builder WithExpectedError(DirectoryReadError error)
        {
            ExpectedError = error;
            ExpectedEntries.Clear();
            return this;
        }
    }
}
