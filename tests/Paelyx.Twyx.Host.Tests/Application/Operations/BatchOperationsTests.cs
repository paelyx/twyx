using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Application.Operations;

public class BatchOperationsTests
{
    [Theory]
    [InlineData(FileOperationErrorCode.AccessDenied, false)]
    [InlineData(FileOperationErrorCode.NotFound, true)]
    public async Task SingleFailure_InvalidatesMarksOnlyOnConfirmedSourceLoss(FileOperationErrorCode error, bool invalidated)
    {
        using var session = new NavigationSession(@"X:\root", (_, _) => new DirectoryListing([new("folder", true)]));
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(SwitchPane);
        var request = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Single!;
        var failure = FileOperationResult.Failure(FileOperationKind.Copy, error, sourcePath: Path.Combine(request.SourcePath, "child"),
            sourceInvalidated: invalidated);

        if (FileOperationWorkflow.BuildRefreshPlan(failure, request.Anchor) is { } plan)
            await session.RefreshAfterOperationAsync(plan);

        session.Right.MarkCount.Should().Be(invalidated ? 0 : 1);
    }

    [Fact]
    public async Task Validator_DetectsDuplicateDestinationsExistingTargetAndDestinationInsideAnySourceDir()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\work"] = new([new("a", true), new("b", true)]),
            [@"C:\work\a"] = new([new("readme.txt", false)]),
            [@"C:\work\b"] = new([new("readme.txt", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"C:\work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Expand a and b, mark both readme.txt files (same basename -> duplicate destination!)
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // a\readme.txt
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // b
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // b\readme.txt
        await session.ExecuteAsync(ToggleMark);

        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();
        var ops = new FakeBatchFileOperations
        {
            ProbeOverride = p => p.Equals(@"D:\out", StringComparison.OrdinalIgnoreCase)
                ? PathProbeKind.Directory
                : PathProbeKind.Missing,
            ValidateOverride = (_, src, isDir, dst) => TransferPrecheckResult.Valid(new FileIdentityToken(1, 1))
        };

        var dupResult = BatchTransferValidator.Validate(snapshot, @"D:\out", ops);
        dupResult.IsValid.Should().BeFalse();
        dupResult.Issues.Should().ContainSingle(i =>
            i.Kind == BatchConflictKind.DuplicateDestination &&
            i.DestinationPath == @"D:\out\readme.txt" &&
            i.ConflictingSourcePath == @"C:\work\a\readme.txt" &&
            i.SourcePath == @"C:\work\b\readme.txt");

        // Destination inside marked directory is also rejected
        await session.ExecuteAsync(ClearMarks);
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down); // a
        await session.ExecuteAsync(ToggleMark);
        var dirSnap = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Move).Batch!.Prepare();
        ops.ProbeOverride = p => p.StartsWith(@"C:\work\a", StringComparison.OrdinalIgnoreCase)
            ? PathProbeKind.Directory
            : PathProbeKind.Missing;
        var insideResult = BatchTransferValidator.Validate(dirSnap, @"C:\work\a\sub", ops);
        insideResult.IsValid.Should().BeFalse();
        insideResult.Issues.Should().ContainSingle().Which.ErrorCode.Should().Be(FileOperationErrorCode.DestinationInsideSource);
    }

