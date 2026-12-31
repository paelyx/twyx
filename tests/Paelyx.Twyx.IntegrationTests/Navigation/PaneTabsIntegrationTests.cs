using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public sealed class PaneTabsIntegrationTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();

    private string CreateDir(params string[] parts)
    {
        var path = Path.Combine([_temp.RootPath, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private void CreateFile(string content, params string[] parts)
    {
        var path = Path.Combine([_temp.RootPath, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public async Task Pin_RejectsUnpairedSurrogateWithoutRedirectingToAnotherDirectory()
    {
        var invalid = CreateDir("A\uD800B");
        var replacement = CreateDir("A\uFFFDB");
        CreateFile("different directory", "A\uFFFDB", "control.txt");
        var good = CreateDir("Valid 🚀");
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(invalid, DirectoryReader.Read,
            tabs: new TabSnapshot([], [new(good, "Valid 🚀")]));
        var rejected = 0;
        session.Resize(8);
        await session.StartAsync(posted.Add, () => { }, onPinRejected: () => rejected++);
        Drain(posted);
        session.Left.IsReadyForDirectoryOperation.Should().BeTrue();
        session.Left.EntryCount.Should().Be(0);

        await session.ExecuteAsync(PinTab);
        rejected.Should().Be(1);
        session.LeftTabs.HasTabs.Should().BeFalse();
        session.Left.Path.Should().Be(invalid);
        await session.ExecuteAsync(Parent);
        Drain(posted);
        await SelectEntryByNameAsync(session, "A\uFFFDB");
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.EntryAt(0).Entry.Name.Should().Be("control.txt");
        await session.ExecuteAsync(PinTab);
        rejected.Should().Be(1);

        var store = new JsonTabStore(Path.Combine(_temp.RootPath, JsonTabStore.DefaultFileName));
        store.Save(session.CaptureTabs(), null).Should().BeNull();
        var restored = store.Load().Tabs;
        restored.Left.Should().Equal(new PaneTab(replacement, "A\uFFFDB"));
        restored.Right.Should().Equal(new PaneTab(good, "Valid 🚀"));
    }

    [Theory]
    [InlineData("A\u2028B", "A B")]
    [InlineData("A\u2029B", "A B")]
    [InlineData("A\u0085B", "A B")]
    [InlineData("A\u007FB", "A B")]
    [InlineData("\u00A0", "Folder")]
    [InlineData("  Work 🚀", "  Work 🚀")]
    public async Task Pin_ProducesSingleLineLabelAndPersistsLastClosureOnOtherSide(string name, string expectedLabel)
    {
        var left = CreateDir(name);
        var right = CreateDir("Other");
        var store = new JsonTabStore(Path.Combine(_temp.RootPath, JsonTabStore.DefaultFileName));
        store.Save(new TabSnapshot([], [new(right, "Other")]), null).Should().BeNull();
        var initial = store.Load();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(left, DirectoryReader.Read, tabs: initial.Tabs);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);
        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(CloseTab);

        store.Save(session.CaptureTabs(), initial.Version).Should().BeNull();

        var restored = store.Load();
        restored.Error.Should().BeNull();
        restored.Tabs.Left.Should().Equal(new PaneTab(left, expectedLabel));
        restored.Tabs.Right.Should().BeEmpty();
    }

    [Fact]
    public async Task Restart_RestoresBothSidesAtHomeThenPersistsEveryClosureIncludingTheLast()
    {
        var start = CreateDir("Start");
        var a = CreateDir("Start", "A");
        var b = CreateDir("Start", "A", "B");
        var sub = CreateDir("Start", "A", "B", "sub");
        var c = CreateDir("Start", "C");
        CreateFile("mark", "Start", "C", "entry.txt");
        var file = Path.Combine(_temp.RootPath, "config", JsonTabStore.DefaultFileName);
        using var posted = new BlockingCollection<Action>();

        async Task Run(string expectedLeft, params NavigationCommand[] commands)
        {
            var store = new JsonTabStore(file);
            var loaded = store.Load();
            loaded.Error.Should().BeNull();
            using var session = new NavigationSession(start, DirectoryReader.Read, tabs: loaded.Tabs);
            session.Resize(8);
            await session.StartAsync(posted.Add, () => { });
            Drain(posted);
            session.Left.Path.Should().Be(loaded.Tabs.Left.FirstOrDefault()?.HomePath ?? start);
            session.Right.Path.Should().Be(loaded.Tabs.Right.FirstOrDefault()?.HomePath ?? start);
            session.ActiveSide.Should().Be(PaneSide.Left);
            session.Left.HasMarks.Should().BeFalse();
            session.Right.HasMarks.Should().BeFalse();
            foreach (var command in commands)
            {
                await session.ExecuteAsync(command);
                Drain(posted);
                if (command == ToggleMark)
                    session.Active.MarkCount.Should().Be(1);
            }

            session.Left.Path.Should().Be(expectedLeft);
            var final = session.CaptureTabs();
            if (!final.HasSameTabs(loaded.Tabs))
                store.Save(final, loaded.Version).Should().BeNull();
        }

        void Check(PaneTab[] left, PaneTab[] right)
        {
            var loaded = new JsonTabStore(file).Load();
            loaded.Error.Should().BeNull();
            loaded.Tabs.Left.Should().Equal(left);
            loaded.Tabs.Right.Should().Equal(right);
        }

        await Run(start);
        File.Exists(file).Should().BeFalse();
        await Run(sub, Open, PinTab, Open, PinTab, Open, SwitchPane, Down, Open, PinTab, ToggleMark);
        Check([new(a, "A"), new(b, "B")], [new(c, "C")]);
        await Run(b, NextTab, Open, GoToTabHome);
        await Run(a, NextTab, CloseTab);
        Check([new(a, "A")], [new(c, "C")]);
        await Run(a, CloseTab);
        Check([], [new(c, "C")]);
        await Run(start, SwitchPane, CloseTab);
        Check([], []);
        await Run(start);
        Check([], []);
    }

    [Fact]
    public async Task Restore_FileInsteadOfHomeDoesNotLaunchAndCanBeRetriedAfterRecreation()
    {
        CreateFile("file", "missing");
        var missing = Path.Combine(_temp.RootPath, "missing");
        var other = CreateDir("other");
        var tabs = new TabSnapshot([new(missing, "Home"), new(other, "Other")], []);
        var launcher = new CountingFileLauncher();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(other, DirectoryReader.Read, fileLauncher: launcher, tabs: tabs);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);
        session.Left.ReadError.Should().NotBeNull();
        session.Right.IsReadyForDirectoryOperation.Should().BeTrue();
        await session.ExecuteAsync(NextTab);
        Drain(posted);
        session.Left.IsReadyForDirectoryOperation.Should().BeTrue();
        await session.ExecuteAsync(PreviousTab);
        File.Delete(missing);
        Directory.CreateDirectory(missing);
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        session.Left.Path.Should().Be(missing);
        session.Left.IsReadyForDirectoryOperation.Should().BeTrue();
        launcher.LaunchCount.Should().Be(0);
        session.CaptureTabs().HasSameTabs(tabs).Should().BeTrue();
    }

    [Fact]
    public async Task EndToEnd_AcceptanceScenario_BothSidesIndependentWithRealFilesystem()
    {
        // Build isolated directory tree: A (with expanded branch + nested file), B (with many files for scroll + branch), C, and Right folders R1/R2.
        var dirA = CreateDir("A");
        var dirANested = CreateDir("A", "BranchA");
        CreateFile("nested", "A", "BranchA", "nested.txt");
        var dirB = CreateDir("A", "B");
        var dirBBranch = CreateDir("A", "B", "SubB");
        CreateFile("b", "A", "B", "SubB", "inside-b.txt");
        for (var i = 1; i <= 15; i++)
            CreateFile($"content-{i}", "A", "B", $"item-{i:00}.txt");
        var dirC = CreateDir("A", "B", "C");
        CreateFile("c", "A", "B", "C", "c.txt");

        var dirR1 = CreateDir("A", "R1");
        var dirR2 = CreateDir("A", "R1", "R2");
        CreateFile("r1", "A", "R1", "r1.txt");
        CreateFile("r2", "A", "R1", "R2", "r2.txt");

        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(dirA, DirectoryReader.Read);
        session.Resize(5, 5);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        // 1. In A, expand BranchA, place cursor on nested.txt, pin A -> label stays "A" (not BranchA or nested.txt).
        await SelectEntryByNameAsync(session, "BranchA");
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down);
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(dirANested, "nested.txt"));

        await session.ExecuteAsync(PinTab);
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(dirA, "A"));
        session.LeftTabs.ActiveIndex.Should().Be(0);

        // 2. Navigate into B, scroll list, expand SubB, remember row; label remains "A".
        await SelectEntryByNameAsync(session, "B");
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.Path.Should().Be(dirB);
        await SelectEntryByNameAsync(session, "SubB");
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(End); // scroll to bottom of B
        var expectedTab1Cursor = session.Left.Cursor;
        var expectedTab1Top = session.Left.Top;
        var expectedTab1Entry = session.Left.SelectedEntry!.Value.FullPath;
        expectedTab1Top.Should().BePositive();
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(dirA, "A"));

        // 3. Pin B as second tab; in it navigate into C.
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(dirA, "A"), new PaneTab(dirB, "B"));
        session.LeftTabs.ActiveIndex.Should().Be(1);
        await SelectEntryByNameAsync(session, "C");
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.Path.Should().Be(dirC);

        // 4. Switch back to first tab and verify B, original scroll, cursor, and expanded SubB branch.
        await session.ExecuteAsync(PreviousTab);
        session.LeftTabs.ActiveIndex.Should().Be(0);
        session.Left.Path.Should().Be(dirB);
        session.Left.Cursor.Should().Be(expectedTab1Cursor);
        session.Left.Top.Should().Be(expectedTab1Top);
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(expectedTab1Entry);
        var entriesInTab1 = Enumerable.Range(0, session.Left.EntryCount).Select(i => session.Left.EntryAt(i).FullPath).ToArray();
        entriesInTab1.Should().Contain(Path.Combine(dirBBranch, "inside-b.txt"));

        // 5. Switch back to second tab and verify C.
        await session.ExecuteAsync(NextTab);
        session.LeftTabs.ActiveIndex.Should().Be(1);
        session.Left.Path.Should().Be(dirC);

        // 6. Alt+Home (GoToTabHome) opens B.
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        session.Left.Path.Should().Be(dirB);

        // 7. Close second tab, then close first tab -> tab bar hides, pane stays in B.
        await session.ExecuteAsync(CloseTab);
        session.LeftTabs.Tabs.Should().Equal(new PaneTab(dirA, "A"));
        session.Left.Path.Should().Be(dirB);

        await session.ExecuteAsync(CloseTab);
        session.LeftTabs.HasTabs.Should().BeFalse();
        session.Left.Path.Should().Be(dirB);

        // 8. Repeat independently on Right side.
        await session.ExecuteAsync(SwitchPane);
        await SelectEntryByNameAsync(session, "R1");
        await session.ExecuteAsync(Open);
        Drain(posted);
        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(PinTab);
        Drain(posted);
        await SelectEntryByNameAsync(session, "R2");
        await session.ExecuteAsync(Open);
        Drain(posted);

        session.RightTabs.Tabs.Should().Equal(new PaneTab(dirR1, "R1"), new PaneTab(dirR1, "R1"));
        session.Right.Path.Should().Be(dirR2);
        session.LeftTabs.HasTabs.Should().BeFalse();
        session.Left.Path.Should().Be(dirB);

        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);
        session.Right.Path.Should().Be(dirR1);
    }

    [Fact]
    public async Task GoToTabHome_DisappearedHomeAndFileAtHomePath_SetOpenErrorAndNeverLaunchFile()
    {
        var homeDir = CreateDir("HomeFolder");
        var otherDir = CreateDir("OtherFolder");
        CreateFile("stay", "OtherFolder", "stay.txt");

        var launcher = new CountingFileLauncher();
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(homeDir, DirectoryReader.Read, fileLauncher: launcher);
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);

        // Pin HomeFolder, then navigate to parent -> OtherFolder.
        await session.ExecuteAsync(PinTab);
        await session.ExecuteAsync(Parent);
        Drain(posted);
        await SelectEntryByNameAsync(session, "OtherFolder");
        await session.ExecuteAsync(Open);
        Drain(posted);
        session.Left.Path.Should().Be(otherDir);

        // Delete HomeFolder on disk -> GoToTabHome fails with OpenError and keeps OtherFolder intact.
        Directory.Delete(homeDir, recursive: false);
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);

        session.Left.Path.Should().Be(otherDir);
        session.Left.OpenError.Should().NotBeNull();
        session.Left.EntryAt(0).Entry.Name.Should().Be("stay.txt");
        launcher.LaunchCount.Should().Be(0);

        // Replace HomeFolder path with a regular FILE -> GoToTabHome fails with OpenError and NEVER launches the file!
        File.WriteAllText(homeDir, "not a directory");
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);

        session.Left.Path.Should().Be(otherDir);
        session.Left.OpenError.Should().NotBeNull();
        launcher.LaunchCount.Should().Be(0);

        // Remove file and recreate HomeFolder directory -> GoToTabHome succeeds on retry!
        File.Delete(homeDir);
        Directory.CreateDirectory(homeDir);
        await session.ExecuteAsync(GoToTabHome);
        Drain(posted);

        session.Left.Path.Should().Be(homeDir);
        session.Left.OpenError.Should().BeNull();
    }

    private static async Task SelectEntryByNameAsync(NavigationSession session, string name)
    {
        await session.ExecuteAsync(Home);
        if (session.Active.IsParentSelected)
            await session.ExecuteAsync(Down);

        var maxSteps = session.Active.EntryCount + 2;
        for (var i = 0; i < maxSteps; i++)
        {
            if (session.Active.SelectedEntry is { } entry &&
                string.Equals(entry.Entry.Name, name, StringComparison.OrdinalIgnoreCase))
                return;

            await session.ExecuteAsync(Down);
        }

        throw new InvalidOperationException($"Entry '{name}' not found in '{session.Active.Path}'.");
    }

    private static void Drain(BlockingCollection<Action> pending)
    {
        while (pending.TryTake(out var action))
            action();
    }

    private sealed class CountingFileLauncher : IFileLauncher
    {
        public int LaunchCount { get; private set; }

        public FileLaunchResult Open(string fullPath)
        {
            LaunchCount++;
            return FileLaunchResult.Success;
        }
    }

    public void Dispose() => _temp.Dispose();
}
