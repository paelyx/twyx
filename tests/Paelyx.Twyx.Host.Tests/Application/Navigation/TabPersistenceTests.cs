using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Paths;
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
    [InlineData(@"C:folder", false)]
    [InlineData(@"C:\bad*name", false)]
    [InlineData(@"\folder", false)]
    public void AbsolutePaths_ValidateSyntaxWithoutProbingFolders(string path, bool expected)
    {
        PathComparison.IsValidAbsolutePath(path).Should().Be(expected);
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