    [Theory]
    [InlineData(FileOperationErrorCode.NameAlreadyExists, null)]
    [InlineData(FileOperationErrorCode.DestinationInspectionFailed, 5)]
    [InlineData(FileOperationErrorCode.DestinationInspectionFailed, 1117)]
    public async Task Executor_LastTargetConflictDuringPreWriteRevalidationLeavesFirstUnwritten(
        FileOperationErrorCode error, int? win32Error)
    {
        var snapshot = await CreateTwoFileSnapshotAsync(FileOperationKind.Copy);
        var plan = new BatchTransferPlan(
            snapshot,
            [
                new BatchTransferTarget(snapshot.EffectiveTargets[0], @"D:\out\a.txt", new FileIdentityToken(1, 10)),
                new BatchTransferTarget(snapshot.EffectiveTargets[1], @"D:\out\b.txt", new FileIdentityToken(1, 20))
            ]);

        var ops = new FakeBatchFileOperations
        {
            ProbeOverride = _ => PathProbeKind.Directory,
            ValidateOverride = (_, src, isDir, dst) => dst.EndsWith("b.txt", StringComparison.OrdinalIgnoreCase)
                ? TransferPrecheckResult.Invalid(error, win32Error)
                : TransferPrecheckResult.Valid(new FileIdentityToken(1, 10))
        };

        var preview = BatchTransferValidator.Validate(snapshot, @"D:\out", ops);
        preview.Issues.Should().ContainSingle().Which.ErrorCode.Should().Be(error);
        preview.InvalidatedMarkIds.Should().BeEmpty();

        var result = BatchOperationExecutor.ExecuteTransfer(plan, ops, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        ops.CopyCalls.Should().BeEmpty();
        result.BatchResult.Should().NotBeNull();
        result.BatchResult!.SucceededCount.Should().Be(0);
        result.BatchResult.FailedCount.Should().Be(1);
        result.BatchResult.NotStartedCount.Should().Be(1);
        result.BatchResult.Items[0].Status.Should().Be(BatchItemStatus.NotStarted);
        result.BatchResult.Items[1].Status.Should().Be(BatchItemStatus.Failed);
        var failure = result.BatchResult.Items[1].Result!;
        failure.ErrorCode.Should().Be(error);
        failure.Win32Error.Should().Be(win32Error);
        failure.SourceInvalidated.Should().BeFalse();
    }

    [Fact]
    public async Task Executor_StopsOnFirstFailureAndExceptionWithoutLosingPreviousResults()
    {
        var snapshot = await CreateThreeFileSnapshotAsync(FileOperationKind.Copy);
        var plan = new BatchTransferPlan(
            snapshot,
            snapshot.EffectiveTargets.Select((t, i) =>
                new BatchTransferTarget(t, Path.Combine(@"D:\out", t.CoveredMarks[0].Mark.Name), new FileIdentityToken(1, (ulong)(i + 1)))).ToArray());

        var progressEvents = new List<FileOperationProgress>();
        var ops = new FakeBatchFileOperations
        {
            ValidateOverride = (_, src, isDir, dst) =>
            {
                var idx = src.EndsWith("a.txt") ? 1UL : src.EndsWith("b.txt") ? 2UL : 3UL;
                return TransferPrecheckResult.Valid(new FileIdentityToken(1, idx));
            },
            CopyOverride = (src, dst, report, _) =>
            {
                if (src.EndsWith("b.txt"))
                    throw new IOException("Disk full", unchecked((int)0x80070070));
                report(new FileOperationProgress(FileOperationKind.Copy, FileOperationPhase.Copying, Path.GetFileName(src), 10, 10, 1, 1));
                return FileOperationResult.Success(FileOperationKind.Copy, src, dst, new OperationRefreshPlan([@"D:\out"]));
            }
        };

        var result = BatchOperationExecutor.ExecuteTransfer(plan, ops, progressEvents.Add, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        var batch = result.BatchResult!;
        batch.SucceededCount.Should().Be(1);
        batch.FailedCount.Should().Be(1);
        batch.NotStartedCount.Should().Be(1);
        batch.Items[0].Status.Should().Be(BatchItemStatus.Succeeded);
        batch.Items[1].Status.Should().Be(BatchItemStatus.Failed);
        batch.Items[1].Result!.Win32Error.Should().Be(0x70);
        batch.Items[2].Status.Should().Be(BatchItemStatus.NotStarted);
        progressEvents.Should().Contain(p => p.BatchCurrentTarget == 1 && p.BatchTotalTargets == 3);
    }

    [Fact]
    public async Task Executor_RecycleErrorNeverFallsBackToDeletePermanently()
    {
        var snapshot = await CreateTwoFileSnapshotAsync(FileOperationKind.Recycle);
        var targets = snapshot.EffectiveTargets.Select((t, i) =>
            new BatchPreparedDeletionTarget(t, new DeletionTarget(t.SourcePath, t.IsDirectory, 1, (ulong)(100 + i)))).ToArray();
        var plan = new BatchDeletionPlan(snapshot, targets);

        var ops = new FakeBatchFileOperations
        {
            PrepareDeletionOverride = (path, isDir, kind) =>
            {
                var id = path.EndsWith("a.txt") ? 100UL : 101UL;
                return new FileOperationResult(kind, true, SourcePath: path, PreparedDeletion: new DeletionTarget(path, isDir, 1, id));
            }
        };
        var recycleBin = new FakeRecycleBin(target =>
            target.Path.EndsWith("a.txt")
                ? FileOperationResult.Success(FileOperationKind.Recycle, target.Path, refreshPlan: new OperationRefreshPlan([@"C:\work"]))
                : FileOperationResult.Failure(FileOperationKind.Recycle, FileOperationErrorCode.RecycleBinUnavailable, sourcePath: target.Path));

        var result = BatchOperationExecutor.ExecuteDeletion(plan, ops, recycleBin, _ => { }, CancellationToken.None);

        ops.DeleteCalls.Should().BeEmpty();
        recycleBin.Calls.Should().HaveCount(2);
        result.BatchResult!.SucceededCount.Should().Be(1);
        result.BatchResult.FailedCount.Should().Be(1);
        result.BatchResult.Items[1].Result!.ErrorCode.Should().Be(FileOperationErrorCode.RecycleBinUnavailable);
    }

    [Fact]
    public async Task Reconciler_ControlExampleClearsSucceededParentAndCoveredDescendantWhileKeepingFailedAndReMarked()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\work"] = new([new("src", true), new("src-old", true), new("notes.txt", false)]),
            [@"C:\work\src"] = new([new("a.cs", false)])
        };
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"C:\work", (p, _) => fs[p]);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Mark src, expand src, mark a.cs, collapse src, mark src-old
        await session.ExecuteAsync(ToggleMark); // src
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // a.cs
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Up); // src
        await session.ExecuteAsync(Collapse);
        await session.ExecuteAsync(Down); // src-old
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // notes.txt (cursor)

        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();

        // Simulate src succeeding and src-old failing
        var outcomes = new[]
        {
            new BatchItemOutcome(snapshot.EffectiveTargets[0], @"D:\out\src", BatchItemStatus.Succeeded,
                FileOperationResult.Success(FileOperationKind.Copy, @"C:\work\src", @"D:\out\src")),
            new BatchItemOutcome(snapshot.EffectiveTargets[1], @"D:\out\src-old", BatchItemStatus.Failed,
                FileOperationResult.Failure(FileOperationKind.Copy, FileOperationErrorCode.AccessDenied, sourcePath: @"C:\work\src-old"))
        };
        var batchResult = new BatchExecutionResult(FileOperationKind.Copy, snapshot, outcomes, Cancelled: false);

        session.ApplyBatchMarkReconciliation(batchResult);

        // src AND covered hidden src\a.cs cleared; src-old stays marked!
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(@"C:\work\src-old");
        session.Left.HiddenMarkCount.Should().Be(0);

        // Test MarkId protection: if user unmarks and re-marks src-old during a running batch, old snapshot clearing does not erase new mark!
        var secondSnap = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();
        await session.ExecuteAsync(Up); // src-old
        await session.ExecuteAsync(ToggleMark); // unmark
        await session.ExecuteAsync(ToggleMark); // re-mark -> NEW MarkId!

        var secondBatch = new BatchExecutionResult(
            FileOperationKind.Copy,
            secondSnap,
            [new BatchItemOutcome(secondSnap.EffectiveTargets[0], @"D:\out\src-old", BatchItemStatus.Succeeded,
                FileOperationResult.Success(FileOperationKind.Copy, @"C:\work\src-old", @"D:\out\src-old"))],
            Cancelled: false);
        session.ApplyBatchMarkReconciliation(secondBatch);

        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(@"C:\work\src-old");
    }

    [Fact]
    public async Task Refresh_MultiRenameUpdatesMultipleBranchesAndAvoidsDuplicateReadsPerDirectory()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\root"] = new([new("dst", true), new("src", true)]),
            [@"D:\root\src"] = new([new("f1.txt", false), new("f2.txt", false), new("stay.txt", false)]),
            [@"D:\root\dst"] = new([])
        };
        var readCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"D:\root", (p, _) =>
        {
            readCounts[p] = readCounts.GetValueOrDefault(p) + 1;
            return fs[p];
        });
        session.Resize(20);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);

        // Expand dst and src in Left pane, keep cursor on stay.txt
        await session.ExecuteAsync(Expand); // dst
        Drain(posted);
        await session.ExecuteAsync(Down); // src
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down); // f1
        await session.ExecuteAsync(Down); // f2
        await session.ExecuteAsync(Down); // stay.txt
        readCounts.Clear();

        // Simulate batch move of f1.txt and f2.txt from src -> dst with a single merged OperationRefreshPlan
        fs[@"D:\root\src"] = new([new("stay.txt", false)]);
        fs[@"D:\root\dst"] = new([new("f1.txt", false), new("f2.txt", false)]);
        var plan = new OperationRefreshPlan(
            [@"D:\root\src", @"D:\root\dst"],
            OriginAnchor: session.Left.CaptureAnchor(),
            SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
            RenamedPaths:
            [
                new PathRename(@"D:\root\src\f1.txt", @"D:\root\dst\f1.txt"),
                new PathRename(@"D:\root\src\f2.txt", @"D:\root\dst\f2.txt")
            ]);

        await session.RefreshAfterOperationAsync(plan);
        Drain(posted);

        // Each affected directory read AT MOST ONCE (not once per moved target)!
        readCounts[@"D:\root\src"].Should().Be(1);
        readCounts[@"D:\root\dst"].Should().Be(1);
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(@"D:\root\src\stay.txt");
    }

    [Fact]
    public void Runner_CancelBeforePreparedBatchDeletionReachesUiTurnsResultIntoCancelled()
    {
        var queued = new Queue<Action>();
        var workerDone = new ManualResetEventSlim(false);
        FileOperationResult? delivered = null;

        using var runner = new FileOperationRunner(
            post: action =>
            {
                queued.Enqueue(action);
                workerDone.Set();
            },
            onProgress: _ => { },
            onCompleted: (_, r) => delivered = r,
            initialDelay: TimeSpan.FromSeconds(5));

        var nav = new DirectoryNavigation(@"C:\work");
        nav.InitialRead.Complete(new DirectoryListing([new("a.txt", false)]));
        nav.Execute(ToggleMark, 10);
        var snapshot = new BatchSelection(FileOperationKind.DeletePermanently, nav.Left.CaptureAnchor(), null).Prepare();
        var batchPlan = new BatchDeletionPlan(snapshot, [new BatchPreparedDeletionTarget(snapshot.EffectiveTargets[0], new DeletionTarget(@"C:\work\a.txt", false, 1, 1))]);

        runner.TryStart(
            FileOperationKind.DeletePermanently,
            (_, _) => new FileOperationResult(FileOperationKind.DeletePermanently, Succeeded: true, PreparedBatchDeletion: batchPlan),
            out _).Should().BeTrue();

        workerDone.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        runner.RequestCancel().Should().BeTrue();
        while (queued.Count > 0) queued.Dequeue()();

        delivered.Should().NotBeNull();
        delivered!.Cancelled.Should().BeTrue();
        delivered.PreparedBatchDeletion.Should().BeNull();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ReplacedRoot_ClearsOnlyOriginalMarksIncludingCoveredDescendants(bool directory, bool remark)
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("a", directory), new("b", false)])
            : new DirectoryListing([new("child", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        if (directory)
        {
            await session.ExecuteAsync(Expand);
            Drain(posted);
        }
        await session.ExecuteAsync(MarkAll);
        if (directory)
            await session.ExecuteAsync(Collapse);
        var ops = new FakeBatchFileOperations();
        var snapshot = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        var plan = BatchDeletionPreparer.Prepare(snapshot, ops, _ => { }, default).PreparedBatchDeletion!;
        ops.PrepareDeletionOverride = (path, isDir, kind) =>
            new(kind, true, PreparedDeletion: new DeletionTarget(path, isDir, 1, 2));
        if (remark)
        {
            await session.ExecuteAsync(ToggleMark);
            await session.ExecuteAsync(ToggleMark);
        }

        var result = BatchOperationExecutor.ExecuteDeletion(plan, ops, null, _ => { }, default);
        session.ApplyBatchMarkReconciliation(result.BatchResult!);
        await session.RefreshAfterOperationAsync(result.RefreshPlan!);
        Drain(posted);

        ops.DeleteCalls.Should().BeEmpty();
        var retry = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        retry.AllMarks.Select(mark => mark.NormalizedPath).Should().Equal(remark
            ? new[] { @"X:\root\a", @"X:\root\b" }
            : new[] { @"X:\root\b" });
        retry.AllMarks.Should().NotContain(mark => mark.MarkId == snapshot.EffectiveTargets[0].CoveredMarks[0].Mark.Id);
    }

    [Theory]
    [InlineData(false, FileOperationErrorCode.NotFound, 0)]
    [InlineData(true, FileOperationErrorCode.NotFound, 0)]
    [InlineData(false, FileOperationErrorCode.AccessDenied, 1)]
    [InlineData(true, FileOperationErrorCode.IoError, 1)]
    public async Task HiddenSource_ReconcilesOnlyConfirmedAbsenceDuringPreparationAndRevalidation(
        bool prepared, FileOperationErrorCode error, int expectedHidden)
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("folder", true), new("other", false)])
            : new DirectoryListing([new("file", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(Expand);
        Drain(posted);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Collapse);
        var ops = new FakeBatchFileOperations();
        var snapshot = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.Recycle, true).Batch!.Prepare();
        var plan = prepared ? BatchDeletionPreparer.Prepare(snapshot, ops, _ => { }, default).PreparedBatchDeletion : null;
        ops.PrepareDeletionOverride = (path, _, kind) => FileOperationResult.Failure(kind, error, sourcePath: path);

        var result = plan is null
            ? BatchDeletionPreparer.Prepare(snapshot, ops, _ => { }, default)
            : BatchOperationExecutor.ExecuteDeletion(plan, ops, null, _ => { }, default);
        session.ApplyBatchMarkReconciliation(result.BatchResult!);

        session.Active.HiddenMarkCount.Should().Be(expectedHidden);
        session.Active.GetMarksSnapshot().Should().Contain(mark => mark.Name == "other");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Revalidation_RejectsMissingIdentityOrReplacementBeforeWriting(bool replacement)
    {
        var snapshot = await CreateTwoFileSnapshotAsync(FileOperationKind.Copy);
        var ops = new FakeBatchFileOperations { ProbeOverride = _ => PathProbeKind.Directory };
        var validation = BatchTransferValidator.Validate(snapshot, @"D:\out", ops);
        ops.ValidateOverride = (_, _, _, _) => TransferPrecheckResult.Valid(replacement ? new FileIdentityToken(2, 1) : null);

        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), ops, _ => { }, default);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        result.BatchResult!.Items[0].Result!.SourceInvalidated.Should().Be(replacement);
        ops.CopyCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task NestedVerificationFailure_PreservesUnchangedRootForRetry()
    {
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"X:\root", (_, _) => new DirectoryListing([new("folder", true)]));
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(MarkAll);
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();
        var ops = new FakeBatchFileOperations
        {
            ProbeOverride = _ => PathProbeKind.Directory,
            CopyOverride = (_, _, _, _) => FileOperationResult.Failure(FileOperationKind.Copy,
                FileOperationErrorCode.VerificationMismatch, sourcePath: @"X:\root\folder\file")
        };
        var validation = BatchTransferValidator.Validate(snapshot, @"D:\out", ops);
        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), ops, _ => { }, default);
        session.ApplyBatchMarkReconciliation(result.BatchResult!);

        session.Active.GetMarksSnapshot().Should().ContainSingle().Which.Should().Be(snapshot.EffectiveTargets[0].CoveredMarks[0].Mark);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void BatchMove_TracksSurvivingSelectionInEitherRefreshOrder(bool destinationFirst, bool userMoved)
    {
        var nav = new DirectoryNavigation(@"X:\root");
        nav.InitialRead.Complete(new([new("dst", true), new("src", true)]));
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([]));
        nav.Execute(Down, 10);
        nav.Execute(Expand, 10).ReadRequest!.Complete(new([new("a", false), new("b", false), new("c", false), new("d", false)]));
        nav.Execute(Down, 10);
        nav.Execute(ToggleMarkAndAdvance, 10);
        var snapshot = new BatchSelection(FileOperationKind.Move, nav.Left.CaptureAnchor(), @"X:\root\dst").Prepare();
        var ops = new FakeBatchFileOperations { ProbeOverride = _ => PathProbeKind.Directory };
        var validation = BatchTransferValidator.Validate(snapshot, @"X:\root\dst", ops);
        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), ops, _ => { }, default);
        var scope = new RefreshScope(result.RefreshPlan!);
        nav.Left.ApplyPathRewrites(scope.Rewrites!);
        var reads = nav.Left.PrepareSilentRefresh(scope, _ => { });
        if (userMoved)
            nav.Execute(Down, 10);
        var destination = reads.Single(read => read.Path == @"X:\root\dst");
        var source = reads.Single(read => read.Path == @"X:\root\src");

        if (destinationFirst)
            destination.Complete(new([new("a", false)]));
        source.Complete(new([new("b", false), new("c", false), new("d", false)]));
        if (!destinationFirst)
            destination.Complete(new([new("a", false)]));

        nav.Left.SelectedEntry!.Value.Entry.Name.Should().Be(userMoved ? "c" : "b");
    }

    [Theory]
    [InlineData(FileOperationKind.Move)]
    [InlineData(FileOperationKind.Recycle)]
    public async Task Completion_KeepsFreshMarksOnRecreatedNameInBothPanes(FileOperationKind kind)
    {
        const string root = @"X:\work";
        const string original = @"X:\work\a";
        const string destination = @"X:\work\d\a";
        var listing = new DirectoryListing([new("d", true), new("a", false), new("b", false)]);
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var session = new NavigationSession(root, (_, _) => listing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        void DrainQueue()
        {
            while (posted.TryDequeue(out var action)) action();
        }
        DrainQueue();
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(SwitchPane);
        var snapshot = kind == FileOperationKind.Move
            ? FileOperationWorkflow.PlanTransfer(session, kind).Batch!.Prepare()
            : FileOperationWorkflow.PlanDeletion(session, kind, true).Batch!.Prepare();
        var plan = kind == FileOperationKind.Move
            ? new OperationRefreshPlan([root, @"X:\work\d"], RenamedPath: new PathRename(original, destination))
            : new OperationRefreshPlan([root], DeletedPath: original);
        var batch = new BatchExecutionResult(kind, snapshot,
            [new(snapshot.EffectiveTargets[0], null, BatchItemStatus.Succeeded, FileOperationResult.Success(kind, original, refreshPlan: plan)),
             new(snapshot.EffectiveTargets[1], null, BatchItemStatus.Failed)], false);

        var before = listing;
        foreach (var entries in new[] { new DirectoryListing([new("d", true), new("b", false)]), before })
        {
            listing = entries;
            await session.RefreshPaneAsync(session.Left);
            await session.RefreshPaneAsync(session.Right);
            DrainQueue();
        }

        for (var pane = 0; pane < 2; pane++)
        {
            await session.ExecuteAsync(Home);
            await session.ExecuteAsync(Down);
            await session.ExecuteAsync(Down);
            await session.ExecuteAsync(ToggleMark);
            await session.ExecuteAsync(SwitchPane);
        }
        var freshLeft = session.Left.GetMarksSnapshot().Single(mark => mark.NormalizedPath == original);
        var freshRight = session.Right.GetMarksSnapshot().Single();
        freshLeft.Id.Should().BeGreaterThan(snapshot.EffectiveTargets[0].CoveredMarks[0].Mark.Id);

        session.ApplyBatchMarkReconciliation(batch);
        await session.RefreshAfterOperationAsync(plan with { OriginAnchor = snapshot.Anchor });
        DrainQueue();

        var retry = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        retry.EffectiveTargets.Select(target => target.CoveredMarks[0].Mark).Should().Equal(freshLeft, snapshot.EffectiveTargets[1].CoveredMarks[0].Mark);
        session.Right.GetMarksSnapshot().Should().Equal(freshRight);
        session.Left.HiddenMarkCount.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removal_ClearsOnlyConfirmedHiddenFilesInOtherPane(bool partial)
    {
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var session = new NavigationSession(@"X:\root", (path, _) => path == @"X:\root"
            ? new DirectoryListing([new("d", true)])
            : new DirectoryListing([new("A", false), new("a", false)]));
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        while (posted.TryDequeue(out var start)) start();
        await session.ExecuteAsync(Expand);
        while (posted.TryDequeue(out var load)) load();
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(ToggleMarkAndAdvance);
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Home);
        await session.ExecuteAsync(Down);
        await session.ExecuteAsync(Collapse);
        session.Left.HiddenMarkCount.Should().Be(2);
        await session.ExecuteAsync(SwitchPane);

        const string path = @"X:\root\d\A";
        var plan = new OperationRefreshPlan([@"X:\root\d"], session.CaptureOperationAnchor(),
            DeletedPath: partial ? null : path, DeletedPaths: partial ? [path] : null);
        await session.RefreshAfterOperationAsync(plan);
        while (posted.TryDequeue(out var refresh)) refresh();

        session.Left.HiddenMarkCount.Should().Be(1);
        session.Left.GetMarksSnapshot().Should().ContainSingle().Which.NormalizedPath.Should().Be(@"X:\root\d\a");
    }

    [Fact]
    public async Task CancelDuringValidation_ReportsCancelledAndUnstartedTargetsWithoutWrites()
    {
        var snapshot = await CreateTwoFileSnapshotAsync(FileOperationKind.Copy);
        var ops = new FakeBatchFileOperations { ProbeOverride = _ => PathProbeKind.Directory };
        var validation = BatchTransferValidator.Validate(snapshot, @"D:\out", ops);
        using var cancel = new CancellationTokenSource();
        ops.ValidateOverride = (_, _, _, _) =>
        {
            cancel.Cancel();
            throw new OperationCanceledException(cancel.Token);
        };

        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), ops, _ => { }, cancel.Token);

        ops.CopyCalls.Should().BeEmpty();
        var batch = result.BatchResult!;
        batch.StopReason.Should().Be(BatchStopReason.ValidationCancelled);
        batch.Items.Select(item => item.Status).Should().Equal(BatchItemStatus.Cancelled, BatchItemStatus.NotStarted);
        batch.Items[1].SourcePath.Should().Be(@"C:\work\b.txt");
    }

    private static async Task<BatchOperationSnapshot> CreateTwoFileSnapshotAsync(FileOperationKind kind)
    {
        var listing = new DirectoryListing([new("a.txt", false), new("b.txt", false)]);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"C:\work", (_, _) => listing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(MarkAll);
        return new BatchSelection(kind, session.Left.CaptureAnchor(), @"D:\out").Prepare();
    }

    private static async Task<BatchOperationSnapshot> CreateThreeFileSnapshotAsync(FileOperationKind kind)
    {
        var listing = new DirectoryListing([new("a.txt", false), new("b.txt", false), new("c.txt", false)]);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(@"C:\work", (_, _) => listing);
        session.Resize(10);
        await session.StartAsync(posted.Enqueue, () => { });
        Drain(posted);
        await session.ExecuteAsync(MarkAll);
        return new BatchSelection(kind, session.Left.CaptureAnchor(), @"D:\out").Prepare();
    }

    private static void Drain(Queue<Action> posted)
    {
        while (posted.Count > 0)
            posted.Dequeue()();
    }

    private sealed class FakeBatchFileOperations : IFileOperations
    {
        public Func<string, PathProbeKind>? ProbeOverride { get; set; }
        public Func<FileOperationKind, string, bool, string, TransferPrecheckResult>? ValidateOverride { get; set; }
        public Func<string, string, Action<FileOperationProgress>, CancellationToken, FileOperationResult>? CopyOverride { get; set; }
        public Func<string, bool, FileOperationKind, FileOperationResult>? PrepareDeletionOverride { get; set; }
        public List<(string Src, string Dst)> CopyCalls { get; } = [];
        public List<DeletionTarget> DeleteCalls { get; } = [];

        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Copy(s, d, report, token);

        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> report, bool? isDirectory, FileIdentityToken? identity, CancellationToken token) =>
            Move(s, d, report, token);

        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory) => new FileIdentityToken(1, 1);
        public PathProbeKind ProbePath(string path) => ProbeOverride?.Invoke(path) ?? PathProbeKind.Missing;

        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string sourcePath, bool expectedIsDirectory, string destinationPath, CancellationToken token) =>
            ValidateOverride?.Invoke(kind, sourcePath, expectedIsDirectory, destinationPath)
            ?? TransferPrecheckResult.Valid(new FileIdentityToken(1, 1));

        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => FileOperationResult.Success(FileOperationKind.Rename);
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => FileOperationResult.Success(FileOperationKind.CreateFile);
        public FileOperationResult CreateDirectory(string p, string f, CancellationToken t) => FileOperationResult.Success(FileOperationKind.CreateDirectory);

        public FileOperationResult Copy(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            CopyCalls.Add((sourcePath, destinationPath));
            return CopyOverride?.Invoke(sourcePath, destinationPath, reportProgress, token)
                ?? FileOperationResult.Success(FileOperationKind.Copy, sourcePath, destinationPath);
        }

        public FileOperationResult Move(string sourcePath, string destinationPath, Action<FileOperationProgress> reportProgress, CancellationToken token) =>
            FileOperationResult.Success(FileOperationKind.Move, sourcePath, destinationPath,
                new OperationRefreshPlan([Path.GetDirectoryName(sourcePath)!, Path.GetDirectoryName(destinationPath)!],
                    RenamedPath: new PathRename(sourcePath, destinationPath)));

        public FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token) =>
            PrepareDeletionOverride?.Invoke(path, isDirectory, kind)
            ?? new FileOperationResult(kind, true, SourcePath: path, PreparedDeletion: new DeletionTarget(path, isDirectory, 1, 1));

        public FileOperationResult DeletePermanently(DeletionTarget target, Action<FileOperationProgress> reportProgress, CancellationToken token)
        {
            DeleteCalls.Add(target);
            return FileOperationResult.Success(FileOperationKind.DeletePermanently, target.Path);
        }
    }

    private sealed class FakeRecycleBin(Func<DeletionTarget, FileOperationResult> handler) : IRecycleBin
    {
        public List<DeletionTarget> Calls { get; } = [];

        public FileOperationResult Recycle(DeletionTarget target, CancellationToken token)
        {
            Calls.Add(target);
            return handler(target);
        }
    }
}
