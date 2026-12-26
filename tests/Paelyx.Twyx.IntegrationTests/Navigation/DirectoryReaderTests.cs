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
    public void Read_ListsOnlyImmediateChildrenWithCreationTimeAndSizeMetadata()
    {
        var folderCreatedUtc = new DateTimeOffset(2026, 12, 20, 10, 15, 30, TimeSpan.Zero);
        var fileCreatedUtc = new DateTimeOffset(2026, 12, 26, 14, 45, 12, TimeSpan.Zero);
        var emptyCreatedUtc = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
        var testData = new Builder()
            .WithDirectory("folder", nestedFile: "nested.txt", nestedContent: "ignored-nested-bytes", createdUtc: folderCreatedUtc)
            .WithFile("file.txt", content: new byte[740], createdUtc: fileCreatedUtc)
            .WithFile("empty.txt", content: [], createdUtc: emptyCreatedUtc);
        var path = Prepare(testData);

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        var actualEntries = listing.Entries;
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
    }

    [Fact]
    public void Read_IncludesHiddenAndSystemEntriesWithMetadataInFileSystemOrder()
    {
        var hiddenDirCreatedUtc = new DateTimeOffset(2026, 11, 1, 9, 30, 0, TimeSpan.Zero);
        var hiddenFileCreatedUtc = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        var regularFileCreatedUtc = new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
        var systemCreatedUtc = new DateTimeOffset(2026, 11, 2, 18, 45, 0, TimeSpan.Zero);
        var testData = new Builder()
            .WithDirectory("hidden", FileAttributes.Hidden, createdUtc: hiddenDirCreatedUtc)
            .WithFile("secret.txt", FileAttributes.Hidden, content: new byte[64], createdUtc: hiddenFileCreatedUtc)
            .WithFile("regular.txt", content: new byte[32], createdUtc: regularFileCreatedUtc)
            .WithFile("system.txt", FileAttributes.System, content: new byte[128], createdUtc: systemCreatedUtc);
        var path = Prepare(testData);
        var expectedEntries = _directory.EnumerateFileSystemInfos()
            .Select(item => new DirectoryEntry(
                item.Name,
                item is DirectoryInfo,
                new DateTimeOffset(item.CreationTimeUtc, TimeSpan.Zero),
                item is FileInfo file ? file.Length : null,
                (item.Attributes & FileAttributes.Hidden) != 0))
            .ToArray();

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        var actualError = listing.Error;
        actualError.Should().Be(testData.ExpectedError);

        expectedEntries.Should().HaveCount(4);
        var actualEntries = listing.Entries;
        actualEntries.Should().Equal(expectedEntries);
        actualEntries.Should().BeEquivalentTo(testData.ExpectedEntries);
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
            if (dir.NestedFile is not null)
                File.WriteAllText(Path.Combine(created.FullName, dir.NestedFile), dir.NestedContent ?? "");
            if (dir.CreatedUtc is { } createdUtc)
                Directory.SetCreationTimeUtc(created.FullName, createdUtc.UtcDateTime);
            if (dir.Attributes != FileAttributes.Normal)
                created.Attributes |= dir.Attributes;
        }

        foreach (var file in testData.Files)
        {
            var filePath = Path.Combine(_directory.FullName, file.Name);
            File.WriteAllBytes(filePath, file.Content);
            if (file.CreatedUtc is { } createdUtc)
                File.SetCreationTimeUtc(filePath, createdUtc.UtcDateTime);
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
        public List<(string Name, FileAttributes Attributes, string? NestedFile, string? NestedContent, DateTimeOffset? CreatedUtc)> Directories { get; } = [];
        public List<(string Name, FileAttributes Attributes, byte[] Content, DateTimeOffset? CreatedUtc)> Files { get; } = [];
        public string? TargetPath { get; private set; }
        public string? MissingDirectoryName { get; private set; }
        public DirectoryReadError? ExpectedError { get; private set; }
        public List<DirectoryEntry> ExpectedEntries { get; } = [];

        public Builder WithDirectory(
            string name,
            FileAttributes attributes = FileAttributes.Normal,
            string? nestedFile = null,
            string? nestedContent = null,
            DateTimeOffset? createdUtc = null)
        {
            Directories.Add((name, attributes, nestedFile, nestedContent, createdUtc));
            ExpectedEntries.Add(new DirectoryEntry(name, true, createdUtc ?? default, null, (attributes & FileAttributes.Hidden) != 0));
            return this;
        }

        public Builder WithFile(
            string name,
            FileAttributes attributes = FileAttributes.Normal,
            byte[]? content = null,
            DateTimeOffset? createdUtc = null)
        {
            var bytes = content ?? [];
            Files.Add((name, attributes, bytes, createdUtc));
            ExpectedEntries.Add(new DirectoryEntry(name, false, createdUtc ?? default, bytes.Length, (attributes & FileAttributes.Hidden) != 0));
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
