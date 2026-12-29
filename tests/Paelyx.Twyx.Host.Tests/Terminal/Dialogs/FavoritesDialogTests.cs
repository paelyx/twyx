using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Favorites;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Dialogs;

[Collection(nameof(HeadlessTerminal))]
public class FavoritesDialogTests
{
    [Theory]
    [InlineData(FavoriteError.AlreadyExists, "Already in favorites")]
    [InlineData(FavoriteError.CorruptData, "Favorites file is corrupted.")]
    [InlineData(FavoriteError.AccessDenied, "Access denied to favorites file.")]
    [InlineData(FavoriteError.IoError, "Could not save favorites.")]
    public void Formatter_AddOutcomeMessagesAreEnglish(FavoriteError error, string expected)
    {
        FavoritesMessageFormatter.FormatAddOutcome(new(FavoriteMutationKind.Add, false, [], Error: error))
            .Should().Be(expected);
        FavoritesMessageFormatter.FormatAddOutcome(new(FavoriteMutationKind.Add, true, []))
            .Should().Be("Added to favorites");
    }

    [Fact]
    public async Task RenameSecondDuplicateAfterScroll_UpdatesOnlyThatRowSupportsDeleteKeyCancelEmptyAndSaveError()
    {
        var items = Enumerable.Range(0, 20)
            .Select(i => i switch
            {
                14 => new Favorite("temp", @"C:\temp"),
                15 => new Favorite("temp", @"D:\temp"),
                _ => new Favorite($"Item {i:00}", $@"C:\folders\item-{i:00}")
            })
            .ToArray();
        var store = new MemoryFavoritesStore(items);
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 12);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 8);

        app.Invoke(() =>
        {
            Drain(posted);
            // Scroll down past the first screen to row 15 (second "temp" entry).
            for (var i = 0; i < 15; i++)
                Press(app, KeyCode.CursorDown);

            dialog.FavoritesListView.SelectedItem.Should().Be(15);
            dialog.FavoritesListView.Viewport.Top.Should().BePositive();
            var savedTop = dialog.FavoritesListView.Viewport.Top;
            var sourceBefore = dialog.FavoritesListView.Source;

            // F2 opens inline editor with full name selected by graphemes; list cannot steal focus.
            Press(app, KeyCode.F2);
            dialog.IsRenaming.Should().BeTrue();
            dialog.RenameField.HasFocus.Should().BeTrue();
            dialog.RenameField.Visible.Should().BeTrue();
            dialog.RenameField.SelectedText.Should().Be("temp");
            dialog.FavoritesListView.CanFocus.Should().BeFalse();

            // Typing Tab, Down, and Del must keep focus in editor and edit draft instead of moving or deleting bookmark.
            Press(app, KeyCode.Tab);
            dialog.RenameField.HasFocus.Should().BeTrue();
            Press(app, KeyCode.CursorDown);
            dialog.FavoritesListView.SelectedItem.Should().Be(15);
            app.RaisePasteEvent("Проект: сборкиX");
            Press(app, KeyCode.CursorLeft);
            Press(app, KeyCode.Delete);
            dialog.RenameField.Text.Should().Be("Проект: сборки");
            store.SaveCalls.Should().Be(0);
            ReferenceEquals(dialog.FavoritesListView.Source, sourceBefore).Should().BeTrue();

            // Whitespace-only submit rejected in place without saving.
            dialog.RenameField.Text = "   ";
            Press(app, KeyCode.Enter);
            dialog.IsRenaming.Should().BeTrue();
            dialog.StatusText.Should().Contain("empty");
            store.SaveCalls.Should().Be(0);

            // Simulate save error -> keeps draft and editor open for retry.
            store.NextSaveError = new(FavoriteError.IoError, "Disk full");
            dialog.RenameField.Text = "Проект: сборки";
            Press(app, KeyCode.Enter);
            Drain(posted);
            dialog.IsRenaming.Should().BeTrue();
            dialog.RenameField.HasFocus.Should().BeTrue();
            dialog.RenameField.Text.Should().Be("Проект: сборки");
            dialog.StatusText.Should().Contain("Disk full");
            store.Items[15].Name.Should().Be("temp");

            // Clear error and retry Enter -> commits ONLY row 15, leaves row 14 as "temp".
            store.NextSaveError = null;
            Press(app, KeyCode.Enter);
            Drain(posted);
            dialog.IsRenaming.Should().BeFalse();
            dialog.FavoritesListView.HasFocus.Should().BeTrue();
            dialog.FavoritesListView.SelectedItem.Should().Be(15);
            dialog.FavoritesListView.Viewport.Top.Should().Be(savedTop);
            store.Items[14].Name.Should().Be("temp");
            store.Items[15].Name.Should().Be("Проект: сборки");
            dialog.FavoritesListView.Source!.ToList()[14]!.ToString().Should().StartWith("temp ");
            dialog.FavoritesListView.Source!.ToList()[15]!.ToString().Should().StartWith("Проект: сборки");

            // Confirming unchanged name does NOT write to store.
            var savesBeforeNoOp = store.SaveCalls;
            Press(app, KeyCode.F2);
            Press(app, KeyCode.Enter);
            Drain(posted);
            store.SaveCalls.Should().Be(savesBeforeNoOp);

            // F2 -> edit -> Esc discards draft without saving, list stays open; second Esc closes dialog.
            Press(app, KeyCode.F2);
            app.RaisePasteEvent("Discarded");
            Press(app, KeyCode.Esc);
            dialog.IsRenaming.Should().BeFalse();
            dialog.IsRunning.Should().BeTrue();
            dialog.FavoritesListView.HasFocus.Should().BeTrue();
            store.Items[15].Name.Should().Be("Проект: сборки");
            store.SaveCalls.Should().Be(savesBeforeNoOp);

            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
        dialog.IsRunning.Should().BeFalse();
    }

    [Fact]
    public async Task InlineRename_HelpRestoresDraftSelectionAndCaretAndResizeRepositionsEditor()
    {
        var store = new MemoryFavoritesStore([
            new Favorite("Alpha", @"C:\Alpha"),
            new Favorite("Beta", @"C:\Beta"),
            new Favorite("Gamma", @"C:\Gamma")
        ]);
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 20);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 76, 16);

        var sawHelp = false;
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog)
                return;
            sawHelp = true;
            Press(app, KeyCode.Esc);
        };

        app.Invoke(() =>
        {
            Drain(posted);
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.F2);
            dialog.RenameField.Text = "DraftName";
            dialog.RenameField.SelectedStart = 0;
            dialog.RenameField.InsertionPoint = 5;

            Press(app, KeyCode.F1);
            sawHelp.Should().BeTrue();
            dialog.IsRenaming.Should().BeTrue();
            dialog.RenameField.HasFocus.Should().BeTrue();
            dialog.RenameField.Text.Should().Be("DraftName");
            dialog.RenameField.SelectedStart.Should().Be(0);
            dialog.RenameField.InsertionPoint.Should().Be(5);

            // Shrink terminal while renaming: row stays visible and rename field stays on the selected visible row.
            app.Driver!.SetScreenSize(44, 10);
            var expectedRow = dialog.FavoritesListView.Frame.Y + (dialog.FavoritesListView.SelectedItem!.Value - dialog.FavoritesListView.Viewport.Top);
            dialog.RenameField.Frame.Y.Should().Be(expectedRow);
            dialog.RenameField.HasFocus.Should().BeTrue();

            Press(app, KeyCode.Esc);
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
    }

    [Fact]
    public async Task Remove_SelectsNextThenPreviousThenShowsEmptyStateRespectingAddKeyBinding()
    {
        var store = new MemoryFavoritesStore([
            new Favorite("One", @"C:\One"),
            new Favorite("Two", @"C:\Two"),
            new Favorite("Three", @"C:\Three")
        ]);
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);
        var available = new HashSet<FileCommand> { FileCommand.ShowFavorites, FileCommand.AddFavorite };

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 14);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 10, available);

        app.Invoke(() =>
        {
            Drain(posted);
            // Delete middle -> selects next ("Three").
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.Delete);
            Drain(posted);
            store.Items.Select(f => f.Name).Should().Equal("One", "Three");
            dialog.FavoritesListView.SelectedItem.Should().Be(1);

            // Delete last -> selects previous ("One").
            Press(app, KeyCode.Delete);
            Drain(posted);
            store.Items.Select(f => f.Name).Should().Equal("One");
            dialog.FavoritesListView.SelectedItem.Should().Be(0);

            // Delete sole entry -> empty state advertising active addFavorite shortcut.
            Press(app, KeyCode.Delete);
            Drain(posted);
            store.Items.Should().BeEmpty();
            dialog.FavoritesListView.SelectedItem.Should().BeNull();
            dialog.EmptyText.Should().Contain("No favorite folders yet.").And.Contain("Ctrl+Shift+D");

            // Enter, F2, Del on empty list do nothing.
            var saves = store.SaveCalls;
            Press(app, KeyCode.Enter);
            Press(app, KeyCode.F2);
            Press(app, KeyCode.Delete);
            dialog.IsRenaming.Should().BeFalse();
            store.SaveCalls.Should().Be(saves);
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);

        // Disabled addFavorite must NOT be advertised in empty state.
        var disabledSettings = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "addFavorite": null } }
            """, @"C:\cfg\settings.json");
        using var emptyDialog = new FavoritesDialog(session, runner, disabledSettings, 72, 10, available);
        app.Invoke(() =>
        {
            Drain(posted);
            emptyDialog.EmptyText.Should().Contain("No favorite folders yet.").And.NotContain("Ctrl+Shift+D");
            Press(app, KeyCode.Esc);
        });
        app.Run(emptyDialog);
    }

    [Fact]
    public async Task OpenFavorite_HandlesFailureBlocksConcurrentInputCancelsOnEscAndSupportsRetry()
    {
        var store = new MemoryFavoritesStore([
            new Favorite("FileNow", @"D:\now-a-file"),
            new Favorite("Valid", @"D:\valid")
        ]);
        using var posted = new BlockingCollection<Action>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var probeCount = 0;

        using var session = new NavigationSession(@"C:\Start", (path, _) =>
            path == @"D:\valid"
                ? new DirectoryListing([new("inside.txt", false)])
                : new DirectoryListing([new("start.txt", false)]),
            probe: (path, token) =>
            {
                if (path == @"D:\valid")
                {
                    var call = Interlocked.Increment(ref probeCount);
                    if (call == 1)
                    {
                        started.SetResult();
                        release.Wait(TimeSpan.FromSeconds(5));
                        token.ThrowIfCancellationRequested();
                    }
                    return new(PathTarget.Directory);
                }
                return new(PathTarget.File);
            });
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 14);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 10);

        app.Invoke(() =>
        {
            Drain(posted);
            // Opening a favorite replaced by a file shows error, keeps selection, and leaves pane unchanged.
            Press(app, KeyCode.Enter);
            Drain(posted);
            dialog.IsRunning.Should().BeTrue();
            dialog.StatusText.Should().Contain("not a directory");
            dialog.FavoritesListView.SelectedItem.Should().Be(0);
            session.Active.Path.Should().Be(@"C:\Start");

            // Move to Valid, press Enter, verify movement/Delete/repeat Enter are blocked while opening, then cancel with Esc.
            Press(app, KeyCode.CursorDown);
            dialog.FavoritesListView.SelectedItem.Should().Be(1);
            Press(app, KeyCode.Enter);
            started.Task.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            Press(app, KeyCode.CursorUp);
            Press(app, KeyCode.Delete);
            Press(app, KeyCode.Enter);
            dialog.FavoritesListView.SelectedItem.Should().Be(1);
            store.SaveCalls.Should().Be(0);
            Press(app, KeyCode.Esc);
            release.Set();
        });

        app.Run(dialog);
        session.Active.Path.Should().Be(@"C:\Start");

        // Reopen and open Valid cleanly.
        using var retryDialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 10);
        app.Invoke(() =>
        {
            Drain(posted);
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.Enter);
            Drain(posted);
        });
        app.Run(retryDialog);
        session.Active.Path.Should().Be(@"D:\valid");
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("inside.txt");
    }

    [Fact]
    public async Task LoadError_DisplaysErrorAndRetriesOnEnter()
    {
        var store = new MemoryFavoritesStore([new Favorite("Recovered", @"C:\Recovered")])
        {
            NextLoadError = new(null, FavoriteError.CorruptData, "Bad JSON syntax")
        };
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 14);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 10);

        app.Invoke(() =>
        {
            Drain(posted);
            dialog.EmptyText.Should().Contain("Bad JSON syntax").And.Contain("retry");

            store.NextLoadError = null;
            Press(app, KeyCode.Enter);
            Drain(posted);
            dialog.FavoritesListView.Source!.Count.Should().Be(1);
            dialog.FavoritesListView.SelectedItem.Should().Be(0);
            dialog.EmptyText.Should().BeEmpty();
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
    }

    [Fact]
    public async Task NarrowWindowWithoutShowFullPathOrHints_WrapsFullSelectedPath()
    {
        var longPath = @"C:\VeryLongSegmentOne\VeryLongSegmentTwo\VeryLongSegmentThree\FinalFolder";
        var store = new MemoryFavoritesStore([new Favorite("Long", longPath)]);
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        var settings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": { "showFullPath": null },
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");

        using var app = CreateApp();
        app.Driver!.SetScreenSize(32, 14);
        using var dialog = new FavoritesDialog(session, runner, settings, 28, 10);

        app.Invoke(() =>
        {
            Drain(posted);
            dialog.HelpText.Should().BeEmpty();
            dialog.DetailText.Replace("\n", "", StringComparison.Ordinal).Should().Be(longPath);
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
    }

    private static async Task<NavigationSession> StartSessionAsync(BlockingCollection<Action> posted)
    {
        var session = new NavigationSession(@"C:\Start", (_, _) => new DirectoryListing([new("dir", true)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Drain(posted);
        return session;
    }

    private static void Drain(BlockingCollection<Action> posted)
    {
        while (posted.TryTake(out var action, TimeSpan.FromMilliseconds(200)))
            action();
    }

    private static void Press(IApplication app, KeyCode key) => app.Keyboard.RaiseKeyDownEvent(new Key(key));

    private static IApplication CreateApp()
    {
        var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        return app;
    }

    private sealed class MemoryFavoritesStore(Favorite[] initial) : IFavoritesStore
    {
        public Favorite[] Items { get; private set; } = [.. initial];
        public int SaveCalls { get; private set; }
        public FavoriteStoreLoadResult? NextLoadError { get; set; }
        public FavoriteStoreSaveResult? NextSaveError { get; set; }

        public FavoriteStoreLoadResult Load() => NextLoadError ?? new(Items, null);

        public FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites)
        {
            SaveCalls++;
            if (NextSaveError is { } err)
                return err;

            Items = [.. favorites];
            return FavoriteStoreSaveResult.Success;
        }
    }
}
