using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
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
using Terminal.Gui.Views;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Operations;

[Collection(nameof(HeadlessTerminal))]
public class OperationCoordinatorTests
{
    [Fact]
    public void ConfirmDialog_DistinguishesUnpairedSurrogateFromDirectorySeparator()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(100, 25);

        string Preview(string path)
        {
            var text = "";
            app.Invoke(() =>
            {
                var dialog = (ConfirmDialog)app.TopRunnableView!;
                text = dialog.SubViews.OfType<Label>().Single().Text;
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            });
            ConfirmDialog.Show(app, "Delete?", $"File: notes.txt\n\n{path}", "Delete", TestSettings.Default)
                .Should().BeFalse();
            return text;
        }

        Preview("C:\\A\uD800B\\notes.txt").Should().Contain(@"C:\A<U+D800>B\notes.txt");
        Preview(@"C:\A\uD800B\notes.txt").Should().Contain(@"C:\A\uD800B\notes.txt");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DestinationDialog_UneditableDefaultRequiresExplicitInputAndKeepsRawTarget(bool malformedName)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var posted = new BlockingCollection<Action>();
        var source = malformedName ? "C:\\A\uD800B" : @"C:\file";
        var folder = malformedName ? @"D:\out" : "D:\\A\uD800B";
        using var dialog = new DestinationDialog("Copy", "Copy", source, folder,
            path => path == folder ? PathProbeKind.Directory : PathProbeKind.Missing, posted.Add, TestSettings.Default);
        app.Invoke(() =>
        {
            dialog.InputField.Text.Should().BeEmpty();
            dialog.ErrorText.Should().Contain("destination");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            dialog.ResolvedDestination.Should().BeNull();
            dialog.InputField.Text = malformedName ? folder : "file";
            posted.TryTake(out var updated, TimeSpan.FromSeconds(5)).Should().BeTrue();
            updated!();
            dialog.PreviewText.Should().Contain("A<U+D800>B");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);

        dialog.ResolvedDestination.Should().Be(Path.Combine(folder, Path.GetFileName(source)));
    }

