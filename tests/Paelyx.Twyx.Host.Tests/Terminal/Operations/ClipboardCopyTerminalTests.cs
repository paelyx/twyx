using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Operations;

[Collection(nameof(HeadlessTerminal))]
public class ClipboardCopyTerminalTests
{
    private static readonly HashSet<FileCommand> CopyCommands =
    [
        FileCommand.CopyFullPath,
        FileCommand.CopyName
    ];

    private static readonly HashSet<FileCommand> AllBarCommands =
    [
        FileCommand.Rename,
        FileCommand.Copy,
        FileCommand.Move,
        FileCommand.NewFolder,
        FileCommand.Recycle,
        FileCommand.DeletePermanently,
        FileCommand.NewFile,
        FileCommand.GoToPath,
        FileCommand.CopyFullPath,
        FileCommand.CopyName
    ];

    [Theory]
    [InlineData(ClipboardCopyKind.FullPath, ClipboardWriteResult.Success, "Path copied")]
    [InlineData(ClipboardCopyKind.Name, ClipboardWriteResult.Success, "Name copied")]
    [InlineData(ClipboardCopyKind.FullPath, ClipboardWriteResult.Busy, "Clipboard is busy. Try again.")]
    [InlineData(ClipboardCopyKind.Name, ClipboardWriteResult.Busy, "Clipboard is busy. Try again.")]
    [InlineData(ClipboardCopyKind.FullPath, ClipboardWriteResult.Unavailable, "Clipboard is unavailable.")]
    [InlineData(ClipboardCopyKind.Name, ClipboardWriteResult.Unavailable, "Clipboard is unavailable.")]
    public void Formatter_ProducesExactEnglishMessages(ClipboardCopyKind kind, ClipboardWriteResult result, string expected)
    {
        ClipboardMessageFormatter.FormatOutcome(new ClipboardCopyOutcome(kind, result)).Should().Be(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resolver_MapsPhysicalShortcutsInPaneAndFilterAcrossLayoutsWithoutCoordinator(bool filterActive)
    {
        var bindings = TestSettings.DefaultBindings;

        // Alt+Shift+C (EN and RU AssociatedText) -> CopyFullPath.
        var altShiftCEn = new Key(KeyCode.C | KeyCode.AltMask | KeyCode.ShiftMask) { AssociatedText = "C" };
        var altShiftCRu = new Key(KeyCode.C | KeyCode.AltMask | KeyCode.ShiftMask) { AssociatedText = "С" };
        MainWindowInputResolver.Resolve(altShiftCEn, bindings, CopyCommands, hasCoordinator: false, isSelectingDrive: false, canSelectDrive: true, filterActive, typeToFilter: true)
            .Should().Be(new MainWindowKeyResolution(MainWindowResolutionKind.FileCommand, FileCommand: FileCommand.CopyFullPath));
        MainWindowInputResolver.Resolve(altShiftCRu, bindings, CopyCommands, hasCoordinator: false, isSelectingDrive: false, canSelectDrive: true, filterActive, typeToFilter: true)
            .Should().Be(new MainWindowKeyResolution(MainWindowResolutionKind.FileCommand, FileCommand: FileCommand.CopyFullPath));

        // Ctrl+Shift+C (EN and RU AssociatedText) -> CopyName.
        var ctrlShiftCEn = new Key(KeyCode.C | KeyCode.CtrlMask | KeyCode.ShiftMask) { AssociatedText = "C" };
        var ctrlShiftCRu = new Key(KeyCode.C | KeyCode.CtrlMask | KeyCode.ShiftMask) { AssociatedText = "С" };
        MainWindowInputResolver.Resolve(ctrlShiftCEn, bindings, CopyCommands, hasCoordinator: false, isSelectingDrive: false, canSelectDrive: true, filterActive, typeToFilter: true)
            .Should().Be(new MainWindowKeyResolution(MainWindowResolutionKind.FileCommand, FileCommand: FileCommand.CopyName));
        MainWindowInputResolver.Resolve(ctrlShiftCRu, bindings, CopyCommands, hasCoordinator: false, isSelectingDrive: false, canSelectDrive: true, filterActive, typeToFilter: true)
            .Should().Be(new MainWindowKeyResolution(MainWindowResolutionKind.FileCommand, FileCommand: FileCommand.CopyName));

        // Plain c / Shift+C remain filter text input.
        var plainC = new Key(KeyCode.C) { AssociatedText = "c" };
        var shiftCRu = new Key(KeyCode.C | KeyCode.ShiftMask) { AssociatedText = "С" };
        MainWindowInputResolver.Resolve(plainC, bindings, CopyCommands, hasCoordinator: false, isSelectingDrive: false, canSelectDrive: true, filterActive, typeToFilter: true)
            .Should().Be(new MainWindowKeyResolution(MainWindowResolutionKind.FilterText, FilterText: "c"));
        MainWindowInputResolver.Resolve(shiftCRu, bindings, CopyCommands, hasCoordinator: false, isSelectingDrive: false, canSelectDrive: true, filterActive, typeToFilter: true)
            .Should().Be(new MainWindowKeyResolution(MainWindowResolutionKind.FilterText, FilterText: "С"));

        // Drive selector does NOT trigger copy commands.
        MainWindowInputResolver.Resolve(altShiftCEn, bindings, CopyCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true)
            .Kind.Should().Be(MainWindowResolutionKind.Swallowed);
        MainWindowInputResolver.Resolve(ctrlShiftCEn, bindings, CopyCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true)
            .Kind.Should().Be(MainWindowResolutionKind.Swallowed);
    }

    [Fact]
    public void Settings_LegacyRemapArrayDisableAndConflictsWorkForCopyCommands()
    {
        // Legacy file without copyFullPath / copyName inherits shipped defaults.
        var legacy = SettingsLoader.Parse("""{ "schemaVersion": 1, "keybindings": { "copy": "F5" } }""", @"C:\cfg\settings.json");
        legacy.Warning.Should().BeNull();
        legacy.KeyBindings.GetGestures(InputContext.Pane, KeyAction.CopyFullPath).Select(g => g.Format()).Should().Equal("Alt+Shift+C");
        legacy.KeyBindings.GetGestures(InputContext.Filter, KeyAction.CopyName).Select(g => g.Format()).Should().Equal("Ctrl+Shift+C");

        // Array of shortcuts and null disable.
        var custom = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "copyFullPath": ["F9", "Alt+Shift+P"],
                "copyName": null
              }
            }
            """, @"C:\cfg\settings.json");
        custom.Warning.Should().BeNull();
        custom.KeyBindings.GetGestures(InputContext.Pane, KeyAction.CopyFullPath).Select(g => g.Format()).Should().Equal("F9", "Alt+Shift+P");
        custom.KeyBindings.GetGestures(InputContext.Pane, KeyAction.CopyName).Should().BeEmpty();
        TerminalApp.IsCopyActionAvailable(custom.KeyBindings, CopyCommands, InputContext.Pane, KeyAction.CopyFullPath, FileCommand.CopyFullPath).Should().BeTrue();
        TerminalApp.IsCopyActionAvailable(custom.KeyBindings, CopyCommands, InputContext.Pane, KeyAction.CopyName, FileCommand.CopyName).Should().BeFalse();

        // Explicit conflict disables the disputed key in Pane and Filter with a warning.
        var conflict = SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "copyFullPath": "F8",
                "copyName": "F8"
              }
            }
            """, @"C:\cfg\settings.json");
        conflict.Warning.Should().NotBeNull();
        conflict.KeyBindings.GetGestures(InputContext.Pane, KeyAction.CopyFullPath).Should().BeEmpty();
        conflict.KeyBindings.GetGestures(InputContext.Pane, KeyAction.CopyName).Should().BeEmpty();
        conflict.KeyBindings.GetGestures(InputContext.Filter, KeyAction.CopyFullPath).Should().BeEmpty();
        conflict.KeyBindings.GetGestures(InputContext.Filter, KeyAction.CopyName).Should().BeEmpty();

