using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Operations.Clipboard;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Operations;

[Collection(nameof(HeadlessTerminal))]
public class BatchCoordinatorTests
{
    [Fact]
    public void BatchReview_ShowsDistinctPathsAndPreservesOriginalPreviewTargets()
    {
        var nav = new DirectoryNavigation(@"C:\");
        nav.InitialRead.Complete(new([new("A", true), new("A\uD800B", true)]));
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(new([new("uD800B", true)]));
        nav.Execute(NavigationCommand.Down, 10);
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(new([new("notes.txt", false)]));
        nav.Execute(NavigationCommand.Down, 10);
        nav.Execute(NavigationCommand.ToggleMark, 10);
        nav.Execute(NavigationCommand.CollapseAll, 10);
        nav.Execute(NavigationCommand.End, 10);
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(new([new("notes.txt", false)]));
        nav.Execute(NavigationCommand.Down, 10);
        nav.Execute(NavigationCommand.ToggleMark, 10);
        var snapshot = new BatchSelection(FileOperationKind.DeletePermanently, nav.Left.CaptureAnchor(), null).Prepare();

        var page = new BatchReviewPages(snapshot, TestSettings.Default.KeyBindings).Render(0, 68);

        page.Lines.Should().Equal(@"[File] [hidden] C:\A\uD800B\notes.txt", @"[File] C:\A<U+D800>B\notes.txt");
        page.FullPaths.Should().Equal(@"C:\A\uD800B\notes.txt", "C:\\A\uD800B\\notes.txt");
    }

    [Fact]
    public void BatchTransfer_UneditableDestinationDoesNotConfirmAnEmptyField()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        var nav = new DirectoryNavigation(@"X:\root");
        nav.InitialRead.Complete(new([new("a", false), new("b", false)]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var selection = new BatchSelection(FileOperationKind.Move, nav.Left.CaptureAnchor(), "D:\\A\uD800B");
        using var dialog = new BatchTransferDialog(selection, new BatchStubOps(), app.Invoke, TestSettings.Default, 88, 20);
        app.Invoke(() =>
        {
            Field(dialog).Text.Should().BeEmpty();
            dialog.SubViews.OfType<Label>().Should().Contain(l => l.Text.StartsWith("Enter a destination", StringComparison.Ordinal));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            dialog.CanConfirm.Should().BeFalse();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);
        dialog.ConfirmedPlan.Should().BeNull();
    }

    [Theory]
    [InlineData(FileOperationKind.Copy, false)]
    [InlineData(FileOperationKind.Move, false)]
    [InlineData(FileOperationKind.Copy, true)]
    [InlineData(FileOperationKind.Move, true)]
    public void BatchTransferDialog_FieldEnterConfirmsVisibleTargetsOnceValidated(FileOperationKind kind, bool early)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var posted = new BlockingCollection<Action>();
        using var dialog = CreateVisibleTransfer(kind, posted.Add);

        app.Invoke(() =>
        {
            Field(dialog).HasFocus.Should().BeTrue();
            posted.TryTake(out var validated, TimeSpan.FromSeconds(5)).Should().BeTrue();
            if (!early)
                validated!();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            if (early)
            {
                dialog.ConfirmedPlan.Should().BeNull();
                validated!();
            }
            if (dialog.ConfirmedPlan is null)
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        app.Run(dialog);

        dialog.ConfirmedPlan.Should().NotBeNull();
        dialog.ConfirmedPlan!.Targets.Select(t => t.DestinationPath).Should().Equal(@"D:\out\a", @"D:\out\b");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BatchTransferDialog_EditingOrLeavingFieldCancelsPendingSubmit(bool edit)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var posted = new BlockingCollection<Action>();
        using var dialog = CreateVisibleTransfer(FileOperationKind.Move, posted.Add);

        app.Invoke(() =>
        {
            posted.TryTake(out var current, TimeSpan.FromSeconds(5)).Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            if (edit)
            {
                Field(dialog).Text = @"D:\new";
                current!();
                dialog.CanConfirm.Should().BeFalse();
                posted.TryTake(out current, TimeSpan.FromSeconds(5)).Should().BeTrue();
            }
            else
            {
                Review(dialog).SetFocus();
                Field(dialog).SetFocus();
            }

            current!();
            dialog.CanConfirm.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        app.Run(dialog);

        dialog.ConfirmedPlan.Should().BeNull();
    }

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

        var selection = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!;
        var ops = new BatchStubOps
        {
            ProbeOverride = p => p.Equals(@"D:\out", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory : PathProbeKind.Missing
        };

        using var dialog = new BatchTransferDialog(selection, ops, posted.Add, TestSettings.Default, 88, 20);
        var sawHiddenButton = false;
        var stillOpenAfterFieldEnter = false;
        var stillOpenAfterListClose = false;

        app.Invoke(() =>
        {
            // Hidden marks default focus to Cancel and label button with hidden count
            Cancel(dialog).HasFocus.Should().BeTrue();
            Confirm(dialog).Text.Should().Contain("1 hidden");
            sawHiddenButton = true;

            // Initial validation against C:\work fails (not D:\out), then switch destination to D:\out
            posted.TryTake(out var firstVal, TimeSpan.FromSeconds(5)).Should().BeTrue();
            firstVal!();
            dialog.CanConfirm.Should().BeFalse();

            Field(dialog).SetFocus();
            Field(dialog).Text = @"D:\out";
            posted.TryTake(out var secondVal, TimeSpan.FromSeconds(5)).Should().BeTrue();
            secondVal!();
            dialog.CanConfirm.Should().BeTrue();

            // Pressing Enter in destination field must NOT confirm batch
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            stillOpenAfterFieldEnter = dialog.ConfirmedPlan is null && dialog.IsRunning;

            // Focusing review list and pressing Enter (listClose) must NOT confirm batch
            Review(dialog).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            stillOpenAfterListClose = dialog.ConfirmedPlan is null && dialog.IsRunning;

            // Explicitly focusing ConfirmButton and pressing Enter DOES confirm
            Confirm(dialog).SetFocus();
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

    [Fact]
    public async Task BatchTransferDialog_AfterFirstShiftDownStepPreviewsOnlyTheMarkedRow()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);

        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\work"] = new([new("A", false), new("B", false), new("C", false), new("D", false)])
        };
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"C:\work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Add, () => { });
        while (posted.TryTake(out var a)) a();

        await session.ExecuteAsync(NavigationCommand.Down); // B
        var resolution = MainWindowInputResolver.Resolve(
            new Key(KeyCode.CursorDown | KeyCode.ShiftMask),
            TestSettings.DefaultBindings,
            new HashSet<FileCommand>(),
            hasCoordinator: true,
            isSelectingDrive: false,
            canSelectDrive: true);
        resolution.Navigation.Should().Be(NavigationCommand.ToggleMarkAndAdvance);
        await session.ExecuteAsync(resolution.Navigation!.Value);

        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("C");
        var plan = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy);
        plan.Batch.Should().NotBeNull();

        var ops = new BatchStubOps
        {
            ProbeOverride = p => p.Equals(@"D:\out", StringComparison.OrdinalIgnoreCase) ? PathProbeKind.Directory : PathProbeKind.Missing
        };

        using var dialog = new BatchTransferDialog(plan.Batch!, ops, posted.Add, TestSettings.Default, 88, 20);
        string[]? previewLines = null;

        app.Invoke(() =>
        {
            posted.TryTake(out var firstVal, TimeSpan.FromSeconds(5)).Should().BeTrue();
            firstVal!();

            Field(dialog).SetFocus();
            Field(dialog).Text = @"D:\out";
            posted.TryTake(out var secondVal, TimeSpan.FromSeconds(5)).Should().BeTrue();
            secondVal!();

            dialog.CanConfirm.Should().BeTrue();
            previewLines = Review(dialog).Source!.ToList().Cast<object>().Select(x => x.ToString() ?? "").ToArray();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);

        previewLines.Should().NotBeNull();
        string.Join('\n', previewLines!).Should().Contain(@"C:\work\B").And.NotContain(@"C:\work\C");
        dialog.ConfirmedPlan.Should().NotBeNull();
        dialog.ConfirmedPlan!.Targets.Should().ContainSingle().Which.SourcePath.Should().Be(@"C:\work\B");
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

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, bin, posted.Add, footer);
        coordinator.HandleCommand(command);
        posted.TryTake(out var prepDone, TimeSpan.FromSeconds(5)).Should().BeTrue();

        var sawCancelFocused = false;
        var sawExpectedButton = false;
        app.Invoke(() =>
        {
            var dlg = (BatchDeleteDialog)app.TopRunnableView!;
            sawCancelFocused = Cancel(dlg).HasFocus;
            sawExpectedButton = Confirm(dlg).Text.Contains(expectedButtonSubstring, StringComparison.Ordinal);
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

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        var openedBatchDialog = false;
        app.Invoke(() =>
        {
            var dlg = (BatchTransferDialog)app.TopRunnableView!;
            openedBatchDialog = true;
            posted.TryTake(out var v1, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v1!();
            Field(dlg).Text = @"D:\dst";
            posted.TryTake(out var v2, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v2!();
            Confirm(dlg).SetFocus();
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
        var snapshot = new BatchSelection(FileOperationKind.Move, nav.Left.CaptureAnchor(), @"D:\dst").Prepare();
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
            Cancelled: false,
            StopReason: BatchStopReason.PartialCompletion);

        var (title, body) = OperationMessageFormatter.FormatBatchReport(batch);
        var details = new BatchReportPages(batch).Render(0);
        title.Should().Be("Move Partially Completed");
        body.Should().Contain("Succeeded: 1").And.Contain("Partial: 1").And.Contain("No rollback");
        var detailText = string.Join('\n', details);
        detailText.Should().Contain("[Succeeded] C:\\work\\a.txt -> D:\\dst\\a.txt");
        detailText.Should().Contain("[Partial] C:\\work\\b.txt -> D:\\dst\\b.txt");
        detailText.Should().Contain("Stopped at: C:\\work\\b.txt");
        detailText.Should().Contain("Temporary item remaining: D:\\dst\\~twyx.tmp");
        detailText.Should().Contain("Remaining original items (1):");
    }

    [Theory]
    [InlineData(FileOperationErrorCode.ReadOnlyProtected, @"C:\work\d\locked.txt", false)]
    [InlineData(FileOperationErrorCode.AccessDenied, @"C:\work\d\private", false)]
    [InlineData(FileOperationErrorCode.UnsupportedReparsePoint, @"C:\work\d\link", true)]
    public void BatchReport_IdentifiesNestedFailureOnce(FileOperationErrorCode error, string path, bool stopped)
    {
        var nav = new DirectoryNavigation(@"C:\work");
        nav.InitialRead.Complete(new([new("d", true)]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var kind = FileOperationKind.DeletePermanently;
        var snapshot = new BatchSelection(kind, nav.Left.CaptureAnchor(), null).Prepare();
        var failure = FileOperationResult.Failure(kind, error, sourcePath: path, stoppedPath: stopped ? path : null,
            failedPhase: FileOperationPhase.Scanning);
        var batch = new BatchExecutionResult(kind, snapshot,
            [new(snapshot.EffectiveTargets[0], null, BatchItemStatus.Failed, failure)], false, BatchStopReason.Failed);

        var lines = new BatchReportPages(batch).Render(0);

        lines.Should().Contain("  Phase: Scanning");
        lines.Should().ContainSingle(line => line.Contains(path, StringComparison.Ordinal));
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

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        coordinator.HandleCommand(FileCommand.DeletePermanently);
        posted.TryTake(out var prepared, TimeSpan.FromSeconds(5)).Should().BeTrue();

        coordinator.HandleCommand(FileCommand.CancelOperation);
        prepared!();
        while (posted.TryTake(out var a)) a();

        ops.DeleteCalls.Should().BeEmpty();
        session.Active.MarkCount.Should().Be(2);
        window.FooterText.Should().Be("Delete permanently cancelled");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BatchCopy_CancellationShowsUnstartedTargetsAndClearsOnlySuccesses(bool firstSucceeded)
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
                    if (!firstSucceeded)
                        token.ThrowIfCancellationRequested();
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

        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        app.Invoke(() =>
        {
            var dlg = (BatchTransferDialog)app.TopRunnableView!;
            posted.TryTake(out var v1, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v1!();
            Field(dlg).Text = @"D:\dst";
            posted.TryTake(out var v2, TimeSpan.FromSeconds(5)).Should().BeTrue();
            v2!();
            Confirm(dlg).SetFocus();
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
                var text = report.SubViews.OfType<Label>().Single().Text;
                text.Should().Contain(@"[Not started] C:\work\b.txt");
                sawReportDialog = report.Title.Contains(firstSucceeded ? "Partially Completed" : "Cancelled", StringComparison.Ordinal);
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            }
        };

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!sawReportDialog && DateTime.UtcNow < deadline)
        {
            if (posted.TryTake(out var action, TimeSpan.FromMilliseconds(50)))
                action();
        }

        sawReportDialog.Should().BeTrue();
        if (firstSucceeded)
            ops.CopyCalls.Should().ContainSingle().Which.Src.Should().Be(@"C:\work\a.txt");
        else
            ops.CopyCalls.Should().BeEmpty();
        var expected = firstSucceeded ? new[] { @"C:\work\b.txt" } : [@"C:\work\a.txt", @"C:\work\b.txt"];
        session.Active.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(expected);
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
        var selection = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!;

        var ops = new BatchStubOps { ProbeOverride = _ => PathProbeKind.Directory };
        using var dialog = new BatchTransferDialog(selection, ops, posted.Add, TestSettings.Default, 88, 20);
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
            Field(dialog).HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F1));
            Field(dialog).HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        app.Run(dialog);
        sawHelp.Should().BeTrue();
        dialog.ConfirmedPlan.Should().BeNull();
    }

    [Theory]
    [InlineData(44, 16, FileOperationKind.Move)]
    [InlineData(92, 16, FileOperationKind.Move)]
    [InlineData(92, 17, FileOperationKind.Move)]
    [InlineData(44, 16, FileOperationKind.DeletePermanently)]
    [InlineData(64, 17, FileOperationKind.DeletePermanently)]
    [InlineData(80, 24, FileOperationKind.DeletePermanently)]
    public void CompactReview_ShowsPathsAndAllButtonsWithCancelFocused(int width, int height, FileOperationKind kind)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(width, height);
        using var posted = new BlockingCollection<Action>();
        var nav = new DirectoryNavigation(@"X:\root");
        nav.InitialRead.Complete(new([new("folder", true)]));
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(
            new([.. Enumerable.Range(1, 64).Select(n => new DirectoryEntry($"file{n}", false))]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        nav.Execute(NavigationCommand.Collapse, 10);
        var selection = new BatchSelection(kind, nav.Left.CaptureAnchor(), @"X:\target");
        var ops = new BatchStubOps { ProbeOverride = _ => PathProbeKind.Directory };
        var settings = TestSettings.ParseJson("""{"schemaVersion":1,"keybindings":{"showFullPath":null}}""");
        app.Invoke(() =>
        {
            var dialog = (TwyxDialog)app.TopRunnableView!;
            if (dialog is BatchTransferDialog transfer)
            {
                posted.TryTake(out var validated, TimeSpan.FromSeconds(5)).Should().BeTrue();
                validated!();
                dialog.Layout();
                transfer.CanConfirm.Should().BeTrue();
            }
            else
                Confirm(dialog).Text.Should().MatchRegex("^(Erase|Delete permanently)");

            Confirm(dialog).Text.Should().Contain("64 hidden");
            Cancel(dialog).HasFocus.Should().BeTrue();
            Review(dialog).Viewport.Height.Should().BePositive();
            Review(dialog).Source!.Count.Should().BeGreaterThanOrEqualTo(64);
            var buttons = dialog.Buttons.Concat(dialog.SubViews.OfType<Button>()).ToList();
            buttons.Should().HaveCount(4);
            foreach (var button in buttons)
            {
                button.Frame.Width.Should().BePositive();
                button.Viewport.Height.Should().BePositive();
                button.Frame.Left.Should().BeGreaterThanOrEqualTo(0);
                button.Frame.Right.Should().BeLessThanOrEqualTo(button.SuperView!.Viewport.Width);
                button.Frame.Top.Should().BeGreaterThanOrEqualTo(0);
                button.Frame.Bottom.Should().BeLessThanOrEqualTo(button.SuperView.Viewport.Height);
            }

            var pageButtons = dialog.SubViews.OfType<Button>().OrderBy(button => button.Frame.Left).ToArray();
            pageButtons[0].Frame.Right.Should().BeLessThanOrEqualTo(pageButtons[1].Frame.Left);
            pageButtons[0].Frame.Bottom.Should().BeLessThanOrEqualTo(Review(dialog).Frame.Top);

            app.Driver.SetScreenSize(width, 10);
            Confirm(dialog).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            dialog.IsRunning.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        if (kind == FileOperationKind.Move)
            BatchTransferDialog.Show(app, (_, _) => { }, selection, ops, posted.Add, settings).Should().BeNull();
        else
            BatchDeleteDialog.Show(app, BatchDeletionPreparer.Prepare(selection.Prepare(), ops, _ => { }, default)
                .PreparedBatchDeletion!, settings).Should().BeFalse();
    }

    [Theory]
    [InlineData(FileOperationKind.Copy, "Copy")]
    [InlineData(FileOperationKind.Move, "Move")]
    public void CompactTransfer_KeepsLargeHiddenCountInWarningWhenButtonIsTooNarrow(FileOperationKind kind, string verb)
    {
        var nav = new DirectoryNavigation(@"X:\root");
        nav.InitialRead.Complete(new([new("folder", true)]));
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(
            new([.. Enumerable.Range(1, 100_000).Select(n => new DirectoryEntry($"file{n}", false))]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        nav.Execute(NavigationCommand.Collapse, 10);
        var selection = new BatchSelection(kind, nav.Left.CaptureAnchor(), @"D:\out");

        using var dialog = new BatchTransferDialog(selection, new BatchStubOps(), _ => { }, TestSettings.Default, 40, 20);

        Confirm(dialog).Text.Should().Be(verb);
        dialog.SubViews.OfType<Label>().Should().Contain(label => label.Text.Contains("100000 hidden"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompactRecycle_AllowsExplicitConfirmationOfTenThousandHiddenFiles(bool enlarge)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(44, 22);
        var nav = new DirectoryNavigation(@"X:\root");
        nav.InitialRead.Complete(new([new("folder", true)]));
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(
            new([.. Enumerable.Range(1, 10_000).Select(n => new DirectoryEntry($"file{n}", false))]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        nav.Execute(NavigationCommand.ToggleMark, 10);
        nav.Execute(NavigationCommand.Collapse, 10);
        var selection = new BatchSelection(FileOperationKind.Recycle, nav.Left.CaptureAnchor(), null);
        var plan = BatchDeletionPreparer.Prepare(selection.Prepare(), new BatchStubOps(), _ => { }, default)
            .PreparedBatchDeletion!;

        app.Invoke(() =>
        {
            var dialog = (BatchDeleteDialog)app.TopRunnableView!;
            if (enlarge)
            {
                app.Driver.SetScreenSize(110, 24);
                dialog.Layout();
            }

            Cancel(dialog).HasFocus.Should().BeTrue();
            Review(dialog).Viewport.Height.Should().BePositive();
            dialog.SubViews.OfType<Label>().Should().Contain(label =>
                label.Visible && label.Text.Contains("10000 hidden") && label.Frame.Bottom <= Review(dialog).Frame.Top);
            Confirm(dialog).Text.Should().StartWith("Recycle");
            Cancel(dialog).Frame.Left.Should().BeGreaterThanOrEqualTo(0);
            Cancel(dialog).Frame.Right.Should().BeLessThanOrEqualTo(Confirm(dialog).Frame.Left);
            Confirm(dialog).Frame.Right.Should().BeLessThanOrEqualTo(Confirm(dialog).SuperView!.Viewport.Width);
            Confirm(dialog).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            if (!dialog.Confirmed)
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        BatchDeleteDialog.Show(app, plan, TestSettings.Default).Should().BeTrue();
    }

    [Theory]
    [InlineData(FileCommand.Recycle, 80, 24, false)]
    [InlineData(FileCommand.Recycle, 44, 16, true)]
    [InlineData(FileCommand.DeletePermanently, 80, 24, false)]
    [InlineData(FileCommand.DeletePermanently, 44, 16, true)]
    public async Task BatchDeleteDialog_CancelIsLeftDefaultAndFocusedWhileRightThenEnterConfirms(
        FileCommand command, int width, int height, bool withHiddenMarks)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(width, height);

        var isRecycle = command == FileCommand.Recycle;
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"X:\root"] = new([new("folder", true), new("visible.txt", false)]),
            [@"X:\root\folder"] = new([new("hidden.txt", false)])
        };
        var ops = new BatchStubOps();
        var bin = new BatchStubRecycleBin(FileOperationResult.Success(FileOperationKind.Recycle));
        using var session = new NavigationSession(@"X:\root", (path, _) => fs[path]);
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();

        if (withHiddenMarks)
        {
            await session.ExecuteAsync(NavigationCommand.Expand);
            while (posted.TryTake(out var action)) action();
            await session.ExecuteAsync(NavigationCommand.Down);
            await session.ExecuteAsync(NavigationCommand.ToggleMark);
            await session.ExecuteAsync(NavigationCommand.Collapse);
        }
        await session.ExecuteAsync(NavigationCommand.End);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);

        var expectedPaths = withHiddenMarks
            ? new[] { @"X:\root\folder\hidden.txt", @"X:\root\visible.txt" }
            : [@"X:\root\visible.txt"];
        var expectedMarks = expectedPaths.Length;
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, bin, posted.Add, footer);

        // 1. Immediate Enter cancels without deleting or losing marks.
        coordinator.HandleCommand(command);
        posted.TryTake(out var prepEnter, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            var dialog = (BatchDeleteDialog)app.TopRunnableView!;
            dialog.Buttons[0].Should().BeSameAs(Cancel(dialog));
            dialog.Buttons[1].Should().BeSameAs(Confirm(dialog));
            dialog.DefaultAcceptView.Should().BeSameAs(Cancel(dialog));
            Cancel(dialog).Visible.Should().BeTrue();
            Cancel(dialog).HasFocus.Should().BeTrue();
            Cancel(dialog).Frame.Left.Should().BeGreaterThanOrEqualTo(0);
            Cancel(dialog).Frame.Right.Should().BeLessThanOrEqualTo(Confirm(dialog).Frame.Left);
            Confirm(dialog).Frame.Right.Should().BeLessThanOrEqualTo(Confirm(dialog).SuperView!.Viewport.Width);
            if (withHiddenMarks)
                Confirm(dialog).Text.Should().MatchRegex(isRecycle ? "^Recycle.*1 hidden" : "^(Erase|Delete permanently).*1 hidden");
            else
                Confirm(dialog).Text.Should().Be(isRecycle ? "Move to Recycle Bin" : "Delete permanently");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        prepEnter!();
        ops.DeleteCalls.Should().BeEmpty();
        bin.Calls.Should().BeEmpty();
        session.Active.MarkCount.Should().Be(expectedMarks);

        // 2. Esc cancels without deleting or losing marks.
        coordinator.HandleCommand(command);
        posted.TryTake(out var prepEsc, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() => app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc)));
        prepEsc!();
        ops.DeleteCalls.Should().BeEmpty();
        bin.Calls.Should().BeEmpty();
        session.Active.MarkCount.Should().Be(expectedMarks);

        // 3. Enter while review list has focus does not confirm or delete; Right from Cancel then Enter executes the chosen deletion.
        var listEnterIgnored = false;
        coordinator.HandleCommand(command);
        posted.TryTake(out var prepConfirm, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            var dialog = (BatchDeleteDialog)app.TopRunnableView!;
            Review(dialog).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            listEnterIgnored = !dialog.Confirmed && dialog.IsRunning;

            Cancel(dialog).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            Confirm(dialog).HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        prepConfirm!();

        var expectedFooter = isRecycle
            ? expectedMarks == 1 ? "Moved 1 item to Recycle Bin" : $"Moved {expectedMarks} items to Recycle Bin"
            : expectedMarks == 1 ? "Deleted 1 item permanently" : $"Deleted {expectedMarks} items permanently";
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (window.FooterText != expectedFooter && DateTime.UtcNow < deadline)
        {
            if (posted.TryTake(out var action, TimeSpan.FromMilliseconds(50)))
                action();
        }

        listEnterIgnored.Should().BeTrue();
        window.FooterText.Should().Be(expectedFooter);
        if (isRecycle)
        {
            bin.Calls.Select(target => target.Path).Should().Equal(expectedPaths);
            ops.DeleteCalls.Should().BeEmpty();
        }
        else
        {
            ops.DeleteCalls.Select(target => target.Path).Should().Equal(expectedPaths);
            bin.Calls.Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(44, 22)]
    [InlineData(40, 14)]
    public void BlockedMove_SourceChangedShowsNextActionOnEveryConflictPage(int width, int height)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(width, height);
        using var posted = new BlockingCollection<Action>();
        var nav = new DirectoryNavigation(@"X:\root");
        nav.InitialRead.Complete(new([new("folder", true)]));
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(
            new([.. Enumerable.Range(1, 65).Select(n => new DirectoryEntry($"file{n}", height == 14))]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        nav.Execute(NavigationCommand.ToggleMark, 10);
        nav.Execute(NavigationCommand.Collapse, 10);
        var selection = new BatchSelection(FileOperationKind.Move, nav.Left.CaptureAnchor(), @"X:\target");
        var ops = new BatchStubOps
        {
            ProbeOverride = _ => PathProbeKind.Directory,
            PrecheckForSource = path => path.EndsWith(@"\file1", StringComparison.Ordinal)
                ? TransferPrecheckResult.Invalid(FileOperationErrorCode.VerificationMismatch, sourceInvalidated: true)
                : TransferPrecheckResult.Invalid(FileOperationErrorCode.NameAlreadyExists)
        };
        app.Invoke(() =>
        {
            var dialog = (BatchTransferDialog)app.TopRunnableView!;
            posted.TryTake(out var validated, TimeSpan.FromSeconds(5)).Should().BeTrue();
            validated!();
            Field(dialog).ReadOnly.Should().BeTrue();
            dialog.CanConfirm.Should().BeFalse();
            for (var page = 1; page <= 2; page++)
            {
                dialog.Layout();
                var labels = dialog.SubViews.OfType<Label>().ToArray();
                labels.Should().Contain(label => label.Text == $"Blocked {page}/2");
                var warning = labels.Should().ContainSingle(label => label.Visible && label.Text == "Source changed. Close and retry.").Which;
                warning.Viewport.Width.Should().BeGreaterThanOrEqualTo(warning.Text.Length);
                warning.Frame.Bottom.Should().BeLessThanOrEqualTo(Review(dialog).Frame.Top);
                Review(dialog).Viewport.Height.Should().BePositive();
                Review(dialog).Source!.Count.Should().Be(page == 1 ? 64 : 1);
                if (page == 1)
                {
                    app.Driver.SetScreenSize(110, 24);
                    dialog.SubViews.OfType<Button>().Single(button => button.Text == "Next").SetFocus();
                    app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
                }
            }
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        BatchTransferDialog.Show(app, (_, _) => { }, selection, ops, posted.Add, TestSettings.Default).Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BatchReview_NextAndFullPathReachTheLastConflictOrCoveredMark(bool conflicts)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var posted = new BlockingCollection<Action>();
        var nav = new DirectoryNavigation(@"C:\work");
        var count = conflicts ? 65 : 2048;
        var entries = new DirectoryListing([.. Enumerable.Range(1, count).Select(i => new DirectoryEntry($"item-{i:D4}", false))]);
        nav.InitialRead.Complete(conflicts ? entries : new DirectoryListing([new("parent", true)]));
        if (!conflicts)
            nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(entries);
        nav.Execute(NavigationCommand.MarkAll, 10);
        var kind = conflicts ? FileOperationKind.Copy : FileOperationKind.DeletePermanently;
        var selection = new BatchSelection(kind, nav.Left.CaptureAnchor(), @"D:\out");
        var ops = new BatchStubOps
        {
            ProbeOverride = _ => PathProbeKind.Directory,
            Precheck = TransferPrecheckResult.Invalid(FileOperationErrorCode.NameAlreadyExists)
        };
        using TwyxDialog dialog = conflicts
            ? new BatchTransferDialog(selection, ops, posted.Add, TestSettings.Default, 88, 20)
            : new BatchDeleteDialog(BatchDeletionPreparer.Prepare(selection.Prepare(), ops, _ => { }, default).PreparedBatchDeletion!,
                TestSettings.Default, 88, 20);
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
            if (conflicts)
            {
                posted.TryTake(out var validated, TimeSpan.FromSeconds(5)).Should().BeTrue();
                validated!();
            }
            var list = Review(dialog);
            list.Source!.Count.Should().Be(64);
            dialog.SubViews.OfType<Button>().Where(button => button.Text is "Prev" or "Next")
                .Should().HaveCount(2).And.AllSatisfy(button =>
                {
                    button.GetScheme().Focus.Should().Be(DialogTheme.ButtonFocus);
                    button.GetScheme().Highlight.Should().Be(Cancel(dialog).GetScheme().Highlight);
                });
            Cancel(dialog).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            if (!conflicts)
            {
                dialog.MostFocused.Should().Be(dialog.SubViews.OfType<Button>().Single(button => button.Text == "Prev"));
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            }
            dialog.MostFocused.Should().Be(dialog.SubViews.OfType<Button>().Single(button => button.Text == "Next"));
            for (var page = 0; page < selection.TotalMarkCount / 64; page++)
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            list.Source!.Count.Should().Be(1);
            list.SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F3));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);

        preview.Should().Contain($"item-{count:D4}");
        ops.DeleteCalls.Should().BeEmpty();
    }

    [Fact]
    public void BatchReview_WhenFullPathIsDisabledWrapsTheEntireSourceAndDestination()
    {
        var nav = new DirectoryNavigation(@"X:\source");
        var name = new string('a', 100) + ".txt";
        nav.InitialRead.Complete(new DirectoryListing([new(name, false)]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var snapshot = new BatchSelection(FileOperationKind.Copy, nav.Left.CaptureAnchor(), @"X:\target").Prepare();
        var ops = new BatchStubOps { ProbeOverride = _ => PathProbeKind.Directory };
        var validation = BatchTransferValidator.Validate(snapshot, @"X:\target", ops);
        var bindings = TestSettings.WithKeybindings("""{"showFullPath":null}""", out _);

        var page = new BatchReviewPages(snapshot, bindings).Render(0, 30, validation);

        string.Concat(page.Lines).Should().Contain(@"X:\source\" + name).And.Contain(@"X:\target\" + name);
    }

    [Theory]
    [InlineData(FileOperationErrorCode.NotFound, 0)]
    [InlineData(FileOperationErrorCode.AccessDenied, 1)]
    public async Task TransferPreview_ReconcilesConfirmedMissingHiddenSourceWhenDialogCloses(
        FileOperationErrorCode error, int expectedHidden)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("folder", true)])
            : new DirectoryListing([new("child", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        for (var pane = 0; pane < 2; pane++)
        {
            await session.ExecuteAsync(NavigationCommand.Expand);
            while (posted.TryTake(out var action)) action();
            await session.ExecuteAsync(NavigationCommand.Down);
            await session.ExecuteAsync(NavigationCommand.ToggleMark);
            await session.ExecuteAsync(NavigationCommand.Up);
            await session.ExecuteAsync(NavigationCommand.Collapse);
            session.Active.HiddenMarkCount.Should().Be(1);
            await session.ExecuteAsync(NavigationCommand.SwitchPane);
        }

        var ops = new BatchStubOps
        {
            ProbeOverride = _ => PathProbeKind.Directory,
            Precheck = TransferPrecheckResult.Invalid(error)
        };
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null, posted.Add, footer);
        app.Invoke(() =>
        {
            posted.TryTake(out var validated, TimeSpan.FromSeconds(5)).Should().BeTrue();
            validated!();
            var dialog = (BatchTransferDialog)app.TopRunnableView!;
            dialog.CanConfirm.Should().BeFalse();
            Field(dialog).ReadOnly.Should().Be(error == FileOperationErrorCode.NotFound);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        coordinator.HandleCommand(FileCommand.Copy);

        session.Left.HiddenMarkCount.Should().Be(expectedHidden);
        session.Right.HiddenMarkCount.Should().Be(expectedHidden);
        ops.CopyCalls.Should().BeEmpty();
    }

    [Fact]
    public void CancelledFirstCopy_WithFailedCleanupRequiresDetailedReport()
    {
        var nav = new DirectoryNavigation(@"C:\work");
        nav.InitialRead.Complete(new DirectoryListing([new("a", false)]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var snapshot = new BatchSelection(FileOperationKind.Copy, nav.Left.CaptureAnchor(), @"D:\out").Prepare();
        var failed = FileOperationResult.Failure(snapshot.Kind, FileOperationErrorCode.Cancelled,
            cancelled: true, cleanupFailedPath: @"D:\out\temporary");
        var batch = new BatchExecutionResult(snapshot.Kind, snapshot,
            [new(snapshot.EffectiveTargets[0], @"D:\out\a", BatchItemStatus.Cancelled, failed)],
            Cancelled: true, BatchStopReason.Cancelled);

        batch.IsCleanCancellation.Should().BeFalse();
        new BatchReportPages(batch).Render(0).Should()
            .Contain(line => line.Contains(@"D:\out\temporary"));
    }

    [Theory]
    [InlineData(62, 1)]
    [InlineData(63, 2)]
    [InlineData(130, 3)]
    public void BatchReport_PagesRemainingOriginalsAndResumesWithNextTarget(int count, int pageCount)
    {
        var nav = new DirectoryNavigation(@"C:\work");
        nav.InitialRead.Complete(new([new("folder", true), new("next", false)]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var snapshot = new BatchSelection(FileOperationKind.Move, nav.Left.CaptureAnchor(), @"D:\out").Prepare();
        var paths = Enumerable.Range(1, count).Select(i => $@"C:\work\folder\file{i}").ToArray();
        var partial = FileOperationResult.Failure(snapshot.Kind, FileOperationErrorCode.PartialCompletion, remainingPaths: paths);
        var batch = new BatchExecutionResult(snapshot.Kind, snapshot,
            [new(snapshot.EffectiveTargets[0], @"D:\out\folder", BatchItemStatus.Partial, partial),
             new(snapshot.EffectiveTargets[1], @"D:\out\next", BatchItemStatus.NotStarted)],
            false, BatchStopReason.PartialCompletion);

        var pages = new BatchReportPages(batch);

        pages.Count.Should().Be(pageCount);
        pages.Render(pageCount - 1).Should().EndWith(@"[Not started] C:\work\next -> D:\out\next");
        var lines = Enumerable.Range(0, pageCount).SelectMany(pages.Render).ToList();
        lines.Where(line => line.StartsWith("    ", StringComparison.Ordinal)).Should().Equal(paths.Select(p => $"    {p}"));
        lines.Should().ContainSingle(line => line.StartsWith("[Not started]", StringComparison.Ordinal));
        pages.Render(0).Should().Contain($"    {paths[Math.Min(count, 63) - 1]}");
        if (count > 63)
            pages.Render(0).Should().NotContain($"    {paths[63]}");
    }

    [Fact]
    public void BatchReport_ShowsOneStopReasonOnEachPageAndAllowsReturningToFirstPage()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(100, 30);
        var nav = new DirectoryNavigation(@"C:\work");
        nav.InitialRead.Complete(new([.. Enumerable.Range(1, 65).Select(i => new DirectoryEntry($"file{i:D2}", false))]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var snapshot = new BatchSelection(FileOperationKind.Copy, nav.Left.CaptureAnchor(), @"D:\out").Prepare();
        var batch = new BatchExecutionResult(snapshot.Kind, snapshot,
            snapshot.EffectiveTargets.Select(t => new BatchItemOutcome(t, null, BatchItemStatus.NotStarted)).ToArray(),
            true, BatchStopReason.ValidationCancelled);
        var visited = new List<string>();
        MessageDialog? previous = null;
        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not MessageDialog report || report == previous)
                return;
            previous = report;
            visited.Add(report.Title);
            var text = report.SubViews.OfType<Label>().SingleOrDefault()?.Text ??
                string.Join('\n', Review(report).Source!.ToList().Cast<string>());
            text.Should().Contain("Operation cancelled during validation.", Exactly.Once());
            if (visited.Count == 2)
                text.Should().Contain(@"[Not started] C:\work\file65").And.NotContain("file64");
            else
                text.Should().Contain(@"[Not started] C:\work\file64").And.NotContain("file65");
            var action = visited.Count switch { 1 => "Next", 2 => "Prev", _ => "OK" };
            report.Buttons.Single(b => b.Text == action).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        };

        MessageDialog.ShowBatch(app, batch, TestSettings.Default, null);

        visited.Should().Equal("Copy Cancelled (1/2)", "Copy Cancelled (2/2)", "Copy Cancelled (1/2)");
    }

    private static BatchTransferDialog CreateVisibleTransfer(FileOperationKind kind, Action<Action> post)
    {
        var nav = new DirectoryNavigation(@"X:\root");
        nav.InitialRead.Complete(new([new("a", false), new("b", false)]));
        nav.Execute(NavigationCommand.MarkAll, 10);
        var selection = new BatchSelection(kind, nav.Left.CaptureAnchor(), @"D:\out");
        var ops = new BatchStubOps { ProbeOverride = _ => PathProbeKind.Directory };
        return new BatchTransferDialog(selection, ops, post, TestSettings.Default, 88, 20);
    }

    private static TextField Field(TwyxDialog dialog) => dialog.SubViews.OfType<TextField>().Single();
    private static ListView Review(TwyxDialog dialog) => dialog.SubViews.OfType<ListView>().Single();
    private static Button Confirm(TwyxDialog dialog) => dialog.Buttons.Single(button => button.Text != "Cancel");
    private static Button Cancel(TwyxDialog dialog) => dialog.Buttons.Single(button => button.Text == "Cancel");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clipboard_HiddenMarksRequireApprovalBeforePublishing(bool approve)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("one", false), new("two", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        session.AppendFilterText("one");

        var clipboard = new MemoryClipboard();
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, new BatchStubOps(), null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);

        coordinator.HandleCommand(FileCommand.CutFiles);
        posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            var dialog = (BatchReviewDialog)app.TopRunnableView!;
            Cancel(dialog).HasFocus.Should().BeTrue();
            Confirm(dialog).Text.Should().Be("Cut");
            clipboard.Current.Should().BeNull();
            if (approve)
            {
                // Publication is accepted at confirmation, not when hidden marks are first collected.
                clipboard.Publish([@"D:\external"], FileOperationKind.Copy);
                Confirm(dialog).SetFocus();
            }
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        review!();

        if (approve)
        {
            posted.TryTake(out var done, TimeSpan.FromSeconds(5)).Should().BeTrue();
            done!();
            clipboard.Current!.Paths.Should().Equal(@"C:\work\one", @"C:\work\two");
            window.FooterText.Should().Be("2 items ready to move");
        }
        else
            clipboard.Current.Should().BeNull();
        session.Active.MarkCount.Should().Be(2);
    }

    [Fact]
    public async Task Clipboard_PasteUsesCapturedSourcesOnceAndKeepsDestinationMarks()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        var ops = new BatchStubOps { ProbeOverride = p => p == @"C:\work" ? PathProbeKind.Directory : PathProbeKind.File };
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("folder", true)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        await session.ExecuteAsync(NavigationCommand.MarkAll);

        var clipboard = new MemoryClipboard();
        clipboard.Publish([@"D:\src\report"], FileOperationKind.Copy);
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);

        coordinator.HandleCommand(FileCommand.PasteFiles);
        coordinator.HandleCommand(FileCommand.PasteFiles);
        posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            var dialog = (BatchReviewDialog)app.TopRunnableView!;
            dialog.SubViews.OfType<TextField>().Should().BeEmpty();
            Confirm(dialog).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        review!();
        posted.TryTake(out var done, TimeSpan.FromSeconds(5)).Should().BeTrue();
        done!();

        ops.CopyCalls.Should().Equal((@"D:\src\report", @"C:\work\report"));
        session.Active.MarkCount.Should().Be(1);
        clipboard.Current!.Paths.Should().Equal(@"D:\src\report");
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("cancel")]
    [InlineData("quit")]
    public async Task Clipboard_StalePasteNeverOpensReviewOrStartsWork(string action)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var callback)) callback();
        var ops = new BatchStubOps { ProbeOverride = p => p == @"C:\work" ? PathProbeKind.Directory : PathProbeKind.File };
        var clipboard = new MemoryClipboard();
        clipboard.Publish([@"D:\src\report"], FileOperationKind.Copy);
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);

        coordinator.HandleCommand(FileCommand.PasteFiles);
        posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
        switch (action)
        {
            case "switch": await session.ExecuteAsync(NavigationCommand.SwitchPane); break;
            case "cancel": coordinator.HandleCommand(FileCommand.CancelOperation); break;
            case "quit": coordinator.HandleQuitRequest(); break;
        }
        var opened = false;
        app.Invoke(() =>
        {
            opened = true;
            app.RequestStop();
        });
        review!();

        opened.Should().BeFalse();
        ops.CopyCalls.Should().BeEmpty();
        clipboard.Current!.Paths.Should().Equal(@"D:\src\report");
    }

    [Theory]
    [InlineData("replace", false, false, 0)]
    [InlineData("replace", true, false, 0)]
    [InlineData("replace", true, true, 1)]
    [InlineData("missing", true, false, 0)]
    [InlineData("denied", true, false, 1)]
    public async Task Clipboard_PreviewReconcilesOnlyConfirmedOldMarks(string fault, bool hide, bool remark, int expected)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("item", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        session.Resize(10);
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var callback)) callback();
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        var ops = new BatchStubOps
        {
            ProbeOverride = path => path == @"C:\work" ? PathProbeKind.Directory : fault switch
            {
                "denied" => PathProbeKind.Inaccessible,
                "missing" => PathProbeKind.Missing,
                _ => PathProbeKind.File
            },
            Precheck = fault == "replace" ? TransferPrecheckResult.Valid(new(1, 2)) :
                TransferPrecheckResult.Invalid(FileOperationErrorCode.AccessDenied)
        };
        var clipboard = new MemoryClipboard();
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);

        coordinator.HandleCommand(FileCommand.CutFiles);
        posted.TryTake(out var published, TimeSpan.FromSeconds(5)).Should().BeTrue();
        published!();
        if (remark)
        {
            await session.ExecuteAsync(NavigationCommand.ClearMarks);
            await session.ExecuteAsync(NavigationCommand.MarkAll);
        }
        if (hide)
            session.AppendFilterText("absent");
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        coordinator.HandleCommand(FileCommand.PasteFiles);
        posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            Confirm((BatchReviewDialog)app.TopRunnableView!).Enabled.Should().BeFalse();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        review!();

        session.Right.MarkCount.Should().Be(expected);
        session.Left.MarkCount.Should().Be(fault == "denied" ? 1 : 0);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("existing target")]
    [InlineData("missing destination")]
    public async Task Clipboard_OtherConflictsDoNotHideAReplacedCutSource(string conflict)
    {
        using var session = new NavigationSession(@"C:\work", (_, _) =>
            new DirectoryListing([new("a", false), new("b", false), new("c", false)]));
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        if (conflict != "missing")
            await session.ExecuteAsync(NavigationCommand.ToggleMark);
        var published = false;
        var ops = new BatchStubOps
        {
            ProbeOverride = path => path switch
            {
                @"C:\work" => conflict == "missing destination" ? PathProbeKind.Missing : PathProbeKind.Directory,
                @"C:\work\a" => PathProbeKind.Missing,
                _ => PathProbeKind.File
            },
            IdentityForSource = path => new(1, published && path == @"C:\work\b" ? 2UL : 1UL),
            PrecheckForSource = path => path == @"C:\work\b"
                ? TransferPrecheckResult.Invalid(FileOperationErrorCode.NameAlreadyExists)
                : TransferPrecheckResult.Valid(new(1, 1))
        };
        var transfers = new ClipboardTransfers(new MemoryClipboard(), ops);
        var cut = FileOperationWorkflow.PlanClipboard(session, FileOperationKind.Move)!.Prepare();
        transfers.Publish(cut, 1, default).Status.Should().Be(FileClipboardStatus.Success);
        published = true;

        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        preview.ReconcileInvalidatedMarks(session);

        preview.Validation.IsValid.Should().BeFalse();
        preview.Validation.Issues.Should().Contain(issue => issue.ErrorCode == FileOperationErrorCode.VerificationMismatch);
        session.Active.GetMarksSnapshot().Should().ContainSingle().Which.Name.Should().Be("c");
    }

    [Fact]
    public async Task Clipboard_UnverifiableRemainderWarnsAndPreservesRetryWithoutRepublishing()
    {
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        await session.StartAsync(action => action(), () => { });
        var updated = false;
        var clipboard = new MemoryClipboard
        {
            OnUpdate = () =>
            {
                updated = true;
                return new(FileClipboardStatus.Success);
            }
        };
        clipboard.Publish([@"D:\a", @"D:\b"], FileOperationKind.Move);
        var ops = new BatchStubOps
        {
            ProbeOverride = path => path == @"C:\work" ? PathProbeKind.Directory : PathProbeKind.File,
            FailMove = @"D:\b",
            IdentityForSource = _ => null
        };
        var transfers = new ClipboardTransfers(clipboard, ops);
        var destination = PasteDestination.Capture(session)!;
        var preview = (await transfers.PrepareAsync(destination, default)).Preview!;

        var (_, failed) = transfers.Execute(preview, _ => { }, default);

        failed.Should().BeTrue();
        updated.Should().BeFalse();
        var retry = (await transfers.PrepareAsync(destination, default)).Preview!;
        retry.Validation.Targets.Should().ContainSingle().Which.SourcePath.Should().Be(@"D:\b");
    }

    [Fact]
    public async Task Clipboard_ExternalChangeDuringCutCancelsPublicationAndQueuedPaste()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("item", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var callback)) callback();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var ops = new BatchStubOps
        {
            OnGetIdentity = () =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            }
        };
        var clipboard = new MemoryClipboard();
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);

        coordinator.HandleCommand(FileCommand.CutFiles);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        clipboard.Publish([@"D:\external"], FileOperationKind.Copy);
        coordinator.HandleCommand(FileCommand.PasteFiles);
        release.Set();
        posted.TryTake(out var published, TimeSpan.FromSeconds(5)).Should().BeTrue();
        published!();
        posted.TryTake(out var pasted, TimeSpan.FromSeconds(5)).Should().BeTrue();
        pasted!();

        window.FooterText.Should().Contain("Clipboard changed");
        clipboard.Current!.Paths.Should().Equal(@"D:\external");
        clipboard.ReadCount.Should().Be(0);
    }

    [Fact]
    public async Task Clipboard_PasteBeforeAcknowledgementRejectsReplacementButNextPasteReadsIt()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("item", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        var probes = new List<string>();
        var ops = new BatchStubOps
        {
            ProbeOverride = path =>
            {
                probes.Add(path);
                return path == @"C:\work" ? PathProbeKind.Directory : PathProbeKind.File;
            }
        };
        var clipboard = new MemoryClipboard();
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);

        coordinator.HandleCommand(FileCommand.CopyFiles);
        posted.TryTake(out var published, TimeSpan.FromSeconds(5)).Should().BeTrue();
        clipboard.Publish([@"D:\external"], FileOperationKind.Move, clipboard.Version);
        coordinator.HandleCommand(FileCommand.PasteFiles);
        published!();
        posted.TryTake(out var skipped, TimeSpan.FromSeconds(5)).Should().BeTrue();
        probes.Should().BeEmpty();
        skipped!();
        window.FooterText.Should().Contain("Clipboard changed");

        coordinator.HandleCommand(FileCommand.PasteFiles);
        posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            Confirm((BatchReviewDialog)app.TopRunnableView!).Text.Should().Be("Move");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        review!();
        probes.Should().Contain(@"D:\external");
    }

    [Fact]
    public async Task Clipboard_QuitDuringUpdateWaitsForWarningBeforeStopping()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        using var updating = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var clipboard = new MemoryClipboard
        {
            OnUpdate = () =>
            {
                updating.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return new(FileClipboardStatus.Busy);
            }
        };
        clipboard.Publish([@"D:\file"], FileOperationKind.Move);
        var ops = new BatchStubOps { ProbeOverride = p => p == @"C:\work" ? PathProbeKind.Directory : PathProbeKind.File };
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);
        var events = new List<string>();
        app.AddTimeout(TimeSpan.FromSeconds(10), () =>
        {
            events.Add("timeout");
            app.RequestStop();
            return false;
        });
        app.Invoke(() =>
        {
            coordinator.HandleCommand(FileCommand.PasteFiles);
            posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
            app.Invoke(() =>
            {
                Confirm((BatchReviewDialog)app.TopRunnableView!).SetFocus();
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            });
            review!();
            updating.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            app.Invoke(() =>
            {
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            });
            coordinator.HandleQuitRequest();
            events.Add("exit confirmed");
            release.Set();
            app.Invoke(() =>
            {
                window.IsRunning.Should().BeTrue();
                var warning = (MessageDialog)app.TopRunnableView!;
                warning.Title.Should().Be("Clipboard warning");
                warning.SubViews.OfType<Label>().Single().Text.Should().Contain("Could not update the clipboard");
                events.Add("warning");
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            });
            while (events.Count == 1 && posted.TryTake(out var callback, TimeSpan.FromSeconds(5)))
                callback();
        });

        app.Run(window);
        events.Add("stopped");
        events.Should().Equal("exit confirmed", "warning", "stopped");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Clipboard_PartialMoveWarnsAndRestoresOnlyOnExplicitRequest(bool cleared, bool restore)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(105, 36);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        var clipboard = new MemoryClipboard { ClearOnUpdate = cleared, OnUpdate = () => new(FileClipboardStatus.Busy) };
        clipboard.Publish([@"D:\a", @"D:\b", @"D:\c"], FileOperationKind.Move);
        var ops = new BatchStubOps
        {
            ProbeOverride = p => p == @"C:\work" ? PathProbeKind.Directory : PathProbeKind.File,
            FailMove = @"D:\b"
        };
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);
        coordinator.HandleCommand(FileCommand.PasteFiles);
        posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            Confirm((BatchReviewDialog)app.TopRunnableView!).SetFocus();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        review!();
        var shown = false;
        app.Invoke(() =>
        {
            var report = (MessageDialog)app.TopRunnableView!;
            report.SubViews.OfType<Label>().Single().Text.Should().Contain("Could not update the clipboard");
            report.Buttons.Single(button => button.Text == "OK").HasFocus.Should().BeTrue();
            var restoreButton = report.Buttons.SingleOrDefault(button => button.Text == "Restore cut");
            (restoreButton is not null).Should().Be(cleared);
            if (restore)
                restoreButton!.SetFocus();
            shown = true;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        while (!shown && posted.TryTake(out var callback, TimeSpan.FromSeconds(5)))
            callback();
        shown.Should().BeTrue();
        if (restore)
        {
            while (window.FooterText != "Remaining items ready to move" &&
                   posted.TryTake(out var callback, TimeSpan.FromSeconds(5)))
                callback();
            window.FooterText.Should().Be("Remaining items ready to move");
            clipboard.Current!.Paths.Should().Equal(@"D:\b", @"D:\c");
            clipboard.Current.Kind.Should().Be(FileOperationKind.Move);
        }
        else if (cleared)
            clipboard.Current.Should().BeNull();
        else
            clipboard.Current!.Paths.Should().Equal(@"D:\a", @"D:\b", @"D:\c");
    }

    [Fact]
    public void Clipboard_ConflictsWithoutMarksExplainHowToChangeClipboardSources()
    {
        var nav = new DirectoryNavigation(@"C:\work");
        var snapshot = new BatchOperationSnapshot(FileOperationKind.Copy, null, null, nav.Active.CaptureAnchor(), [], []);
        var validation = new BatchTransferValidationResult(false, @"C:\work", [], [
            new(BatchConflictKind.DuplicateDestination, FileOperationErrorCode.NameAlreadyExists,
                @"D:\b\a", @"C:\work\a", @"D:\a"),
            new(BatchConflictKind.TargetConflict, FileOperationErrorCode.UnsupportedReparsePoint, @"D:\link"),
            new(BatchConflictKind.TargetConflict, FileOperationErrorCode.NotFound, @"D:\lost"),
            new(BatchConflictKind.TargetConflict, FileOperationErrorCode.VerificationMismatch, @"D:\changed")]);

        var pages = new BatchReviewPages(snapshot, TestSettings.Default.KeyBindings);
        var messages = pages.Render(0, 200, validation).FullPaths;

        messages.Should().HaveCount(4).And.OnlyContain(message => message.Contains("Copy or Cut") && !message.Contains("mark"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clipboard_QuitWaitsForPendingCutPublication(bool succeed)
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([new("item", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var ops = new BatchStubOps
        {
            IdentityForSource = _ =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return succeed ? new FileIdentityToken(1, 2) : null;
            }
        };
        var clipboard = new MemoryClipboard();
        clipboard.Publish([@"D:\previous"], FileOperationKind.Move);
        using var dispatcher = new ClipboardDispatcher(posted.Add);
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);
        var events = new List<string>();
        app.AddTimeout(TimeSpan.FromSeconds(10), () =>
        {
            events.Add("timeout");
            app.RequestStop();
            return false;
        });

        app.Invoke(() =>
        {
            coordinator.HandleCommand(FileCommand.CutFiles);
            started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            coordinator.HandleQuitRequest();
            window.IsRunning.Should().BeTrue();
            window.FooterText.Should().Contain("Waiting for clipboard update");
            events.Add("quit requested");
            release.Set();
            posted.TryTake(out var completed, TimeSpan.FromSeconds(5)).Should().BeTrue();
            if (!succeed)
            {
                app.Invoke(() =>
                {
                    window.IsRunning.Should().BeTrue();
                    var warning = (MessageDialog)app.TopRunnableView!;
                    warning.Title.Should().Be("Clipboard warning");
                    warning.SubViews.OfType<Label>().Single().Text.Should().Contain("previous content");
                    events.Add("warning");
                    app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
                });
            }
            completed!();
        });

        app.Run(window);
        events.Add("stopped");
        if (succeed)
        {
            events.Should().Equal("quit requested", "stopped");
            clipboard.Current!.Paths.Should().Equal(@"C:\work\item");
        }
        else
        {
            events.Should().Equal("quit requested", "warning", "stopped");
            clipboard.Current!.Paths.Should().Equal(@"D:\previous");
        }
    }

    [Fact]
    public async Task Clipboard_StandalonePasteRejectsClipboardChangedWhileQueued()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var session = new NavigationSession(@"C:\work", (_, _) => new DirectoryListing([]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        var probes = new List<string>();
        var ops = new BatchStubOps
        {
            ProbeOverride = path =>
            {
                probes.Add(path);
                return path == @"C:\work" ? PathProbeKind.Directory : PathProbeKind.File;
            }
        };
        var clipboard = new MemoryClipboard();
        clipboard.Publish([@"D:\old"], FileOperationKind.Copy);
        var queued = new Queue<Action>();
        using var dispatcher = new ClipboardDispatcher(posted.Add, action =>
        {
            queued.Enqueue(action);
            return Task.CompletedTask;
        });
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, ops, null,
            posted.Add, footer, clipboard: clipboard, dispatcher: dispatcher);

        coordinator.HandleCommand(FileCommand.PasteFiles);
        clipboard.Publish([@"D:\new"], FileOperationKind.Move, clipboard.Version);
        while (queued.Count > 0)
            queued.Dequeue()();
        posted.TryTake(out var rejected, TimeSpan.FromSeconds(5)).Should().BeTrue();
        rejected!();

        probes.Should().BeEmpty();
        clipboard.ReadCount.Should().Be(0);
        window.FooterText.Should().Contain("Clipboard changed");

        coordinator.HandleCommand(FileCommand.PasteFiles);
        while (queued.Count > 0)
            queued.Dequeue()();
        posted.TryTake(out var review, TimeSpan.FromSeconds(5)).Should().BeTrue();
        app.Invoke(() =>
        {
            Confirm((BatchReviewDialog)app.TopRunnableView!).Text.Should().Be("Move");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        review!();
        probes.Should().Contain(@"D:\new");
    }

    [Fact]
    public async Task Clipboard_QuitDoesNotWaitForUnconfirmedHiddenMarksReview()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        app.Driver!.SetScreenSize(92, 24);
        using var session = new NavigationSession(@"C:\work", (path, _) => path == @"C:\work"
            ? new DirectoryListing([new("folder", true)])
            : new DirectoryListing([new("nested", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = app };
        using var posted = new BlockingCollection<Action>();
        await session.StartAsync(posted.Add, window.NavigationChanged);
        while (posted.TryTake(out var action)) action();
        await session.ExecuteAsync(NavigationCommand.Expand);
        while (posted.TryTake(out var action)) action();
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        await session.ExecuteAsync(NavigationCommand.Collapse);
        session.Left.HiddenMarkCount.Should().Be(1);
        var queued = new Queue<Action>();
        using var dispatcher = new ClipboardDispatcher(posted.Add, action =>
        {
            queued.Enqueue(action);
            return Task.CompletedTask;
        });
        using var footer = new FooterStatusController(app, session, window, TestSettings.Default);
        using var coordinator = new OperationCoordinator(app, session, window, TestSettings.Default, new BatchStubOps(),
            null, posted.Add, footer, clipboard: new MemoryClipboard(), dispatcher: dispatcher);

        app.Invoke(() =>
        {
            coordinator.HandleCommand(FileCommand.CutFiles);
            queued.Should().ContainSingle();
            coordinator.HandleQuitRequest();
        });

        app.Run(window);
        window.IsRunning.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clipboard_CaseVariantFolderAndChildStaySeparateOrBlockWhenUnreadable(bool unreadable)
    {
        using var session = new NavigationSession(@"C:\dest", (_, _) => new DirectoryListing([]));
        await session.StartAsync(action => action(), () => { });
        const string folder = @"C:\src\Folder";
        const string child = @"C:\src\folder\sample.txt";
        var ops = new BatchStubOps
        {
            ProbeOverride = path => path == child ? PathProbeKind.File : PathProbeKind.Directory,
            IdentityForSource = path => unreadable
                ? null
                : path == folder
                    ? new FileIdentityToken(1, 10)
                    : new FileIdentityToken(1, 20)
        };
        var clipboard = new MemoryClipboard();
        clipboard.Publish([folder, child], FileOperationKind.Copy);
        var transfers = new ClipboardTransfers(clipboard, ops);

        var (status, preview) = await transfers.PrepareAsync(PasteDestination.Capture(session)!, default);

        status.Should().Be(FileClipboardStatus.Success);
        if (unreadable)
        {
            preview!.Validation.IsValid.Should().BeFalse();
            preview.Validation.Issues.Should().Contain(issue => issue.ErrorCode == FileOperationErrorCode.AccessDenied);
        }
        else
        {
            preview!.Validation.IsValid.Should().BeTrue();
            preview.Validation.Targets.Select(target => target.SourcePath).Should().BeEquivalentTo(folder, child);
        }
    }

    private sealed class MemoryClipboard : IFileClipboard
    {
        public uint Version => Current?.Version ?? 1;
        public FileClipboardSnapshot? Current { get; private set; }
        public int ReadCount { get; private set; }
        public Func<uint, FileClipboardResult>? OnRead { get; init; }
        public FileClipboardResult Read(uint? expectedVersion = null)
        {
            if (expectedVersion is > 0 && Version != expectedVersion.Value)
                return new(FileClipboardStatus.Changed, ObservedVersion: Version);
            ReadCount++;
            return OnRead?.Invoke(Version) ?? new(FileClipboardStatus.Success, Current);
        }
        public FileClipboardResult Publish(IReadOnlyList<string> paths, FileOperationKind kind, uint expectedVersion = 1)
        {
            if (expectedVersion != Version)
                return new(FileClipboardStatus.Changed);
            Current = new(paths, kind, Version + 1);
            return new(FileClipboardStatus.Success, Current);
        }
        public Func<FileClipboardResult>? OnUpdate { get; init; }
        public bool ClearOnUpdate { get; init; }
        public FileClipboardResult UpdateCut(FileClipboardSnapshot expected, IReadOnlyList<string> remaining)
        {
            if (!ClearOnUpdate)
                return OnUpdate?.Invoke() ?? throw new NotSupportedException();
            Current = null;
            return new(FileClipboardStatus.Cleared, ObservedVersion: Version);
        }
        public FileClipboardResult RestoreCut(uint emptyVersion, IReadOnlyList<string> remaining) =>
            Publish(remaining, FileOperationKind.Move, emptyVersion);
    }

    private sealed class BatchStubOps : IFileOperations
    {
        public Func<string, PathProbeKind>? ProbeOverride { get; init; }
        public TransferPrecheckResult? Precheck { get; init; }
        public Func<string, TransferPrecheckResult>? PrecheckForSource { get; init; }
        public Action<string, string, CancellationToken>? OnCopy { get; init; }
        public List<(string Src, string Dst)> CopyCalls { get; } = [];
        public List<DeletionTarget> DeleteCalls { get; } = [];

        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Copy(s, d, report, token);

        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Move(s, d, report, token);

        public Action? OnGetIdentity { get; init; }
        public Func<string, FileIdentityToken?>? IdentityForSource { get; init; }
        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory)
        {
            OnGetIdentity?.Invoke();
            return IdentityForSource is null ? new FileIdentityToken(1, 1) : IdentityForSource(path);
        }
        public PathProbeKind ProbePath(string path) => ProbeOverride?.Invoke(path) ?? PathProbeKind.Missing;

        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string sourcePath, bool expectedIsDirectory, string destinationPath, CancellationToken token) =>
            PrecheckForSource?.Invoke(sourcePath) ?? Precheck ?? TransferPrecheckResult.Valid(new FileIdentityToken(1, 1));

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

        public string? FailMove { get; init; }
        public FileOperationResult Move(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token) =>
            sourcePath == FailMove ? FileOperationResult.Failure(FileOperationKind.Move, FileOperationErrorCode.AccessDenied) :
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
