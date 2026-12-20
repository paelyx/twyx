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
        using var navigation = new NavigationSession(_root.FullName, DirectoryReader.Read);
        navigation.Resize(10);
        await navigation.StartAsync(action => action(), () => { });

        await navigation.ExecuteAsync(Open);
        var pane = navigation.Left;
        Assert.Equal(folder.FullName, pane.Path);
        Assert.Equal(_root.FullName, navigation.Right.Path);
        Assert.Equal(1, navigation.Right.EntryCount);
        Assert.Equal(2, pane.EntryCount);

        var directoryFirst = pane.EntryAt(0).Entry.IsDirectory;
        await navigation.ExecuteAsync(directoryFirst ? End : Home);
        var selectedFile = pane.SelectedEntry!.Value;
        Assert.Equal(Path.Combine(folder.FullName, "file.txt"), selectedFile.FullPath);
        await navigation.ExecuteAsync(Open);
        Assert.Equal(selectedFile, pane.SelectedEntry);
        Assert.Null(pane.LoadingPath);

        await navigation.ExecuteAsync(directoryFirst ? Home : End);
        Assert.Equal(empty.FullName, pane.SelectedEntry!.Value.FullPath);
        await navigation.ExecuteAsync(Open);
        Assert.Equal(empty.FullName, pane.Path);
        Assert.Equal(0, pane.EntryCount);
        Assert.Null(pane.ReadError);
        Assert.Null(pane.Cursor);
        Assert.Equal(original, Directory.GetCurrentDirectory());
    }

    [Fact]
    public async Task Parent_FromEmptyStartupDirectoryClimbsOneLevelAtATime()
    {
        var parent = _root.CreateSubdirectory("папка 文字");
        var child = parent.CreateSubdirectory("empty");
        parent.CreateSubdirectory("sibling");
        using var navigation = new NavigationSession(child.FullName, DirectoryReader.Read);
        navigation.Resize(1);
        await navigation.StartAsync(action => action(), () => { });

        await navigation.ExecuteAsync(Parent);
        var pane = navigation.Left;
        Assert.Equal(parent.FullName, pane.Path);
        Assert.Equal(child.FullName, pane.SelectedEntry!.Value.FullPath);
        Assert.Equal(pane.Cursor, pane.Top);

        await navigation.ExecuteAsync(Parent);
        Assert.Equal(_root.FullName, pane.Path);
        Assert.Equal(1, pane.EntryCount);
        Assert.Equal(parent.FullName, pane.SelectedEntry!.Value.FullPath);
        Assert.Equal(child.FullName, navigation.Right.Path);
    }

    [Fact]
    public async Task Open_RemovedDirectoryKeepsListingUntilAnotherDirectoryIsOpened()
    {
        _root.CreateSubdirectory("first");
        _root.CreateSubdirectory("second");
        using var navigation = new NavigationSession(_root.FullName, DirectoryReader.Read);
        navigation.Resize(1);
        await navigation.StartAsync(action => action(), () => { });
        var pane = navigation.Left;
        var removed = pane.EntryAt(0);
        var remaining = pane.EntryAt(1);
        Directory.Delete(removed.FullPath);

        await navigation.ExecuteAsync(Open);
        Assert.Equal(DirectoryReadError.ReadFailed, pane.OpenError);
        Assert.Equal(_root.FullName, pane.Path);
        Assert.Equal(removed, pane.SelectedEntry);
        Assert.Equal(remaining, pane.EntryAt(1));
        Assert.Equal(0, pane.Cursor);

        await navigation.ExecuteAsync(Down);
        Assert.Null(pane.OpenError);
        await navigation.ExecuteAsync(Open);
        Assert.Equal(remaining.FullPath, pane.Path);
        Assert.Equal(0, pane.EntryCount);
        Assert.Null(pane.ReadError);
    }

    [Fact]
    public async Task Dispose_PreventsQueuedResultAndRedrawAfterExit()
    {
        var navigation = new NavigationSession(_root.FullName, DirectoryReader.Read);
        var pending = new Queue<Action>();
        var redraws = 0;
        using (navigation)
            await navigation.StartAsync(pending.Enqueue, () => redraws++);

        Assert.Single(pending).Invoke();

        Assert.Equal(_root.FullName, navigation.Left.LoadingPath);
        Assert.Equal(_root.FullName, navigation.Right.LoadingPath);
        Assert.Equal(0, redraws);
    }
}