        // Reset restores both defaults while preserving unrelated sections.
        var dir = Directory.CreateTempSubdirectory("twyx-copy-reset-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(path, """{ "schemaVersion": 1, "keybindings": { "copyFullPath": "F9", "copyName": null }, "ui": { "showKeyHints": false } }""");
            var env = SettingsPathEnvironment.ForTest(dir.FullName, dir.FullName, dir.FullName);
            var reset = KeybindingsResetter.Reset(env);
            reset.Succeeded.Should().BeTrue();
            reset.SettingsPath.Should().Be(path);
            var reloaded = SettingsLoader.Parse(File.ReadAllText(path), path);
            reloaded.Warning.Should().BeNull();
            reloaded.ShowKeyHints.Should().BeFalse();
            reloaded.KeyBindings.GetGestures(InputContext.Pane, KeyAction.CopyFullPath).Select(g => g.Format()).Should().Equal("Alt+Shift+C");
            reloaded.KeyBindings.GetGestures(InputContext.Pane, KeyAction.CopyName).Select(g => g.Format()).Should().Equal("Ctrl+Shift+C");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void KeyHints_IncludeConfiguredCopyBindingsAndPrioritizeOperationsOn80Columns()
    {
        var wide = FormatHints(TestSettings.DefaultBindings, AllBarCommands, 280);
        wide.Should().Contain("Alt+Shift+C Copy path").And.Contain("Ctrl+Shift+C Copy name");

        var compact80 = FormatHints(TestSettings.DefaultBindings, AllBarCommands, 80);
        compact80.Should().Be(" F2 Ren F5 Cp F6 Mv F7 Folder Del Rec Shift+Del Del Ctrl+N File Ctrl+L Path");

        var custom = TestSettings.WithKeybindings("""{ "copyFullPath": "F9", "copyName": null }""", out var warning);
        warning.Should().BeNull();
        var customWide = FormatHints(custom, AllBarCommands, 280);
        customWide.Should().Contain("F9 Copy path").And.NotContain("Copy name").And.NotContain("Alt+Shift+C");
    }

    [Fact]
    public void FooterStatus_ShowsClipboardOutcomeWhenKeyHintsHiddenAndRestoresProgress()
    {
        var time = new VirtualTimeProvider();
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create(time).Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        var settings = TestSettings.Default with { ShowKeyHints = false };
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, settings)
        { App = app, Frame = new System.Drawing.Rectangle(0, 0, 80, 24) };

        using var footer = new FooterStatusController(app, session, window, settings);
        var progress = new FileOperationProgress(FileOperationKind.Copy, FileOperationPhase.Copying, "big.bin", BytesProcessed: 50, TotalBytes: 100);
        footer.SetProgress(progress);
        window.FooterText.Should().StartWith("Copy  big.bin");

        footer.ShowTransient(ClipboardMessageFormatter.FormatOutcome(new(ClipboardCopyKind.FullPath, ClipboardWriteResult.Success)));
        window.FooterText.Should().Be("Path copied");

        time.Advance(TimeSpan.FromSeconds(3.1));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().StartWith("Copy  big.bin");

        // Failure message replaces previous status and clears back to null when no progress is active.
        footer.SetProgress(null);
        window.FooterText.Should().BeNull();
        footer.ShowTransient(ClipboardMessageFormatter.FormatOutcome(new(ClipboardCopyKind.Name, ClipboardWriteResult.Busy)));
        window.FooterText.Should().Be("Clipboard is busy. Try again.");

        time.Advance(TimeSpan.FromSeconds(3.1));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().BeNull();
    }

    [Fact]
    public void HelpFormatter_OmitsCancelOperationWhenOnlyGoToPathAndCopyCommandsAreAvailable()
    {
        var available = new HashSet<FileCommand> { FileCommand.GoToPath, FileCommand.CopyFullPath, FileCommand.CopyName };
        var entries = KeybindingsHelpFormatter.BuildEntries(TestSettings.DefaultBindings, available, innerWidth: 80);

        entries.Should().Contain(e => e.Action == KeyAction.CopyFullPath);
        entries.Should().Contain(e => e.Action == KeyAction.CopyName);
        entries.Should().NotContain(e => e.Action == KeyAction.CancelOperation);
    }

    [Fact]
    public void DialogTextField_DoesNotCloseOrInvokeCopyShortcuts()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);
        var stayedOpen = false;
        string? text = null;

        app.Invoke(() =>
        {
            var dialog = (NewFolderDialog)app.TopRunnableView!;
            dialog.InputField.Text = "Notes";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.C | KeyCode.AltMask | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.C | KeyCode.CtrlMask | KeyCode.ShiftMask));
            stayedOpen = ReferenceEquals(app.TopRunnableView, dialog) && dialog.IsRunning;
            text = dialog.InputField.Text;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        NewFolderDialog.Show(app, @"C:\Work", TestSettings.Default, availableCommands: AllBarCommands).Should().BeNull();
        stayedOpen.Should().BeTrue();
        text.Should().Be("Notes");
    }

    private static string FormatHints(CommandKeyBindings bindings, IReadOnlySet<FileCommand> available, int width) =>
        string.Concat(KeyHintsFormatter.Format(bindings, available, width, InputContext.Pane)
            .Select(hint => $"{new string(' ', hint.Gap)}{hint.Key} {hint.Label}"));
}
