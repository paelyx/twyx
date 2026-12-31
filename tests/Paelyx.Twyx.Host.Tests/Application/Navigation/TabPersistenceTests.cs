using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Application.Navigation;

public sealed class TabPersistenceTests
{
    [Theory]
    [InlineData(@"c:\", true)]
    [InlineData(@"C:\  Work  \", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\server\share\folder", true)]
    [InlineData(@"\\server", false)]
    [InlineData(@"\\?\C:\", false)]
    [InlineData(@"\\.\device", false)]
    [InlineData(@"\??\C:\folder", false)]
    [InlineData(@"/??/C:/folder", false)]
    [InlineData(@"1:\folder", false)]
    [InlineData(@"//server/share/folder", true)]
    [InlineData(@"C:folder", false)]
    [InlineData(@"C:\bad*name", false)]
    [InlineData(@"\folder", false)]
    public void AbsolutePaths_ValidateSyntaxWithoutProbingFolders(string path, bool expected)
    {
        new PaneTab(path, "Home").IsValid().Should().Be(expected);
    }

    [Fact]
    public async Task Restore_UsesResolvedPathsForBothVisibleAndLazyTabsAndKeepsOriginalSnapshot()
    {
        var tabs = new TabSnapshot(
            [new(@"c:\Top\First\.", "First"), new(@"c:\Top\First\..\Second. ", "Second")],
            [new(@"\\server\share\A\..\B", "Remote")]);
        var reads = new ConcurrentQueue<string>();
        var callbacks = new ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"C:\Start", (path, _) =>
        {
            reads.Enqueue(path);
            return new DirectoryListing([]);
        }, tabs: tabs);

        async Task Run(Task task)
        {
            await task;
            while (callbacks.TryDequeue(out var callback))
                callback();
        }

        await Run(session.StartAsync(callbacks.Enqueue, () => { }));
        session.Left.Path.Should().Be(@"c:\Top\First");
        session.Right.Path.Should().Be(@"\\server\share\B");
        await Run(session.ExecuteAsync(NavigationCommand.Parent));
        session.Left.Path.Should().Be(@"c:\Top");
        await Run(session.ExecuteAsync(NavigationCommand.GoToTabHome));
        session.Left.Path.Should().Be(@"c:\Top\First");

        reads.Clear();
        await Run(session.ExecuteAsync(NavigationCommand.NextTab));
        await Run(session.ExecuteAsync(NavigationCommand.GoToTabHome));
        await Run(session.ExecuteAsync(NavigationCommand.Parent));
        await Run(session.ExecuteAsync(NavigationCommand.Parent));
        await Run(session.ExecuteAsync(NavigationCommand.GoToTabHome));
        reads.Should().Equal(@"c:\Top\Second. ", @"c:\Top", @"c:\", @"c:\Top\Second. ");
        session.CaptureTabs().HasSameTabs(tabs).Should().BeTrue();
    }

    [Fact]
    public void NormalExit_SavesOnlyFinalStateAndReportsWriteFailure()
    {
        var initial = new TabSnapshot([], [new(@"C:\Home", "Home")]);
        var store = new Store(new TabLoadResult(initial, "original")) { SaveError = TabStoreError.Conflict };

        var error = TabPersistence.Run(store, (tabs, warning) =>
        {
            warning.Should().BeNull();
            tabs.HasSameTabs(initial).Should().BeTrue();
            store.Saves.Should().BeEmpty();
            return TabSnapshot.Empty;
        });

        error.Should().Be(TabStoreError.Conflict);
        store.Saves.Should().Equal((TabSnapshot.Empty, "original"));
    }

    [Fact]
    public void ExceptionalExit_DoesNotSave()
    {
        var store = new Store(new TabLoadResult(TabSnapshot.Empty));

        Action run = () => TabPersistence.Run(store, (_, _) => throw new InvalidOperationException());

        run.Should().Throw<InvalidOperationException>();
        store.Saves.Should().BeEmpty();
    }

    [Fact]
    public void NoConfigurationDirectory_StartsWithoutRestoringOrSaving()
    {
        var error = TabPersistence.Run(null, (tabs, warning) =>
        {
            warning.Should().NotBeNull();
            tabs.HasSameTabs(TabSnapshot.Empty).Should().BeTrue();
            return new TabSnapshot([new(@"C:\Home", "Home")], []);
        });

        error.Should().BeNull();
    }

    [Fact]
    public void MissingFileWithoutPins_DoesNotWrite()
    {
        var store = new Store(new TabLoadResult(TabSnapshot.Empty));

        TabPersistence.Run(store, (_, _) => new TabSnapshot([], [])).Should().BeNull();

        store.Saves.Should().BeEmpty();
    }

    private sealed class Store(TabLoadResult initial) : ITabStore
    {
        public List<(TabSnapshot Tabs, string? Version)> Saves { get; } = [];
        public TabStoreError? SaveError { get; init; }

        public TabLoadResult Load() => initial;

        public TabStoreError? Save(TabSnapshot tabs, string? expectedVersion)
        {
            Saves.Add((tabs, expectedVersion));
            return SaveError;
        }
    }
}
