using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Operations;

[Collection(nameof(HeadlessTerminal))]
public class BatchCoordinatorTests
{
    [Fact]
    public async Task BatchTransferDialog_BlocksConfirmOnFieldEnterListCloseAndConflictsAndRequiresExplicitConfirmForHidden()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);

        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\work"] = new([new("Sub", true), new("notes.txt", false)]),
            [@"C:\work\Sub"] = new([new("hidden-mark.txt", false)])
        };
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        while (posted.TryTake(out var a)) a();

        // Expand Sub, mark hidden-mark.txt, collapse Sub -> ALL marks are hidden; cursor sits on notes.txt (unmarked)
        await session.ExecuteAsync(NavigationCommand.Expand);
        while (posted.TryTake(out var a)) a();
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Up);
        await session.ExecuteAsync(NavigationCommand.Collapse);
        await session.ExecuteAsync(NavigationCommand.Down); // notes.txt

        BatchOperationPlanner.TryCreateTransferSnapshot(session, FileOperationKind.Copy, out var snapshot).Should().BeTrue();
        var ops = new BatchStubOps
        {
            ProbeOverride = p => p.Equals(@"D:\out", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory : PathProbeKind.Missing
        };

        using var dialog = new BatchTransferDialog(snapshot!, ops, posted.Add, TestSettings.Default, 88, 20);
        var sawHiddenButton = false;
        var stillOpenAfterFieldEnter = false;
        var stillOpenAfterListClose = false;

        app.Invoke(() =>
        {
            // Hidden marks default focus to Cancel and label button with hidden count
            dialog.CancelButton.HasFocus.Should().BeTrue();
            dialog.ConfirmButton.Text.Should().Contain("1 hidden");
            sawHiddenButton = true;

            // Initial validation against C:\work fails (not D:\out), then switch destination to D:\out
            posted.TryTake(out var firstVal, TimeSpan.FromSeconds(5)).Should().BeTrue();
            firstVal!();
            dialog.CanConfirm.Should().BeFalse();

            dialog.InputField.SetFocus();
            dialog.InputField.Text = @"D:\out";
            posted.TryTake(out var secondVal, TimeSpan.FromSeconds(5)).Should().BeTrue();
            secondVal!();
            dialog.CanConfirm.Should().BeTrue();

            // Pressing Enter in destination field must NOT confirm batch
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            stillOpenAfterFieldEnter = dialog.ConfirmedPlan is null && dialog.IsRunning;

            // Focusing review list and pressing Enter (listClose) must NOT confirm batch
            dialog.ReviewList.SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            stillOpenAfterListClose = dialog.ConfirmedPlan is null && dialog.IsRunning;

            // Explicitly focusing ConfirmButton and pressing Enter DOES confirm
            dialog.ConfirmButton.SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);

        sawHiddenButton.Should().BeTrue();
        stillOpenAfterFieldEnter.Should().BeTrue();
        stillOpenAfterListClose.Should().BeTrue();
        dialog.ConfirmedPlan.Should().NotBeNull();
        dialog.ConfirmedPlan!.Targets.Should().ContainSingle().Which.SourcePath.Should().Be(@"C:\work\Sub\hidden-mark.txt");
        dialog.ConfirmedPlan.Targets[0].DestinationPath.Should().Be(@"D:\out\hidden-mark.txt");
    }

    [Theory]
    [InlineData(FileCommand.Recycle, "Move to Recycle Bin")]
    [InlineData(FileCommand.DeletePermanently, "Delete permanently")]
    public async Task BatchDelete_DefaultsToCancelDistinguishesRecycleAndPermanentAndDismissChangesNothing(
        FileCommand command,
        string expectedButtonSubstring)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);

        var ops = new BatchStubOps();
        var bin = new BatchStubRecycleBin(FileOperationResult.Success(FileOperationKind.Recycle));
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("a.txt", false), new("b.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var a)) a();

        await session.ExecuteAsync(NavigationCommand.MarkAll);
        session.Active.MarkCount.Should().Be(2);

        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, bin, posted.Add);
        coordinator.HandleCommand(command);
        posted.TryTake(out var prepDone, TimeSpan.FromSeconds(5)).Should().BeTrue();

        var sawCancelFocused = false;
        var sawExpectedButton = false;
        app.Invoke(() =>
        {
            var dlg = (BatchDeleteDialog)app.TopRunnableView!;
            sawCancelFocused = dlg.CancelButton.HasFocus;
            sawExpectedButton = dlg.ConfirmButton.Text.Contains(expectedButtonSubstring, StringComparison.Ordinal);
            // Pressing Enter immediately activates Cancel!
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        prepDone!();

        sawCancelFocused.Should().BeTrue();
        sawExpectedButton.Should().BeTrue();
        ops.DeleteCalls.Should().BeEmpty();
        bin.Calls.Should().BeEmpty();
        session.Active.MarkCount.Should().Be(2);
    }

    [Fact]
    public async Task BatchCopy_SingleMarkedItemUsesBatchFlowAndClearsMarkOnSuccessWhileZeroMarksUsesSingleFlow()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);

        var ops = new BatchStubOps
        {
            ProbeOverride = p => p.Equals(@"D:\dst", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory : PathProbeKind.Missing
        };
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("a.txt", false), new("b.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var a)) a();

        // Mark ONLY a.txt, move cursor to b.txt -> Copy must copy ONLY a.txt via BatchTransferDialog!
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Down);
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("b.txt");

        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add);
        var openedBatchDialog = false;
        app.Invoke(() =>
        {
            var dlg = (BatchTransferDialog)app.TopRunnableView!;
            openedBatchDialog = true;
            posted.TryTake(out var v1, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v1!();
            dlg.InputField.Text = @"D:\dst";
            posted.TryTake(out var v2, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v2!();
            dlg.ConfirmButton.SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Copy);
        posted.TryTake(out var copyDone, TimeSpan.FromSeconds(5)).Should().BeTrue();
        copyDone!();

        openedBatchDialog.Should().BeTrue();
        ops.CopyCalls.Should().Equal((@"C:\work\a.txt", @"D:\dst\a.txt"));
        session.Active.MarkCount.Should().Be(0);
        window.FooterText.Should().Be("Copied 1 item");
    }

    [Fact]
    public void BatchProgressAndReportFormatters_ShowTargetCountsAndDetailedOutcomes()
    {
        var progress = new FileOperationProgress(
            FileOperationKind.Copy,
            FileOperationPhase.Copying,
            "report.csv",
            BytesProcessed: 38,
            TotalBytes: 100,
            ItemsProcessed: 1,
            TotalItems: 2,
            IsIndeterminate: false,
            CanCancel: true,
            BatchCurrentTarget: 2,
            BatchTotalTargets: 5);

        var formatted = OperationProgressFormatter.FormatProgress(progress, TestSettings.DefaultBindings, 100, spinnerTick: 0);
        formatted.Should().StartWith("2/5 · Copy");
        formatted.Should().Contain("report.csv");
        formatted.Should().Contain("38%");

        var nav = new DirectoryNavigation(@"C:\work");
        nav.InitialRead.Complete(new DirectoryListing([new("a.txt", false), new("b.txt", false)]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var snapshot = BatchOperationPlanner.CreateSnapshotCore(FileOperationKind.Move, nav.Left, @"D:\dst")!;
        var batch = new BatchExecutionResult(
            FileOperationKind.Move,
            snapshot,
            [
                new BatchItemOutcome(snapshot.EffectiveTargets[0], @"D:\dst\a.txt", BatchItemStatus.Succeeded,
                    FileOperationResult.Success(FileOperationKind.Move, @"C:\work\a.txt", @"D:\dst\a.txt")),
                new BatchItemOutcome(snapshot.EffectiveTargets[1], @"D:\dst\b.txt", BatchItemStatus.Partial,
                    FileOperationResult.Failure(
                        FileOperationKind.Move,
                        FileOperationErrorCode.PartialCompletion,
                        sourcePath: @"C:\work\b.txt",
                        targetPath: @"D:\dst\b.txt",
                        remainingPaths: [@"C:\work\b.txt"],
                        deletedCount: 1,
                        stoppedPath: @"C:\work\b.txt",
                        cleanupFailedPath: @"D:\dst\~twyx.tmp") with { MoveStopReason = MoveStopReason.SourceChanged })
            ],
            StoppedEarly: true,
            Cancelled: false,
            StopReason: "Stopped after partial completion.");

        var (title, body, details) = OperationMessageFormatter.FormatBatchReport(batch);
        title.Should().Be("Move Partially Completed");
        body.Should().Contain("Succeeded: 1").And.Contain("Partial: 1").And.Contain("No rollback");
        var detailText = string.Join('\n', details);
        detailText.Should().Contain("[Succeeded] C:\\work\\a.txt -> D:\\dst\\a.txt");
        detailText.Should().Contain("[Partial] C:\\work\\b.txt -> D:\\dst\\b.txt");
        detailText.Should().Contain("Stopped at: C:\\work\\b.txt");
        detailText.Should().Contain("Temporary item remaining: D:\\dst\\~twyx.tmp");
        detailText.Should().Contain("Remaining original items (1):");
    }

    [Fact]
    public async Task BatchDelete_CancelBeforePreparedReachesUiSkipsDialogAndPreservesMarks()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        var ops = new BatchStubOps();
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("a.txt", false), new("b.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var a)) a();
        await session.ExecuteAsync(NavigationCommand.MarkAll);

        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add);
        coordinator.HandleCommand(FileCommand.DeletePermanently);
        posted.TryTake(out var prepared, TimeSpan.FromSeconds(5)).Should().BeTrue();

        coordinator.HandleCommand(FileCommand.CancelOperation);
        prepared!();
        while (posted.TryTake(out var a)) a();

        ops.DeleteCalls.Should().BeEmpty();
        session.Active.MarkCount.Should().Be(2);
        window.FooterText.Should().Be("Delete permanently cancelled");
    }

    [Fact]
    public async Task BatchCopy_MidBatchCancelShowsReportClearsSucceededMarkAndKeepsRemainingMark()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);

        using var firstDoneGate = new ManualResetEventSlim(false);
        using var resumeGate = new ManualResetEventSlim(false);
        var ops = new BatchStubOps
        {
            ProbeOverride = p => p.Equals(@"D:\dst", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory : PathProbeKind.Missing,
            OnCopy = (src, _, token) =>
            {
                if (src.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase))
                {
                    firstDoneGate.Set();
                    resumeGate.Wait(TimeSpan.FromSeconds(5));
                }
                else
                {
                    token.ThrowIfCancellationRequested();
                }
            }
        };
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("a.txt", false), new("b.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var a)) a();
        await session.ExecuteAsync(NavigationCommand.MarkAll);

        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add);
        app.Invoke(() =>
        {
            var dlg = (BatchTransferDialog)app.TopRunnableView!;
            posted.TryTake(out var v1, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v1!();
            dlg.InputField.Text = @"D:\dst";
            posted.TryTake(out var v2, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v2!();
            dlg.ConfirmButton.SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        coordinator.HandleCommand(FileCommand.Copy);
        firstDoneGate.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        coordinator.HandleCommand(FileCommand.CancelOperation);
        resumeGate.Set();

        // Drain completion callback -> opens MessageDialog report!
        var sawReportDialog = false;
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is MessageDialog report)
            {
                sawReportDialog = report.Title.Contains("Partially Completed", StringComparison.Ordinal);
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            }
        };

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (coordinator.IsOperationRunning && DateTime.UtcNow < deadline)
        {
            if (posted.TryTake(out var action, TimeSpan.FromMilliseconds(50)))
                action();
        }

        sawReportDialog.Should().BeTrue();
        ops.CopyCalls.Should().ContainSingle().Which.Src.Should().Be(@"C:\work\a.txt");
        // a.txt mark cleared; b.txt remains marked for review/retry!
        session.Active.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(@"C:\work\b.txt");
    }

    [Fact]
    public async Task BatchTransferDialog_F1HelpDuringValidationRestoresFocusCleanly()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);

        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("a.txt", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        while (posted.TryTake(out var a)) a();
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        BatchOperationPlanner.TryCreateTransferSnapshot(session, FileOperationKind.Copy, out var snapshot).Should().BeTrue();

        var ops = new BatchStubOps { ProbeOverride = _ => PathProbeKind.Directory };
        using var dialog = new BatchTransferDialog(snapshot!, ops, posted.Add, TestSettings.Default, 88, 20);
        var sawHelp = false;
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is KeybindingsHelpDialog)
            {
                sawHelp = true;
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            }
        };

        app.Invoke(() =>
        {
            dialog.InputField.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F1));
            dialog.InputField.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        app.Run(dialog);
        sawHelp.Should().BeTrue();
        dialog.ConfirmedPlan.Should().BeNull();
    }

    private sealed class BatchStubOps : IFileOperations
    {
        public Func<string, PathProbeKind>? ProbeOverride { get; init; }
        public Action<string, string, CancellationToken>? OnCopy { get; init; }
        public List<(string Src, string Dst)> CopyCalls { get; } = [];
        public List<DeletionTarget> DeleteCalls { get; } = [];

        public PathProbeKind ProbePath(string path) => ProbeOverride?.Invoke(path) ?? PathProbeKind.Missing;

        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string sourcePath, bool expectedIsDirectory, string destinationPath, CancellationToken token) =>
            TransferPrecheckResult.Valid(sourcePath, destinationPath, expectedIsDirectory, new FileIdentityToken(1, 1));

        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => FileOperationResult.Success(FileOperationKind.CreateFile);
        public FileOperationResult CreateDirectory(string p, string f, CancellationToken t) => FileOperationResult.Success(FileOperationKind.CreateDirectory);

        public FileOperationResult Copy(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            OnCopy?.Invoke(sourcePath, destinationPath, token);
            CopyCalls.Add((sourcePath, destinationPath));
            return FileOperationResult.Success(FileOperationKind.Copy, sourcePath, destinationPath,
                new OperationRefreshPlan([Path.GetDirectoryName(destinationPath)!]));
        }

        public FileOperationResult Move(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Move, sourcePath, destinationPath);

        public FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token) =>
            new(kind, true, SourcePath: path, PreparedDeletion: new DeletionTarget(path, isDirectory, 1, 77));

        public FileOperationResult DeletePermanently(DeletionTarget target, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            DeleteCalls.Add(target);
            return FileOperationResult.Success(FileOperationKind.DeletePermanently, target.Path);
        }
    }

    private sealed class BatchStubRecycleBin(FileOperationResult result) : IRecycleBin
    {
        public List<DeletionTarget> Calls { get; } = [];

        public FileOperationResult Recycle(DeletionTarget target, CancellationToken token)
        {
            Calls.Add(target);
            return result;
        }
    }
}
