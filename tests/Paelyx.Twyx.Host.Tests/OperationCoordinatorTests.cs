using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Terminal;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests;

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

    [Fact]
    public async Task RecycleCommand_UsesOnlyRecyclePortAndNeverCallsPermanentDelete()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var ops = new StubFileOperations();
        var bin = new StubRecycleBin(FileOperationResult.Failure(
            FileOperationKind.Recycle,
            FileOperationErrorCode.RecycleBinUnavailable,
            "Recycle Bin unavailable"));

        using var session = new NavigationSession(@"C:\Work", (_, _) => new DirectoryListing([new("doc.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default) { App = app };
        var posted = new Queue<Action>();
        await session.StartAsync(posted.Enqueue, window.NavigationChanged);
        while (posted.Count > 0) posted.Dequeue()();

        using var coordinator = new OperationCoordinator(app, session, window, TerminalSettings.Default, ops, bin, posted.Enqueue);

        // Confirm recycle dialog explicitly via Tab + Enter
        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        coordinator.HandleCommand(FileCommand.Recycle);

        // Wait for background recycle to finish and post completion
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (posted.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        bin.Calls.Should().ContainSingle().Which.Should().Be(@"C:\Work\doc.txt");
        ops.DeleteCalls.Should().BeEmpty();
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
        OperationProgressFormatter.FormatSuccessStatus(
            FileOperationResult.Success(FileOperationKind.CreateDirectory, targetPath: @"C:\Empty\Релиз 1.2"))
            .Should().Be("Created folder: Релиз 1.2");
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
        public FileOperationResult DeletePermanently(string s, Action<FileOperationProgress> r, CancellationToken t) => FileOperationResult.Success(FileOperationKind.DeletePermanently);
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
        public List<string> DeleteCalls { get; } = [];
        public List<(string Parent, string Name)> CreateDirCalls { get; } = [];
        public PathProbeKind ProbePath(string path) => PathProbeKind.Missing;
        public FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.CreateFile);
        public FileOperationResult CreateDirectory(string parentDirectory, string folderName, CancellationToken token)
        {
            CreateDirCalls.Add((parentDirectory, folderName));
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
        public FileOperationResult DeletePermanently(string targetPath, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            DeleteCalls.Add(targetPath);
            return FileOperationResult.Success(FileOperationKind.DeletePermanently);
        }
    }

    private sealed class StubRecycleBin(FileOperationResult result) : IRecycleBin
    {
        public List<string> Calls { get; } = [];
        public FileOperationResult Recycle(string targetPath, CancellationToken token)
        {
            Calls.Add(targetPath);
            return result;
        }
    }
}
