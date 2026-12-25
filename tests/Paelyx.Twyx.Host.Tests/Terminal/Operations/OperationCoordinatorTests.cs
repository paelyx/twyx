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
using Terminal.Gui.Views;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Operations;

[Collection(nameof(HeadlessTerminal))]
public class OperationCoordinatorTests
{
    [Fact]
    public void ConfirmDialog_DefaultsToCancelSoEnterOrDelNeverConfirms()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        // Pressing Enter immediately activates the default Cancel button
        app.Invoke(() => app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter)));
        var confirmedByEnter = ConfirmDialog.Show(app, "Delete permanently?", "Delete?", "Delete permanently", "Cancel", defaultToCancel: true);
        confirmedByEnter.Should().BeFalse();

        // Pressing Del repeatedly then Esc never confirms
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Delete));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Delete | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        var confirmedByRepeat = ConfirmDialog.Show(app, "Move to Recycle Bin?", "Recycle?", "Move to Recycle Bin", "Cancel", defaultToCancel: true);
        confirmedByRepeat.Should().BeFalse();

        // Explicitly tabbing to confirm button and pressing Enter DOES confirm
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        var confirmedExplicitly = ConfirmDialog.Show(app, "Move to Recycle Bin?", "Recycle?", "Move to Recycle Bin", "Cancel", defaultToCancel: true);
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
        using var window = new MainWindow(session, TerminalTheme.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var coordinator = new OperationCoordinator(app, session, window, TerminalSettings.Default, ops, bin, posted.Add);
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

    [Fact]
    public async Task QuitDuringRunningOperation_CancelAndExitCancelsWithoutDeadlock()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var startedGate = new ManualResetEventSlim(false);
        var ops = new BlockingCopyOperations(startedGate);
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("big.bin", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default) { App = app };
        var posted = new Queue<Action>();
        await session.StartAsync(posted.Enqueue, window.NavigationChanged);
        while (posted.Count > 0) posted.Dequeue()();

        using var coordinator = new OperationCoordinator(app, session, window, TerminalSettings.Default, ops, null, action => app.Invoke(action));

        // Start a blocking Copy via DestinationDialog (edit to big.bi2 + Enter -> async probe confirms & launches!)
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Backspace));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'2'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleCommand(FileCommand.Copy);
        startedGate.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        coordinator.IsOperationRunning.Should().BeTrue();

        // Trigger Q -> select "Cancel and exit" (Tab + Enter)
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleQuitRequest();

        // Run Terminal.Gui timed events so app.Invoke completion callback executes on UI thread!
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (coordinator.IsOperationRunning && DateTime.UtcNow < deadline)
        {
            app.TimedEvents?.RunTimers();
            await Task.Delay(10);
        }

        coordinator.IsOperationRunning.Should().BeFalse();
        ops.WasCancelled.Should().BeTrue();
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
            posted.Add);
        app.Invoke(() =>
        {
            posted.TryTake(out var initial, TimeSpan.FromSeconds(5)).Should().BeTrue();
            initial!();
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
        }, app.Invoke);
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
    public void DestinationDialog_ReportsProbeErrorInEnglishAndPreservesInput()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var posted = new BlockingCollection<Action>();
        using var dialog = new DestinationDialog("Copy", "Copy", @"C:\a.txt", @"E:\Backup",
            _ => throw new IOException("Ошибка чтения"), posted.Add);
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
                action => app.Invoke(action));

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

        var created = false;
        var ops = new StubFileOperations();
        using var session = new NavigationSession(@"C:\Empty", (_, _) =>
            created ? new DirectoryListing([new("Релиз 1.2", true)]) : new DirectoryListing([]));
        using var window = new MainWindow(session, TerminalTheme.Default) { App = app };
        var posted = new Queue<Action>();
        await session.StartAsync(posted.Enqueue, window.NavigationChanged);
        while (posted.Count > 0) posted.Dequeue()();
        session.Left.Cursor.Should().BeNull();

        using var coordinator = new OperationCoordinator(app, session, window, TerminalSettings.Default, ops, null, posted.Enqueue);

        app.Invoke(() =>
        {
            var dlg = (NewFolderDialog)app.TopRunnableView!;
            dlg.InputField.Text = "Релиз 1.2";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        created = true;
        coordinator.HandleCommand(FileCommand.NewFolder);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            while (posted.Count > 0) posted.Dequeue()();
            if (session.Left.SelectedEntry is { Entry.Name: "Релиз 1.2" })
                break;
            await Task.Delay(10);
        }

        ops.CreateDirCalls.Should().ContainSingle().Which.Should().Be((@"C:\Empty", "Релиз 1.2"));
        session.Left.Path.Should().Be(@"C:\Empty"); // did NOT enter the new folder
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("Релиз 1.2");
        session.Left.SelectedEntry!.Value.Entry.IsDirectory.Should().BeTrue();
        OperationMessageFormatter.FormatSuccessStatus(
            FileOperationResult.Success(FileOperationKind.CreateDirectory, targetPath: @"C:\Empty\Релиз 1.2"))
            .Should().Be("Created folder: Релиз 1.2");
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

        ConfirmDialog.Show(app, "Delete?", "Delete?\n\nFolder: sub\n\n" + new string('x', 90), "Delete");
        count.Should().Be(6);
        visible.Should().BeGreaterThanOrEqualTo(count);
    }

    [Fact]
    public void ConfirmDialog_LongPathCanBeReadToTheEndFromKeyboard()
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
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        ConfirmDialog.Show(app, "Delete?", "File: last.txt\n" + path, "Delete").Should().BeFalse();
        reachedEnd.Should().BeTrue();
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
        using var window = new MainWindow(session, TerminalTheme.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        using var coordinator = new OperationCoordinator(app, session, window, TerminalSettings.Default, ops, null, posted.Add);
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
        {
            posted.TryTake(out var success, TimeSpan.FromSeconds(5)).Should().BeTrue();
            success!();
            for (var i = 0; i < 2; i++)
            {
                posted.TryTake(out var refresh, TimeSpan.FromSeconds(5)).Should().BeTrue();
                refresh!();
            }
        }
        coordinator.IsOperationRunning.Should().BeFalse();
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
        var input = transfer ? @"..\result.txt" : "новая";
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
                path => path == folder ? PathProbeKind.Directory : PathProbeKind.Missing, posted.Add).Should().BeNull();
        else
            NewFolderDialog.Show(app, folder).Should().BeNull();

        preview.Should().Be(expected);
    }

    [Fact]
    public void MessageDialog_PagesRemainingPathsAndReachesLastItemFromKeyboard()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(80, 24);
        var paths = Enumerable.Range(1, 65).Select(i => $@"D:\папка\{i}").ToArray();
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
            else
            {
                dialog.SubViews.OfType<Label>().Single().Text.Should().Be(paths[^1]);
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            }
        };

        MessageDialog.Show(app, "Failed", "Summary", paths);
        pages.Should().Equal("Failed (1/2)", "Failed (2/2)");
    }

    [Fact]
    public async Task RepeatedCommand_RestoresAndAnimatesProgressWhileCopyIsBlocked()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        using var started = new ManualResetEventSlim();
        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("big.bin", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default) { App = app };
        await session.StartAsync(action => action(), window.NavigationChanged);
        using var coordinator = new OperationCoordinator(app, session, window, TerminalSettings.Default,
            new BlockingCopyOperations(started), null, app.Invoke);
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Backspace));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'2'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Copy);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        await WaitForFooter(text => text.StartsWith("Scanning"));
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

    private sealed class BlockingCopyOperations(ManualResetEventSlim started) : IFileOperations
    {
        public bool WasCancelled { get; private set; }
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
        public PathProbeKind ProbePath(string path) => PathProbeKind.Missing;
        public FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.CreateFile);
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
        public FileOperationResult Copy(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Copy);
        public FileOperationResult Move(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Move);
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
