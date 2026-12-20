using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.IntegrationTests;

public sealed class DirectoryNavigationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task Open_NavigatesNestedDirectoryAndIgnoresFileWithoutChangingWorkingDirectory()
    {
        var original = Directory.GetCurrentDirectory();
        var folder = _root.CreateSubdirectory("папка 文字" + new string('a', 80));
        var empty = folder.CreateSubdirectory("empty");
        File.WriteAllText(Path.Combine(folder.FullName, "file.txt"), "");
        var navigation = new DirectoryNavigation(_root.FullName);
        using var loader = new DirectoryLoader(DirectoryReader.Read, action => action(), () => { });
        await loader.LoadAsync(navigation.InitialRead);

        await loader.LoadAsync(navigation.Execute(Open, 10)!);
        var pane = navigation.Left;
        Assert.Equal(folder.FullName, pane.Path);
        Assert.Equal(_root.FullName, navigation.Right.Path);
        Assert.Single(navigation.Right.Listing!.Entries);
        var listing = pane.Listing!;
        Assert.Equal(2, listing.Entries.Length);

        var directoryFirst = listing.Entries[0].IsDirectory;
        navigation.Execute(directoryFirst ? End : Home, 10);
        Assert.Equal(Path.Combine(folder.FullName, "file.txt"), pane.SelectedEntry!.Value.FullPath);
        Assert.Null(navigation.Execute(Open, 10));
        Assert.Same(listing, pane.Listing);
        Assert.Null(pane.LoadingPath);

        navigation.Execute(directoryFirst ? Home : End, 10);
        Assert.Equal(empty.FullName, pane.SelectedEntry!.Value.FullPath);
        await loader.LoadAsync(navigation.Execute(Open, 10)!);
        Assert.Equal(empty.FullName, pane.Path);
        Assert.Empty(pane.Listing!.Entries);
        Assert.Null(pane.Cursor);
        Assert.Equal(original, Directory.GetCurrentDirectory());
    }

    [Fact]
    public async Task Parent_FromEmptyStartupDirectoryClimbsOneLevelAtATime()
    {
        var parent = _root.CreateSubdirectory("папка 文字");
        var child = parent.CreateSubdirectory("empty");
        parent.CreateSubdirectory("sibling");
        var navigation = new DirectoryNavigation(child.FullName);
        using var loader = new DirectoryLoader(DirectoryReader.Read, action => action(), () => { });
        await loader.LoadAsync(navigation.InitialRead);

        await loader.LoadAsync(navigation.Execute(Parent, 1)!);
        var pane = navigation.Left;
        Assert.Equal(parent.FullName, pane.Path);
        Assert.Equal(child.Name, pane.Listing!.Entries[pane.Cursor!.Value].Name);
        Assert.Equal(pane.Cursor, pane.Top);

        await loader.LoadAsync(navigation.Execute(Parent, 1)!);
        Assert.Equal(_root.FullName, pane.Path);
        Assert.Equal(parent.Name, Assert.Single(pane.Listing!.Entries).Name);
        Assert.Equal(child.FullName, navigation.Right.Path);
    }

    [Fact]
    public async Task Open_RemovedDirectoryKeepsListingUntilAnotherDirectoryIsOpened()
    {
        _root.CreateSubdirectory("first");
        _root.CreateSubdirectory("second");
        var navigation = new DirectoryNavigation(_root.FullName);
        using var loader = new DirectoryLoader(DirectoryReader.Read, action => action(), () => { });
        await loader.LoadAsync(navigation.InitialRead);
        var pane = navigation.Left;
        var listing = pane.Listing!;
        var remaining = Path.Combine(_root.FullName, listing.Entries[1].Name);
        Directory.Delete(Path.Combine(_root.FullName, listing.Entries[0].Name));

        await loader.LoadAsync(navigation.Execute(Open, 1)!);
        Assert.Equal(DirectoryReadError.ReadFailed, pane.OpenError);
        Assert.Equal(_root.FullName, pane.Path);
        Assert.Same(listing, pane.Listing);
        Assert.Equal(0, pane.Cursor);

        navigation.Execute(Down, 1);
        Assert.Null(pane.OpenError);
        await loader.LoadAsync(navigation.Execute(Open, 1)!);
        Assert.Equal(remaining, pane.Path);
        Assert.Empty(pane.Listing!.Entries);
    }

    [Fact]
    public async Task Dispose_PreventsQueuedResultAndRedrawAfterExit()
    {
        var navigation = new DirectoryNavigation(_root.FullName);
        var pending = new Queue<Action>();
        var redraws = 0;
        using (var loader = new DirectoryLoader(DirectoryReader.Read, pending.Enqueue, () => redraws++))
            await loader.LoadAsync(navigation.InitialRead);

        Assert.Single(pending).Invoke();

        Assert.Null(navigation.Left.Listing);
        Assert.Null(navigation.Right.Listing);
        Assert.Equal(0, redraws);
    }
}
