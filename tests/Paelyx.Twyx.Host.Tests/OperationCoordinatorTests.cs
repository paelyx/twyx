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

        using var coordinator = new OperationCoordinator(app, session, window, TerminalSettings.Default, ops, null, posted.Enqueue);

        // Start a blocking Copy via DestinationDialog (edit to big-copy.bin + Enter)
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

        // Drain completion callback posted by background thread
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (coordinator.IsOperationRunning && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        while (posted.Count > 0)
            posted.Dequeue()();

        coordinator.IsOperationRunning.Should().BeFalse();
        ops.WasCancelled.Should().BeTrue();
    }

    private sealed class BlockingCopyOperations(ManualResetEventSlim started) : IFileOperations
    {
        public bool WasCancelled { get; private set; }
        public PathProbeKind ProbePath(string path) =>
            path.EndsWith("Work", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory : PathProbeKind.Missing;
        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => FileOperationResult.Success(FileOperationKind.CreateFile);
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
        public PathProbeKind ProbePath(string path) => PathProbeKind.Missing;
        public FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.CreateFile);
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
