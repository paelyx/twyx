using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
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
        var expected = Prepare(_directory);

        var listing = DirectoryReader.Read(_directory.FullName, CancellationToken.None);

        Assert.Null(listing.Error);
        Assert.Equivalent(expected, listing.Entries, strict: true);
    }

    [Fact]
    public void Read_IncludesHiddenAndSystemEntriesInFileSystemOrder()
    {
        var hidden = _directory.CreateSubdirectory("hidden");
        hidden.Attributes |= FileAttributes.Hidden;
        var file = Path.Combine(_directory.FullName, "system.txt");
        File.WriteAllText(file, "");
        File.SetAttributes(file, FileAttributes.System);
        var expected = _directory.EnumerateFileSystemInfos()
            .Select(item => new DirectoryEntry(item.Name, item is DirectoryInfo)).ToArray();

        var listing = DirectoryReader.Read(_directory.FullName, CancellationToken.None);

        Assert.Equal(2, expected.Length);
        Assert.Equal(expected, listing.Entries);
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

            Assert.Equal(DirectoryReadError.AccessDenied, listing.Error);
            Assert.Empty(listing.Entries);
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

        Assert.Equal(DirectoryReadError.ReadFailed, listing.Error);
        Assert.Empty(listing.Entries);
    }

    [Fact]
    public void Read_EmptyDirectoryReturnsNoEntriesOrError()
    {
        var listing = DirectoryReader.Read(_directory.FullName, CancellationToken.None);

        Assert.Null(listing.Error);
        Assert.Empty(listing.Entries);
    }

    [Fact]
    public void Read_MissingDirectoryReturnsAnErrorAndNoEntries()
    {
        var path = Path.Combine(_directory.FullName, "missing");

        var listing = DirectoryReader.Read(path, CancellationToken.None);

        Assert.Equal(DirectoryReadError.ReadFailed, listing.Error);
        Assert.Empty(listing.Entries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_CanceledTokenStopsEnumeration(bool empty)
    {
        if (!empty)
            _directory.CreateSubdirectory("folder");
        var token = new CancellationToken(canceled: true);

        Assert.Throws<OperationCanceledException>(() => DirectoryReader.Read(_directory.FullName, token));
    }

    private static DirectoryEntry[] Prepare(DirectoryInfo directory)
    {
        var child = directory.CreateSubdirectory("folder");
        File.WriteAllText(Path.Combine(child.FullName, "nested.txt"), "");
        File.WriteAllText(Path.Combine(directory.FullName, "file.txt"), "");

        return [new DirectoryEntry("folder", true), new DirectoryEntry("file.txt", false)];
    }
}
