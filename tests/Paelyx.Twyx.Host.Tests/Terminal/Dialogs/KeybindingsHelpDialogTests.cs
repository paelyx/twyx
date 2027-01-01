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
        var entries = KeybindingsHelpFormatter.BuildEntries(settings.KeyBindings, available, innerWidth: 72);
        var text = string.Join('\n', entries.Select(e => e.Text));

        text.Should().Contain("General:");
        entries.Where(e => e.Action == KeyAction.ShowKeybindings).Should().ContainSingle().Which.Text.Should().Contain("F4, Ctrl+H");
        entries.Where(e => e.Action == KeyAction.Quit).Should().ContainSingle().Which.Text.Should().Contain("F10");
        entries.Where(e => e.Action == KeyAction.SortByName).Should().ContainSingle().Which.Text.Should().Contain("Alt+N");
        entries.Where(e => e.Action == KeyAction.PinTab).Should().ContainSingle().Which.Text.Should().Contain("Alt+P");
        entries.Where(e => e.Action == KeyAction.PreviousTab).Should().ContainSingle().Which.Text.Should().Contain("Ctrl+Alt+Left");
        entries.Where(e => e.Action == KeyAction.NextTab).Should().ContainSingle().Which.Text.Should().Contain("Ctrl+Alt+Right");
        entries.Where(e => e.Action == KeyAction.GoToTabHome).Should().ContainSingle().Which.Text.Should().Contain("Alt+Home");
        entries.Where(e => e.Action == KeyAction.CloseTab).Should().ContainSingle().Which.Text.Should().Contain("Alt+W");
        entries.Where(e => e.Action == KeyAction.NewFile).Should().ContainSingle().Which.Text.Should().Contain("Ctrl+N");
        entries.Where(e => e.Action == KeyAction.DialogActivate).Should().ContainSingle().Which.Text.Should().Contain("Enter, Space");
        entries.Where(e => e.Action == KeyAction.ListUp).Select(e => e.Text.Trim())
            .Should().Contain(line => line.Contains("Up, Ctrl+P", StringComparison.Ordinal));
        entries.Should().NotContain(e => e.Action == KeyAction.Copy);
        entries.Should().NotContain(e => e.Action == KeyAction.Rename);
        text.Should().NotContain("F1 ");
        text.Should().NotContain("Ctrl+Q");
    }

    [Fact]
    public void Help_ShowsOrderedKeysByContextWhenOnlyThePaneHasAConflict()
    {
        var settings = TestSettings.ParseJson("""
            { "schemaVersion": 1, "keybindings": { "showKeybindings": ["F4", "F8"], "copy": "F4" } }
            """);
        var bindings = settings.KeyBindings;
        var entries = KeybindingsHelpFormatter.BuildEntries(bindings, AllCommands, innerWidth: 200);
        entries.Where(entry => entry.Action == KeyAction.ShowKeybindings)
            .Select(entry => entry.Text.Trim())
            .Should().SatisfyRespectively(
                pane => pane.Should().MatchRegex(@"^F8\s+Show keyboard shortcuts \(Pane, Filter\)$"),
                others => others.Should().MatchRegex(@"^F4, F8\s+Show keyboard shortcuts \(Drive selector, Dialog buttons, Dialog text field, Scrollable list, Go to path, Favorites list\)$"));

        MainWindowInputResolver.Resolve(new Key(KeyCode.F4), bindings, AllCommands, true, false, true)
            .Kind.Should().Be(MainWindowResolutionKind.Unhandled);
        MainWindowInputResolver.Resolve(new Key(KeyCode.F8), bindings, AllCommands, true, false, true)
            .Kind.Should().Be(MainWindowResolutionKind.ShowKeybindings);

        using var app = CreateApp();
        var opened = 0;
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog)
                return;
            opened++;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        };
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F4));
            opened.Should().Be(1);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F8));
            opened.Should().Be(2);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        RenameDialog.Show(app, @"D:\Work", "report.txt", false, settings).Should().BeNull();
    }

    [Theory]
    [InlineData("""{"dialogActivate":"F3"}""", "")]
    [InlineData("""{"dialogActivate":"F3","showFullPath":["F3","F8"]}""", " [F8 Full path]")]
    public void PathHint_OnlyAdvertisesKeysSharedByFieldAndButtons(string bindings, string hint)
    {
        var settings = TestSettings.Default with { KeyBindings = TestSettings.WithKeybindings(bindings, out _) };
        using var app = CreateApp();
        using var dialog = new NewFolderDialog(@"D:\" + new string('a', 100) + "Work", settings, "folder");
        app.Invoke(() =>
        {
            var label = dialog.SubViews.OfType<Label>().Single(l => l.Text.Contains("Work"));
            label.Text.Should().EndWith("Work" + hint);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            dialog.MostFocused.Should().BeOfType<Button>();
            label.Text.Should().EndWith("Work" + hint);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab | KeyCode.ShiftMask));
            dialog.InputField.HasFocus.Should().BeTrue();
            label.Text.Should().EndWith("Work" + hint);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);
    }

    [Theory]
    [InlineData("{}", 2)]
    [InlineData("""{"listDown":"B"}""", 1)]
    public void MessageList_SearchesByPrefixUnlessTheLetterIsBound(string bindings, int expectedRow)
    {
        var settings = TestSettings.Default with { KeyBindings = TestSettings.WithKeybindings(bindings, out _) };
        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 14);
        app.Invoke(() =>
        {
            var list = ((MessageDialog)app.TopRunnableView!).SubViews.OfType<ListView>().Single();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            list.SelectedItem = 0;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.B));
            list.SelectedItem.Should().Be(expectedRow);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        MessageDialog.Show(app, "Files", "Alpha\nCharlie\nBravo\n" + new string('x', 500), settings);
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
            ListOf(dialog).HasFocus.Should().BeTrue();
            ListOf(dialog).SelectedItem.Should().Be(0);

            // Pressing showKeybindings (F4) inside Help must NOT reopen another Help dialog
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F4));
            openedHelpNested = !ReferenceEquals(app.TopRunnableView, dialog);

            // Remapped scroll keys work; old Down/Ctrl+N do nothing
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown));
            ListOf(dialog).SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.J));
            selectedAfterMove = ListOf(dialog).SelectedItem!.Value;

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.G));
            selectedAfterEnd = ListOf(dialog).SelectedItem!.Value;
            dialog.Draw();
            var list = ListOf(dialog);
            var bounds = list.ViewportToScreen();
            dialog.Highlight.Should().Be(new CursorHighlight(bounds.Left - 1, bounds.Right,
                bounds.Top + selectedAfterEnd - list.Viewport.Top, Dialog: true));

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.K));
            ListOf(dialog).SelectedItem.Should().Be(selectedAfterEnd - 1);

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
            if (app.TopRunnableView is not KeybindingsHelpDialog help)
                return;
            sawHelp = true;
            help.Highlight.Should().NotBeNull();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        };

        app.Invoke(() =>
        {
            var rename = (RenameDialog)app.TopRunnableView!;
            rename.InputField.HasFocus.Should().BeTrue();
            rename.InputField.SelectedText.Should().Be("report");

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F1));

            // Focus, text, and selection are restored cleanly after closing Help
            rename.Highlight.Should().Be(CursorHighlight.Around(rename.Buttons[0]));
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
            goTo.SubViews.OfType<Label>().Last().Text.Should().NotContain("Complete").And.Contain("F9 Go").And.Contain("F12 Cancel");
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
        var entriesNarrow = KeybindingsHelpFormatter.BuildEntries(settings.KeyBindings, AllCommands, innerWidth: 22);
        foreach (var line in entriesNarrow)
            TerminalText.MeasureColumns(line.Text).Should().BeLessThanOrEqualTo(22);

        var joined = string.Join('\n', entriesNarrow.Select(l => l.Text));
        joined.Should().Contain("F4");
        joined.Should().Contain("Ctrl+H");
        joined.Should().Contain("Enter, Space, F9");
        entriesNarrow.Should().NotContain(e => e.Action == KeyAction.Copy);
        entriesNarrow.Should().NotContain(e => e.Action == KeyAction.Move);
        entriesNarrow.Should().NotContain(e => e.Action == KeyAction.DeletePermanently);

        // Every displayed shortcut in every group must actually dispatch to its action in that context
        entriesNarrow.Should().NotBeEmpty();
        foreach (var descriptor in KeyActionCatalog.All)
        {
            if (descriptor.FileCommand is { } fc && fc != FileCommand.CancelOperation && !AllCommands.Contains(fc))
                continue;

            var anyActive = KeyActionCatalog.LeafContexts
                .Where(c => descriptor.Contexts.HasFlag(c))
                .Any(c => settings.KeyBindings.GetGestures(c, descriptor.Action).Count > 0);
            var inHelp = entriesNarrow.Any(e => e.Action == descriptor.Action);
            inHelp.Should().Be(anyActive, $"Help presence for '{descriptor.Id}' must match active dispatch");
        }
    }

    [Fact]
    public void DestinationDialog_PendingSubmitCompletingWhileHelpIsOpen_ClosesCleanlyAndReturnsOnce()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);
        using var posted = new BlockingCollection<Action>();

        Action? probeCallback = null;
        var helpRemainedTopAfterProbe = false;
        var helpClosed = false;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog help || probeCallback is null)
                return;

            var deliver = probeCallback;
            probeCallback = null;
            deliver();

            helpRemainedTopAfterProbe = ReferenceEquals(app.TopRunnableView, help) && help.IsRunning;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            helpClosed = true;
        };

        app.Invoke(() =>
        {
            var dialog = (DestinationDialog)app.TopRunnableView!;
            // Initial probe is still pending; press Enter to queue early submit, then open Help before probe arrives.
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            posted.TryTake(out probeCallback, TimeSpan.FromSeconds(5)).Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F1));
        });

        var resolved = DestinationDialog.Show(
            app,
            "Copy",
            "Copy",
            @"C:\Src\file.txt",
            @"D:\Target",
            path => path == @"D:\Target" ? PathProbeKind.Directory : PathProbeKind.Missing,
            posted.Add,
            TestSettings.Default,
            AllCommands);

        helpRemainedTopAfterProbe.Should().BeTrue();
        helpClosed.Should().BeTrue();
        resolved.Should().Be(@"D:\Target\file.txt");
    }

    [Fact]
    public void HelpDialog_ResizesWithTerminalShrinkAndExpandWhileKeepingCloseButtonAndSelectionVisible()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);

        var shrinkChecked = false;
        var expandChecked = false;
        var phase = 0;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog dialog)
                return;

            if (phase == 0)
            {
                var source = ListOf(dialog).Source!.ToList();
                var targetIndex = Enumerable.Range(0, source.Count)
                    .First(i => (source[i]?.ToString() ?? "").Contains("Open drive D:", StringComparison.Ordinal));
                for (var i = 0; i < targetIndex; i++)
                    app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown));
                ListOf(dialog).SelectedItem.Should().Be(targetIndex);
                (source[targetIndex]?.ToString() ?? "").Should().Contain("Open drive D:");

                app.Driver!.SetScreenSize(40, 12);
                phase = 1;
                return;
            }

            if (phase == 1)
            {
                dialog.Frame.X.Should().BeGreaterThanOrEqualTo(0);
                dialog.Frame.Y.Should().BeGreaterThanOrEqualTo(0);
                dialog.Frame.Right.Should().BeLessThanOrEqualTo(40);
                dialog.Frame.Bottom.Should().BeLessThanOrEqualTo(12);
                dialog.Frame.Width.Should().BeLessThanOrEqualTo(40);
                dialog.Frame.Height.Should().BeLessThanOrEqualTo(12);
                CloseOf(dialog).FrameToScreen().Bottom.Should().BeLessThanOrEqualTo(12);
                CloseOf(dialog).FrameToScreen().Right.Should().BeLessThanOrEqualTo(40);

                var listWidth = ListOf(dialog).Viewport.Width;
                listWidth.Should().BePositive();
                var source = ListOf(dialog).Source!.ToList();
                for (var i = 0; i < source.Count; i++)
                {
                    var text = source[i]?.ToString() ?? "";
                    TerminalText.MeasureColumns(text).Should().BeLessThanOrEqualTo(listWidth);
                }

                ListOf(dialog).SelectedItem.Should().HaveValue();
                var shrunkSelected = ListOf(dialog).SelectedItem!.Value;
                (source[shrunkSelected]?.ToString() ?? "").Should().Contain("Open drive D:");
                shrunkSelected.Should().BeInRange(
                    ListOf(dialog).Viewport.Y,
                    ListOf(dialog).Viewport.Y + ListOf(dialog).Viewport.Height - 1);
                shrinkChecked = true;

                app.Driver!.SetScreenSize(100, 30);
                phase = 2;
                return;
            }

            if (phase == 2)
            {
                dialog.Frame.X.Should().BeGreaterThanOrEqualTo(0);
                dialog.Frame.Y.Should().BeGreaterThanOrEqualTo(0);
                dialog.Frame.Right.Should().BeLessThanOrEqualTo(100);
                dialog.Frame.Bottom.Should().BeLessThanOrEqualTo(30);
                dialog.Frame.Width.Should().BeGreaterThan(36);
                dialog.Frame.Height.Should().BeGreaterThan(10);
                ListOf(dialog).SelectedItem.Should().HaveValue();
                var expandedSelected = ListOf(dialog).SelectedItem!.Value;
                var expandedSource = ListOf(dialog).Source!.ToList();
                (expandedSource[expandedSelected]?.ToString() ?? "").Should().Contain("Open drive D:");
                expandedSelected.Should().BeInRange(
                    ListOf(dialog).Viewport.Y,
                    ListOf(dialog).Viewport.Y + ListOf(dialog).Viewport.Height - 1);
                expandChecked = true;

                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
                phase = 3;
            }
        };

        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands);

        shrinkChecked.Should().BeTrue();
        expandChecked.Should().BeTrue();
    }

    [Fact]
    public void TextField_DialogSubmitBoundToCtrlDIsRejectedAndPreservesNativeDeleteCharRight()
    {
        var settings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "dialogSubmit": "Ctrl+D"
              }
            }
            """, @"C:\cfg\settings.json");

        settings.Warning.Should().NotBeNull();
        settings.Warning!.Reason.Should().ContainAll("Dialog text field", "Ctrl+D", "dialogSubmit", "text editing");
        settings.KeyBindings.GetGestures(InputContext.DialogTextField, KeyAction.DialogSubmit).Should().BeEmpty();

        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);
        string? textAfterCtrlD = null;
        var stayedOpenAfterCtrlD = false;

        app.Invoke(() =>
        {
            var dialog = (NewFolderDialog)app.TopRunnableView!;
            dialog.InputField.Text = "Folder";
            dialog.InputField.SelectedStart = -1;
            dialog.InputField.InsertionPoint = 1;

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.D | KeyCode.CtrlMask));

            stayedOpenAfterCtrlD = ReferenceEquals(app.TopRunnableView, dialog) && dialog.IsRunning;
            textAfterCtrlD = dialog.InputField.Text;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        NewFolderDialog.Show(app, @"D:\Work", settings).Should().BeNull();

        stayedOpenAfterCtrlD.Should().BeTrue();
        textAfterCtrlD.Should().Be("Flder");
    }

    [Fact]
    public void HelpAndDialogs_ShowShiftArrowMarkBindingsWhenHintsHiddenAndPreserveListAndTextFieldInput()
    {
        var hiddenHintsSettings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");
        hiddenHintsSettings.Warning.Should().BeNull();

        var entries = KeybindingsHelpFormatter.BuildEntries(hiddenHintsSettings.KeyBindings, AllCommands, innerWidth: 90);
        var advanceLine = entries.Where(e => e.Action == KeyAction.ToggleMarkAndAdvance).Should().ContainSingle().Which.Text;
        advanceLine.Should().Contain("Shift+Down").And.Contain("Toggle mark and move to next item").And.NotContain("Shift+Up").And.NotContain("Ins");
        var retreatLine = entries.Where(e => e.Action == KeyAction.ToggleMarkAndRetreat).Should().ContainSingle().Which.Text;
        retreatLine.Should().Contain("Shift+Up").And.Contain("Toggle mark and move to previous item").And.NotContain("Shift+Down");
        var collapseAllLine = entries.Where(e => e.Action == KeyAction.CollapseAll).Should().ContainSingle().Which.Text;
        collapseAllLine.Should().Contain("Shift+Left").And.Contain("Collapse all branches");
        var openRightLine = entries.Where(e => e.Action == KeyAction.OpenInRightPane).Should().ContainSingle().Which.Text;
        openRightLine.Should().Contain("Ctrl+Right").And.Contain("Open folder or reveal file in right pane");
        var openLeftLine = entries.Where(e => e.Action == KeyAction.OpenInLeftPane).Should().ContainSingle().Which.Text;
        openLeftLine.Should().Contain("Ctrl+Left").And.Contain("Open folder or reveal file in left pane");
        var backLine = entries.Where(e => e.Action == KeyAction.HistoryBack).Should().ContainSingle().Which.Text;
        backLine.Should().Contain("Alt+[").And.Contain("Go back in folder history");
        var fwdLine = entries.Where(e => e.Action == KeyAction.HistoryForward).Should().ContainSingle().Which.Text;
        fwdLine.Should().Contain("Alt+]").And.Contain("Go forward in folder history");

        // External file remapping shows all active variants in F1 and omits individually disabled actions
        var temp = Directory.CreateTempSubdirectory("twyx-history-cfg-");
        try
        {
            var settingsPath = Path.Combine(temp.FullName, "settings.json");
            var env = SettingsPathEnvironment.ForTest(temp.FullName, temp.FullName, temp.FullName);

            File.WriteAllText(settingsPath, """
                {
                  "schemaVersion": 1,
                  "keybindings": {
                    "historyBack": ["F8", "Alt+B"],
                    "historyForward": "F9"
                  }
                }
                """);
            var remapped = SettingsLoader.LoadWithConfigDirectory(env).Settings;
            remapped.Warning.Should().BeNull();
            var remappedEntries = KeybindingsHelpFormatter.BuildEntries(remapped.KeyBindings, AllCommands, innerWidth: 90);
            remappedEntries.Where(e => e.Action == KeyAction.HistoryBack).Should().ContainSingle().Which.Text
                .Should().Contain("F8, Alt+B").And.NotContain("Alt+[");
            remappedEntries.Where(e => e.Action == KeyAction.HistoryForward).Should().ContainSingle().Which.Text
                .Should().Contain("F9").And.NotContain("Alt+]");

            File.WriteAllText(settingsPath, """{ "schemaVersion": 1, "keybindings": { "historyBack": null } }""");
            var noBack = SettingsLoader.LoadWithConfigDirectory(env).Settings;
            noBack.Warning.Should().BeNull();
            var noBackEntries = KeybindingsHelpFormatter.BuildEntries(noBack.KeyBindings, AllCommands, innerWidth: 90);
            noBackEntries.Should().NotContain(e => e.Action == KeyAction.HistoryBack);
            noBackEntries.Should().ContainSingle(e => e.Action == KeyAction.HistoryForward);

            File.WriteAllText(settingsPath, """{ "schemaVersion": 1, "keybindings": { "historyForward": null } }""");
            var noFwd = SettingsLoader.LoadWithConfigDirectory(env).Settings;
            noFwd.Warning.Should().BeNull();
            var noFwdEntries = KeybindingsHelpFormatter.BuildEntries(noFwd.KeyBindings, AllCommands, innerWidth: 90);
            noFwdEntries.Should().ContainSingle(e => e.Action == KeyAction.HistoryBack);
            noFwdEntries.Should().NotContain(e => e.Action == KeyAction.HistoryForward);
        }
        finally
        {
            temp.Delete(recursive: true);
        }

        // Legacy explicit Insert binding appears on ToggleMarkAndAdvance while ToggleMarkAndRetreat inherits Shift+Up
        var legacySettings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": { "toggleMarkAndAdvance": "Insert" },
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");
        legacySettings.Warning.Should().BeNull();
        var legacyEntries = KeybindingsHelpFormatter.BuildEntries(legacySettings.KeyBindings, AllCommands, innerWidth: 90);
        legacyEntries.Where(e => e.Action == KeyAction.ToggleMarkAndAdvance).Should().ContainSingle().Which.Text
            .Should().Contain("Ins").And.Contain("Toggle mark and move to next item").And.NotContain("Shift+Down");
        legacyEntries.Where(e => e.Action == KeyAction.ToggleMarkAndRetreat).Should().ContainSingle().Which.Text
            .Should().Contain("Shift+Up").And.Contain("Toggle mark and move to previous item");

        // Disabled mark-move action is omitted from F1 Help entries
        var disabledSettings = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": { "toggleMarkAndRetreat": null },
              "ui": { "showKeyHints": false }
            }
            """, @"C:\cfg\settings.json");
        disabledSettings.Warning.Should().BeNull();
        var disabledEntries = KeybindingsHelpFormatter.BuildEntries(disabledSettings.KeyBindings, AllCommands, innerWidth: 90);
        disabledEntries.Should().ContainSingle(e => e.Action == KeyAction.ToggleMarkAndAdvance);
        disabledEntries.Should().NotContain(e => e.Action == KeyAction.ToggleMarkAndRetreat);

        // F1 Help list still scrolls with Shift+Down (listDown) and Shift+Up (listUp) when hints are hidden
        using var app = CreateApp();
        app.Driver!.SetScreenSize(72, 16);
        var selectedAfterShiftDown = -1;
        var selectedAfterShiftUp = -1;
        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            ListOf(dialog).SelectedItem.Should().Be(0);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown | KeyCode.ShiftMask));
            selectedAfterShiftDown = ListOf(dialog).SelectedItem!.Value;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorUp | KeyCode.ShiftMask));
            selectedAfterShiftUp = ListOf(dialog).SelectedItem!.Value;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        KeybindingsHelpDialog.Show(app, hiddenHintsSettings, AllCommands);
        selectedAfterShiftDown.Should().Be(1);
        selectedAfterShiftUp.Should().Be(0);

        // TextField in dialogs preserves native text editing and does not intercept Shift+Up / Shift+Down
        string? typedText = null;
        string? selectedBeforeReplace = null;
        var stayedInField = false;
        app.Invoke(() =>
        {
            var dialog = (NewFolderDialog)app.TopRunnableView!;
            dialog.InputField.Text = "abc";
            dialog.InputField.SelectedStart = -1;
            dialog.InputField.InsertionPoint = 3;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorUp | KeyCode.ShiftMask));
            stayedInField = ReferenceEquals(app.TopRunnableView, dialog) && dialog.InputField.HasFocus;

            dialog.InputField.SelectedStart = -1;
            dialog.InputField.InsertionPoint = 3;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorLeft | KeyCode.ShiftMask));
            selectedBeforeReplace = dialog.InputField.SelectedText;
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'x'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Backspace));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'e'));
            typedText = dialog.InputField.Text;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        NewFolderDialog.Show(app, @"D:\Work", hiddenHintsSettings).Should().BeNull();
        stayedInField.Should().BeTrue();
        selectedBeforeReplace.Should().Be("c");
        typedText.Should().Be("abe");
    }

    [Fact]
    public void HelpDialog_CopyButtonsReturnSelectedKindAndNormalCloseCopiesNothing()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);

        // Esc closes without copying.
        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            CopyPathOf(dialog).Should().NotBeNull().And.Match<Button>(b => b.Text == "Copy path");
            CopyNameOf(dialog).Should().NotBeNull().And.Match<Button>(b => b.Text == "Copy name");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands, offerCopyPath: true, offerCopyName: true)
            .Should().BeNull();

        // Enter in list (listClose) invokes Close and does NOT copy.
        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            ListOf(dialog).HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands, offerCopyPath: true, offerCopyName: true)
            .Should().BeNull();

        // Explicit button navigation: Tab -> Close, Right -> Copy path, Enter -> FullPath.
        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            CloseOf(dialog).HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            CopyPathOf(dialog)!.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands, offerCopyPath: true, offerCopyName: true)
            .Should().Be(ClipboardCopyKind.FullPath);

        // Tab -> Close, Right -> Copy path, Right -> Copy name, Left -> Copy path, Right -> Copy name, Enter -> Name.
        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            CopyNameOf(dialog)!.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorLeft));
            CopyPathOf(dialog)!.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            CopyNameOf(dialog)!.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands, offerCopyPath: true, offerCopyName: true)
            .Should().Be(ClipboardCopyKind.Name);
    }

    [Fact]
    public void HelpDialog_OmitsDisabledCopyButtonsAndDefaultsToCloseOnly()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);

        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            CopyPathOf(dialog).Should().BeNull();
            CopyNameOf(dialog).Should().BeNull();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands).Should().BeNull();

        app.Invoke(() =>
        {
            var dialog = (KeybindingsHelpDialog)app.TopRunnableView!;
            CopyPathOf(dialog).Should().BeNull();
            CopyNameOf(dialog).Should().NotBeNull();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            CopyNameOf(dialog)!.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands, offerCopyPath: false, offerCopyName: true)
            .Should().Be(ClipboardCopyKind.Name);
    }

    [Fact]
    public void HelpDialog_AdaptsCopyButtonsOnNarrowAndUltraNarrowScreens()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(40, 12);
        var checkedShortLabels = false;
        var checkedHiddenOnUltraNarrow = false;
        var phase = 0;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog dialog)
                return;

            if (phase == 0)
            {
                var copyPath = CopyPathOf(dialog)!;
                var copyName = CopyNameOf(dialog)!;
                copyPath.Visible.Should().BeTrue();
                copyName.Visible.Should().BeTrue();
                copyPath.Text.Should().Be("Path");
                copyName.Text.Should().Be("Name");
                CloseOf(dialog).FrameToScreen().Right.Should().BeLessThanOrEqualTo(40);
                copyPath.FrameToScreen().Right.Should().BeLessThanOrEqualTo(40);
                copyName.FrameToScreen().Right.Should().BeLessThanOrEqualTo(40);
                copyName.SetFocus();
                checkedShortLabels = true;

                app.Driver!.SetScreenSize(28, 12);
                phase = 1;
                return;
            }

            if (phase == 1)
            {
                CopyPathOf(dialog)!.Visible.Should().BeFalse();
                CopyNameOf(dialog)!.Visible.Should().BeFalse();
                CloseOf(dialog).Visible.Should().BeTrue();
                CloseOf(dialog).HasFocus.Should().BeTrue();
                CloseOf(dialog).FrameToScreen().Right.Should().BeLessThanOrEqualTo(28);
                checkedHiddenOnUltraNarrow = true;

                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
                phase = 2;
            }
        };

        KeybindingsHelpDialog.Show(app, TestSettings.Default, AllCommands, offerCopyPath: true, offerCopyName: true)
            .Should().BeNull();

        checkedShortLabels.Should().BeTrue();
        checkedHiddenOnUltraNarrow.Should().BeTrue();
    }

    private static ListView ListOf(KeybindingsHelpDialog dialog) =>
        dialog.SubViews.OfType<ListView>().Single();

    private static Button CloseOf(KeybindingsHelpDialog dialog) =>
        dialog.Buttons[0];

    private static Button? CopyPathOf(KeybindingsHelpDialog dialog) =>
        dialog.Buttons.FirstOrDefault(static button => button.Text is "Copy path" or "Path");

    private static Button? CopyNameOf(KeybindingsHelpDialog dialog) =>
        dialog.Buttons.FirstOrDefault(static button => button.Text is "Copy name" or "Name");

    private static IApplication CreateApp() =>
        CreateAppImpl();

    private static IApplication CreateAppImpl()
    {
        var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        return app;
    }
}
