using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Navigation;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public sealed class DirectoryNavigationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task Open_NavigatesNestedDirectoryAndIgnoresFileWithoutChangingWorkingDirectory()
    {
        var originalCwd = Directory.GetCurrentDirectory();
        var folderName = "folder 文字" + new string('a', 80);
        var testData = new Builder()
            .WithDirectory(folderName)
            .WithDirectory(Path.Combine(folderName, "empty"))
            .WithFile(Path.Combine(folderName, "file.txt"))
            .WithViewport(10);
        using var navigation = await Prepare(testData);
        var folderPath = Path.Combine(_root.FullName, folderName);
        var emptyPath = Path.Combine(folderPath, "empty");
        var filePath = Path.Combine(folderPath, "file.txt");

        await navigation.ExecuteAsync(Open);
        var pane = navigation.Left;

        var actualLeftPath = pane.Path;
        actualLeftPath.Should().Be(folderPath);

        var actualRightPath = navigation.Right.Path;
        actualRightPath.Should().Be(_root.FullName);

        var actualRightEntryCount = navigation.Right.EntryCount;
        actualRightEntryCount.Should().Be(1);

        var actualLeftEntryCount = pane.EntryCount;
        actualLeftEntryCount.Should().Be(2);

        var directoryFirst = pane.EntryAt(0).Entry.IsDirectory;
        await navigation.ExecuteAsync(directoryFirst ? End : Home);
        if (!directoryFirst && pane.HasParent)
            await navigation.ExecuteAsync(Down);
        var selectedFile = pane.SelectedEntry!.Value;

        var actualFilePath = selectedFile.FullPath;
        actualFilePath.Should().Be(filePath);

        await navigation.ExecuteAsync(Open);

        var actualSelectionAfterOpenFile = pane.SelectedEntry;
        actualSelectionAfterOpenFile.Should().Be(selectedFile);

        var actualLoadingAfterOpenFile = pane.LoadingPath;
        actualLoadingAfterOpenFile.Should().BeNull();

        await navigation.ExecuteAsync(directoryFirst ? Home : End);
        if (directoryFirst && pane.HasParent)
            await navigation.ExecuteAsync(Down);

        var actualEmptySelection = pane.SelectedEntry!.Value.FullPath;
        actualEmptySelection.Should().Be(emptyPath);

        await navigation.ExecuteAsync(Open);

        var actualEmptyPath = pane.Path;
        actualEmptyPath.Should().Be(emptyPath);

        var actualEmptyEntryCount = pane.EntryCount;
        actualEmptyEntryCount.Should().Be(0);

        var actualReadError = pane.ReadError;
        actualReadError.Should().BeNull();

        var actualCursor = pane.Cursor;
        actualCursor.Should().BeNull();
        pane.IsParentSelected.Should().BeTrue();

        var actualCwd = Directory.GetCurrentDirectory();
        actualCwd.Should().Be(originalCwd);
    }

    [Fact]
    public async Task Parent_FromEmptyStartupDirectoryClimbsOneLevelAtATime()
    {
        const string parentName = "parent folder";
        var testData = new Builder()
            .WithDirectory(parentName)
            .WithDirectory(Path.Combine(parentName, "empty"))
            .WithDirectory(Path.Combine(parentName, "sibling"))
            .WithStartupSubPath(Path.Combine(parentName, "empty"))
            .WithViewport(1);
        using var navigation = await Prepare(testData);
        var parentPath = Path.Combine(_root.FullName, parentName);
        var childPath = Path.Combine(parentPath, "empty");

        await navigation.ExecuteAsync(Parent);
        var pane = navigation.Left;

        var actualParentPath = pane.Path;
        actualParentPath.Should().Be(parentPath);

        var actualSelectedChild = pane.SelectedEntry!.Value.FullPath;
        actualSelectedChild.Should().Be(childPath);

        var actualTop = pane.Top;
        actualTop.Should().Be(pane.Cursor);

        await navigation.ExecuteAsync(Parent);

        var actualRootPath = pane.Path;
        actualRootPath.Should().Be(_root.FullName);

        var actualRootEntryCount = pane.EntryCount;
        actualRootEntryCount.Should().Be(1);

        var actualSelectedParent = pane.SelectedEntry!.Value.FullPath;
        actualSelectedParent.Should().Be(parentPath);

        var actualRightPath = navigation.Right.Path;
        actualRightPath.Should().Be(childPath);
    }

    [Fact]
    public async Task Open_RemovedDirectoryKeepsListingUntilAnotherDirectoryIsOpened()
    {
        var testData = new Builder()
            .WithDirectory("first")
            .WithDirectory("second")
            .WithViewport(1);
        using var navigation = await Prepare(testData);
        var pane = navigation.Left;
        var removed = pane.EntryAt(0);
        var remaining = pane.EntryAt(1);
        Directory.Delete(removed.FullPath);

        await navigation.ExecuteAsync(Open);

        var actualOpenError = pane.OpenError;
        actualOpenError.Should().Be(DirectoryReadError.ReadFailed);

        var actualPathAfterFailure = pane.Path;
        actualPathAfterFailure.Should().Be(_root.FullName);

        var actualSelectedAfterFailure = pane.SelectedEntry;
        actualSelectedAfterFailure.Should().Be(removed);

        var actualSecondEntry = pane.EntryAt(1);
        actualSecondEntry.Should().Be(remaining);

        var actualCursorAfterFailure = pane.Cursor;
        actualCursorAfterFailure.Should().Be(0);

        await navigation.ExecuteAsync(Down);

        var actualOpenErrorAfterMove = pane.OpenError;
        actualOpenErrorAfterMove.Should().BeNull();

        await navigation.ExecuteAsync(Open);

        var actualOpenedPath = pane.Path;
        actualOpenedPath.Should().Be(remaining.FullPath);

        var actualEntryCount = pane.EntryCount;
        actualEntryCount.Should().Be(0);

        var actualReadError = pane.ReadError;
        actualReadError.Should().BeNull();
    }

    [Fact]
    public async Task Dispose_PreventsQueuedResultAndRedrawAfterExit()
    {
        var pending = new Queue<Action>();
        var redraws = 0;
        var testData = new Builder();
        var navigation = CreateSession(testData);
        using (navigation)
            await navigation.StartAsync(pending.Enqueue, () => redraws++);

        pending.Should().ContainSingle().Which.Invoke();

        var actualLeftLoadingPath = navigation.Left.LoadingPath;
        actualLeftLoadingPath.Should().Be(_root.FullName);

        var actualRightLoadingPath = navigation.Right.LoadingPath;
        actualRightLoadingPath.Should().Be(_root.FullName);

        var actualRedraws = redraws;
        actualRedraws.Should().Be(0);
    }

    [Fact]
    public async Task Tree_ExpandsNestedSameNamedEmptyAndRemovedFoldersWithRealPaths()
    {
        var originalCwd = Directory.GetCurrentDirectory();
        var testData = new Builder()
            .WithDirectory("a")
            .WithDirectory(Path.Combine("a", "shared"))
            .WithFile(Path.Combine("a", "shared", "from-a.txt"))
            .WithDirectory("b")
            .WithDirectory(Path.Combine("b", "shared"))
            .WithFile(Path.Combine("b", "shared", "from-b.txt"))
            .WithDirectory("empty")
            .WithDirectory("doomed")
            .WithViewport(20);
        using var navigation = await Prepare(testData);
        var branchB = Path.Combine(_root.FullName, "b");
        var sharedA = Path.Combine(_root.FullName, "a", "shared");
        var sharedB = Path.Combine(branchB, "shared");
        var doomedDir = Path.Combine(_root.FullName, "doomed");
        var pane = navigation.Left;

        int IndexOf(string name) =>
            Enumerable.Range(0, pane.EntryCount).First(i => pane.EntryAt(i).Entry.Name == name);

        async Task MoveTo(string name)
        {
            await navigation.ExecuteAsync(Home);
            if (pane.HasParent)
                await navigation.ExecuteAsync(Down);
            var target = IndexOf(name);
            for (var i = 0; i < target; i++)
                await navigation.ExecuteAsync(Down);
        }

        await MoveTo("a");
        await navigation.ExecuteAsync(Expand);
        var actualBranchAState = pane.SelectedEntry!.Value.BranchState;
        actualBranchAState.Should().Be(BranchState.Expanded);

        await MoveTo("b");
        await navigation.ExecuteAsync(Expand);
        var actualBranchBState = pane.SelectedEntry!.Value.BranchState;
        actualBranchBState.Should().Be(BranchState.Expanded);

        var actualSharedEntries = Enumerable.Range(0, pane.EntryCount)
            .Select(pane.EntryAt)
            .Where(e => e.Entry.Name == "shared")
            .Select(e => (e.FullPath, e.Depth))
            .ToArray();
        actualSharedEntries.Should().BeEquivalentTo([(sharedA, 1), (sharedB, 1)]);

        await MoveTo("empty");
        await navigation.ExecuteAsync(Expand);
        var actualEmptyEntry = pane.SelectedEntry!.Value;
        (actualEmptyEntry.BranchState, actualEmptyEntry.IsExpanded).Should().Be((BranchState.Empty, true));

        Directory.Delete(doomedDir);
        await MoveTo("doomed");
        await navigation.ExecuteAsync(Expand);
        var actualDoomedEntry = pane.SelectedEntry!.Value;
        (actualDoomedEntry.IsExpanded, actualDoomedEntry.BranchError).Should().Be((false, DirectoryReadError.ReadFailed));

        await MoveTo("b");
        await navigation.ExecuteAsync(Expand); // moves cursor to b\shared
        var actualSelectedSharedB = pane.SelectedEntry!.Value.FullPath;
        actualSelectedSharedB.Should().Be(sharedB);

        await navigation.ExecuteAsync(Open);
        var actualOpenedSharedB = pane.Path;
        actualOpenedSharedB.Should().Be(sharedB);
        var actualChildFile = pane.EntryAt(0).Entry.Name;
        actualChildFile.Should().Be("from-b.txt");

        await navigation.ExecuteAsync(Parent);
        var actualReturnedPath = pane.Path;
        actualReturnedPath.Should().Be(branchB);
        var actualSelectedAfterParent = pane.SelectedEntry!.Value.FullPath;
        actualSelectedAfterParent.Should().Be(sharedB);
        var actualCwd = Directory.GetCurrentDirectory();
        actualCwd.Should().Be(originalCwd);
    }

    [Fact]
    public async Task OpenInOppositePane_RevealsNestedFileAndReportsMissingFileOnRealDisk()
    {
        var testData = new Builder()
            .WithDirectory("src")
            .WithFile(Path.Combine("src", "Program.cs"))
            .WithDirectory("tests")
            .WithFile(Path.Combine("tests", "Program.cs"))
            .WithViewport(10);
        using var navigation = await Prepare(testData);
        var srcDir = Path.Combine(_root.FullName, "src");
        var srcFile = Path.Combine(srcDir, "Program.cs");
        var testsDir = Path.Combine(_root.FullName, "tests");
        var testsFile = Path.Combine(testsDir, "Program.cs");

        // Expand src and tests in left pane.
        await navigation.ExecuteAsync(Expand); // src
        await navigation.ExecuteAsync(Down); // src\Program.cs
        await navigation.ExecuteAsync(OpenInRightPane);

        navigation.ActiveSide.Should().Be(PaneSide.Left);
        navigation.Right.Path.Should().Be(srcDir);
        navigation.Right.SelectedEntry!.Value.FullPath.Should().Be(srcFile);
        navigation.Right.HighlightWhenInactive.Should().BeTrue();
        navigation.Right.OpenError.Should().BeNull();

        // Delete tests\Program.cs before revealing -> fails with ReadFailed and preserves previous right view.
        await navigation.ExecuteAsync(Down); // tests
        await navigation.ExecuteAsync(Expand); // tests
        await navigation.ExecuteAsync(Down); // tests\Program.cs
        File.Delete(testsFile);
        await navigation.ExecuteAsync(OpenInRightPane);

        navigation.Right.OpenError.Should().Be(DirectoryReadError.ReadFailed);
        navigation.Right.Path.Should().Be(srcDir);
        navigation.Right.SelectedEntry!.Value.FullPath.Should().Be(srcFile);
        navigation.Right.HighlightWhenInactive.Should().BeTrue();

        // Opposite direction (Right -> Left): select src folder from right after returning to root.
        await navigation.ExecuteAsync(SwitchPane);
        await navigation.ExecuteAsync(Parent);
        await navigation.ExecuteAsync(OpenInLeftPane);

        navigation.ActiveSide.Should().Be(PaneSide.Right);
        navigation.Left.Path.Should().Be(srcDir);
        navigation.Left.HighlightWhenInactive.Should().BeFalse();
    }

    private NavigationSession CreateSession(Builder testData)
    {
        foreach (var dir in testData.Directories)
            _root.CreateSubdirectory(dir);

        foreach (var file in testData.Files)
        {
            var filePath = Path.Combine(_root.FullName, file);
            var parent = Path.GetDirectoryName(filePath);
            if (parent is not null)
                Directory.CreateDirectory(parent);
            File.WriteAllText(filePath, "");
        }

        var startupPath = testData.StartupSubPath is null
            ? _root.FullName
            : Path.Combine(_root.FullName, testData.StartupSubPath);
        var navigation = new NavigationSession(startupPath, DirectoryReader.Read);
        if (testData.ViewportRows is int rows)
            navigation.Resize(rows);
        return navigation;
    }

    private async Task<NavigationSession> Prepare(Builder testData)
    {
        var navigation = CreateSession(testData);
        await navigation.StartAsync(action => action(), () => { });
        return navigation;
    }

    private sealed class Builder
    {
        public List<string> Directories { get; } = [];
        public List<string> Files { get; } = [];
        public string? StartupSubPath { get; private set; }
        public int? ViewportRows { get; private set; }

        public Builder WithDirectory(string relativePath)
        {
            Directories.Add(relativePath);
            return this;
        }

        public Builder WithFile(string relativePath)
        {
            Files.Add(relativePath);
            return this;
        }

        public Builder WithStartupSubPath(string relativePath)
        {
            StartupSubPath = relativePath;
            return this;
        }

        public Builder WithViewport(int rows)
        {
            ViewportRows = rows;
            return this;
        }
    }
}
