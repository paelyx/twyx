using Paelyx.Twyx.Host;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public class DirectoryReaderTests
{
    [Fact]
    public void Read_ListsOnlyImmediateChildrenAndDistinguishesDirectories()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var expected = Prepare(directory);

            var listing = DirectoryReader.Read(directory.FullName, CancellationToken.None);

            Assert.Null(listing.Error);
            Assert.Equivalent(expected, listing.Entries, strict: true);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static DirectoryEntry[] Prepare(DirectoryInfo directory)
    {
        var child = directory.CreateSubdirectory("folder");
        File.WriteAllText(Path.Combine(child.FullName, "nested.txt"), "");
        File.WriteAllText(Path.Combine(directory.FullName, "file.txt"), "");

        return [new DirectoryEntry("folder", true), new DirectoryEntry("file.txt", false)];
    }
}
