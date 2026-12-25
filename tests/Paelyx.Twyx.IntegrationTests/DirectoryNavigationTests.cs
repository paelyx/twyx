using FluentAssertions;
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
        pane.Path.Should().Be(folder.FullName);
        navigation.Right.Path.Should().Be(_root.FullName);
        navigation.Right.EntryCount.Should().Be(1);
        pane.EntryCount.Should().Be(2);

        var directoryFirst = pane.EntryAt(0).Entry.IsDirectory;
        await navigation.ExecuteAsync(directoryFirst ? End : Home);
        var selectedFile = pane.SelectedEntry!.Value;
        selectedFile.FullPath.Should().Be(Path.Combine(folder.FullName, "file.txt"));
        await navigation.ExecuteAsync(Open);
        pane.SelectedEntry.Should().Be(selectedFile);
        pane.LoadingPath.Should().BeNull();

        await navigation.ExecuteAsync(directoryFirst ? Home : End);
        pane.SelectedEntry!.Value.FullPath.Should().Be(empty.FullName);
        await navigation.ExecuteAsync(Open);
        pane.Path.Should().Be(empty.FullName);
        pane.EntryCount.Should().Be(0);
        pane.ReadError.Should().BeNull();
        pane.Cursor.Should().BeNull();
        Directory.GetCurrentDirectory().Should().Be(original);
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
        pane.Path.Should().Be(parent.FullName);
        pane.SelectedEntry!.Value.FullPath.Should().Be(child.FullName);
        pane.Top.Should().Be(pane.Cursor);

        await navigation.ExecuteAsync(Parent);
        pane.Path.Should().Be(_root.FullName);
        pane.EntryCount.Should().Be(1);
        pane.SelectedEntry!.Value.FullPath.Should().Be(parent.FullName);
        navigation.Right.Path.Should().Be(child.FullName);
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
        pane.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        pane.Path.Should().Be(_root.FullName);
        pane.SelectedEntry.Should().Be(removed);
        pane.EntryAt(1).Should().Be(remaining);
        pane.Cursor.Should().Be(0);

        await navigation.ExecuteAsync(Down);
        pane.OpenError.Should().BeNull();
        await navigation.ExecuteAsync(Open);
        pane.Path.Should().Be(remaining.FullPath);
        pane.EntryCount.Should().Be(0);
        pane.ReadError.Should().BeNull();
    }

    [Fact]
    public async Task Dispose_PreventsQueuedResultAndRedrawAfterExit()
    {
        var navigation = new NavigationSession(_root.FullName, DirectoryReader.Read);
        var pending = new Queue<Action>();
        var redraws = 0;
        using (navigation)
            await navigation.StartAsync(pending.Enqueue, () => redraws++);

        pending.Should().ContainSingle().Which.Invoke();

        navigation.Left.LoadingPath.Should().Be(_root.FullName);
        navigation.Right.LoadingPath.Should().Be(_root.FullName);
        redraws.Should().Be(0);
    }

    [Fact]
    public async Task Tree_ExpandsNestedSameNamedEmptyAndRemovedFoldersWithRealPaths()
    {
        var originalCwd = Directory.GetCurrentDirectory();
        var branchA = _root.CreateSubdirectory("a");
        var sharedA = branchA.CreateSubdirectory("shared");
        File.WriteAllText(Path.Combine(sharedA.FullName, "from-a.txt"), "");
        var branchB = _root.CreateSubdirectory("b");
        var sharedB = branchB.CreateSubdirectory("shared");
        File.WriteAllText(Path.Combine(sharedB.FullName, "from-b.txt"), "");
        _root.CreateSubdirectory("empty");
        var doomedDir = _root.CreateSubdirectory("doomed");

        using var navigation = new NavigationSession(_root.FullName, DirectoryReader.Read);
        navigation.Resize(20);
        await navigation.StartAsync(action => action(), () => { });
        var pane = navigation.Left;

        // Expand 'a' and 'b' and 'empty'
        int IndexOf(string name) =>
            Enumerable.Range(0, pane.EntryCount).First(i => pane.EntryAt(i).Entry.Name == name);

        async Task MoveTo(string name)
        {
            await navigation.ExecuteAsync(Home);
            var target = IndexOf(name);
            for (var i = 0; i < target; i++)
                await navigation.ExecuteAsync(Down);
        }

        await MoveTo("a");
        await navigation.ExecuteAsync(Expand);
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Expanded);

        await MoveTo("b");
        await navigation.ExecuteAsync(Expand);
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Expanded);

        // Verify distinct full paths for both 'shared' folders
        var sharedEntries = Enumerable.Range(0, pane.EntryCount)
            .Select(pane.EntryAt)
            .Where(e => e.Entry.Name == "shared")
            .ToArray();
        sharedEntries.Should().HaveCount(2);
        sharedEntries.Should().Contain(e => e.FullPath == sharedA.FullName && e.Depth == 1);
        sharedEntries.Should().Contain(e => e.FullPath == sharedB.FullName && e.Depth == 1);

        // Empty folder expands as Empty
        await MoveTo("empty");
        await navigation.ExecuteAsync(Expand);
        pane.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Empty);
        pane.SelectedEntry!.Value.IsExpanded.Should().BeTrue();

        // Removed folder fails expand without remaining expanded
        Directory.Delete(doomedDir.FullName);
        await MoveTo("doomed");
        await navigation.ExecuteAsync(Expand);
        pane.SelectedEntry!.Value.IsExpanded.Should().BeFalse();
        pane.SelectedEntry!.Value.BranchError.Should().Be(DirectoryReadError.ReadFailed);

        // Enter on b\shared opens b\shared as pane root, then Backspace goes to b
        await MoveTo("b");
        await navigation.ExecuteAsync(Expand); // moves cursor to b\shared
        pane.SelectedEntry!.Value.FullPath.Should().Be(sharedB.FullName);
        await navigation.ExecuteAsync(Open);
        pane.Path.Should().Be(sharedB.FullName);
        pane.EntryAt(0).Entry.Name.Should().Be("from-b.txt");

        await navigation.ExecuteAsync(Parent);
        pane.Path.Should().Be(branchB.FullName);
        pane.SelectedEntry!.Value.FullPath.Should().Be(sharedB.FullName);
        Directory.GetCurrentDirectory().Should().Be(originalCwd);
    }
}
