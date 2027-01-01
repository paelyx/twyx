using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Clipboard;
using Paelyx.Twyx.Host.Settings;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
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
        var wide = FormatHints(TestSettings.DefaultBindings, AllBarCommands, 460);
        wide.Should().Contain("Alt+Shift+C Copy path").And.Contain("Ctrl+Shift+C Copy name");

        var compact80 = FormatHints(TestSettings.DefaultBindings, AllBarCommands, 80);
        compact80.Should().Be(" F2 Ren F5 Cp F6 Mv F7 Folder Del Rec Shift+Del Del Ctrl+N File Ctrl+L Path");

        var custom = TestSettings.WithKeybindings("""{ "copyFullPath": "F9", "copyName": null }""", out var warning);
        warning.Should().BeNull();
        var customWide = FormatHints(custom, AllBarCommands, 460);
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

        // Intermediate progress updates (e.g. 100ms spinner ticks) must NOT wipe the active transient message.
        time.Advance(TimeSpan.FromMilliseconds(100));
        app.TimedEvents?.RunTimers();
        footer.SetProgress(progress with { BytesProcessed = 75 });
        window.FooterText.Should().Be("Path copied");

        time.Advance(TimeSpan.FromSeconds(1));
        app.TimedEvents?.RunTimers();
        footer.SetProgress(progress with { BytesProcessed = 90 });
        window.FooterText.Should().Be("Path copied");

        // Once the 3s timer expires, the latest buffered progress is drawn.
        time.Advance(TimeSpan.FromSeconds(2));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().StartWith("Copy  big.bin").And.Contain("90%");

        // Operation finishing (SetProgress(null)) while a failure message is visible preserves it until timer expiry.
        footer.ShowTransient(ClipboardMessageFormatter.FormatOutcome(new(ClipboardCopyKind.Name, ClipboardWriteResult.Busy)));
        window.FooterText.Should().Be("Clipboard is busy. Try again.");
        footer.SetProgress(null);
        window.FooterText.Should().Be("Clipboard is busy. Try again.");

        time.Advance(TimeSpan.FromSeconds(3.1));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().BeNull();
    }

    [Fact]
    public void WindowsClipboardWriter_PreparesBufferBeforeOpeningWithValidOwnerHwnd()
    {
        var native = new FakeWindowsClipboardNative();
        var writer = new WindowsClipboardWriter(native);

        writer.WriteText(@"C:\Мои отчёты\Итог.v2.XLSX", TimeSpan.FromMilliseconds(100), 1)
            .Should().Be(ClipboardWriteResult.Success);

        native.Calls.Should().Equal(
            "GlobalAlloc",
            "GlobalLock",
            "CopyUnicodeText",
            "GlobalUnlock",
            "CreateOwnerWindow",
            "OpenClipboard:owner",
            "EmptyClipboard",
            "SetClipboardData:13",
            "CloseClipboard",
            "DestroyOwnerWindow");
        native.CopiedText.Should().Be(@"C:\Мои отчёты\Итог.v2.XLSX");
        native.FreedHandles.Should().BeEmpty();
    }

    [Theory]
    [InlineData("GlobalAlloc")]
    [InlineData("GlobalLock")]
    [InlineData("CreateOwnerWindow")]
    public void WindowsClipboardWriter_DoesNotEmptyClipboardWhenPreparationOrOwnerWindowFails(string failAt)
    {
        var native = new FakeWindowsClipboardNative { FailAt = failAt };
        var writer = new WindowsClipboardWriter(native);

        writer.WriteText("report.txt", TimeSpan.FromMilliseconds(100), 1)
            .Should().Be(ClipboardWriteResult.Unavailable);

        native.Calls.Should().NotContain("EmptyClipboard");
        native.Calls.Should().NotContain("OpenClipboard:owner");
        if (failAt != "GlobalAlloc")
            native.FreedHandles.Should().ContainSingle();
    }

    [Theory]
    [InlineData(5, ClipboardWriteResult.Busy)]
    [InlineData(87, ClipboardWriteResult.Unavailable)]
    public void WindowsClipboardWriter_FreesBufferAndClassifiesSetClipboardDataError(int win32Error, ClipboardWriteResult expected)
    {
        var native = new FakeWindowsClipboardNative { FailAt = "SetClipboardData", LastError = win32Error };
        var writer = new WindowsClipboardWriter(native);

        writer.WriteText("report.txt", TimeSpan.FromMilliseconds(100), 1)
            .Should().Be(expected);

        native.FreedHandles.Should().ContainSingle();
        native.Calls.Should().ContainInOrder("EmptyClipboard", "SetClipboardData:13", "CloseClipboard", "DestroyOwnerWindow");
    }

    [Fact]
    public void WindowsClipboardWriter_RetriesBusyOpenClipboardWithinBudgetAndStopsOnOtherErrors()
    {
        var time = new ManualTimeProvider();
        var busyNative = new FakeWindowsClipboardNative
        {
            FailAt = "OpenClipboard",
            LastError = 5,
            OnSleep = delay => time.Advance(delay)
        };
        var busyWriter = new WindowsClipboardWriter(busyNative, time);

        busyWriter.WriteText("report.txt", TimeSpan.FromMilliseconds(50), 1)
            .Should().Be(ClipboardWriteResult.Busy);

        busyNative.Calls.Should().NotContain("EmptyClipboard");
        busyNative.FreedHandles.Should().ContainSingle();
        busyNative.TotalSlept.Should().Be(TimeSpan.FromMilliseconds(50));

        var errorNative = new FakeWindowsClipboardNative { FailAt = "OpenClipboard", LastError = 87 };
        var errorWriter = new WindowsClipboardWriter(errorNative, time);

        errorWriter.WriteText("report.txt", TimeSpan.FromMilliseconds(50), 1)
            .Should().Be(ClipboardWriteResult.Unavailable);

        errorNative.TotalSlept.Should().Be(TimeSpan.Zero);
        errorNative.FreedHandles.Should().ContainSingle();
    }

    [Fact]
    public void WindowsClipboardWriter_AbortsWithoutOpeningOrEmptyingWhenDeadlineExpiresDuringSleep()
    {
        var time = new ManualTimeProvider();
        var native = new FakeWindowsClipboardNative
        {
            FailAt = "OpenClipboard",
            LastError = 5
        };
        native.OnSleep = _ =>
        {
            // Simulate a late thread wakeup past the 10ms budget after the clipboard becomes free.
            time.Advance(TimeSpan.FromMilliseconds(100));
            native.FailAt = null;
        };

        var writer = new WindowsClipboardWriter(native, time);
        writer.WriteText("report.txt", TimeSpan.FromMilliseconds(10), 1)
            .Should().Be(ClipboardWriteResult.Busy);

        native.Calls.Count(static call => call == "OpenClipboard:owner").Should().Be(1);
        native.Calls.Should().NotContain("EmptyClipboard");
        native.Calls.Should().NotContain("SetClipboardData:13");
        native.Calls.Should().Contain("DestroyOwnerWindow");
        native.FreedHandles.Should().ContainSingle();
    }

    [Fact]
    public async Task OperationCompletion_DefersBehindProtectedClipboardErrorAndShowsBoth()
    {
        var time = new VirtualTimeProvider();
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create(time).Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var started = new ManualResetEventSlim();
        using var allowFinish = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var ops = new GatedCopyOperations(started, allowFinish, finished);
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default)
        { App = app, Frame = new System.Drawing.Rectangle(0, 0, 80, 24) };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var initAction)) initAction();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);

        app.Invoke(() =>
        {
            var dialog = (DestinationDialog)app.TopRunnableView!;
            dialog.InputField.Text = @"C:\Work\doc2.txt";
            posted.TryTake(out var resolve, TimeSpan.FromSeconds(5)).Should().BeTrue();
            resolve!();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Copy);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Protected clipboard error is shown right before the copy completes.
        footer.ShowTransient(
            ClipboardMessageFormatter.FormatOutcome(new(ClipboardCopyKind.Name, ClipboardWriteResult.Busy)),
            protect: true);
        window.FooterText.Should().Be("Clipboard is busy. Try again.");

        // Finish copy through coordinator (runs real HandleProgress(null) and HandleCompleted).
        allowFinish.Set();
        finished.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        posted.TryTake(out var firstPost, TimeSpan.FromSeconds(5)).Should().BeTrue();
        firstPost!();
        while (posted.TryTake(out var next, TimeSpan.FromMilliseconds(150)))
            next();

        // Clipboard error stays visible instead of being overwritten by completion status.
        window.FooterText.Should().Be("Clipboard is busy. Try again.");

        // After 3s, the deferred file operation outcome is displayed.
        time.Advance(TimeSpan.FromSeconds(3.1));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().Be("Copied doc2.txt");

        // After another 3s, the footer clears.
        time.Advance(TimeSpan.FromSeconds(3.1));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().BeNull();
    }

    [Fact]
    public async Task CancelOperation_ReplacesOperationInProgressImmediatelyWithCancelling()
    {
        var time = new VirtualTimeProvider();
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create(time).Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var started = new ManualResetEventSlim();
        using var allowFinish = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var ops = new GatedCopyOperations(started, allowFinish, finished);
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default)
        { App = app, Frame = new System.Drawing.Rectangle(0, 0, 80, 24) };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var initAction)) initAction();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);

        app.Invoke(() =>
        {
            var dialog = (DestinationDialog)app.TopRunnableView!;
            dialog.InputField.Text = @"C:\Work\doc2.txt";
            posted.TryTake(out var resolve, TimeSpan.FromSeconds(5)).Should().BeTrue();
            resolve!();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        // F5 -> starts copy.
        coordinator.HandleCommand(FileCommand.Copy);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // F5 -> shows non-protected "Operation in progress".
        coordinator.HandleCommand(FileCommand.Copy);
        window.FooterText.Should().Be("Operation in progress");

        // Esc -> immediately replaces "Operation in progress" with "Cancelling…" without waiting 3s.
        coordinator.HandleCommand(FileCommand.CancelOperation);
        while (posted.TryTake(out var cb, TimeSpan.FromMilliseconds(200)))
            cb();
        window.FooterText.Should().Be("Cancelling…");

        // Protected clipboard error is still preserved during Cancelling until its timer expires.
        footer.ShowTransient(
            ClipboardMessageFormatter.FormatOutcome(new(ClipboardCopyKind.FullPath, ClipboardWriteResult.Unavailable)),
            protect: true);
        footer.SetProgress(new FileOperationProgress(FileOperationKind.Copy, FileOperationPhase.Cancelling, IsIndeterminate: true));
        window.FooterText.Should().Be("Clipboard is unavailable.");

        time.Advance(TimeSpan.FromSeconds(3.1));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().Be("Cancelling…");

        allowFinish.Set();
        while (posted.TryTake(out var finishCb, TimeSpan.FromMilliseconds(500)))
            finishCb();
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

    [Theory]
    [InlineData(KeyCode.C, "с", FileCommand.CopyFiles)]
    [InlineData(KeyCode.X, "ч", FileCommand.CutFiles)]
    [InlineData(KeyCode.V, "м", FileCommand.PasteFiles)]
    public void FileCommands_UsePhysicalKeysOnlyInPaneAndFilter(KeyCode code, string text, FileCommand command)
    {
        var bindings = TestSettings.DefaultBindings;
        var available = new HashSet<FileCommand> { command };
        foreach (var value in new[] { text, code.ToString() })
        {
            var key = new Key(code | KeyCode.CtrlMask) { AssociatedText = value };
            foreach (var filter in new[] { true, false })
                MainWindowInputResolver.Resolve(key, bindings, available, true, false, true, filter)
                    .Should().Be(new MainWindowKeyResolution(MainWindowResolutionKind.FileCommand, FileCommand: command));

            bindings.TryGetAction(InputContext.DialogTextField, key, out _).Should().BeFalse();
            bindings.TryGetAction(InputContext.GoToPath, key, out _).Should().BeFalse();
            bindings.TryGetAction(InputContext.DriveSelector, key, out _).Should().BeFalse();
            if (code == KeyCode.V)
            {
                bindings.TryGetAction(InputContext.DialogList, key, out var action).Should().BeTrue();
                action.Should().Be(KeyAction.ListPageDown);
            }
        }
    }

    [Fact]
    public void FileCommands_HelpAndHintsFollowRemappingAndConflicts()
    {
        var available = new HashSet<FileCommand> { FileCommand.CopyFiles, FileCommand.CutFiles, FileCommand.PasteFiles };
        var custom = TestSettings.WithKeybindings("""{ "pasteFiles": ["F10","Ctrl+V"], "cutFiles": null }""", out var warning);
        warning.Should().BeNull();
        FormatHints(custom, available, 460).Should().Contain("F10 Paste files").And.NotContain("Cut files");
        var help = KeybindingsHelpFormatter.BuildEntries(custom, available, 120);
        help.Should().NotContain(line => line.Action == KeyAction.CutFiles);
        help.Should().Contain(line => line.Action == KeyAction.PasteFiles && line.Text.Contains("Ctrl+V") && line.Text.Contains("F10"));

        var conflict = TestSettings.WithKeybindings("""{ "rename": "Ctrl+C" }""", out warning);
        warning.Should().NotBeNull();
        conflict.GetGestures(InputContext.Pane, KeyAction.CopyFiles).Should().BeEmpty();
        conflict.GetGestures(InputContext.Filter, KeyAction.CopyFiles).Should().BeEmpty();
    }

    [Theory]
    [InlineData(FileOperationKind.Copy, 1)]
    [InlineData(FileOperationKind.Move, 2)]
    public void WindowsFiles_ExchangesBothFormatsAndTransfersOwnership(FileOperationKind kind, int effect)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        string[] paths = [@"C:\папка с пробелами\report.txt", @"\\host\share\folder"];
        var published = clipboard.Publish(paths, kind, native.Version);

        published.Status.Should().Be(FileClipboardStatus.Success);
        native.Freed.Should().BeEmpty();
        native.Blocks[15].Should().StartWith(new byte[] { 20, 0, 0, 0 }).And.EndWith(new byte[4]);
        native.Blocks[15][16].Should().Be(1);
        native.Blocks[FileNative.Effect].Should().Equal(BitConverter.GetBytes(effect));
        clipboard.Read().Snapshot!.Matches(published.Snapshot!).Should().BeTrue();
        native.Opens.Should().Be(2);
        native.Closes.Should().Be(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(-1)]
    public void WindowsFiles_OnlyAnExactMoveEffectAllowsMoving(int effect)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        clipboard.Read().Status.Should().Be(FileClipboardStatus.NoFiles);
        native.Blocks[15] = FileDropFormat.Encode([@"C:\a", @"C:\a", @"C:\A"])!;
        if (effect != 0)
            native.Blocks[FileNative.Effect] = effect == -1 ? [2] : BitConverter.GetBytes(effect);

        var snapshot = clipboard.Read().Snapshot!;
        snapshot.Kind.Should().Be(FileOperationKind.Copy);
        snapshot.Paths.Should().Equal(@"C:\a", @"C:\A");
    }

    [Theory]
    [InlineData("short")]
    [InlineData("offset")]
    [InlineData("alignment")]
    [InlineData("terminator")]
    [InlineData("relative")]
    [InlineData("ansi")]
    [InlineData("surrogate")]
    public void WindowsFiles_RejectsEntireMalformedList(string fault)
    {
        using var native = new FileNative();
        var block = FileDropFormat.Encode([@"C:\one", @"D:\two"])!;
        switch (fault)
        {
            case "short": block = block[..16]; break;
            case "offset": block[0] = 250; break;
            case "alignment": block[0]++; break;
            case "terminator": block = block[..^2]; break;
            case "relative": block[36] = (byte)'x'; break;
            case "ansi": block[16] = 0; break;
            case "surrogate": block[^5] = 0xd8; break;
        }
        native.Blocks[15] = block;
        new WindowsFileClipboard(native).Read().Status.Should().Be(FileClipboardStatus.InvalidData);
        native.Closes.Should().Be(1);
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\folder\\item")]
    [InlineData(@"C:\folder\..\outside")]
    [InlineData(@"C:\folder\CON .txt")]
    [InlineData(@"C:\folder\file:stream")]
    [InlineData(@"C:\folder\name.")]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\C:\folder\file")]
    public void WindowsFiles_RejectsInvalidSegmentsBeforePublicationOrDiskAccess(string path)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        string[] paths = [@"C:\valid", path];
        clipboard.Publish(paths, FileOperationKind.Move, native.Version).Status.Should().Be(FileClipboardStatus.InvalidData);
        native.Opens.Should().Be(0);
        native.Blocks[15] = FileDropFormat.Encode(paths)!;
        clipboard.Read().Status.Should().Be(FileClipboardStatus.InvalidData);
    }

    [Fact]
    public void WindowsFiles_SecondFormatFailureClearsPartialDataAndFreesOnlyUnpublishedBlock()
    {
        using var native = new FileNative { FailEffect = true };
        var result = new WindowsFileClipboard(native).Publish([@"C:\a"], FileOperationKind.Move, native.Version);
        result.Status.Should().Be(FileClipboardStatus.Unavailable);
        native.Freed.Should().Equal(2);
        native.Blocks.Should().BeEmpty();
        native.Closes.Should().Be(1);
    }

    [Theory]
    [InlineData(true, "none")]
    [InlineData(false, "none")]
    [InlineData(true, "text")]
    [InlineData(false, "sameVersion")]
    [InlineData(false, "emptiedAgain")]
    public void WindowsFiles_RestoresAfterClearOnlyIfStillEmptyAndUnchanged(bool failDrop, string change)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var original = clipboard.Publish([@"D:\a", @"D:\b"], FileOperationKind.Move, native.Version).Snapshot!;
        native.FailDrop = failDrop;
        native.FailEffect = !failDrop;
        string[] remaining = [@"D:\b"];

        var update = clipboard.UpdateCut(original, remaining);

        update.Status.Should().Be(FileClipboardStatus.Cleared);
        update.ObservedVersion.Should().Be(native.Version).And.NotBe(original.Version);
        native.Blocks.Should().BeEmpty();
        native.FailDrop = native.FailEffect = false;
        switch (change)
        {
            case "text": clipboard.TextWriter.WriteText("external", TimeSpan.FromSeconds(1), clipboard.Version); break;
            case "sameVersion": native.Blocks[13] = [1, 0, 0, 0]; break;
            case "emptiedAgain": native.EmptyClipboard(); break;
        }
        var before = native.Version;
        var blocks = native.Blocks.ToArray();
        var restored = clipboard.RestoreCut(update.ObservedVersion, remaining);

        if (change == "none")
        {
            restored.Status.Should().Be(FileClipboardStatus.Success);
            var snapshot = clipboard.Read().Snapshot!;
            snapshot.Paths.Should().Equal(remaining);
            snapshot.Kind.Should().Be(FileOperationKind.Move);
            snapshot.Matches(restored.Snapshot!).Should().BeTrue();
        }
        else
        {
            restored.Status.Should().Be(FileClipboardStatus.Changed);
            native.Version.Should().Be(before);
            native.Blocks.Should().Equal(blocks);
        }
    }

    [Theory]
    [InlineData("version")]
    [InlineData("effect")]
    [InlineData("path")]
    public void WindowsFiles_ConditionalClearPreservesChangedClipboard(string change)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var original = clipboard.Publish([@"C:\a"], FileOperationKind.Move, native.Version).Snapshot!;
        switch (change)
        {
            case "version": native.Version++; break;
            case "effect": native.Blocks[FileNative.Effect][0] = 1; break;
            case "path": native.Blocks[15] = FileDropFormat.Encode([@"C:\b"])!; break;
        }
        clipboard.UpdateCut(original, []).Status.Should().Be(change == "version" ? FileClipboardStatus.Changed : FileClipboardStatus.Unavailable);
        native.Blocks.Should().HaveCount(2);
    }

    [Fact]
    public void WindowsFiles_ZeroSequenceNeverClearsAnUnverifiableCut()
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var original = clipboard.Publish([@"C:\a"], FileOperationKind.Move, native.Version).Snapshot!;
        native.Version = 0;
        clipboard.UpdateCut(original, []).Status.Should().Be(FileClipboardStatus.Unavailable);
        native.Blocks.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(FileOperationKind.Move)]
    [InlineData(FileOperationKind.Copy)]
    public async Task WindowsFiles_ZeroVersionBlocksOnlyMoveUntilTheSameDataHasAKnownVersion(FileOperationKind kind)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var snapshot = clipboard.Publish([@"D:\item"], kind, native.Version).Snapshot!;
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var probes = 0;
        var ops = new GatedCopyOperations(started, release, moveSource: snapshot.Paths.Single()) { OnProbe = () => probes++ };
        var transfers = new ClipboardTransfers(clipboard, ops);
        native.Version = 0;

        var (status, preview) = await transfers.PrepareAsync(destination, default);

        if (kind == FileOperationKind.Move)
        {
            status.Should().Be(FileClipboardStatus.Unavailable);
            preview.Should().BeNull();
            probes.Should().Be(0);
        }
        else
            preview!.Validation.IsValid.Should().BeTrue();

        native.Version = snapshot.Version;
        var retry = (await transfers.PrepareAsync(destination, default)).Preview!;
        retry.Clipboard.Matches(snapshot).Should().BeTrue();
        retry.Validation.IsValid.Should().BeTrue();
    }

    [Fact]
    public void WindowsFiles_BusyReadStopsAtDeadlineWithoutEmptying()
    {
        var clock = new ManualTimeProvider();
        using var native = new FileNative { Delay = clock.Advance };
        new WindowsFileClipboard(native, clock).Read().Status.Should().Be(FileClipboardStatus.Busy);
        native.Opens.Should().BeGreaterThan(1);
        native.Closes.Should().Be(0);
        native.Version.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowsFiles_UnreadableEffectDoesNotForgetCompletedMove(bool stillUnavailable)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var cut = clipboard.Publish([@"D:\item"], FileOperationKind.Move, native.Version).Snapshot!;
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var transfers = new ClipboardTransfers(clipboard, new GatedCopyOperations(started, release, moveSource: cut.Paths.Single()));
        var preview = (await transfers.PrepareAsync(destination, default)).Preview!;

        native.EffectUnreadable = true;
        var (result, failed) = transfers.Execute(preview, _ => { }, default);

        result.Succeeded.Should().BeTrue();
        failed.Should().BeTrue();
        native.Version.Should().Be(cut.Version);
        if (stillUnavailable)
            (await transfers.PrepareAsync(destination, default)).Status.Should().Be(FileClipboardStatus.Unavailable);
        native.EffectUnreadable = false;
        clipboard.Read().Snapshot!.Matches(cut).Should().BeTrue();
        (await transfers.PrepareAsync(destination, default)).Status.Should().Be(FileClipboardStatus.NoFiles);
    }

    [Fact]
    public void WindowsFiles_StopsAtFirstInvalidPathAndRejectsLateErrors()
    {
        static IEnumerable<string> InvalidFirst()
        {
            yield return "relative";
            throw new InvalidOperationException("The invalid first path should stop enumeration.");
        }

        new FileClipboardSnapshot(InvalidFirst(), FileOperationKind.Move, 1).IsValid.Should().BeFalse();
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        native.Blocks[15] = FileDropFormat.Encode([.. Enumerable.Repeat(@"C:\valid", 65536), "relative"])!;
        clipboard.Read().Should().Match<FileClipboardResult>(result =>
            result.Status == FileClipboardStatus.InvalidData && result.Snapshot == null);
        native.Blocks[15] = FileDropFormat.Encode([@"C:\valid", "", @"D:\other"])!;
        clipboard.Read().Status.Should().Be(FileClipboardStatus.InvalidData);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("path")]
    [InlineData("effect")]
    [InlineData("text")]
    public async Task WindowsFiles_DependentPasteRequiresTheExactPublishedSnapshot(string change)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        const string path = @"D:\item";
        var expected = clipboard.Publish([path], FileOperationKind.Copy, native.Version).Snapshot!;
        switch (change)
        {
            case "version": native.Version++; break;
            case "path": native.Blocks[15] = FileDropFormat.Encode([@"D:\external"])!; break;
            case "effect": native.Blocks[FileNative.Effect][0] = 2; break;
            case "text": clipboard.TextWriter.WriteText("new", TimeSpan.FromSeconds(1), clipboard.Version); break;
        }
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim(true);
        var ops = new GatedCopyOperations(started, release, moveSource: path) { OnProbe = started.Set };
        var transfers = new ClipboardTransfers(clipboard, ops);

        var dependent = await transfers.PrepareAsync(destination, default, expected);

        dependent.Status.Should().Be(FileClipboardStatus.Changed);
        dependent.Preview.Should().BeNull();
        started.IsSet.Should().BeFalse();
        var independent = await transfers.PrepareAsync(destination, default);
        independent.Status.Should().Be(change == "text" ? FileClipboardStatus.NoFiles : FileClipboardStatus.Success);
        started.IsSet.Should().Be(change != "text");
    }

    [Fact]
    public async Task WindowsFiles_TextWriteFinishesDuringPasteValidationAndSurvivesMove()
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        const string path = @"D:\item";
        clipboard.Publish([path], FileOperationKind.Move, native.Version);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var transfers = new ClipboardTransfers(clipboard, new GatedCopyOperations(started, release, moveSource: path)
        {
            OnProbe = () => { started.Set(); release.Wait(TimeSpan.FromSeconds(5)); }
        });
        var text = new TaskCompletionSource<ClipboardCopyOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var review = new TaskCompletionSource<PastePreview?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runner = new ClipboardCopyRunner(clipboard.TextWriter, action => action(), value => text.SetResult(value));
        runner.Queue.EnqueuePaste((expected, token) => transfers.PrepareAsync(destination, token, expected),
            result => review.SetResult(result.Preview), default, default);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        try
        {
            runner.Enqueue(new(ClipboardCopyKind.FullPath, @"C:\work\text"));
            (await text.Task.WaitAsync(TimeSpan.FromSeconds(3))).Result.Should().Be(ClipboardWriteResult.Success);
            review.Task.IsCompleted.Should().BeFalse();
        }
        finally
        {
            release.Set();
        }

        var preview = await review.Task.WaitAsync(TimeSpan.FromSeconds(5));
        transfers.Execute(preview!, _ => { }, default).Result.Succeeded.Should().BeTrue();
        native.Blocks.Keys.Should().Equal(13u);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WindowsFiles_NoFilesForgetsCompletedCutOnlyWithKnownVersionChange(bool known)
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var cut = clipboard.Publish([@"D:\item"], FileOperationKind.Move, native.Version).Snapshot!;
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var transfers = new ClipboardTransfers(clipboard, new GatedCopyOperations(started, release, moveSource: cut.Paths.Single()));
        var preview = (await transfers.PrepareAsync(destination, default)).Preview!;
        native.EffectUnreadable = true;
        transfers.Execute(preview, _ => { }, default).UpdateFailed.Should().BeTrue();
        native.EffectUnreadable = false;
        clipboard.TextWriter.WriteText("text", TimeSpan.FromSeconds(1), clipboard.Version);
        if (!known)
            native.Version = 0;
        (await transfers.PrepareAsync(destination, default)).Status.Should().Be(FileClipboardStatus.NoFiles);

        // Replay the original sequence number to observe whether the old suppression is still active.
        native.Blocks[15] = FileDropFormat.Encode(cut.Paths)!;
        native.Blocks[FileNative.Effect] = BitConverter.GetBytes(2);
        native.Version = cut.Version;
        (await transfers.PrepareAsync(destination, default)).Status.Should().Be(
            known ? FileClipboardStatus.Success : FileClipboardStatus.NoFiles);
    }

    [Fact]
    public void WindowsFiles_QueuedWritesCanFollowOwnTextAndFileWritesButNotExternalChanges()
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var version = clipboard.Version;
        clipboard.TextWriter.WriteText("name", TimeSpan.FromSeconds(1), version).Should().Be(ClipboardWriteResult.Success);
        clipboard.Publish([@"C:\one"], FileOperationKind.Copy, version).Status.Should().Be(FileClipboardStatus.Success);
        clipboard.Publish([@"C:\two"], FileOperationKind.Move, version).Status.Should().Be(FileClipboardStatus.Success);
        native.Version++;
        native.Blocks[15] = FileDropFormat.Encode([@"C:\external"])!;

        clipboard.Publish([@"C:\three"], FileOperationKind.Move, version).Status.Should().Be(FileClipboardStatus.Changed);
        clipboard.Read().Snapshot!.Paths.Should().Equal(@"C:\external");
    }

    [Fact]
    public void WindowsFiles_ReadChecksExpectedVersionBeforeReadingAndAllowsDelayedRendering()
    {
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native);
        var first = clipboard.Publish([@"D:\first"], FileOperationKind.Copy, native.Version).Snapshot!;
        clipboard.Publish([@"D:\second"], FileOperationKind.Move, native.Version);

        var changed = clipboard.Read(expectedVersion: first.Version);

        changed.Status.Should().Be(FileClipboardStatus.Changed);
        changed.ObservedVersion.Should().Be(native.Version);
        native.DataReads.Should().Be(0);

        var expected = native.Version;
        native.OnGetData = format =>
        {
            if (format == 15)
                native.Version++;
        };
        var delayed = clipboard.Read(expectedVersion: expected);

        delayed.Status.Should().Be(FileClipboardStatus.Success);
        delayed.Snapshot!.Version.Should().Be(expected + 1);
        delayed.Snapshot.Paths.Should().Equal(@"D:\second");
        delayed.Snapshot.Kind.Should().Be(FileOperationKind.Move);
    }

    [Fact]
    public async Task WindowsFiles_TextCopySucceedsAfterSlowCutPrepAndKeepsBusyLimit()
    {
        var clock = new ManualTimeProvider();
        using var native = new FileNative();
        var clipboard = new WindowsFileClipboard(native, clock);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("file", false)]));
        await session.StartAsync(action => action(), () => { });
        var selection = FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Move)!.Prepare();
        using var prepStarted = new ManualResetEventSlim();
        using var releasePrep = new ManualResetEventSlim();
        var ops = new GatedCopyOperations(prepStarted, releasePrep)
        {
            OnGetIdentity = () =>
            {
                prepStarted.Set();
                releasePrep.Wait(TimeSpan.FromSeconds(5));
                clock.Advance(TimeSpan.FromMilliseconds(300));
            }
        };
        var transfers = new ClipboardTransfers(clipboard, ops);
        var outcome = new TaskCompletionSource<ClipboardCopyOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runner = new ClipboardCopyRunner(clipboard.TextWriter, action => action(), outcome.SetResult,
            timeProvider: clock, busyTimeout: TimeSpan.FromMilliseconds(240));
        var cutVersion = clipboard.Version;
        var cutDone = new TaskCompletionSource<FileClipboardResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Queue.Enqueue(
            token => transfers.Publish(selection, cutVersion, token, runner.Queue.RunClipboard),
            cutDone.SetResult,
            new(FileClipboardStatus.Unavailable),
            result => result.Snapshot);

        prepStarted.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        runner.Enqueue(new(ClipboardCopyKind.FullPath, @"C:\work\file"));
        releasePrep.Set();

        (await cutDone.Task.WaitAsync(TimeSpan.FromSeconds(5))).Status.Should().Be(FileClipboardStatus.Success);
        (await outcome.Task.WaitAsync(TimeSpan.FromSeconds(5))).Result.Should().Be(ClipboardWriteResult.Success);
        native.Blocks.Keys.Should().Equal(13u);

        // When the clipboard itself is busy, the existing retry budget still bounds text writes.
        var busyNative = new FileNative { Delay = delay => clock.Advance(delay) };
        var busyClipboard = new WindowsFileClipboard(busyNative, clock);
        var busyOutcome = new TaskCompletionSource<ClipboardCopyOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var busyRunner = new ClipboardCopyRunner(busyClipboard.TextWriter, action => action(), busyOutcome.SetResult,
            timeProvider: clock, busyTimeout: TimeSpan.FromMilliseconds(240));
        var busyCutDone = new TaskCompletionSource<FileClipboardResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var busyTransfers = new ClipboardTransfers(busyClipboard, new GatedCopyOperations(prepStarted, releasePrep));
        busyRunner.Queue.Enqueue(
            token => busyTransfers.Publish(selection, busyClipboard.Version, token, busyRunner.Queue.RunClipboard),
            busyCutDone.SetResult,
            new(FileClipboardStatus.Unavailable),
            result => result.Snapshot);

        (await busyCutDone.Task.WaitAsync(TimeSpan.FromSeconds(5))).Status.Should().Be(FileClipboardStatus.Busy);
        var before = clock.GetElapsedTime(0);
        busyRunner.Enqueue(new(ClipboardCopyKind.FullPath, @"C:\work\file"));
        (await busyOutcome.Task.WaitAsync(TimeSpan.FromSeconds(5))).Result.Should().Be(ClipboardWriteResult.Busy);
        (clock.GetElapsedTime(0) - before).Should().BeLessThanOrEqualTo(TimeSpan.FromMilliseconds(240));
    }

    [Theory]
    [InlineData(1u, FileClipboardStatus.Changed, ClipboardWriteResult.Changed)]
    [InlineData(0u, FileClipboardStatus.Unavailable, ClipboardWriteResult.Unavailable)]
    public async Task WindowsFiles_DelayedTextCopyDoesNotOverwriteExternalClipboardChange(
        uint initialVersion, FileClipboardStatus expectedCut, ClipboardWriteResult expectedText)
    {
        var clock = new ManualTimeProvider();
        using var native = new FileNative { Version = initialVersion };
        var clipboard = new WindowsFileClipboard(native, clock);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("file", false)]));
        await session.StartAsync(action => action(), () => { });
        var selection = FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Move)!.Prepare();
        using var prepStarted = new ManualResetEventSlim();
        using var releasePrep = new ManualResetEventSlim();
        var ops = new GatedCopyOperations(prepStarted, releasePrep)
        {
            OnGetIdentity = () =>
            {
                prepStarted.Set();
                releasePrep.Wait(TimeSpan.FromSeconds(5));
                clock.Advance(TimeSpan.FromMilliseconds(320));
            }
        };
        var transfers = new ClipboardTransfers(clipboard, ops);
        var outcome = new TaskCompletionSource<ClipboardCopyOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runner = new ClipboardCopyRunner(clipboard.TextWriter, action => action(), outcome.SetResult,
            timeProvider: clock, busyTimeout: TimeSpan.FromMilliseconds(240));
        var cutVersion = clipboard.Version;
        var cutDone = new TaskCompletionSource<FileClipboardResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Queue.Enqueue(
            token => transfers.Publish(selection, cutVersion, token, runner.Queue.RunClipboard),
            cutDone.SetResult,
            new(FileClipboardStatus.Unavailable),
            result => result.Snapshot);

        prepStarted.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        runner.Enqueue(new(ClipboardCopyKind.FullPath, @"C:\work\file"));
        // External application writes new text after both Twyx commands were queued.
        native.Version++;
        var externalBytes = System.Text.Encoding.Unicode.GetBytes("external\0");
        native.Blocks.Clear();
        native.Blocks[13u] = externalBytes;
        var emptiesBefore = native.Empties;
        releasePrep.Set();

        (await cutDone.Task.WaitAsync(TimeSpan.FromSeconds(5))).Status.Should().Be(expectedCut);
        (await outcome.Task.WaitAsync(TimeSpan.FromSeconds(5))).Result.Should().Be(expectedText);
        native.Empties.Should().Be(emptiesBefore);
        native.Blocks[13u].Should().Equal(externalBytes);
    }

    private sealed class FileNative : IWindowsClipboardNative, IDisposable
    {
        public const uint Effect = 0xc123;
        private readonly Dictionary<nint, GCHandle> _memory = [];
        public Dictionary<uint, byte[]> Blocks { get; } = [];
        public List<int> Freed { get; } = [];
        public bool EffectUnreadable { get; set; }
        public bool FailEffect { get; set; }
        public bool FailDrop { get; set; }
        public Action<uint>? OnGetData { get; set; }
        public int DataReads { get; private set; }
        public Action<TimeSpan>? Delay { get; init; }
        public uint Version { get; set; } = 1;
        public int Opens { get; private set; }
        public int Empties { get; private set; }
        public int Closes { get; private set; }
        public bool IsSupported => true;
        public uint RegisterClipboardFormat(string format) => format == "Preferred DropEffect" ? Effect : 0;
        public uint GetClipboardSequenceNumber() => Version;
        public bool IsClipboardFormatAvailable(uint format) => Blocks.ContainsKey(format);
        public nint GetClipboardData(uint format)
        {
            DataReads++;
            OnGetData?.Invoke(format);
            return !(format == Effect && EffectUnreadable) && Blocks.TryGetValue(format, out var bytes) ? Pin(bytes) : 0;
        }
        public nuint GlobalSize(nint handle) => (nuint)((byte[])_memory[handle].Target!).Length;
        public nint GlobalAlloc(uint flags, nuint bytes) => Pin(new byte[(int)bytes]);
        public nint GlobalFree(nint handle) { Freed.Add((int)handle); return 0; }
        public nint GlobalLock(nint handle) => _memory[handle].AddrOfPinnedObject();
        public bool GlobalUnlock(nint handle) => true;
        public void CopyUnicodeText(nint destination, string text) => Marshal.Copy(text.ToCharArray(), 0, destination, text.Length);
        public nint CreateOwnerWindow() => 100;
        public bool DestroyOwnerWindow(nint hwnd) => true;
        public bool OpenClipboard(nint hwndOwner) { Opens++; return Delay is null; }
        public bool CloseClipboard() { Closes++; return true; }
        public bool EmptyClipboard() { Empties++; Version++; Blocks.Clear(); return true; }
        public bool IsClipboardEmpty() => Blocks.Count == 0;
        public nint SetClipboardData(uint format, nint handle)
        {
            if (format == Effect && FailEffect || format == 15 && FailDrop)
                return 0;
            Version++;
            Blocks[format] = (byte[])_memory[handle].Target!;
            return handle;
        }
        public int GetLastError() => Delay is null ? 0 : 5;
        public void Sleep(TimeSpan delay) => Delay!(delay);
        private nint Pin(byte[] bytes)
        {
            var id = _memory.Count + 1;
            _memory[id] = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            return id;
        }
        public void Dispose()
        {
            foreach (var handle in _memory.Values)
                handle.Free();
        }
    }

    private sealed class FakeWindowsClipboardNative : IWindowsClipboardNative
    {
        private static readonly IntPtr FakeHandle = new(0x100);
        private static readonly IntPtr FakePointer = new(0x200);
        private static readonly IntPtr FakeOwner = new(0x300);

        public bool IsSupported => true;
        public string? FailAt { get; set; }
        public int LastError { get; init; }
        public Action<TimeSpan>? OnSleep { get; set; }
        public List<string> Calls { get; } = [];
        public List<IntPtr> FreedHandles { get; } = [];
        public string? CopiedText { get; private set; }
        public TimeSpan TotalSlept { get; private set; }

        public IntPtr GlobalAlloc(uint flags, nuint bytes)
        {
            Calls.Add("GlobalAlloc");
            return FailAt == "GlobalAlloc" ? IntPtr.Zero : FakeHandle;
        }

        public IntPtr GlobalFree(IntPtr handle)
        {
            FreedHandles.Add(handle);
            Calls.Add("GlobalFree");
            return IntPtr.Zero;
        }

        public IntPtr GlobalLock(IntPtr handle)
        {
            Calls.Add("GlobalLock");
            return FailAt == "GlobalLock" ? IntPtr.Zero : FakePointer;
        }

        public bool GlobalUnlock(IntPtr handle)
        {
            Calls.Add("GlobalUnlock");
            return true;
        }

        public void CopyUnicodeText(IntPtr destination, string text)
        {
            Calls.Add("CopyUnicodeText");
            CopiedText = text;
        }

        public IntPtr CreateOwnerWindow()
        {
            Calls.Add("CreateOwnerWindow");
            return FailAt == "CreateOwnerWindow" ? IntPtr.Zero : FakeOwner;
        }

        public bool DestroyOwnerWindow(IntPtr hwnd)
        {
            Calls.Add("DestroyOwnerWindow");
            return hwnd == FakeOwner;
        }

        public bool OpenClipboard(IntPtr hwndOwner)
        {
            Calls.Add(hwndOwner == FakeOwner ? "OpenClipboard:owner" : $"OpenClipboard:{hwndOwner}");
            return FailAt != "OpenClipboard" && hwndOwner == FakeOwner;
        }

        public bool CloseClipboard()
        {
            Calls.Add("CloseClipboard");
            return true;
        }

        public bool EmptyClipboard()
        {
            Calls.Add("EmptyClipboard");
            return FailAt != "EmptyClipboard";
        }

        public IntPtr SetClipboardData(uint format, IntPtr handle)
        {
            Calls.Add($"SetClipboardData:{format}");
            return FailAt == "SetClipboardData" ? IntPtr.Zero : handle;
        }

        public uint RegisterClipboardFormat(string format) => throw new NotSupportedException();
        public uint GetClipboardSequenceNumber() => 1;
        public bool IsClipboardEmpty() => throw new NotSupportedException();
        public bool IsClipboardFormatAvailable(uint format) => throw new NotSupportedException();
        public IntPtr GetClipboardData(uint format) => throw new NotSupportedException();
        public nuint GlobalSize(IntPtr handle) => throw new NotSupportedException();

        public int GetLastError() => LastError;

        public void Sleep(TimeSpan delay)
        {
            TotalSlept += delay;
            OnSleep?.Invoke(delay);
        }
    }

    private sealed class GatedCopyOperations(
        ManualResetEventSlim started,
        ManualResetEventSlim allowFinish,
        ManualResetEventSlim? finished = null, string? moveSource = null) : IFileOperations
    {
        public Action? OnGetIdentity { get; init; }
        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory)
        {
            OnGetIdentity?.Invoke();
            return new FileIdentityToken(1, 1);
        }
        public Action? OnProbe { get; init; }
        public PathProbeKind ProbePath(string path)
        {
            OnProbe?.Invoke();
            return path.EndsWith("Work", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory :
                path == moveSource ? PathProbeKind.File : PathProbeKind.Missing;
        }
        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => throw new NotSupportedException();
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => throw new NotSupportedException();
        public FileOperationResult CreateDirectory(string p, string f, CancellationToken t) => throw new NotSupportedException();
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, CancellationToken t) => throw new NotSupportedException();
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, bool? isDirectory, FileIdentityToken? identity, CancellationToken t) =>
            FileOperationResult.Success(FileOperationKind.Move, s, d);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, bool? isDirectory, FileIdentityToken? identity, CancellationToken t) => Copy(s, d, r, t);
        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string source, bool isDirectory, string destination, CancellationToken token) =>
            TransferPrecheckResult.Valid(new(1, 1));
        public FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token) => throw new NotSupportedException();
        public FileOperationResult DeletePermanently(DeletionTarget s, Action<FileOperationProgress> r, CancellationToken t) => throw new NotSupportedException();
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, CancellationToken t)
        {
            started.Set();
            allowFinish.Wait(TimeSpan.FromSeconds(5));
            finished?.Set();
            return FileOperationResult.Success(FileOperationKind.Copy, sourcePath: s, targetPath: d);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(TimeSpan delta) => Interlocked.Add(ref _ticks, delta.Ticks);
    }
}
