using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Navigation;

public sealed class JsonTabStoreTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private string FilePath => Path.Combine(_temp.RootPath, JsonTabStore.DefaultFileName);

    [Fact]
    public async Task Restart_PreservesUnvisitedDuplicatesAndExactLabelsWithoutWritingUnchangedTabs()
    {
        var path = Path.Combine(_temp.RootPath, "Mixed Case");
        var tab = new PaneTab(path, "  Проект 🚀  ");
        var tabs = new TabSnapshot([tab, tab, new(Path.Combine(_temp.RootPath, "other"), tab.Label)], [tab]);
        var store = new JsonTabStore(FilePath);
        store.Save(tabs, null).Should().BeNull();
        var original = File.ReadAllBytes(FilePath);
        using var document = JsonDocument.Parse(original);
        document.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        document.RootElement.GetProperty("left")[0].GetProperty("homePath").GetString().Should().Be(path);
        document.RootElement.GetProperty("right")[0].GetProperty("label").GetString().Should().Be(tab.Label);

        for (var i = 0; i < 2; i++)
        {
            using var preventReplacement = File.OpenRead(FilePath);
            TabPersistence.Run(new JsonTabStore(FilePath), (initial, error) =>
            {
                error.Should().BeNull();
                initial.HasSameTabs(tabs).Should().BeTrue();
                using var session = new NavigationSession(_temp.RootPath, (_, _) => throw new InvalidOperationException(), tabs: initial);
                return session.CaptureTabs();
            }).Should().BeNull();
        }
        File.ReadAllBytes(FilePath).Should().Equal(original);

        var restored = store.Load();
        using var posted = new BlockingCollection<Action>();
        using var reopened = new NavigationSession(_temp.RootPath, (_, _) => new DirectoryListing([]), tabs: restored.Tabs);
        await reopened.StartAsync(posted.Add, () => { });
        await reopened.ExecuteAsync(NavigationCommand.CloseTab);
        while (posted.TryTake(out var action))
            action();
        store.Save(reopened.CaptureTabs(), restored.Version).Should().BeNull();
        new JsonTabStore(FilePath).Load().Tabs.Left.Should().Equal(tab, tabs.Left[2]);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"schemaVersion":1,"left":[]}""")]
    [InlineData("""{"schemaVersion":1,"left":[],"right":null}""")]
    [InlineData("""{"schemaVersion":1,"left":[],"right":[null]}""")]
    [InlineData("""{"schemaVersion":1,"left":[],"right":[],"left":[]}""")]
    [InlineData("""{"schemaVersion":1,"left":[{"homePath":"relative","label":"A"}],"right":[]}""")]
    [InlineData("""{"schemaVersion":1,"left":[{"homePath":"\\??\\C:\\folder","label":"A"}],"right":[]}""")]
    [InlineData("""{"schemaVersion":1,"left":[{"homePath":"C:\\","label":" "}],"right":[]}""")]
    [InlineData("""{"schemaVersion":1,"left":[{"homePath":"C:\\","label":"a\nb"}],"right":[]}""")]
    [InlineData("""{"schemaVersion":1,"left":[{"homePath":"C:\\","label":"\uD800"}],"right":[]}""")]
    [InlineData("""{"schemaVersion":2,"left":[],"right":[]}""", TabStoreError.UnsupportedVersion)]
    public void InvalidDocument_WarnsAndDisablesSavingForThisSession(string json, TabStoreError expected = TabStoreError.InvalidData)
    {
        File.WriteAllText(FilePath, json, Encoding.UTF8);
        var original = File.ReadAllBytes(FilePath);

        var result = TabPersistence.Run(new JsonTabStore(FilePath), (tabs, error) =>
        {
            tabs.HasSameTabs(TabSnapshot.Empty).Should().BeTrue();
            error.Should().Be(expected);
            return new TabSnapshot([new(_temp.RootPath, "New")], []);
        });

        result.Should().BeNull();
        File.ReadAllBytes(FilePath).Should().Equal(original);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Save_RejectsUnpairedSurrogatesWithoutReplacingValidTabs(bool inPath)
    {
        var store = new JsonTabStore(FilePath);
        var home = Path.Combine(_temp.RootPath, "Valid 🚀");
        var original = new TabSnapshot([new(home, "Valid 🚀")], []);
        store.Save(original, null).Should().BeNull();
        var bytes = File.ReadAllBytes(FilePath);
        var loaded = store.Load();
        loaded.Tabs.HasSameTabs(original).Should().BeTrue();
        var invalid = inPath ? new PaneTab(home + "\uD800", "Valid") : new PaneTab(home, "\uDC00");

        store.Save(new TabSnapshot([invalid], []), loaded.Version).Should().Be(TabStoreError.InvalidData);

        File.ReadAllBytes(FilePath).Should().Equal(bytes);
        Directory.GetFiles(_temp.RootPath, "*.tmp").Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleWriter_CannotReplaceAnotherSessionsChanges(bool existed)
    {
        var first = new JsonTabStore(FilePath);
        var second = new JsonTabStore(FilePath);
        if (existed)
            first.Save(TabSnapshot.Empty, null).Should().BeNull();
        var version = first.Load().Version;
        var tab = new PaneTab(_temp.RootPath, "Home");
        second.Save(new TabSnapshot([tab], []), second.Load().Version).Should().BeNull();

        first.Save(new TabSnapshot([], [tab]), version).Should().Be(TabStoreError.Conflict);

        first.Load().Tabs.Left.Should().Equal(tab);
        Directory.GetFiles(_temp.RootPath, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task ConcurrentSaves_WithTheSameVersionCommitExactlyOneSnapshot()
    {
        var store = new JsonTabStore(FilePath);
        store.Save(TabSnapshot.Empty, null).Should().BeNull();
        var version = store.Load().Version;
        var tab = new PaneTab(_temp.RootPath, "Home");
        TabSnapshot[] snapshots = [new([tab], []), new([], [tab])];
        using var start = new ManualResetEventSlim();
        var writers = snapshots.Select(snapshot => Task.Run(() =>
        {
            start.Wait();
            return new JsonTabStore(FilePath).Save(snapshot, version);
        })).ToArray();

        start.Set();
        var results = await Task.WhenAll(writers);

        results.Should().ContainSingle(result => result == TabStoreError.Conflict);
        results.Should().ContainSingle(result => result == null);
        store.Load().Tabs.HasSameTabs(snapshots[Array.IndexOf(results, null)]).Should().BeTrue();
        Directory.GetFiles(_temp.RootPath, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public void ExclusiveReaderBlocksLoadingAndFailedReplacementCleansUpTemporaryFile()
    {
        var store = new JsonTabStore(FilePath);
        store.Save(TabSnapshot.Empty, null).Should().BeNull();
        var version = store.Load().Version;
        using (File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            store.Load().Error.Should().Be(TabStoreError.IoError);

        using (File.OpenRead(FilePath))
            store.Save(new TabSnapshot([new(_temp.RootPath, "New")], []), version).Should().NotBeNull();

        store.Load().Version.Should().Be(version);
        Directory.GetFiles(_temp.RootPath, "*.tmp").Should().BeEmpty();
    }

    public void Dispose() => _temp.Dispose();
}
