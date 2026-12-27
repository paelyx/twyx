using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Dialogs;

[Collection(nameof(HeadlessTerminal))]
public class KeybindingsHelpDialogTests
{
    private static readonly HashSet<FileCommand> AllCommands =
    [
        FileCommand.GoToPath,
        FileCommand.Rename,
        FileCommand.Copy,
        FileCommand.Move,
        FileCommand.NewFolder,
        FileCommand.Recycle,
        FileCommand.DeletePermanently,
        FileCommand.NewFile
    ];

    [Fact]
    public void Formatter_IncludesActiveSecondaryAndRemappedShortcutsAndOmitsDisabledAndUnavailable()
    {
        var settings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "showKeybindings": ["F4", "Ctrl+H"],
                "newFile": "Ctrl+N",
                "copy": null,
                "quit": "F10"
              },
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");

        settings.Warning.Should().BeNull();
        var available = new HashSet<FileCommand> { FileCommand.NewFile, FileCommand.Copy, FileCommand.GoToPath };
        var lines = KeybindingsHelpFormatter.BuildLines(settings.KeyBindings, available, innerWidth: 72);
        var text = string.Join('\n', lines);

        text.Should().Contain("General:");
        text.Should().Contain("F4, Ctrl+H");
        text.Should().Contain("F10");
        text.Should().Contain("Alt+N");
        text.Should().Contain("Ctrl+N");
        text.Should().Contain("Enter, Space");
        text.Should().Contain("Up, Ctrl+P");
        text.Should().NotContain("Copy selected item");
        text.Should().NotContain("Rename selected item");
        text.Should().NotContain("F1 ");
        text.Should().NotContain("Ctrl+Q");
    }

    [Fact]
    public void HelpDialog_ScrollsWithConfiguredKeysDoesNotReopenOnHelpKeyAndClosesWithRemappedCancel()
    {
        var settings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "showKeybindings": "F4",
                "dialogCancel": "F12",
                "listDown": "J",
                "listUp": "K",
                "listEnd": "G"
              },
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");
        settings.Warning.Should().BeNull();

        using var app = CreateApp();
        app.Driver!.SetScreenSize(72, 16);
        var openedHelpNested = false;
        var selectedAfterMove = -1;
        var selectedAfterEnd = -1;
        var stillOpenAfterOldEsc = false;

        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            dialog.ListView.HasFocus.Should().BeTrue();
            dialog.ListView.SelectedItem.Should().Be(0);

            // Pressing showKeybindings (F4) inside Help must NOT reopen another Help dialog
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F4));
            openedHelpNested = !ReferenceEquals(app.TopRunnableView, dialog);

            // Remapped scroll keys work; old Down/Ctrl+N do nothing
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown));
            dialog.ListView.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.J));
            selectedAfterMove = dialog.ListView.SelectedItem!.Value;

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.G));
            selectedAfterEnd = dialog.ListView.SelectedItem!.Value;

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.K));
            dialog.ListView.SelectedItem.Should().Be(selectedAfterEnd - 1);

            // Old Esc no longer closes Help
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            stillOpenAfterOldEsc = ReferenceEquals(app.TopRunnableView, dialog);

            // Configured dialogCancel (F12) closes Help
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F12));
        });

        KeybindingsHelpDialog.Show(app, settings, AllCommands);

        openedHelpNested.Should().BeFalse();
        selectedAfterMove.Should().Be(1);
        selectedAfterEnd.Should().BePositive();
        stillOpenAfterOldEsc.Should().BeTrue();
    }

    [Fact]
    public void HelpDialog_CanCloseViaCloseButtonWhenDialogCancelIsDisabled()
    {
        var settings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "dialogCancel": null,
                "dialogActivate": "F9"
              }
            }
            """, @"C:\cfg\settings.json");
        settings.Warning.Should().BeNull();

        using var app = CreateApp();
        app.Driver!.SetScreenSize(72, 16);
        var closedByButton = false;

        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            ReferenceEquals(app.TopRunnableView, dialog).Should().BeTrue();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            dialog.Buttons.Single().HasFocus.Should().BeTrue();

            // Old Enter/Space must NOT activate when dialogActivate is rebound to F9
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Space));
            ReferenceEquals(app.TopRunnableView, dialog).Should().BeTrue();

            closedByButton = true;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F9));
        });

        KeybindingsHelpDialog.Show(app, settings, AllCommands);
        closedByButton.Should().BeTrue();
    }

    [Fact]
    public void HelpDialog_OpenedFromRenameDialogRestoresFieldFocusSelectionAndCaretOnClose()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);
        var sawHelp = false;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog)
                return;
            sawHelp = true;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        };

        app.Invoke(() =>
        {
            var rename = (RenameDialog)app.TopRunnableView!;
            rename.InputField.HasFocus.Should().BeTrue();
            rename.InputField.SelectedText.Should().Be("report");

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F1));

            // Focus, text, and selection are restored cleanly after closing Help
            rename.InputField.HasFocus.Should().BeTrue();
            rename.InputField.Text.Should().Be("report.txt");
            rename.InputField.SelectedText.Should().Be("report");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        RenameDialog.Show(app, @"D:\Work", "report.txt", isDirectory: false, TestSettings.Default, availableCommands: AllCommands)
            .Should().BeNull();
        sawHelp.Should().BeTrue();
    }

    [Fact]
    public async Task Dialogs_DisableAndRebindNegativeChecksPreventOldTriggersFromFiring()
    {
        var settings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "dialogSubmit": "F9",
                "dialogActivate": null,
                "dialogCancel": "F12",
                "showFullPath": null,
                "goToPathComplete": null,
                "goToPathSubmit": "F9"
              }
            }
            """, @"C:\cfg\settings.json");
        settings.Warning.Should().BeNull();

        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);
        var sawFullPath = false;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is MessageDialog)
            {
                sawFullPath = true;
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F12));
            }
        };

        // NamePromptDialog: Enter does not submit, F3 does not open full path, Esc does not cancel, F9 submits
        app.Invoke(() =>
        {
            var dialog = (NewFolderDialog)app.TopRunnableView!;
            dialog.InputField.Text = "FolderA";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            ReferenceEquals(app.TopRunnableView, dialog).Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F3));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            ReferenceEquals(app.TopRunnableView, dialog).Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F9));
        });

        NewFolderDialog.Show(app, @"D:\" + new string('a', 90), settings).Should().Be("FolderA");
        sawFullPath.Should().BeFalse();

        // GoToPathDialog: Tab does not complete when goToPathComplete is null, Enter does not submit, F12 cancels
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([new("Projects", true)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        posted.Take()();

        using var nav = session.TryBeginGoToPath()!;
        using var goTo = new GoToPathDialog(nav, settings);
        app.Invoke(() =>
        {
            app.RaisePasteEvent("Pro");
            posted.Take()();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            goTo.InputField.Text.Should().Be("Pro");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            ReferenceEquals(app.TopRunnableView, goTo).Should().BeTrue();
            goTo.HelpText.Should().NotContain("Complete").And.Contain("F9 Go").And.Contain("F12 Cancel");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F12));
        });

        app.Run(goTo);
        session.Active.Path.Should().Be(@"D:\Start");
    }

    [Fact]
    public void HelpDialog_NarrowWidthAndResizeWrapWithoutOverflowAndMatchDispatchAcrossContexts()
    {
        var settings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "showKeybindings": ["F4", "Ctrl+H"],
                "copy": "F5",
                "move": "F5",
                "deletePermanently": null,
                "dialogActivate": ["Enter", "Space", "F9"]
              }
            }
            """, @"C:\cfg\settings.json");

        // copy & move conflicted on F5 in Pane -> both excluded from Pane and omitted from Help!
        var linesNarrow = KeybindingsHelpFormatter.BuildLines(settings.KeyBindings, AllCommands, innerWidth: 22);
        foreach (var line in linesNarrow)
            TerminalText.MeasureColumns(line).Should().BeLessThanOrEqualTo(22);

        var joined = string.Join('\n', linesNarrow);
        joined.Should().Contain("F4");
        joined.Should().Contain("Ctrl+H");
        joined.Should().Contain("Enter, Space, F9");
        joined.Should().NotContain("Copy selected item");
        joined.Should().NotContain("Delete selected item permanently");

        // Every displayed shortcut in every group must actually dispatch to its action in that context
        var sections = KeybindingsHelpFormatter.BuildSections(settings.KeyBindings, AllCommands);
        sections.SelectMany(s => s.Entries).Should().NotContain(e => e.Description == "Move selected item");
        sections.Should().NotBeEmpty();
        foreach (var descriptor in KeyActionCatalog.All)
        {
            if (descriptor.FileCommand is { } fc && fc != FileCommand.CancelOperation && !AllCommands.Contains(fc))
                continue;

            var anyActive = KeyActionCatalog.LeafContexts
                .Where(c => descriptor.Contexts.HasFlag(c))
                .Any(c => settings.KeyBindings.GetGestures(c, descriptor.Action).Count > 0);
            var inHelp = sections.SelectMany(s => s.Entries).Any(e =>
                e.Description == descriptor.Description ||
                e.Description.StartsWith(descriptor.Description + " (", StringComparison.Ordinal));
            inHelp.Should().Be(anyActive, $"Help presence for '{descriptor.Id}' must match active dispatch");
        }
    }

    private static IApplication CreateApp()
    {
        var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        return app;
    }
}