    [Theory]
    [InlineData(KeyCode.CursorRight)]
    [InlineData(KeyCode.CursorLeft)]
    public void ConfirmDialog_ArrowSelectsConfirmEvenWithScrollableMessage(KeyCode arrow)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(48, 14);

        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(arrow));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        ConfirmDialog.Show(app, "Delete?", new string('x', 500), "Delete", TestSettings.Default).Should().BeTrue();
    }

    [Fact]
    public void ConfirmDialog_DefaultsToCancelSoEnterOrDelNeverConfirms()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        // Pressing Enter immediately activates the default Cancel button
        app.Invoke(() => app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter)));
        var confirmedByEnter = ConfirmDialog.Show(app, "Delete permanently?", "Delete?", "Delete permanently", TestSettings.Default, "Cancel", defaultToCancel: true);
        confirmedByEnter.Should().BeFalse();

        // Pressing Del repeatedly then Esc never confirms
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Delete));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Delete | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        var confirmedByRepeat = ConfirmDialog.Show(app, "Move to Recycle Bin?", "Recycle?", "Move to Recycle Bin", TestSettings.Default, "Cancel", defaultToCancel: true);
        confirmedByRepeat.Should().BeFalse();

        // Explicitly tabbing to confirm button and pressing Enter DOES confirm
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        var confirmedExplicitly = ConfirmDialog.Show(app, "Move to Recycle Bin?", "Recycle?", "Move to Recycle Bin", TestSettings.Default, "Cancel", defaultToCancel: true);
        confirmedExplicitly.Should().BeTrue();
    }

    [Theory]
    [InlineData(FileCommand.Recycle, @"C:\Work")]
    [InlineData(FileCommand.DeletePermanently, @"C:\Work.")]
    public async Task Deletion_UsesOnlyRequestedPortWithExactPreparedTarget(FileCommand command, string directory)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var ops = new StubFileOperations();
        var bin = new StubRecycleBin(FileOperationResult.Failure(
            FileOperationKind.Recycle,
            FileOperationErrorCode.RecycleBinUnavailable,
            "Recycle Bin unavailable"));

        using var session = new NavigationSession(directory, (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, bin, posted.Add, footer);
        coordinator.HandleCommand(command);
        posted.TryTake(out var prepared, TimeSpan.FromSeconds(5)).Should().BeTrue();
        bin.Calls.Should().BeEmpty();

        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        prepared!();
        posted.TryTake(out _, TimeSpan.FromSeconds(5)).Should().BeTrue();

        var expected = new DeletionTarget(Path.Combine(directory, "doc.txt"), false, 1, 42);
        var requested = command == FileCommand.Recycle ? bin.Calls : ops.DeleteCalls;
        var other = command == FileCommand.Recycle ? ops.DeleteCalls : bin.Calls;
        requested.Should().Equal(expected);
        other.Should().BeEmpty();
    }

    [Theory]
    [InlineData(FileCommand.Rename)]
    [InlineData(FileCommand.Copy)]
    [InlineData(FileCommand.Move)]
    [InlineData(FileCommand.Recycle)]
    [InlineData(FileCommand.DeletePermanently)]
    public async Task EntryCommands_OnParentRowDoNothingWithoutDialogsOrCalls(FileCommand command)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var ops = new StubFileOperations();
        var bin = new StubRecycleBin(FileOperationResult.Success(FileOperationKind.Recycle));
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        await session.ExecuteAsync(NavigationCommand.Home);
        session.Active.IsParentSelected.Should().BeTrue();
        session.Active.SelectedEntry.Should().BeNull();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, bin, posted.Add, footer);
        coordinator.HandleCommand(command);

        posted.Should().BeEmpty();
        ops.DeleteCalls.Should().BeEmpty();
        bin.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(FileCommand.NewFolder, "CreatedDir", true)]
    [InlineData(FileCommand.NewFile, "created.txt", false)]
    public async Task CreateCommands_OnParentRowTargetCurrentDirectoryAndSelectCreatedEntry(
        FileCommand command,
        string createdName,
        bool isDirectory)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var ops = new StubFileOperations();
        using var session = new NavigationSession(@"C:\Work", (_, _) =>
        {
            var created = isDirectory ? ops.CreateDirCalls.Count > 0 : ops.CreateFileCalls.Count > 0;
            return created
                ? new DirectoryListing([new("doc.txt", false), new(createdName, isDirectory)])
                : new DirectoryListing([new("doc.txt", false)]);
        });
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        await session.ExecuteAsync(NavigationCommand.Home);
        session.Active.IsParentSelected.Should().BeTrue();
        session.Active.SelectedEntry.Should().BeNull();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        app.Invoke(() =>
        {
            ((NamePromptDialog)app.TopRunnableView!).InputField.Text = createdName;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleCommand(command);
        CompleteFolderCreation(posted);

        if (isDirectory)
        {
            ops.CreateDirCalls.Should().ContainSingle().Which.Should().Be((@"C:\Work", createdName));
            ops.CreateFileCalls.Should().BeEmpty();
        }
        else
        {
            ops.CreateFileCalls.Should().ContainSingle().Which.Should().Be((@"C:\Work", createdName));
            ops.CreateDirCalls.Should().BeEmpty();
        }

        session.Left.IsParentSelected.Should().BeFalse();
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be(createdName);
        session.Left.SelectedEntry!.Value.Entry.IsDirectory.Should().Be(isDirectory);
    }

    [Fact]
    public async Task QuitDuringRunningOperation_CancelAndExitCancelsWithoutDeadlock()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var startedGate = new ManualResetEventSlim(false);
        var ops = new BlockingCopyOperations(startedGate);
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("big.bin", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        var posted = new Queue<Action>();
        await session.StartAsync(posted.Enqueue, window.NavigationChanged);
        while (posted.Count > 0) posted.Dequeue()();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, action => app.Invoke(action), footer);

        // Start a blocking Copy via DestinationDialog (edit to big.bi2 + Enter -> async probe confirms & launches!)
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Backspace));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'2'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleCommand(FileCommand.Copy);
        startedGate.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Trigger Q -> select "Cancel and exit" (Tab + Enter)
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleQuitRequest();

        // A new modal at this point could prevent the pending exit from finishing.
        var opened = false;
        coordinator.RunModal(() => opened = true);
        opened.Should().BeFalse();

        // Run Terminal.Gui timed events so app.Invoke completion callback executes on UI thread!
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (window.FooterText != "Copy cancelled" && DateTime.UtcNow < deadline)
        {
            app.TimedEvents?.RunTimers();
            await Task.Delay(10);
        }

        window.FooterText.Should().Be("Copy cancelled");
        ops.WasCancelled.Should().BeTrue();
    }

    [Theory]
    [InlineData(24)]
    [InlineData(12)]
    public void MessageDialog_AccentsCaptionsAndPreservesPathColors(int height)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, height);
        app.Invoke(() =>
        {
            var dialog = (MessageDialog)app.TopRunnableView!;
            var message = dialog.SubViews.Single(view => view is Label or ListView);
            dialog.SetClipToScreen();
            dialog.Draw();
            var frame = message.FrameToScreen();
            var cells = app.Driver.GetOutputBuffer().Contents!;
            var row = frame.Y + 1;
            cells[row, frame.X].Grapheme.Should().Be("S");
            cells[row, frame.X].Attribute.Should().Be(DialogTheme.Title);
            cells[row, frame.X + 6].Attribute.Should().Be(DialogTheme.Title);
            cells[row, frame.X + 8].Grapheme.Should().Be("C");
            cells[row, frame.X + 8].Attribute.Should().Be(DialogTheme.Text);
            cells[row + 1, frame.X].Attribute.Should().Be(DialogTheme.Title);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        MessageDialog.Show(app, "Copy Failed", "Access denied.\nSource: C:\\file.txt\nDestination: D:\\file.txt\n\nMore details", TestSettings.Default);
    }

    [Theory]
    [InlineData("2026", @"E:\Backup\2026\a.txt")]
    [InlineData(@"..\out\result.txt", @"E:\out\result.txt")]
    public void DestinationDialog_EarlyEnterRequiresConfirmationOfChangedPreview(string input, string expected)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var posted = new BlockingCollection<Action>();
        using var dialog = new DestinationDialog("Move", "Move", @"C:\Work\a.txt", @"E:\Backup",
            path => path is @"E:\Backup" or @"E:\Backup\2026" or @"E:\out" ? PathProbeKind.Directory : PathProbeKind.Missing,
            posted.Add,
            TestSettings.Default);
        app.Invoke(() =>
        {
            posted.TryTake(out var initial, TimeSpan.FromSeconds(5)).Should().BeTrue();
            initial!();
            dialog.SubViews.OfType<Label>().Where(label => label.GetScheme().Normal == DialogTheme.Title)
                .Select(label => label.Text).Should().Equal("From:", "To:", "Destination:");
            dialog.PreviewText.Should().Contain(@"E:\Backup\a.txt");

            dialog.InputField.Text = input;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            posted.TryTake(out var updated, TimeSpan.FromSeconds(5)).Should().BeTrue();
            updated!();

            dialog.ResolvedDestination.Should().BeNull();
            dialog.PreviewText.Should().Contain(expected);
            dialog.ErrorText.Should().Contain("Enter again");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);

        dialog.ResolvedDestination.Should().Be(expected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DestinationDialog_HiddenHintsKeepEarlyConfirmationPromptKeyFree(bool submitByKey)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var posted = new BlockingCollection<Action>();
        var bindings = submitByKey ? """{"dialogSubmit":"F8"}""" : """{"dialogSubmit":null}""";
        var settings = new TerminalSettings(TestSettings.WithKeybindings(bindings, out _), ShowKeyHints: false);
        using var dialog = new DestinationDialog("Copy", "Copy", @"C:\Work\a.txt", @"E:\Backup",
            path => path == @"E:\Backup" ? PathProbeKind.Directory : PathProbeKind.Missing, posted.Add, settings);
        app.Invoke(() =>
        {
            posted.TryTake(out var initial, TimeSpan.FromSeconds(5)).Should().BeTrue();
            initial!();
            dialog.InputField.Text = "new.txt";
            if (!submitByKey)
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(submitByKey ? KeyCode.F8 : KeyCode.Enter));
            posted.TryTake(out var updated, TimeSpan.FromSeconds(5)).Should().BeTrue();
            updated!();
            dialog.ErrorText.Should().Be("Review the resolved destination and confirm again.");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);
        dialog.ResolvedDestination.Should().BeNull();
    }

    [Fact]
    public void DestinationDialog_NarrowPreviewKeepsEndOfPathAndF3Hint()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var posted = new BlockingCollection<Action>();
        using var dialog = new DestinationDialog("Copy", "Copy", @"C:\file.txt", @"E:\Long folder",
            path => path == @"E:\Long folder" ? PathProbeKind.Directory : PathProbeKind.Missing,
            posted.Add, TestSettings.Default, width: 32);

        app.Invoke(() =>
        {
            posted.TryTake(out var resolve, TimeSpan.FromSeconds(5)).Should().BeTrue();
            resolve!();
            dialog.PreviewText.Should().EndWith(".txt [F3]");
            TerminalText.MeasureColumns("Destination: " + dialog.PreviewText).Should().BeLessThanOrEqualTo(26);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        app.Run(dialog);
    }

    [Fact]
    public void DestinationDialog_RapidEditsAndEscStopQueuedAndInFlightProbes()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var calls = new ConcurrentQueue<string>();
        using var dialog = new DestinationDialog("Copy", "Copy", @"C:\a.txt", @"E:\Backup", path =>
        {
            calls.Enqueue(path);
            started.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            finished.Set();
            return PathProbeKind.Missing;
        }, app.Invoke, TestSettings.Default);
        app.Invoke(() =>
        {
            for (var i = 0; i < 10; i++)
                dialog.InputField.Text = $"item{i}";
            started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            dialog.InputField.Text = "another";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        try
        {
            app.Run(dialog);
        }
        finally
        {
            release.Set();
        }

        finished.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        calls.Should().Equal(@"E:\Backup\item9");
        dialog.ResolvedDestination.Should().BeNull();
    }

    [Fact]
    public void DestinationDialog_ReportsProbeErrorInEnglishAndPreservesCyrillicInput()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var posted = new BlockingCollection<Action>();
        using var dialog = new DestinationDialog("Copy", "Copy", @"C:\a.txt", @"E:\Backup",
            _ => throw new IOException("Ошибка чтения"), posted.Add, TestSettings.Default);
        app.Invoke(() =>
        {
            dialog.InputField.Text = "папка";
            posted.TryTake(out var completed, TimeSpan.FromSeconds(5)).Should().BeTrue();
            completed!();
            dialog.ErrorText.Should().Be("Could not check the destination path.");
            dialog.InputField.Text.Should().Be("папка");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        app.Run(dialog);
        dialog.ResolvedDestination.Should().BeNull();
    }

    [Fact]
    public void DestinationDialog_DoesNotBlockUiOnSlowProbeAndClosesImmediatelyOnEsc()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        using var blockProbe = new ManualResetEventSlim(false);
        try
        {
            app.Invoke(() => app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc)));

            var result = DestinationDialog.Show(
                app,
                "Copy",
                "Copy",
                @"C:\Work\big.bin",
                @"D:\Backup",
                _ =>
                {
                    blockProbe.Wait(TimeSpan.FromSeconds(5));
                    return PathProbeKind.Missing;
                },
                action => app.Invoke(action),
                TestSettings.Default);

            result.Should().BeNull();
        }
        finally
        {
            blockProbe.Set();
        }
    }

    [Fact]
    public async Task NewFolderCommand_WorksInEmptyDirectoryAndSelectsCreatedFolderWithoutEntering()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        const string folderName = "Release 1.2";
        var ops = new StubFileOperations();
        using var session = new NavigationSession(@"C:\Empty", (_, _) =>
            ops.CreateDirCalls.Count == 0 ? new DirectoryListing([]) : new DirectoryListing([new(folderName, true)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        session.Left.Cursor.Should().BeNull();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        app.Invoke(() =>
        {
            ((NewFolderDialog)app.TopRunnableView!).InputField.Text = folderName;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleCommand(FileCommand.NewFolder);
        CompleteFolderCreation(posted);

        ops.CreateDirCalls.Should().ContainSingle().Which.Should().Be((@"C:\Empty", folderName));
        session.Left.Path.Should().Be(@"C:\Empty");
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be(folderName);
        session.Left.SelectedEntry!.Value.Entry.IsDirectory.Should().BeTrue();
        window.FooterText.Should().Be("Created folder: Release 1.2");
    }

    [Fact]
    public void ConfirmDialog_ShortMessageFitsAboveButtonsWithoutScrolling()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);
        var visible = 0;
        var count = 0;
        app.Invoke(() =>
        {
            var dialog = (ConfirmDialog)app.TopRunnableView!;
            var label = dialog.SubViews.OfType<Label>().Single();
            visible = label.Viewport.Height;
            count = label.Text.Split('\n').Length;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        ConfirmDialog.Show(app, "Delete?", "Delete?\n\nFolder: sub\n\n" + new string('x', 90), "Delete", TestSettings.Default);
        count.Should().Be(6);
        visible.Should().BeGreaterThanOrEqualTo(count);
    }

    [Theory]
    [InlineData(KeyCode.Esc)]
    [InlineData(KeyCode.Enter)]
    public void ConfirmDialog_ReadingToEndOfLongPathAndClosingFromListDoesNotConfirm(KeyCode closeKey)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(48, 14);
        var reachedEnd = false;
        var path = @"D:\" + string.Concat(Enumerable.Repeat(@"long-folder\", 150)) + "last.txt";
        app.Invoke(() =>
        {
            var dialog = (ConfirmDialog)app.TopRunnableView!;
            var list = dialog.SubViews.OfType<ListView>().Single();
            list.HasFocus.Should().BeFalse();
            for (var i = 0; i < 3 && !list.HasFocus; i++)
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            list.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.End));
            list.SelectedItem.Should().Be(list.Source!.Count - 1);
            reachedEnd = list.Viewport.Y > 0 && list.Viewport.Bottom >= list.Source.Count;
            app.Keyboard.RaiseKeyDownEvent(new Key(closeKey));
        });

        ConfirmDialog.Show(app, "Delete?", "File: last.txt\n" + path, "Delete", TestSettings.Default).Should().BeFalse();
        reachedEnd.Should().BeTrue();
    }

    [Fact]
    public void MessageDialog_ScrolledRowRegainsCaptionColorWhenFocusReturnsToButton()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 14);
        var theme = TerminalTheme.Default;
        app.Invoke(() =>
        {
            var dialog = (MessageDialog)app.TopRunnableView!;
            var list = dialog.SubViews.OfType<ListView>().Single();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            list.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.End));
            list.Viewport.Top.Should().BePositive();
            dialog.SetClipToScreen();
            dialog.Draw();
            var frame = list.FrameToScreen();
            var row = frame.Y + list.SelectedItem!.Value - list.Viewport.Top;
            var cells = app.Driver.GetOutputBuffer().Contents!;
            cells[row, frame.X].Grapheme.Should().Be("R");
            cells[row, frame.X].Attribute.Should().Be(theme.Cursor);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            dialog.Buttons.Single().HasFocus.Should().BeTrue();
            dialog.SetClipToScreen();
            dialog.Draw();
            cells[row, frame.X].Attribute.Should().Be(DialogTheme.Title);
            cells[row, frame.X + "Reason: ".Length].Attribute.Should().Be(DialogTheme.Text);
            cells[row - 1, frame.X].Attribute.Should().Be(DialogTheme.Text);
            cells[row - 2, frame.X].Attribute.Should().Be(DialogTheme.Title);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        MessageDialog.Show(app, "Move Failed",
            "Move stopped.\n\nSource: C:\\file.txt\nDestination: D:\\file.txt\n\nRemaining original items (1):\nC:\\file.txt\nReason: Access denied.",
            TestSettings.Default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuitDuringFolderConflict_OnlyStayAllowsAnotherAttempt(bool exit)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);
        var ops = new StubFileOperations { ConflictOnFirstFolder = true };
        using var session = new NavigationSession(@"C:\Empty", (_, _) => new DirectoryListing([]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        void Submit(string name)
        {
            ((NewFolderDialog)app.TopRunnableView!).InputField.Text = name;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        }

        app.Invoke(() => Submit("exists"));
        coordinator.HandleCommand(FileCommand.NewFolder);
        posted.TryTake(out var conflict, TimeSpan.FromSeconds(5)).Should().BeTrue();
        var retried = false;
        app.Invoke(() =>
        {
            app.TopRunnableView.Should().BeOfType<ConfirmDialog>();
            conflict!();
            if (exit)
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        app.Iteration += (_, _) =>
        {
            if (!retried && app.TopRunnableView is NewFolderDialog)
            {
                retried = true;
                Submit("unique");
            }
        };
        coordinator.HandleQuitRequest();

        retried.Should().Be(!exit);
        if (!exit)
            CompleteFolderCreation(posted);
        ops.CreateDirCalls.Select(call => call.Name).Should().Equal(exit ? ["exists"] : new[] { "exists", "unique" });
    }

    [Theory]
    [InlineData(@"D:\", true)]
    [InlineData(@"E:\", true)]
    [InlineData(@"D:\", false)]
    public void FullPath_F3ShowsUnclippedPathAndPreservesInput(string drive, bool transfer)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);
        using var posted = new BlockingCollection<Action>();
        var folder = drive + new string('a', 90);
        var input = transfer ? @"..\result.txt" : "new folder";
        var expected = transfer ? Path.Combine(folder, "result.txt") : folder;
        string? preview = null;
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not MessageDialog details)
                return;
            preview = details.SubViews.OfType<Label>().Single().Text.Replace("\n", "");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        };

        app.Invoke(() =>
        {
            var field = transfer ? ((DestinationDialog)app.TopRunnableView!).InputField
                : ((NewFolderDialog)app.TopRunnableView!).InputField;
            field.Text = input;
            if (transfer)
            {
                posted.TryTake(out var resolve, TimeSpan.FromSeconds(5)).Should().BeTrue();
                resolve!();
                ((DestinationDialog)app.TopRunnableView!).PreviewText.Should().Contain("F3");
            }
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F3));
            field.Text.Should().Be(input);
            field.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        if (transfer)
            DestinationDialog.Show(app, "Move", "Move", @"C:\a.txt", Path.Combine(folder, "sub"),
                path => path == folder ? PathProbeKind.Directory : PathProbeKind.Missing, posted.Add, TestSettings.Default).Should().BeNull();
        else
            NewFolderDialog.Show(app, folder, TestSettings.Default).Should().BeNull();

        preview.Should().Be(expected);
    }

    [Fact]
    public void MessageDialog_PagesRemainingPathsAndReachesLastItemFromKeyboard()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);
        var paths = Enumerable.Range(1, 129).Select(i => $@"D:\Folder\{i}").ToArray();
        var pages = new List<string>();
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not MessageDialog dialog || pages.Contains(dialog.Title))
                return;
            pages.Add(dialog.Title);
            if (pages.Count == 1)
            {
                dialog.SubViews.OfType<ListView>().Single().Source!.Count.Should().Be(65);
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            }
            else if (pages.Count == 2)
            {
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
                dialog.MostFocused.Should().Be(dialog.Buttons.Single(button => button.Text == "Prev"));
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorLeft));
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorLeft));
                dialog.MostFocused.Should().Be(dialog.Buttons.Single(button => button.Text == "Next"));
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            }
            else
            {
                dialog.SubViews.OfType<Label>().Single().Text.Should().Be(paths[^1]);
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            }
        };

        MessageDialog.Show(app, "Failed", "Summary", TestSettings.Default, paths: paths);
        pages.Should().Equal("Failed (1/3)", "Failed (2/3)", "Failed (3/3)");
    }

    [Fact]
    public async Task RepeatedCommand_RestoresAndAnimatesProgressWhileCopyIsBlocked()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var started = new ManualResetEventSlim();
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("big.bin", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default)
        { App = app, Frame = new System.Drawing.Rectangle(0, 0, 80, 24) };
        await session.StartAsync(action => action(), window.NavigationChanged);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default,
            new BlockingCopyOperations(started), null, app.Invoke, footer);
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Backspace));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'2'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Copy);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        await WaitForFooter(text => text.StartsWith("Scanning"));
        window.FooterText.Should().Contain("Esc Cancel");
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        window.FooterText.Should().StartWith("Scanning").And.NotContain("Cancel");
        session.CancelDriveSelection();
        window.FooterText.Should().Contain("Esc Cancel");
        coordinator.HandleCommand(FileCommand.Copy);
        window.FooterText.Should().Be("Operation in progress");
        await WaitForFooter(text => text.StartsWith("Scanning"));
        var firstFrame = window.FooterText;
        await WaitForFooter(text => text.StartsWith("Scanning") && text != firstFrame);
        coordinator.HandleCommand(FileCommand.CancelOperation);

        async Task WaitForFooter(Func<string, bool> matches)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                app.TimedEvents?.RunTimers();
                if (window.FooterText is { } text && matches(text))
                    return;
                await Task.Delay(10);
            }
            throw new TimeoutException(window.FooterText);
        }
    }

    [Fact]
    public async Task Copy_EarlySubmitCompletingWhileHelpIsOpen_ClosesDialogAfterHelpAndCopiesOnce()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);

        var ops = new StubFileOperations
        {
            ProbeOverride = path => path.Equals(@"C:\Work", StringComparison.OrdinalIgnoreCase)
                ? PathProbeKind.Directory
                : PathProbeKind.Missing
        };
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);

        Action? probeCallback = null;
        var helpRemainedTopAfterProbe = false;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog help || probeCallback is null)
                return;

            var deliver = probeCallback;
            probeCallback = null;
            deliver();

            helpRemainedTopAfterProbe = ReferenceEquals(app.TopRunnableView, help) && help.IsRunning;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        };

        app.Invoke(() =>
        {
            var dialog = (DestinationDialog)app.TopRunnableView!;
            dialog.InputField.Text = @"C:\Work\doc-copy.txt";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            posted.TryTake(out probeCallback, TimeSpan.FromSeconds(5)).Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F1));
        });

        coordinator.HandleCommand(FileCommand.Copy);

        // Wait for the background copy completion callback posted to UI
        posted.TryTake(out var copyDone, TimeSpan.FromSeconds(5)).Should().BeTrue();
        copyDone!();

        helpRemainedTopAfterProbe.Should().BeTrue();
        ops.CopyCalls.Should().Equal((@"C:\Work\doc.txt", @"C:\Work\doc-copy.txt"));
    }

    [Fact]
    public async Task SingleMove_EditedDestinationPassesExactResolvedPathAndPreservesNewCursor()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);

        var ops = new StubFileOperations
        {
            ProbeOverride = path => path.Equals(@"C:\Work", StringComparison.OrdinalIgnoreCase)
                ? PathProbeKind.Directory
                : PathProbeKind.Missing
        };
        var entries = new DirectoryListing([new("first.txt", false), new("second.txt", false)]);
        using var session = new NavigationSession(@"C:\Work", (_, _) => entries);
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);

        app.Invoke(() =>
        {
            var dialog = (DestinationDialog)app.TopRunnableView!;
            dialog.InputField.Text = @"C:\Work\moved.txt";
            posted.TryTake(out var resolve, TimeSpan.FromSeconds(5)).Should().BeTrue();
            resolve!();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Move);

        // User moves cursor to second.txt before move completes.
        await session.ExecuteAsync(NavigationCommand.Down);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("second.txt");

        entries = new DirectoryListing([new("moved.txt", false), new("second.txt", false)]);
        posted.TryTake(out var moveDone, TimeSpan.FromSeconds(5)).Should().BeTrue();
        moveDone!();

        while (posted.TryTake(out var refresh, TimeSpan.FromMilliseconds(200)))
            refresh();

        ops.MoveCalls.Should().Equal((@"C:\Work\first.txt", @"C:\Work\moved.txt"));
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("second.txt");
    }

    [Fact]
    public async Task Deletion_CancelBeforeConfirmationReachesUiSkipsDialogAndDoesNotDelete()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var ops = new StubFileOperations();
        var bin = new StubRecycleBin(FileOperationResult.Success(FileOperationKind.Recycle));
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, bin, posted.Add, footer);
        coordinator.HandleCommand(FileCommand.DeletePermanently);
        posted.TryTake(out var prepared, TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Cancel before the prepared-deletion callback runs on the UI thread.
        coordinator.HandleCommand(FileCommand.CancelOperation);
        prepared!();
        while (posted.TryTake(out var action)) action();

        ops.DeleteCalls.Should().BeEmpty();
        bin.Calls.Should().BeEmpty();
        window.FooterText.Should().Be("Delete permanently cancelled");
    }

    [Fact]
    public async Task TransientStatus_ReplacingMessageCancelsPreviousTimerAndRestoresProgress()
    {
        var time = new VirtualTimeProvider();
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create(time).Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var started = new ManualResetEventSlim();
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("big.bin", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default)
        { App = app, Frame = new System.Drawing.Rectangle(0, 0, 80, 24) };
        await session.StartAsync(action => action(), window.NavigationChanged);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default,
            new BlockingCopyOperations(started), null, app.Invoke, footer);

        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Backspace));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'2'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Copy);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        await WaitForFooterAsync(app, window, text => text.StartsWith("Scanning"));
        window.FooterText.Should().StartWith("Scanning").And.Contain("Esc Cancel");

        // First transient message.
        coordinator.HandleCommand(FileCommand.Copy);
        window.FooterText.Should().Be("Operation in progress");

        // Advance 2s (before first 3s timer expires) and replace with a second transient message.
        time.Advance(TimeSpan.FromSeconds(2));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().Be("Operation in progress");

        coordinator.HandleCommand(FileCommand.Move);
        window.FooterText.Should().Be("Operation in progress");

        // Advance 1.5s: old timer would have fired at 3s, new timer should still have 1.5s left.
        time.Advance(TimeSpan.FromMilliseconds(1500));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().Be("Operation in progress");

        // Drive selection and filter changes while transient status is active must NOT overwrite it.
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        window.FooterText.Should().Be("Operation in progress");
        session.CancelDriveSelection();
        window.FooterText.Should().Be("Operation in progress");
        session.AppendFilterText("b");
        window.FooterText.Should().Be("Operation in progress");
        session.ClearFilter();
        window.FooterText.Should().Be("Operation in progress");

        // Advance past second timer's 3s deadline: progress is restored.
        time.Advance(TimeSpan.FromMilliseconds(1600));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().StartWith("Scanning").And.Contain("Esc Cancel");

        coordinator.HandleCommand(FileCommand.CancelOperation);
    }

    [Fact]
    public async Task DrawProgress_UpdatesCancelHintOnFilterAndDriveSelectionChanges()
    {
        var time = new VirtualTimeProvider();
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create(time).Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var started = new ManualResetEventSlim();
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("big.bin", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default)
        { App = app, Frame = new System.Drawing.Rectangle(0, 0, 80, 24) };
        await session.StartAsync(action => action(), window.NavigationChanged);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default,
            new BlockingCopyOperations(started), null, app.Invoke, footer);

        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Backspace));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'2'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Copy);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        await WaitForFooterAsync(app, window, text => text.StartsWith("Scanning"));
        window.FooterText.Should().StartWith("Scanning").And.Contain("Esc Cancel");

        // Filter active changes hint to Esc Clear filter.
        session.AppendFilterText("b");
        window.FooterText.Should().StartWith("Scanning").And.Contain("Esc Clear filter");

        // Drive selection hides cancel hint even with filter active.
        await session.BeginDriveSelectionAsync(PaneSide.Left);
        window.FooterText.Should().StartWith("Scanning").And.NotContain("Esc");

        // Exiting drive selection restores filter cancel hint.
        session.CancelDriveSelection();
        window.FooterText.Should().StartWith("Scanning").And.Contain("Esc Clear filter");

        // Clearing filter restores operation cancel hint.
        session.ClearFilter();
        window.FooterText.Should().StartWith("Scanning").And.Contain("Esc Cancel");

        // Wait for the completion callback to finish so disposal isn't racing with test exit.
        coordinator.HandleCommand(FileCommand.CancelOperation);
    }

    private static async Task WaitForFooterAsync(global::Terminal.Gui.App.IApplication app, MainWindow window, Func<string, bool> matches)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            app.TimedEvents?.RunTimers();
            if (window.FooterText is { } text && matches(text))
                return;
            await Task.Delay(10);
        }

        throw new TimeoutException($"Timed out waiting for footer match. Last value: '{window.FooterText}'");
    }

    [Fact]
    public async Task TransientStatus_WithoutProgressClearsFooterOnTimerExpirationAndRespectsDispose()
    {
        var time = new VirtualTimeProvider();
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create(time).Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        var ops = new StubFileOperations();
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default)
        { App = app, Frame = new System.Drawing.Rectangle(0, 0, 80, 24) };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        app.Invoke(() =>
        {
            ((NewFolderDialog)app.TopRunnableView!).InputField.Text = "alpha";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleCommand(FileCommand.NewFolder);
        CompleteFolderCreation(posted);
        window.FooterText.Should().Be("Created folder: alpha");

        // Before 3s timer fires, status stays visible.
        time.Advance(TimeSpan.FromSeconds(2));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().Be("Created folder: alpha");

        // After 3s timer fires with no active progress, footer clears to null.
        time.Advance(TimeSpan.FromSeconds(2));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().BeNull();

        // Trigger another transient status, then dispose before timer fires.
        app.Invoke(() =>
        {
            ((NewFolderDialog)app.TopRunnableView!).InputField.Text = "beta";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleCommand(FileCommand.NewFolder);
        CompleteFolderCreation(posted);
        window.FooterText.Should().Be("Created folder: beta");

        coordinator.Dispose();
        footer.Dispose();
        time.Advance(TimeSpan.FromSeconds(5));
        app.TimedEvents?.RunTimers();
        window.FooterText.Should().Be("Created folder: beta");
    }

    private static void CompleteFolderCreation(BlockingCollection<Action> posted)
    {
        posted.TryTake(out var success, TimeSpan.FromSeconds(5)).Should().BeTrue();
        success!();
        for (var i = 0; i < 2; i++)
        {
            posted.TryTake(out var refresh, TimeSpan.FromSeconds(5)).Should().BeTrue();
            refresh!();
        }
    }

    private sealed class BlockingCopyOperations(ManualResetEventSlim started) : IFileOperations
    {
        public bool WasCancelled { get; private set; }
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Copy(s, d, report, token);

        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Move(s, d, report, token);

        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string source, bool isDirectory, string destination, CancellationToken token) =>
            throw new NotSupportedException();

        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory) => new FileIdentityToken(1, 1);
        public PathProbeKind ProbePath(string path) =>
            path.EndsWith("Work", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory : PathProbeKind.Missing;
        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => FileOperationResult.Success(FileOperationKind.CreateFile);
        public FileOperationResult CreateDirectory(string p, string f, CancellationToken t) => FileOperationResult.Success(FileOperationKind.CreateDirectory);
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, CancellationToken t) => FileOperationResult.Success(FileOperationKind.Move);
        public FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token) =>
            new(kind, true, PreparedDeletion: new DeletionTarget(path, isDirectory, 1, 42));
        public FileOperationResult DeletePermanently(DeletionTarget s, Action<FileOperationProgress> r, CancellationToken t) => FileOperationResult.Success(FileOperationKind.DeletePermanently);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, CancellationToken token)
        {
            started.Set();
            try
            {
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
            }
            finally
            {
                WasCancelled = token.IsCancellationRequested;
            }
            return FileOperationResult.Failure(FileOperationKind.Copy, FileOperationErrorCode.Cancelled, cancelled: true);
        }
    }

    private sealed class StubFileOperations : IFileOperations
    {
        public bool ConflictOnFirstFolder { get; init; }
        public List<DeletionTarget> DeleteCalls { get; } = [];
        public List<(string Parent, string Name)> CreateDirCalls { get; } = [];
        public List<(string Parent, string Name)> CreateFileCalls { get; } = [];
        public List<(string Source, string Destination)> CopyCalls { get; } = [];
        public List<(string Source, string Destination)> MoveCalls { get; } = [];
        public Func<string, PathProbeKind>? ProbeOverride { get; init; }
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Copy(s, d, report, token);

        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Move(s, d, report, token);

        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string source, bool isDirectory, string destination, CancellationToken token) =>
            throw new NotSupportedException();

        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory) => new FileIdentityToken(1, 1);
        public PathProbeKind ProbePath(string path) => ProbeOverride?.Invoke(path) ?? PathProbeKind.Missing;
        public FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token)
        {
            CreateFileCalls.Add((parentDirectory, fileName));
            var target = Path.Combine(parentDirectory, fileName);
            return FileOperationResult.Success(
                FileOperationKind.CreateFile,
                targetPath: target,
                refreshPlan: new OperationRefreshPlan(
                    [parentDirectory],
                    SelectionKind: RefreshSelectionKind.SelectName,
                    TargetParentPath: parentDirectory,
                    TargetEntryName: fileName));
        }
        public FileOperationResult CreateDirectory(string parentDirectory, string folderName, CancellationToken token)
        {
            CreateDirCalls.Add((parentDirectory, folderName));
            if (ConflictOnFirstFolder && CreateDirCalls.Count == 1)
                return FileOperationResult.Failure(FileOperationKind.CreateDirectory, FileOperationErrorCode.NameAlreadyExists);
            var target = Path.Combine(parentDirectory, folderName);
            return FileOperationResult.Success(
                FileOperationKind.CreateDirectory,
                targetPath: target,
                refreshPlan: new OperationRefreshPlan(
                    [parentDirectory],
                    SelectionKind: RefreshSelectionKind.SelectName,
                    TargetParentPath: parentDirectory,
                    TargetEntryName: folderName));
        }
        public FileOperationResult Copy(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            CopyCalls.Add((sourcePath, destinationPath));
            return FileOperationResult.Success(FileOperationKind.Copy);
        }
        public FileOperationResult Move(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            MoveCalls.Add((sourcePath, destinationPath));
            var srcParent = Path.GetDirectoryName(sourcePath)!;
            var dstParent = Path.GetDirectoryName(destinationPath)!;
            return FileOperationResult.Success(
                FileOperationKind.Move,
                sourcePath: sourcePath,
                targetPath: destinationPath,
                refreshPlan: new OperationRefreshPlan(
                    [srcParent, dstParent],
                    SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                    RenamedPath: new Paelyx.Twyx.Application.Paths.PathRename(sourcePath, destinationPath)));
        }
        public FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token) =>
            new(kind, true, PreparedDeletion: new DeletionTarget(path, isDirectory, 1, 42));
        public FileOperationResult DeletePermanently(DeletionTarget targetPath, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            DeleteCalls.Add(targetPath);
            return FileOperationResult.Success(FileOperationKind.DeletePermanently);
        }
    }

    private sealed class StubRecycleBin(FileOperationResult result) : IRecycleBin
    {
        public List<DeletionTarget> Calls { get; } = [];
        public FileOperationResult Recycle(DeletionTarget targetPath, CancellationToken token)
        {
            Calls.Add(targetPath);
            return result;
        }
    }
}
