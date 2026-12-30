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
    [InlineData(FavoriteError.Conflict, "Favorites changed in another session. Retry or open favorites to reload.")]
    [InlineData(FavoriteError.IoError, "Could not save favorites.")]
    public void Formatter_AddOutcomeMessagesAreEnglish(FavoriteError error, string expected)
    {
        FavoritesMessageFormatter.FormatAddOutcome(new(false, [], Error: error))
            .Should().Be(expected);
        FavoritesMessageFormatter.FormatAddOutcome(new(true, []))
            .Should().Be("Added to favorites");
    }

    [Fact]
    public void CanClose_RequiresEffectiveDialogCancelBindingInFavoritesList()
    {
        var conflicted = TestSettings.WithKeybindings("""{ "removeFavorite": "Esc" }""", out var warning);
        warning.Should().NotBeNull();
        FavoritesDialog.CanClose(conflicted).Should().BeFalse();

        var disabled = TestSettings.WithKeybindings("""{ "dialogCancel": null }""", out _);
        FavoritesDialog.CanClose(disabled).Should().BeFalse();

        var remapped = TestSettings.WithKeybindings("""{ "removeFavorite": "Esc", "dialogCancel": "F12" }""", out _);
        FavoritesDialog.CanClose(remapped).Should().BeTrue();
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
        using var runner = new FavoritesRunner(store, posted.Add, RunInline);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 12);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 8);
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 20);
            // Scroll down past the first screen to row 15 (second "temp" entry).
            for (var i = 0; i < 15; i++)
                Press(app, KeyCode.CursorDown);

            views.FavoritesList.SelectedItem.Should().Be(15);
            views.FavoritesList.Viewport.Top.Should().BePositive();
            var savedTop = views.FavoritesList.Viewport.Top;
            var sourceBefore = views.FavoritesList.Source;

            // F2 opens inline editor with full name selected by graphemes; list cannot steal focus.
            Press(app, KeyCode.F2);
            views.IsRenaming.Should().BeTrue();
            views.RenameField.HasFocus.Should().BeTrue();
            views.RenameField.Visible.Should().BeTrue();
            views.RenameField.SelectedText.Should().Be("temp");
            views.FavoritesList.CanFocus.Should().BeFalse();

            // Typing Tab, Down, and Del must keep focus in editor and edit draft instead of moving or deleting bookmark.
            Press(app, KeyCode.Tab);
            views.RenameField.HasFocus.Should().BeTrue();
            Press(app, KeyCode.CursorDown);
            views.FavoritesList.SelectedItem.Should().Be(15);
            app.RaisePasteEvent("Проект: сборкиX");
            Press(app, KeyCode.CursorLeft);
            Press(app, KeyCode.Delete);
            views.RenameField.Text.Should().Be("Проект: сборки");
            store.SaveCalls.Should().Be(0);
            ReferenceEquals(views.FavoritesList.Source, sourceBefore).Should().BeTrue();

            // Whitespace-only submit rejected in place without saving.
            views.RenameField.Text = "   ";
            Press(app, KeyCode.Enter);
            views.IsRenaming.Should().BeTrue();
            views.StatusLabel.Text.Should().Contain("empty");
            store.SaveCalls.Should().Be(0);

            // Simulate save error -> keeps draft and editor open for retry.
            store.NextSaveError = new(FavoriteError.IoError, "Disk full");
            views.RenameField.Text = "Проект: сборки";
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => !views.RenameField.ReadOnly && views.StatusLabel.Text.Contains("Disk full", StringComparison.Ordinal));
            views.IsRenaming.Should().BeTrue();
            views.RenameField.HasFocus.Should().BeTrue();
            views.RenameField.Text.Should().Be("Проект: сборки");
            store.Items[15].Name.Should().Be("temp");

            // Clear error and retry Enter -> commits ONLY row 15, leaves row 14 as "temp".
            store.NextSaveError = null;
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => !views.IsRenaming);
            views.FavoritesList.HasFocus.Should().BeTrue();
            views.FavoritesList.SelectedItem.Should().Be(15);
            views.FavoritesList.Viewport.Top.Should().Be(savedTop);
            store.Items[14].Name.Should().Be("temp");
            store.Items[15].Name.Should().Be("Проект: сборки");
            views.FavoritesList.Source!.ToList()[14]!.ToString().Should().StartWith("temp ");
            views.FavoritesList.Source!.ToList()[15]!.ToString().Should().StartWith("Проект: сборки");

            // Confirming unchanged name does NOT write to store.
            var savesBeforeNoOp = store.SaveCalls;
            Press(app, KeyCode.F2);
            Press(app, KeyCode.Enter);
            store.SaveCalls.Should().Be(savesBeforeNoOp);

            // F2 -> edit -> Esc discards draft without saving, list stays open; second Esc closes dialog.
            Press(app, KeyCode.F2);
            app.RaisePasteEvent("Discarded");
            Press(app, KeyCode.Esc);
            views.IsRenaming.Should().BeFalse();
            dialog.IsRunning.Should().BeTrue();
            views.FavoritesList.HasFocus.Should().BeTrue();
            store.Items[15].Name.Should().Be("Проект: сборки");
            store.SaveCalls.Should().Be(savesBeforeNoOp);

            Press(app, KeyCode.Esc);
        });

        dialog.IsRunning.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedRenameSave_LocksEditorBlocksCancelAndCompletesOriginalTarget(bool failSave)
    {
        var store = new MemoryFavoritesStore([
            new Favorite("One", @"C:\One"),
            new Favorite("Two", @"C:\Two")
        ]);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        store.OnSave = () =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        };
        if (failSave)
            store.NextSaveError = new(FavoriteError.IoError, "Write failed");

        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 12);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 8);
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 2);
            Press(app, KeyCode.F2);
            views.RenameField.Text = "Saved";
            Press(app, KeyCode.Enter);
            started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

            // While save is in flight, editor is read-only and Esc/move/F2/paste cannot start another draft.
            views.IsRenaming.Should().BeTrue();
            views.RenameField.ReadOnly.Should().BeTrue();
            Press(app, KeyCode.Esc);
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.F2);
            app.RaisePasteEvent("Overwritten");
            views.IsRenaming.Should().BeTrue();
            views.RenameField.Text.Should().Be("Saved");
            views.FavoritesList.SelectedItem.Should().Be(0);

            release.Set();
            if (failSave)
            {
                DrainUntil(posted, () => !views.RenameField.ReadOnly);
                views.IsRenaming.Should().BeTrue();
                views.RenameField.HasFocus.Should().BeTrue();
                views.RenameField.Text.Should().Be("Saved");
                views.StatusLabel.Text.Should().Contain("Write failed");
                store.Items[0].Name.Should().Be("One");
                Press(app, KeyCode.Esc);
            }
            else
            {
                DrainUntil(posted, () => !views.IsRenaming);
                views.FavoritesList.HasFocus.Should().BeTrue();
                views.FavoritesList.SelectedItem.Should().Be(0);
                store.Items.Select(f => f.Name).Should().Equal("Saved", "Two");
                views.FavoritesList.Source!.ToList()[0]!.ToString().Should().StartWith("Saved ");
                views.FavoritesList.Source!.ToList()[1]!.ToString().Should().StartWith("Two ");
            }

            Press(app, KeyCode.Esc);
        });
    }

    [Fact]
    public async Task RenameConflict_KeepsDraftRequiresReloadAndReloadsFreshItems()
    {
        var store = new MemoryFavoritesStore([new Favorite("Initial", @"C:\One")])
        {
            NextSaveError = new(FavoriteError.Conflict, "Modified elsewhere")
        };
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add, RunInline);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 12);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 8);
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 1);
            Press(app, KeyCode.F2);
            views.RenameField.Text = "MyDraft";
            store.Items = [new Favorite("FromOther", @"C:\One"), new Favorite("Added", @"C:\Two")];
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => !views.RenameField.ReadOnly && views.StatusLabel.Text.Contains("reload", StringComparison.OrdinalIgnoreCase));

            views.IsRenaming.Should().BeTrue();
            views.RenameField.Text.Should().Be("MyDraft");
            views.StatusLabel.Text.Should().ContainAll("Esc", "Enter");
            views.HelpLabel.Text.Should().NotContain("Save").And.Contain("Cancel");

            // Resubmitting Enter after conflict must not overwrite the external changes.
            var callsAfterConflict = store.SaveCalls;
            Press(app, KeyCode.Enter);
            store.SaveCalls.Should().Be(callsAfterConflict);

            // Esc exits to list mode with reload prompt; Enter reloads fresh list.
            Press(app, KeyCode.Esc);
            views.IsRenaming.Should().BeFalse();
            views.StatusLabel.Text.Should().Contain("reload");
            views.HelpLabel.Text.Should().Contain("Reload");

            store.NextSaveError = null;
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 2);
            views.FavoritesList.Source!.ToList()[0]!.ToString().Should().StartWith("FromOther");
            views.FavoritesList.Source!.ToList()[1]!.ToString().Should().StartWith("Added");
            Press(app, KeyCode.Esc);
        });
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
        var views = new DialogViews(dialog);

        var sawHelp = false;
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog)
                return;
            sawHelp = true;
            Press(app, KeyCode.Esc);
        };

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 3);
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.F2);
            views.RenameField.Text = "DraftName";
            views.RenameField.SelectedStart = 0;
            views.RenameField.InsertionPoint = 5;

            Press(app, KeyCode.F1);
            sawHelp.Should().BeTrue();
            views.IsRenaming.Should().BeTrue();
            views.RenameField.HasFocus.Should().BeTrue();
            views.RenameField.Text.Should().Be("DraftName");
            views.RenameField.SelectedStart.Should().Be(0);
            views.RenameField.InsertionPoint.Should().Be(5);

            // Shrink terminal while renaming: row stays visible and rename field stays on the selected visible row.
            app.Driver!.SetScreenSize(44, 10);
            var expectedRow = views.FavoritesList.Frame.Y + (views.FavoritesList.SelectedItem!.Value - views.FavoritesList.Viewport.Top);
            views.RenameField.Frame.Y.Should().Be(expectedRow);
            views.RenameField.HasFocus.Should().BeTrue();

            Press(app, KeyCode.Esc);
            Press(app, KeyCode.Esc);
        });
    }

    [Fact]
    public async Task BeginRename_BlocksWhenDialogCancelUnusableInTextFieldAndSupportsRemappedCancelOnConflict()
    {
        var store = new MemoryFavoritesStore([new Favorite("Initial", @"C:\One")]);
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        // "D" works in FavoritesList, but is reserved for typing inside DialogTextField -> F2 must refuse to enter editor.
        var listOnlyCancelSettings = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "dialogCancel": "D" } }
            """, @"C:\cfg\settings.json");
        FavoritesDialog.CanClose(listOnlyCancelSettings.KeyBindings).Should().BeTrue();

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 12);
        using var blockedDialog = new FavoritesDialog(session, runner, listOnlyCancelSettings, 72, 8);
        var blockedViews = new DialogViews(blockedDialog);
        RunDialog(app, blockedDialog, () =>
        {
            DrainUntil(posted, () => blockedViews.FavoritesList.Source?.Count == 1);
            Press(app, KeyCode.F2);
            blockedViews.IsRenaming.Should().BeFalse();
            blockedViews.FavoritesList.HasFocus.Should().BeTrue();
            blockedViews.StatusLabel.Text.Should().ContainAll("dialogCancel", "settings.json");
            Press(app, KeyCode.D);
        });

        // Properly remapped F12 works in both FavoritesList and DialogTextField across Conflict and reload.
        var remappedSettings = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "dialogCancel": "F12" } }
            """, @"C:\cfg\settings.json");
        store.NextSaveError = new(FavoriteError.Conflict, "Modified elsewhere");
        using var remappedDialog = new FavoritesDialog(session, runner, remappedSettings, 72, 8);
        var remappedViews = new DialogViews(remappedDialog);
        RunDialog(app, remappedDialog, () =>
        {
            DrainUntil(posted, () => remappedViews.FavoritesList.Source?.Count == 1);
            Press(app, KeyCode.F2);
            remappedViews.IsRenaming.Should().BeTrue();
            remappedViews.RenameField.Text = "Draft";
            store.Items = [new Favorite("Updated", @"C:\One"), new Favorite("Second", @"C:\Two")];
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => !remappedViews.RenameField.ReadOnly && remappedViews.StatusLabel.Text.Contains("reload", StringComparison.OrdinalIgnoreCase));
            remappedViews.HelpLabel.Text.Should().NotContain("Save").And.Contain("F12 Cancel");
            remappedViews.StatusLabel.Text.Should().ContainAll("F12", "Enter");

            Press(app, KeyCode.F12);
            remappedViews.IsRenaming.Should().BeFalse();
            store.NextSaveError = null;
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => remappedViews.FavoritesList.Source?.Count == 2);
            Press(app, KeyCode.F12);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConflictOnLongPath_ShowsHintsForFocusedListAndHidesReloadWhileLoading(bool rename)
    {
        var path = @"C:\Root\" + string.Join('\\', Enumerable.Repeat("LongFolderName", 40));
        var store = new MemoryFavoritesStore([new Favorite("Original", path)])
        {
            NextSaveError = new(FavoriteError.Conflict, "Modified elsewhere")
        };
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add, RunInline);
        var settings = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "listClose": "Esc", "openFavorite": "F8" } }
            """, @"C:\cfg\settings.json");
        using var app = CreateApp();
        app.Driver!.SetScreenSize(110, 14);
        using var dialog = new FavoritesDialog(session, runner, settings, 84, 10);
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 1);
            Press(app, rename ? KeyCode.F2 : KeyCode.Delete);
            if (rename)
            {
                views.RenameField.Text = "Draft";
                Press(app, KeyCode.Enter);
            }

            DrainUntil(posted, () => views.StatusLabel.Text.Contains("reload", StringComparison.OrdinalIgnoreCase));
            if (rename)
                Press(app, KeyCode.Esc);

            views.HelpLabel.Text.Should().ContainAll("F8 Reload", "Esc Close");
            Press(app, KeyCode.Tab);
            views.DetailList.HasFocus.Should().BeTrue();
            views.HelpLabel.Text.Should().Contain("Tab List").And.NotContain("Reload").And.NotContain("Esc Close");

            Press(app, KeyCode.Tab);
            views.FavoritesList.HasFocus.Should().BeTrue();
            views.HelpLabel.Text.Should().Contain("F8 Reload");
            store.Items = [new Favorite("Updated", @"C:\Short")];
            Press(app, KeyCode.F8);
            views.StatusLabel.Text.Should().Contain("Loading");
            views.HelpLabel.Text.Should().ContainAll("Esc Close", "F1 Help").And.NotContain("Reload").And.NotContain("Scroll");

            DrainUntil(posted, () => !views.EmptyLabel.Visible);
            views.HelpLabel.Text.Should().Contain("F8 Open");
            views.DetailList.Visible.Should().BeFalse();
            Press(app, KeyCode.Esc);
        });
    }

    [Theory]
    [InlineData(null, "Tab Scroll")]
    [InlineData("F8", "F8 Scroll")]
    public async Task SelectionChange_UpdatesScrollHintWithoutFocusChange(string? nextControlOverride, string expectedHint)
    {
        var shortPath = @"C:\Short";
        var longPath = @"C:\Root\" + string.Join('\\', Enumerable.Range(1, 24).Select(i => $"VeryLongSegment{i:00}"));
        var store = new MemoryFavoritesStore([
            new Favorite("Short", shortPath),
            new Favorite("Long", longPath)
        ]);
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        var settings = nextControlOverride is null
            ? TestSettings.Default
            : SettingsLoader.Parse($$"""{ "schemaVersion": 1, "keybindings": { "dialogNextControl": "{{nextControlOverride}}" } }""", @"C:\cfg\settings.json");

        using var app = CreateApp();
        app.Driver!.SetScreenSize(110, 14);
        using var dialog = new FavoritesDialog(session, runner, settings, 84, 10);
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 2);
            views.FavoritesList.HasFocus.Should().BeTrue();
            views.HelpLabel.Text.Should().NotContain("Scroll");

            Press(app, KeyCode.CursorDown);
            views.FavoritesList.HasFocus.Should().BeTrue();
            views.HelpLabel.Text.Should().Contain(expectedHint);

            Press(app, KeyCode.CursorUp);
            views.FavoritesList.HasFocus.Should().BeTrue();
            views.HelpLabel.Text.Should().NotContain("Scroll");

            Press(app, KeyCode.Esc);
        });
    }

    [Fact]
    public async Task ReopeningDialog_ReloadsFreshItemsAfterExternalChange()
    {
        var store = new MemoryFavoritesStore([new Favorite("One", @"C:\One")]);
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var runner = new FavoritesRunner(store, posted.Add);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 12);
        using var first = new FavoritesDialog(session, runner, TestSettings.Default, 72, 8);
        var firstViews = new DialogViews(first);
        RunDialog(app, first, () =>
        {
            DrainUntil(posted, () => firstViews.FavoritesList.Source?.Count == 1);
            Press(app, KeyCode.Esc);
        });

        store.Items = [new Favorite("One", @"C:\One"), new Favorite("Two", @"C:\Two")];
        using var second = new FavoritesDialog(session, runner, TestSettings.Default, 72, 8);
        var secondViews = new DialogViews(second);
        RunDialog(app, second, () =>
        {
            DrainUntil(posted, () => secondViews.FavoritesList.Source?.Count == 2);
            Press(app, KeyCode.Esc);
        });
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
        using var runner = new FavoritesRunner(store, posted.Add, RunInline);
        var available = new HashSet<FileCommand> { FileCommand.ShowFavorites, FileCommand.AddFavorite };

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 14);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 10, available);
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 3);
            // Delete middle -> selects next ("Three").
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.Delete);
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 2);
            store.Items.Select(f => f.Name).Should().Equal("One", "Three");
            views.FavoritesList.SelectedItem.Should().Be(1);

            // Delete last -> selects previous ("One").
            Press(app, KeyCode.Delete);
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 1);
            store.Items.Select(f => f.Name).Should().Equal("One");
            views.FavoritesList.SelectedItem.Should().Be(0);

            // Delete sole entry -> empty state advertising active addFavorite shortcut.
            Press(app, KeyCode.Delete);
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 0);
            store.Items.Should().BeEmpty();
            views.FavoritesList.SelectedItem.Should().BeNull();
            views.EmptyLabel.Text.Should().Contain("No favorite folders yet.").And.Contain("Ctrl+Shift+D");

            // Enter, F2, Del on empty list do nothing.
            var saves = store.SaveCalls;
            Press(app, KeyCode.Enter);
            Press(app, KeyCode.F2);
            Press(app, KeyCode.Delete);
            views.IsRenaming.Should().BeFalse();
            store.SaveCalls.Should().Be(saves);
            Press(app, KeyCode.Esc);
        });

        // Disabled addFavorite must NOT be advertised in empty state.
        var disabledSettings = SettingsLoader.Parse("""
            { "schemaVersion": 1, "keybindings": { "addFavorite": null } }
            """, @"C:\cfg\settings.json");
        using var emptyDialog = new FavoritesDialog(session, runner, disabledSettings, 72, 10, available);
        var emptyViews = new DialogViews(emptyDialog);
        RunDialog(app, emptyDialog, () =>
        {
            DrainUntil(posted, () => emptyViews.EmptyLabel.Text.Contains("No favorite folders yet.", StringComparison.Ordinal));
            emptyViews.EmptyLabel.Text.Should().NotContain("Ctrl+Shift+D");
            Press(app, KeyCode.Esc);
        });
    }

    [Fact]
    public async Task OpenFavorite_HandlesFailureBlocksConcurrentInputCancelsOnEscAndWaitsBeyond200Ms()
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
                    else
                    {
                        // Simulate a response arriving after 300ms (past the old 200ms idle drain pause).
                        Thread.Sleep(300);
                    }
                    return new(PathTarget.Directory);
                }
                return new(PathTarget.File);
            });
        await session.StartAsync(posted.Add, () => { });
        DrainUntil(posted, () => session.Active.IsReadyForDirectoryOperation);
        using var runner = new FavoritesRunner(store, posted.Add);

        using var app = CreateApp();
        app.Driver!.SetScreenSize(76, 14);
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 10);
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 2);
            // Opening a favorite replaced by a file shows error, keeps selection, and leaves pane unchanged.
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => views.StatusLabel.Text.Contains("not a directory", StringComparison.Ordinal));
            dialog.IsRunning.Should().BeTrue();
            views.FavoritesList.SelectedItem.Should().Be(0);
            session.Active.Path.Should().Be(@"C:\Start");

            // Move to Valid, press Enter, verify movement/Delete/repeat Enter are blocked while opening, then cancel with Esc.
            Press(app, KeyCode.CursorDown);
            views.FavoritesList.SelectedItem.Should().Be(1);
            Press(app, KeyCode.Enter);
            started.Task.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            Press(app, KeyCode.CursorUp);
            Press(app, KeyCode.Delete);
            Press(app, KeyCode.Enter);
            views.FavoritesList.SelectedItem.Should().Be(1);
            store.SaveCalls.Should().Be(0);
            Press(app, KeyCode.Esc);
            release.Set();
        });
        session.Active.Path.Should().Be(@"C:\Start");

        // Reopen and open Valid cleanly even with a 300ms delayed probe response.
        using var retryDialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 10);
        var retryViews = new DialogViews(retryDialog);
        RunDialog(app, retryDialog, () =>
        {
            DrainUntil(posted, () => retryViews.FavoritesList.Source?.Count == 2);
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => session.Active.Path == @"D:\valid");
        });
        retryDialog.IsRunning.Should().BeFalse();
        session.Active.Path.Should().Be(@"D:\valid");
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("inside.txt");
    }

    [Fact]
    public async Task EscWhileLoading_CancelsTheDialogReadAndSuppressesItsCallback()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = await StartSessionAsync(posted);
        using var app = CreateApp();
        using var started = new ManualResetEventSlim();
        var store = new MemoryFavoritesStore([])
        {
            OnLoad = token =>
            {
                started.Set();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
            }
        };
        Task worker = Task.CompletedTask;
        using var runner = new FavoritesRunner(store, posted.Add, work => worker = Task.Run(work));
        using var dialog = new FavoritesDialog(session, runner, TestSettings.Default, 72, 8);

        RunDialog(app, dialog, () =>
        {
            started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            Press(app, KeyCode.Esc);
        });

        await worker.WaitAsync(TimeSpan.FromSeconds(2));
        posted.Should().BeEmpty();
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
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.EmptyLabel.Text.Contains("Bad JSON syntax", StringComparison.Ordinal));
            views.EmptyLabel.Text.Should().Contain("retry");

            store.NextLoadError = null;
            Press(app, KeyCode.Enter);
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 1);
            views.FavoritesList.SelectedItem.Should().Be(0);
            views.EmptyLabel.Text.Should().BeEmpty();
            Press(app, KeyCode.Esc);
        });
    }

    [Fact]
    public async Task NarrowWindowWithoutShowFullPathOrHints_ScrollsOverflowingPathAndUpdatesDetailsDuringRenameResize()
    {
        var longPath = @"C:\Root\SegmentAlpha\SegmentBeta\SegmentGamma\MIDDLE-MARKER-123456\SegmentDelta\SegmentEpsilon\SegmentZeta\SegmentEta\SegmentTheta\SegmentIota\SegmentKappa\SegmentLambda\SegmentMu\TAIL-MARKER-987654";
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
        var views = new DialogViews(dialog);

        RunDialog(app, dialog, () =>
        {
            DrainUntil(posted, () => views.FavoritesList.Source?.Count == 1);
            views.HelpLabel.Text.Should().BeEmpty();
            views.DetailText.Replace("\n", "", StringComparison.Ordinal).Should().Be(longPath);
            views.DetailList.Source!.Count.Should().BeGreaterThan(views.DetailList.Viewport.Height);
            views.DetailList.CanFocus.Should().BeTrue();

            // Tab moves focus into the detail list so arrows/End scroll to the middle and tail without F3.
            Press(app, KeyCode.Tab);
            views.DetailList.HasFocus.Should().BeTrue();
            Press(app, KeyCode.End);
            var endVisibleTop = views.DetailList.Viewport.Top;
            endVisibleTop.Should().BePositive();
            views.DetailList.SelectedItem.Should().Be(views.DetailList.Source.Count - 1);

            // Pressing Enter in the detail list must not close the dialog.
            Press(app, KeyCode.Enter);
            dialog.IsRunning.Should().BeTrue();

            // Tab returns focus to the favorites list.
            Press(app, KeyCode.Tab);
            views.FavoritesList.HasFocus.Should().BeTrue();
            Press(app, KeyCode.Esc);
        });

        // Shrinking during F2 must immediately wrap and show details instead of leaving them blank until Esc.
        var mediumPath = @"C:\Projects\Twyx\SomeLongSubfolder\Final";
        var resizeStore = new MemoryFavoritesStore([new Favorite("Med", mediumPath)]);
        using var resizeRunner = new FavoritesRunner(resizeStore, posted.Add);
        app.Driver!.SetScreenSize(80, 24);
        using var resizeDialog = new FavoritesDialog(session, resizeRunner, TestSettings.Default, 76, 20);
        var resizeViews = new DialogViews(resizeDialog);

        RunDialog(app, resizeDialog, () =>
        {
            DrainUntil(posted, () => resizeViews.FavoritesList.Source?.Count == 1);
            Press(app, KeyCode.F2);
            resizeViews.IsRenaming.Should().BeTrue();
            resizeViews.DetailList.Visible.Should().BeFalse();

            app.Driver!.SetScreenSize(32, 14);
            resizeViews.IsRenaming.Should().BeTrue();
            resizeViews.DetailList.Visible.Should().BeTrue();
            resizeViews.DetailText.Replace("\n", "", StringComparison.Ordinal).Should().Be(mediumPath);

            Press(app, KeyCode.Esc);
            Press(app, KeyCode.Esc);
        });
    }

    private static async Task<NavigationSession> StartSessionAsync(BlockingCollection<Action> posted)
    {
        var session = new NavigationSession(@"C:\Start", (_, _) => new DirectoryListing([new("dir", true)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        DrainUntil(posted, () => session.Active.IsReadyForDirectoryOperation);
        return session;
    }

    private static void RunDialog(IApplication app, FavoritesDialog dialog, Action body, TimeSpan? timeout = null)
    {
        Exception? bodyError = null;
        var bodyFinished = false;
        var closeTimeout = app.AddTimeout(timeout ?? TimeSpan.FromSeconds(5), () =>
        {
            bodyError ??= new TimeoutException("Timed out waiting for dialog to close on its own.");
            if (dialog.IsRunning)
                app.RequestStop(dialog);
            return false;
        });

        app.Invoke(() =>
        {
            try
            {
                body();
                bodyFinished = true;
            }
            catch (Exception ex)
            {
                bodyError = ex;
                if (dialog.IsRunning)
                    app.RequestStop(dialog);
            }
        });

        try
        {
            app.Run(dialog);
        }
        finally
        {
            if (closeTimeout is not null)
                app.RemoveTimeout(closeTimeout);
        }

        if (bodyError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(bodyError).Throw();

        bodyFinished.Should().BeTrue();
        dialog.IsRunning.Should().BeFalse();
    }

    private static void DrainUntil(BlockingCollection<Action> posted, Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = Environment.TickCount64 + (long)(timeout ?? TimeSpan.FromSeconds(5)).TotalMilliseconds;
        while (!condition())
        {
            var remainingMs = deadline - Environment.TickCount64;
            if (remainingMs <= 0)
                throw new TimeoutException("Timed out waiting for expected UI callback.");

            if (posted.TryTake(out var action, TimeSpan.FromMilliseconds(Math.Min(remainingMs, 100))))
                action();
        }
    }

    private static Task RunInline(Action work)
    {
        work();
        return Task.CompletedTask;
    }

    private static void Press(IApplication app, KeyCode key) => app.Keyboard.RaiseKeyDownEvent(new Key(key));

    private static IApplication CreateApp()
    {
        var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        return app;
    }

    private sealed class DialogViews
    {
        public ListView FavoritesList { get; }
        public ListView DetailList { get; }
        public TextField RenameField { get; }
        public Label EmptyLabel { get; }
        public Label StatusLabel { get; }
        public Label HelpLabel { get; }

        public DialogViews(FavoritesDialog dialog)
        {
            var lists = dialog.SubViews.OfType<ListView>().ToArray();
            lists.Should().HaveCount(2);
            FavoritesList = lists[0];
            DetailList = lists[1];
            RenameField = dialog.SubViews.OfType<TextField>().Single();
            var labels = dialog.SubViews.OfType<Label>().ToArray();
            labels.Should().HaveCount(3);
            EmptyLabel = labels[0];
            StatusLabel = labels[1];
            HelpLabel = labels[2];
        }

        public bool IsRenaming => RenameField.Visible && RenameField.HasFocus;

        public string DetailText => DetailList.Source is null
            ? ""
            : string.Join('\n', DetailList.Source.ToList().Cast<object>().Select(static x => x.ToString()));
    }

    private sealed class MemoryFavoritesStore(Favorite[] initial) : IFavoritesStore
    {
        public Favorite[] Items { get; set; } = [.. initial];
        public int SaveCalls { get; private set; }
        public FavoriteStoreLoadResult? NextLoadError { get; set; }
        public FavoriteStoreSaveResult? NextSaveError { get; set; }
        public Action<CancellationToken>? OnLoad { get; init; }
        public Action? OnSave { get; set; }

        public FavoriteStoreLoadResult Load(CancellationToken cancellationToken = default)
        {
            OnLoad?.Invoke(cancellationToken);
            return NextLoadError ?? new(Items, null, Version: "v1");
        }

        public FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites, string? expectedVersion)
        {
            SaveCalls++;
            OnSave?.Invoke();
            if (NextSaveError is { } err)
                return err;

            Items = [.. favorites];
            return new(Version: $"v{SaveCalls + 1}");
        }
    }
}
