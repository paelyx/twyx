using FluentAssertions;
using Microsoft.Win32.SafeHandles;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Operations.Clipboard;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Navigation;
using Paelyx.Twyx.FileSystem.Operations.Move;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class BatchOperationsIntegrationTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Theory]
    [InlineData(FileOperationKind.Copy)]
    [InlineData(FileOperationKind.Move)]
    public void BatchTransfer_CollisionOnLastTargetLeavesFirstTargetUnwrittenOnDisk(FileOperationKind kind)
    {
        var srcDir = Path.Combine(_temp.RootPath, "src");
        var dstDir = Path.Combine(_temp.RootPath, "dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        var file1 = Path.Combine(srcDir, "a.txt");
        var file2 = Path.Combine(srcDir, "b.txt");
        File.WriteAllText(file1, "one");
        File.WriteAllText(file2, "two");

        var snapshot = CreateSnapshot(kind, srcDir, dstDir, (file1, false), (file2, false));
        var validation = BatchTransferValidator.Validate(snapshot, dstDir, _ops);
        validation.IsValid.Should().BeTrue();

        // Destination for the LAST target appears AFTER preview, BEFORE execution!
        var conflictPath = Path.Combine(dstDir, "b.txt");
        File.WriteAllText(conflictPath, "existing");

        var plan = new BatchTransferPlan(snapshot, validation.Targets);
        var result = BatchOperationExecutor.ExecuteTransfer(plan, _ops, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.BatchResult!.SucceededCount.Should().Be(0);
        result.BatchResult.FailedCount.Should().Be(1);
        result.BatchResult.NotStartedCount.Should().Be(1);
        File.Exists(Path.Combine(dstDir, "a.txt")).Should().BeFalse();
        File.ReadAllText(file1).Should().Be("one");
        File.ReadAllText(file2).Should().Be("two");
        File.ReadAllText(conflictPath).Should().Be("existing");
    }

    [Fact]
    public void BatchCopy_DestinationCreatedMidBatchStopsWithoutOverwritingAndLeavesRemainingNotStarted()
    {
        var srcDir = Path.Combine(_temp.RootPath, "src");
        var dstDir = Path.Combine(_temp.RootPath, "dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        var f1 = Path.Combine(srcDir, "1.txt");
        var f2 = Path.Combine(srcDir, "2.txt");
        var f3 = Path.Combine(srcDir, "3.txt");
        File.WriteAllText(f1, "one");
        File.WriteAllText(f2, "two");
        File.WriteAllText(f3, "three");

        var snapshot = CreateSnapshot(FileOperationKind.Copy, srcDir, dstDir, (f1, false), (f2, false), (f3, false));
        var validation = BatchTransferValidator.Validate(snapshot, dstDir, _ops);
        validation.IsValid.Should().BeTrue();
        var plan = new BatchTransferPlan(snapshot, validation.Targets);

        // Inject conflict on 2.txt AFTER 1.txt finishes copying!
        var interceptor = new InterceptingFileOperations(_ops, onAfterCopy: (src, _) =>
        {
            if (src.EndsWith("1.txt", StringComparison.OrdinalIgnoreCase))
                File.WriteAllText(Path.Combine(dstDir, "2.txt"), "concurrent");
        });

        var result = BatchOperationExecutor.ExecuteTransfer(plan, interceptor, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.BatchResult!.SucceededCount.Should().Be(1);
        result.BatchResult.FailedCount.Should().Be(1);
        result.BatchResult.NotStartedCount.Should().Be(1);
        File.ReadAllText(Path.Combine(dstDir, "1.txt")).Should().Be("one");
        File.ReadAllText(Path.Combine(dstDir, "2.txt")).Should().Be("concurrent");
        File.Exists(Path.Combine(dstDir, "3.txt")).Should().BeFalse();
    }

    [Fact]
    public void BatchTransfer_DetectsReplacedSourceIdentityBetweenPreviewAndExecution()
    {
        var srcDir = Path.Combine(_temp.RootPath, "src");
        var dstDir = Path.Combine(_temp.RootPath, "dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        var file = Path.Combine(srcDir, "swap.txt");
        File.WriteAllText(file, "original");

        var snapshot = CreateSnapshot(FileOperationKind.Copy, srcDir, dstDir, (file, false));
        var validation = BatchTransferValidator.Validate(snapshot, dstDir, _ops);
        validation.IsValid.Should().BeTrue();
        validation.Targets[0].SourceIdentity.Should().NotBeNull();

        // Replace source file with a brand new file (different FileIndex on NTFS)
        var replacement = Path.Combine(srcDir, "temp.txt");
        File.WriteAllText(replacement, "impostor");
        File.Delete(file);
        File.Move(replacement, file);

        var plan = new BatchTransferPlan(snapshot, validation.Targets);
        var result = BatchOperationExecutor.ExecuteTransfer(plan, _ops, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.BatchResult!.Items[0].Status.Should().Be(BatchItemStatus.Failed);
        result.BatchResult.Items[0].Result!.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        result.BatchResult.Items[0].Result!.SourceInvalidated.Should().BeTrue();
        File.Exists(Path.Combine(dstDir, "swap.txt")).Should().BeFalse();
    }

    [Fact]
    public void BatchValidation_RejectsJunctionAndDirectoryWithAlternateDataStream()
    {
        var srcDir = Path.Combine(_temp.RootPath, "src");
        var targetDir = Path.Combine(_temp.RootPath, "real-target");
        var dstDir = Path.Combine(_temp.RootPath, "dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(targetDir);
        Directory.CreateDirectory(dstDir);

        var junction = Path.Combine(srcDir, "link");
        _temp.CreateJunction(junction, targetDir);

        var juncSnapshot = CreateSnapshot(FileOperationKind.Copy, srcDir, dstDir, (junction, true));
        var juncValidation = BatchTransferValidator.Validate(juncSnapshot, dstDir, _ops);
        juncValidation.IsValid.Should().BeFalse();
        juncValidation.Issues.Should().Contain(i => i.ErrorCode == FileOperationErrorCode.UnsupportedReparsePoint);

        var delPrep = BatchDeletionPreparer.Prepare(
            CreateSnapshot(FileOperationKind.DeletePermanently, srcDir, null, (junction, true)),
            _ops,
            _ => { },
            CancellationToken.None);
        delPrep.Succeeded.Should().BeFalse();
        delPrep.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        // Directory with ADS is rejected by CopyEngine during execution
        var adsDir = Path.Combine(srcDir, "ads-folder");
        Directory.CreateDirectory(adsDir);
        File.WriteAllText(adsDir + ":secret", "hidden stream");
        var adsSnap = CreateSnapshot(FileOperationKind.Copy, srcDir, dstDir, (adsDir, true));
        var adsVal = BatchTransferValidator.Validate(adsSnap, dstDir, _ops);
        adsVal.IsValid.Should().BeTrue();
        var adsResult = BatchOperationExecutor.ExecuteTransfer(
            new BatchTransferPlan(adsSnap, adsVal.Targets),
            _ops,
            _ => { },
            CancellationToken.None);
        adsResult.Succeeded.Should().BeFalse();
        adsResult.BatchResult!.Items[0].Result!.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedDirectoryStreams);
    }

    [Fact]
    public void BatchPermanentDelete_PartialFailureStopsCleanlyAndLeavesRemainingTargetUntouched()
    {
        var srcDir = Path.Combine(_temp.RootPath, "src");
        Directory.CreateDirectory(srcDir);

        var f1 = Path.Combine(srcDir, "1-ok.txt");
        var dir2 = Path.Combine(srcDir, "2-partial");
        var f3 = Path.Combine(srcDir, "3-untouched.txt");
        Directory.CreateDirectory(dir2);
        File.WriteAllText(f1, "ok");
        var roFile = Path.Combine(dir2, "locked.txt");
        File.WriteAllText(roFile, "locked");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);
        _temp.TrackReadOnlyFile(roFile);
        File.WriteAllText(f3, "stay");

        var snapshot = CreateSnapshot(FileOperationKind.DeletePermanently, srcDir, null, (f1, false), (dir2, true), (f3, false));
        var prep = BatchDeletionPreparer.Prepare(snapshot, _ops, _ => { }, CancellationToken.None);
        prep.Succeeded.Should().BeTrue();

        var result = BatchOperationExecutor.ExecuteDeletion(prep.PreparedBatchDeletion!, _ops, null, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.BatchResult!.SucceededCount.Should().Be(1);
        result.BatchResult.FailedCount.Should().Be(1);
        result.BatchResult.NotStartedCount.Should().Be(1);
        File.Exists(f1).Should().BeFalse();
        File.Exists(roFile).Should().BeTrue();
        File.Exists(f3).Should().BeTrue();
    }

    [Fact]
    public void BatchCrossVolumeMove_PreservesVerifiedSemanticsViaCrossVolumeEngine()
    {
        var srcDir = Path.Combine(_temp.RootPath, "src");
        var dstDir = Path.Combine(_temp.RootPath, "dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        var f1 = Path.Combine(srcDir, "a.txt");
        var f2 = Path.Combine(srcDir, "b.txt");
        File.WriteAllText(f1, "alpha");
        File.WriteAllText(f2, "beta");

        var snapshot = CreateSnapshot(FileOperationKind.Move, srcDir, dstDir, (f1, false), (f2, false));
        var validation = BatchTransferValidator.Validate(snapshot, dstDir, _ops);
        validation.IsValid.Should().BeTrue();

        // Force cross-volume path where f2's source changes before verification -> f1 succeeds, f2 stops without deleting original!
        var xvolOps = new CrossVolumeMoveTestOps(_ops, path =>
        {
            if (path == f2)
                File.WriteAllText(path, "mutated-during-move");
        });
        var result = BatchOperationExecutor.ExecuteTransfer(
            new BatchTransferPlan(snapshot, validation.Targets),
            xvolOps,
            _ => { },
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.BatchResult!.SucceededCount.Should().Be(1);
        result.BatchResult.PartialCount.Should().Be(1);
        File.Exists(f1).Should().BeFalse();
        File.ReadAllText(Path.Combine(dstDir, "a.txt")).Should().Be("alpha");
        // f2 original was NOT deleted because verification detected modification!
        File.Exists(f2).Should().BeTrue();
        File.ReadAllText(f2).Should().Be("mutated-during-move");
        result.BatchResult.Items[1].Result!.SourceInvalidated.Should().BeFalse();
        result.BatchResult.Items[1].Result!.MoveStopReason.Should().Be(MoveStopReason.VerificationFailed);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task CrossVolumeMove_ExcludesMissingOrReplacedRootFromRetry(bool directory, bool replace)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dst")).FullName;
        var item = Path.Combine(src, "a");
        var backup = Path.Combine(_temp.RootPath, "original");
        if (directory)
            Directory.CreateDirectory(item);
        File.WriteAllText(directory ? Path.Combine(item, "file") : item, "original");
        File.WriteAllText(Path.Combine(src, "b"), "untouched");
        using var session = new NavigationSession(src, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Move).Batch!.Prepare();
        var validation = BatchTransferValidator.Validate(snapshot, dst, _ops);
        validation.IsValid.Should().BeTrue();
        var replacement = directory ? Path.Combine(item, "new") : item;
        var ops = new CrossVolumeMoveTestOps(_ops, path =>
        {
            if (directory)
                Directory.Move(path, backup);
            else
                File.Move(path, backup);
            if (!replace)
                return;
            if (directory)
                Directory.CreateDirectory(path);
            File.WriteAllText(replacement, "replacement");
        });

        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), ops, _ => { }, default);

        var batch = result.BatchResult!;
        batch.Items[0].Status.Should().Be(BatchItemStatus.Partial);
        batch.Items[0].Result!.SourceInvalidated.Should().BeTrue();
        batch.Items[1].Status.Should().Be(BatchItemStatus.NotStarted);
        if (replace)
            File.ReadAllText(replacement).Should().Be("replacement");
        File.ReadAllText(directory ? Path.Combine(backup, "file") : backup).Should().Be("original");
        session.ApplyBatchMarkReconciliation(batch);
        await session.RefreshAfterOperationAsync(result.RefreshPlan!);
        var retry = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        retry.EffectiveTargets.Should().ContainSingle().Which.CoveredMarks[0].Mark.Should().Be(snapshot.EffectiveTargets[1].CoveredMarks[0].Mark);
    }

    [Fact]
    public void Copy_ReplacedRootAfterScanInvalidatesOriginalMark()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var dst = Path.Combine(_temp.RootPath, "dst");
        var result = _ops.Copy(src, dst, progress =>
        {
            if (progress.Phase != FileOperationPhase.Scanning || progress.TotalItems != 1)
                return;
            Directory.Move(src, src + "-old");
            Directory.CreateDirectory(src);
        }, default);

        result.SourceInvalidated.Should().BeTrue();
        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        Directory.Exists(dst).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CrossVolumeMove_CancelDuringVerificationChecksOriginalFileIdentity(bool replace)
    {
        var source = Path.Combine(_temp.RootPath, "file");
        var destination = Path.Combine(_temp.RootPath, "copy");
        File.WriteAllText(source, "original");
        using var cancellation = new CancellationTokenSource();

        var result = MoveEngine.ExecuteCrossVolumeMove(source, destination, false, progress =>
        {
            if (progress.Phase != FileOperationPhase.Verifying)
                return;
            if (replace)
            {
                File.Move(source, Path.Combine(_temp.RootPath, "backup"));
                File.WriteAllText(source, "replacement");
            }
            cancellation.Cancel();
        }, cancellation.Token);

        result.Should().BeEquivalentTo(new { Cancelled = true, SourceInvalidated = replace, DeletedCount = 0 });
        File.ReadAllText(destination).Should().Be("original");
        File.ReadAllText(source).Should().Be(replace ? "replacement" : "original");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossVolumeMove_ChangedSourceParentInvalidatesOriginalBeforeRemoval(bool replace)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var source = Path.Combine(src, "file");
        var backup = Path.Combine(_temp.RootPath, "backup");
        var destination = Path.Combine(_temp.RootPath, "copy");
        File.WriteAllText(source, "original");

        var result = MoveEngine.ExecuteCrossVolumeMove(source, destination, false, _ => { }, default, _ =>
        {
            Directory.Move(src, backup);
            if (!replace)
                return;
            Directory.CreateDirectory(src);
            File.WriteAllText(source, "replacement");
        });

        result.Should().BeEquivalentTo(new
        {
            SourceInvalidated = true,
            StoppedPath = src,
            MoveStopReason = MoveStopReason.SourceChanged,
            DeletedCount = 0
        });
        File.ReadAllText(destination).Should().Be("original");
        File.ReadAllText(Path.Combine(backup, "file")).Should().Be("original");
        if (replace)
            File.ReadAllText(source).Should().Be("replacement");
    }

    [Theory]
    [InlineData(FileOperationKind.Copy)]
    [InlineData(FileOperationKind.Move)]
    public void BatchTransfer_DestinationUnderMarkedDirectoryReportsOneConflict(FileOperationKind kind)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(src, "child")).FullName;
        var snapshot = CreateSnapshot(kind, _temp.RootPath, dst, (src, true));

        var preview = BatchTransferValidator.Validate(snapshot, dst, _ops);

        preview.IsValid.Should().BeFalse();
        preview.Issues.Should().ContainSingle().Which.ErrorCode.Should().Be(FileOperationErrorCode.DestinationInsideSource);
    }

    [Theory]
    [InlineData(FileOperationKind.Move, 1, true)]
    [InlineData(FileOperationKind.Move, 1, false)]
    [InlineData(FileOperationKind.Move, 2, true)]
    [InlineData(FileOperationKind.Move, 2, false)]
    [InlineData(FileOperationKind.DeletePermanently, 2, false)]
    public async Task CancelAfterFirstFile_ClearsOnlyInvalidMarksInBothCollapsedBranches(
        FileOperationKind kind, int fileCount, bool replace)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dst")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(src, "folder")).FullName;
        var files = Enumerable.Range(0, fileCount).Select(n => Path.Combine(folder, $"file{n}")).ToArray();
        foreach (var file in files)
            File.WriteAllText(file, "data");
        using var cancel = new CancellationTokenSource();
        void Report(FileOperationProgress progress)
        {
            if (progress.Phase is not (FileOperationPhase.Deleting or FileOperationPhase.RemovingOriginals) ||
                progress.ItemsProcessed != 1)
                return;

            if (replace)
            {
                Directory.Move(folder, Path.Combine(_temp.RootPath, "original"));
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "replacement"), "keep");
            }
            cancel.Cancel();
        }

        using var session = new NavigationSession(src, DirectoryReader.Read);
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        for (var pane = 0; pane < 2; pane++)
        {
            await session.ExecuteAsync(NavigationCommand.Expand);
            await session.ExecuteAsync(NavigationCommand.MarkAll);
            await session.ExecuteAsync(NavigationCommand.Collapse);
            session.Active.HiddenMarkCount.Should().Be(fileCount);
            await session.ExecuteAsync(NavigationCommand.SwitchPane);
        }

        var snapshot = kind == FileOperationKind.Move
            ? FileOperationWorkflow.PlanTransfer(session, kind).Batch!.Prepare()
            : FileOperationWorkflow.PlanDeletion(session, kind, true).Batch!.Prepare();
        var result = kind == FileOperationKind.Move
            ? BatchOperationExecutor.ExecuteTransfer(new(snapshot, BatchTransferValidator.Validate(snapshot, dst, _ops).Targets),
                new CrossVolumeMoveTestOps(_ops, _ => { }), Report, cancel.Token)
            : BatchOperationExecutor.ExecuteDeletion(BatchDeletionPreparer.Prepare(snapshot, _ops, Report, cancel.Token)
                .PreparedBatchDeletion!, _ops, null, Report, cancel.Token);

        result.BatchResult!.PartialCount.Should().Be(1);
        result.DeletedCount.Should().Be(1);
        result.Cancelled.Should().BeTrue();
        result.BatchResult.Items.Single().Result!.SourceInvalidated.Should().Be(replace);
        result.RefreshPlan!.DeletedPaths.Should().ContainSingle().Which.Should().BeOneOf(files);

        session.ApplyBatchMarkReconciliation(result.BatchResult);
        await session.RefreshAfterOperationAsync(result.RefreshPlan);
        if (replace)
            File.ReadAllText(Path.Combine(folder, "replacement")).Should().Be("keep");
        var remaining = replace ? [] : files.Where(File.Exists).Prepend(folder).ToArray();
        foreach (var pane in new[] { session.Left, session.Right })
        {
            pane.HiddenMarkCount.Should().Be(replace ? 0 : fileCount - 1);
            pane.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().Equal(remaining);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SingleDelete_ReplacedFolderClearsOnlyOriginalMarksInOtherPane(bool inside, bool markAgain)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        var child = Path.Combine(folder, "file");
        File.WriteAllText(child, "old");
        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        await session.ExecuteAsync(inside ? NavigationCommand.Open : NavigationCommand.Expand);
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        if (!inside)
            await session.ExecuteAsync(NavigationCommand.Collapse);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        var plan = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Single!;
        var target = FileOperationWorkflow.PrepareDeletion(_ops, plan, default).PreparedDeletion!;
        Directory.Move(folder, Path.Combine(_temp.RootPath, "original"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(child, "keep");
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        if (markAgain)
        {
            await session.ExecuteAsync(NavigationCommand.ToggleMark);
            await session.ExecuteAsync(NavigationCommand.ToggleMark);
        }

        var result = FileOperationWorkflow.ExecuteDeletion(_ops, null, plan.Kind, target, _ => { }, default);
        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        await session.RefreshAfterOperationAsync(FileOperationWorkflow.BuildRefreshPlan(result, plan.Anchor)!);

        session.Right.Path.Should().Be(inside ? folder : _temp.RootPath);
        session.Right.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().Equal(markAgain ? [folder] : []);
        File.ReadAllText(child).Should().Be("keep");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialDelete_DropsReplacedChildButKeepsLockedChildAndValidParent(bool replace)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        foreach (var name in new[] { "a", "b" })
            File.WriteAllText(Path.Combine(folder, name), "old");
        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        for (var pane = 0; pane < 2; pane++)
        {
            await session.ExecuteAsync(NavigationCommand.Expand);
            await session.ExecuteAsync(NavigationCommand.MarkAll);
            if (pane == 1)
                await session.ExecuteAsync(NavigationCommand.ToggleMark);
            await session.ExecuteAsync(NavigationCommand.Collapse);
            await session.ExecuteAsync(NavigationCommand.SwitchPane);
        }

        var snapshot = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        var plan = BatchDeletionPreparer.Prepare(snapshot, _ops, _ => { }, default).PreparedBatchDeletion!;
        FileStream? held = null;
        var result = BatchOperationExecutor.ExecuteDeletion(plan, _ops, null, progress =>
        {
            if (progress is not { Phase: FileOperationPhase.Deleting, ItemsProcessed: 1 })
                return;

            var remaining = Directory.GetFiles(folder).Single();
            if (replace)
            {
                File.Move(remaining, Path.Combine(_temp.RootPath, "original"));
                File.WriteAllText(remaining, "keep");
            }
            else
                held = File.OpenRead(remaining);
        }, default);

        using var lockStream = held;
        var child = Directory.GetFiles(folder).Single();
        var partial = result.BatchResult!.Items.Single().Result!;
        partial.Should().BeEquivalentTo(new { DeletedCount = 1, StoppedPath = child, SourceInvalidated = false });
        result.RefreshPlan!.DeletedPaths.Should().ContainSingle().Which.Should().NotBe(child);
        session.ApplyBatchMarkReconciliation(result.BatchResult);
        await session.RefreshAfterOperationAsync(result.RefreshPlan);
        session.Left.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().Equal(replace ? [folder] : [folder, child]);
        session.Right.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().Equal(replace ? [] : [child]);
        File.ReadAllText(child).Should().Be(replace ? "keep" : "old");
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(2, true, false)]
    [InlineData(2, false, false)]
    [InlineData(1, true, true)]
    [InlineData(1, false, true)]
    public async Task PermanentDelete_AfterFirstFileInvalidatesOnlyAReplacedRoot(int fileCount, bool replace, bool cancel)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        for (var n = 0; n < fileCount; n++)
            File.WriteAllText(Path.Combine(folder, $"file{n}"), "original");

        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        for (var pane = 0; pane < 2; pane++)
        {
            await session.ExecuteAsync(NavigationCommand.Expand);
            await session.ExecuteAsync(NavigationCommand.MarkAll);
            await session.ExecuteAsync(NavigationCommand.Collapse);
            await session.ExecuteAsync(NavigationCommand.SwitchPane);
        }

        var snapshot = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        var plan = BatchDeletionPreparer.Prepare(snapshot, _ops, _ => { }, default).PreparedBatchDeletion!;
        using var cancellation = new CancellationTokenSource();
        FileStream? held = null;
        var result = BatchOperationExecutor.ExecuteDeletion(plan, _ops, null, progress =>
        {
            if (progress is not { Phase: FileOperationPhase.Deleting, ItemsProcessed: 1 })
                return;

            if (replace)
            {
                Directory.Move(folder, Path.Combine(_temp.RootPath, "original"));
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "replacement"), "keep");
            }
            else if (!cancel)
                held = File.OpenRead(Directory.GetFiles(folder).Single());

            if (cancel)
                cancellation.Cancel();
        }, cancellation.Token);

        using var lockStream = held;
        var batch = result.BatchResult!;
        batch.PartialCount.Should().Be(1);
        var partial = batch.Items.Single().Result!;
        partial.SourceInvalidated.Should().Be(replace);
        partial.Cancelled.Should().Be(cancel);
        partial.DeletedCount.Should().Be(1);
        partial.FailedPhase.Should().Be(FileOperationPhase.Deleting);
        if (cancel)
        {
            partial.StoppedPath.Should().Be(folder);
            partial.RefreshPlan!.DeletedPaths.Should().Equal(Path.Combine(folder, "file0"));
        }

        session.ApplyBatchMarkReconciliation(batch);
        await session.RefreshAfterOperationAsync(result.RefreshPlan!);
        for (var pane = 0; pane < 2; pane++)
        {
            session.Active.MarkCount.Should().Be(replace ? 0 : fileCount);
            var retry = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch;
            if (replace)
                retry.Should().BeNull();
            else
                retry!.Prepare().EffectiveTargets.Should().ContainSingle().Which.SourcePath.Should().Be(folder);
            await session.ExecuteAsync(NavigationCommand.SwitchPane);
        }

        if (replace)
            File.ReadAllText(Path.Combine(folder, "replacement")).Should().Be("keep");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchMove_StoredDestinationSpellingKeepsOneVisibleMarkInOtherPane(bool crossVolume)
    {
        var source = Path.Combine(_temp.RootPath, "item");
        File.WriteAllText(source, "original");
        var destination = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dst")).FullName;
        var typedPath = Path.Combine(_temp.RootPath, "DST");
        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        session.Resize(10);
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        await session.StartAsync(posted.Enqueue, () => { });
        while (posted.TryDequeue(out var action)) action();
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        await session.ExecuteAsync(NavigationCommand.Expand);
        while (posted.TryDequeue(out var action)) action();
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);

        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Move).Batch!.Prepare();
        var preview = BatchTransferValidator.Validate(snapshot, typedPath, _ops);
        preview.IsValid.Should().BeTrue();
        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, preview.Targets),
            crossVolume ? new CrossVolumeMoveTestOps(_ops, _ => { }) : _ops, _ => { }, default);

        result.Succeeded.Should().BeTrue();
        result.RefreshPlan!.RenamedPath!.NewPath.Should().Be(Path.Combine(destination, "item"));
        session.ApplyBatchMarkReconciliation(result.BatchResult!);
        await session.RefreshAfterOperationAsync(result.RefreshPlan);
        while (posted.TryDequeue(out var action)) action();
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        await session.ExecuteAsync(NavigationCommand.End);
        session.Active.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(destination, "item"));
        session.Active.HiddenMarkCount.Should().Be(0);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        session.Active.HasMarks.Should().BeFalse();
    }

    [Fact]
    public void BatchTransfer_MissingSourceBeforeExecutionBlocksEntireBatch()
    {
        var srcDir = Path.Combine(_temp.RootPath, "src");
        var dstDir = Path.Combine(_temp.RootPath, "dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        var f1 = Path.Combine(srcDir, "keep.txt");
        var f2 = Path.Combine(srcDir, "vanish.txt");
        File.WriteAllText(f1, "keep");
        File.WriteAllText(f2, "vanish");

        var snapshot = CreateSnapshot(FileOperationKind.Copy, srcDir, dstDir, (f1, false), (f2, false));
        var validation = BatchTransferValidator.Validate(snapshot, dstDir, _ops);
        validation.IsValid.Should().BeTrue();

        File.Delete(f2);

        var result = BatchOperationExecutor.ExecuteTransfer(
            new BatchTransferPlan(snapshot, validation.Targets),
            _ops,
            _ => { },
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.BatchResult!.SucceededCount.Should().Be(0);
        result.BatchResult.Items[1].Result!.ErrorCode.Should().Be(FileOperationErrorCode.NotFound);
        var retry = BatchTransferValidator.Validate(snapshot, dstDir, _ops);
        retry.InvalidatedMarkIds.Should().Equal(snapshot.EffectiveTargets[1].CoveredMarks[0].Mark.Id);
        File.Exists(Path.Combine(dstDir, "keep.txt")).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BatchDeletion_ReplacedTargetInvalidatesOriginalMarkAndLeavesReplacementUntouched(bool directory)
    {
        var source = Path.Combine(_temp.RootPath, "item");
        var original = Path.Combine(_temp.RootPath, "original");
        if (directory)
            Directory.CreateDirectory(source);
        else
            File.WriteAllText(source, "original");
        var snapshot = CreateSnapshot(FileOperationKind.DeletePermanently, _temp.RootPath, null, (source, directory));
        var prepared = BatchDeletionPreparer.Prepare(snapshot, _ops, _ => { }, CancellationToken.None);

        if (directory)
        {
            Directory.Move(source, original);
            Directory.CreateDirectory(source);
        }
        else
            File.Move(source, original);
        var replacement = directory ? Path.Combine(source, "child") : source;
        File.WriteAllText(replacement, "replacement");

        var result = BatchOperationExecutor.ExecuteDeletion(
            prepared.PreparedBatchDeletion!, _ops, null, _ => { }, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        result.BatchResult!.Items.Should().ContainSingle().Which.Result!.SourceInvalidated.Should().BeTrue();
        File.ReadAllText(replacement).Should().Be("replacement");
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("remove")]
    [InlineData("lock")]
    public async Task PartialDelete_ChecksParentIdentityBeforeClearingHiddenSubtree(string change)
    {
        var (src, folder, sub, child) = CreateNestedSource();
        using var session = new NavigationSession(src, DirectoryReader.Read);
        await MarkCollapsedBranches(session, markSubdirectoryOnRight: true);
        var snapshot = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        var plan = BatchDeletionPreparer.Prepare(snapshot, _ops, _ => { }, default).PreparedBatchDeletion!;
        SafeFileHandle? held = null;

        var result = BatchOperationExecutor.ExecuteDeletion(plan, _ops, null, progress =>
        {
            if (progress is not { Phase: FileOperationPhase.Deleting, ItemsProcessed: 1 })
                return;
            if (change == "lock")
            {
                held = FileIdentity.OpenForRename(sub);
                return;
            }

            Directory.Move(sub, Path.Combine(_temp.RootPath, "original"));
            if (change == "replace")
            {
                Directory.CreateDirectory(sub);
                File.WriteAllText(child, "new");
            }
        }, default);

        using var parentLock = held;
        result.BatchResult!.Items.Single().Result.Should().BeEquivalentTo(
            new { DeletedCount = 1, StoppedPath = child, SourceInvalidated = false });
        result.RefreshPlan!.DeletedPaths.Should().Equal(Path.Combine(folder, "a"));
        session.ApplyBatchMarkReconciliation(result.BatchResult);
        await session.RefreshAfterOperationAsync(result.RefreshPlan);
        var locked = change == "lock";
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(locked ? [folder, sub, child] : [folder]);
        session.Right.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(locked ? [sub, child] : []);
        if (change == "replace")
            File.ReadAllText(child).Should().Be("new");
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public async Task BatchCopy_RefreshesChangedDescendantEvenWhenCleanupFails(bool directory, bool missing, bool failCleanup)
    {
        var (src, folder, sub, child) = CreateNestedSource();
        var dst = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dst")).FullName;
        using var session = new NavigationSession(src, DirectoryReader.Read);
        await MarkCollapsedBranches(session, directory);
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();
        var validation = BatchTransferValidator.Validate(snapshot, dst, _ops);
        var changed = directory ? sub : child;
        var backup = Path.Combine(_temp.RootPath, "original");
        string? foreign = null;

        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), _ops, progress =>
        {
            if (progress is { Phase: FileOperationPhase.Scanning, TotalItems: 4 })
            {
                if (directory)
                    Directory.Move(sub, backup);
                else
                    File.Move(child, backup);
                if (!missing)
                {
                    Directory.CreateDirectory(sub);
                    File.WriteAllText(child, "new");
                }
            }
            if (failCleanup && foreign is null && progress.Phase == FileOperationPhase.Copying)
            {
                foreign = Path.Combine(Directory.GetDirectories(dst).Single(), "foreign");
                File.WriteAllText(foreign, "keep");
            }
        }, default);

        var failure = result.BatchResult!.Items.Single().Result!;
        failure.Should().BeEquivalentTo(new { SourcePath = changed, SourceInvalidated = false, Succeeded = false });
        if (failCleanup)
        {
            File.ReadAllText(foreign!).Should().Be("keep");
            failure.CleanupFailedPath.Should().Be(Path.GetDirectoryName(foreign));
            result.RefreshPlan!.AffectedDirectories.Should().Contain(dst);
        }
        else
            Directory.GetFileSystemEntries(dst).Should().BeEmpty();
        result.RefreshPlan.Should().NotBeNull();
        result.RefreshPlan!.InvalidatedMarkPaths.Should().Equal(changed);
        session.ApplyBatchMarkReconciliation(result.BatchResult);
        await session.RefreshAfterOperationAsync(result.RefreshPlan);
        var first = Path.Combine(folder, "a");
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should()
            .BeEquivalentTo(directory ? new[] { folder, first } : [folder, sub, first]);
        session.Right.GetMarksSnapshot().Should().BeEmpty();
        if (!missing)
            File.ReadAllText(child).Should().Be("new");
    }

    [Fact]
    public async Task BatchCopy_LockedDescendantKeepsHiddenMarkForRetry()
    {
        var (src, _, _, child) = CreateNestedSource();
        var dst = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dst")).FullName;
        using var session = new NavigationSession(src, DirectoryReader.Read);
        await MarkCollapsedBranches(session, markSubdirectoryOnRight: false);
        var marks = session.Left.GetMarksSnapshot();
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Copy).Batch!.Prepare();
        var validation = BatchTransferValidator.Validate(snapshot, dst, _ops);
        using var held = File.Open(child, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), _ops, _ => { }, default);

        result.BatchResult!.Items.Single().Result.Should().BeEquivalentTo(
            new { ErrorCode = FileOperationErrorCode.AccessDenied, SourceInvalidated = false, SourcePath = child });
        session.ApplyBatchMarkReconciliation(result.BatchResult);
        if (result.RefreshPlan is { } plan)
            await session.RefreshAfterOperationAsync(plan);
        session.Left.GetMarksSnapshot().Should().Equal(marks);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        var retry = FileOperationWorkflow.PlanDeletion(session, FileOperationKind.DeletePermanently, true).Batch!.Prepare();
        retry.EffectiveTargets.Should().ContainSingle().Which.SourcePath.Should().Be(child);
    }

    [Theory]
    [InlineData(0, "replace")]
    [InlineData(1, "replace")]
    [InlineData(0, "remove")]
    [InlineData(1, "remove")]
    [InlineData(0, "resize")]
    [InlineData(1, "resize")]
    [InlineData(1, "lock")]
    [InlineData(0, "destination")]
    [InlineData(1, "destination")]
    [InlineData(0, "directory")]
    [InlineData(1, "directory")]
    [InlineData(2, "directory")]
    [InlineData(0, "missing directory")]
    [InlineData(1, "missing directory")]
    [InlineData(2, "missing directory")]
    public async Task CrossVolumeMove_OnlyInvalidatesConfirmedSourceChanges(int afterRemovals, string change)
    {
        var (src, folder, sub, child) = CreateNestedSource();
        var dst = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dst")).FullName;
        using var session = new NavigationSession(src, DirectoryReader.Read);
        var directory = change is "directory" or "missing directory";
        await MarkCollapsedBranches(session, directory);
        var snapshot = FileOperationWorkflow.PlanTransfer(session, FileOperationKind.Move).Batch!.Prepare();
        var validation = BatchTransferValidator.Validate(snapshot, dst, _ops);
        FileStream? held = null;
        void ChangeTree()
        {
            var backup = Path.Combine(_temp.RootPath, "original");
            switch (change)
            {
                case "missing directory":
                    Directory.Move(sub, backup);
                    break;
                case "directory":
                    Directory.Move(sub, backup);
                    Directory.CreateDirectory(sub);
                    File.WriteAllText(child, "new");
                    break;
                case "lock":
                    held = File.OpenRead(child);
                    break;
                case "resize":
                    File.AppendAllText(child, "more");
                    break;
                default:
                    var path = change == "destination" ? Path.Combine(dst, "folder", "sub", "b") : child;
                    File.Move(path, backup);
                    if (change != "remove")
                        File.WriteAllText(path, "new");
                    break;
            }
        }

        var ops = new CrossVolumeMoveTestOps(_ops, _ =>
        {
            if (afterRemovals == 0)
                ChangeTree();
        });
        var result = BatchOperationExecutor.ExecuteTransfer(new(snapshot, validation.Targets), ops, progress =>
        {
            if (progress.Phase == FileOperationPhase.RemovingOriginals && progress.ItemsProcessed == afterRemovals)
                ChangeTree();
        }, default);

        using var fileLock = held;
        result.BatchResult!.Items.Single().Result.Should().BeEquivalentTo(new
        {
            ErrorCode = FileOperationErrorCode.PartialCompletion,
            DeletedCount = afterRemovals,
            SourceInvalidated = false
        });
        session.ApplyBatchMarkReconciliation(result.BatchResult);
        await session.RefreshAfterOperationAsync(result.RefreshPlan!);
        var valid = change is "lock" or "resize" or "destination";
        var expected = new List<string> { folder };
        if (afterRemovals == 0)
            expected.Add(Path.Combine(folder, "a"));
        if (!directory)
            expected.Add(sub);
        if (valid)
            expected.Add(child);
        session.Left.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().BeEquivalentTo(expected);
        session.Right.GetMarksSnapshot().Select(m => m.NormalizedPath).Should().Equal(valid ? [child] : []);
        if (change is "replace" or "directory")
            File.ReadAllText(child).Should().Be("new");
    }

    private (string Source, string Folder, string Subdirectory, string Child) CreateNestedSource()
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var folder = Path.Combine(src, "folder");
        var sub = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
        var child = Path.Combine(sub, "b");
        File.WriteAllText(Path.Combine(folder, "a"), "one");
        File.WriteAllText(child, "old");
        return (src, folder, sub, child);
    }

    private static async Task MarkCollapsedBranches(NavigationSession session, bool markSubdirectoryOnRight)
    {
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        for (var pane = 0; pane < 2; pane++)
        {
            await session.ExecuteAsync(NavigationCommand.Expand);
            await session.ExecuteAsync(NavigationCommand.Down);
            await session.ExecuteAsync(NavigationCommand.Expand);
            if (pane == 0)
                await session.ExecuteAsync(NavigationCommand.MarkAll);
            else
            {
                if (markSubdirectoryOnRight)
                    await session.ExecuteAsync(NavigationCommand.ToggleMark);
                await session.ExecuteAsync(NavigationCommand.Down);
                await session.ExecuteAsync(NavigationCommand.ToggleMark);
                await session.ExecuteAsync(NavigationCommand.Up);
            }
            await session.ExecuteAsync(NavigationCommand.Up);
            await session.ExecuteAsync(NavigationCommand.Collapse);
            session.Active.HiddenMarkCount.Should().Be(pane == 0 ? 3 : markSubdirectoryOnRight ? 2 : 1);
            await session.ExecuteAsync(NavigationCommand.SwitchPane);
        }
    }

    [Theory]
    [InlineData(FileOperationKind.Copy)]
    [InlineData(FileOperationKind.Move)]
    public async Task Clipboard_MixedSourcesIgnoreDestinationMarksAndCollapseCoveredChildren(FileOperationKind kind)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "Мои файлы")).FullName;
        var child = Path.Combine(folder, "child.txt");
        var sibling = Directory.CreateDirectory(folder + "-old").FullName;
        var file = Path.Combine(sibling, "a b.txt");
        File.WriteAllText(child, "inside");
        File.WriteAllText(file, "outside");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "out")).FullName;
        Directory.CreateDirectory(Path.Combine(dest, "focus"));
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        var clipboard = new TestClipboard(new([child, file, folder, child], kind, 12));
        var transfers = new ClipboardTransfers(clipboard, _ops);

        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;

        preview.Batch.SourcePane.Should().BeNull();
        preview.Batch.EffectiveTargetCount.Should().Be(2);
        preview.Validation.IsValid.Should().BeTrue();
        var (result, failed) = transfers.Execute(preview, _ => { }, default);
        result.Succeeded.Should().BeTrue();
        failed.Should().BeFalse();
        session.ApplyBatchMarkReconciliation(result.BatchResult!);
        await session.RefreshAfterOperationAsync(result.RefreshPlan!);
        session.Active.GetMarksSnapshot().Should().ContainSingle().Which.Name.Should().Be("focus");
        File.ReadAllText(Path.Combine(dest, "Мои файлы", "child.txt")).Should().Be("inside");
        File.ReadAllText(Path.Combine(dest, "a b.txt")).Should().Be("outside");
        File.Exists(child).Should().Be(kind == FileOperationKind.Copy);
        File.Exists(file).Should().Be(kind == FileOperationKind.Copy);
        clipboard.Read().Status.Should().Be(kind == FileOperationKind.Copy ? FileClipboardStatus.Success : FileClipboardStatus.NoFiles);
    }

    [Theory]
    [InlineData(FileOperationKind.Copy)]
    [InlineData(FileOperationKind.Move)]
    public async Task Clipboard_DriveLetterCaseDoesNotSeparateChildFromFolder(FileOperationKind kind)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        var file = Path.Combine(folder, "child.txt");
        File.WriteAllText(file, "inside");
        var child = (char.IsUpper(file[0]) ? char.ToLowerInvariant(file[0]) : char.ToUpperInvariant(file[0])) + file[1..];
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new([child, folder], kind, 12));
        var transfers = new ClipboardTransfers(clipboard, _ops);

        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;

        preview.Clipboard.Paths.Should().Equal(child, folder);
        preview.Validation.Targets.Should().ContainSingle().Which.SourcePath.Should().Be(folder);
        transfers.Execute(preview, _ => { }, default).Result.Succeeded.Should().BeTrue();
        File.ReadAllText(Path.Combine(dest, "folder", "child.txt")).Should().Be("inside");
        File.Exists(Path.Combine(dest, "child.txt")).Should().BeFalse();
        File.Exists(file).Should().Be(kind == FileOperationKind.Copy);
        clipboard.Read().Status.Should().Be(kind == FileOperationKind.Copy ? FileClipboardStatus.Success : FileClipboardStatus.NoFiles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clipboard_PartialMoveExcludesReplacedFailedOrUnstartedSource(bool cancel)
    {
        var a = Path.Combine(_temp.RootPath, "a");
        var b = Path.Combine(_temp.RootPath, "b");
        var c = Path.Combine(_temp.RootPath, "c");
        File.WriteAllText(a, "first");
        File.WriteAllText(b, "original");
        File.WriteAllText(c, "last");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new([a, b, c], FileOperationKind.Move, 5));
        var transfers = new ClipboardTransfers(clipboard, _ops);
        var destination = PasteDestination.Capture(session)!;
        var preview = (await transfers.PrepareAsync(destination, default)).Preview!;
        using var cancellation = new CancellationTokenSource();
        var changed = cancel ? c : b;
        var remaining = cancel ? b : c;

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is not { BatchCurrentTarget: 2, Phase: FileOperationPhase.Moving } || File.Exists(changed + ".saved"))
                return;
            File.Move(changed, changed + ".saved");
            File.WriteAllText(changed, "replacement");
            if (cancel)
                cancellation.Cancel();
        }, cancellation.Token);

        failed.Should().BeFalse();
        result.BatchResult!.Items.Select(item => item.Status).Should().Equal(BatchItemStatus.Succeeded,
            cancel ? BatchItemStatus.Cancelled : BatchItemStatus.Failed, BatchItemStatus.NotStarted);
        var updated = clipboard.Read().Snapshot!;
        updated.Version.Should().NotBe(5);
        updated.Kind.Should().Be(FileOperationKind.Move);
        updated.Paths.Should().Equal(remaining);
        var retry = (await transfers.PrepareAsync(destination, default)).Preview!;
        retry.Validation.IsValid.Should().BeTrue();
        retry.Validation.Targets.Should().ContainSingle().Which.SourcePath.Should().Be(remaining);
        File.ReadAllText(Path.Combine(dest, "a")).Should().Be("first");
        File.ReadAllText(changed).Should().Be("replacement");
        File.ReadAllText(changed + ".saved").Should().Be(cancel ? "last" : "original");
        File.ReadAllText(remaining).Should().Be(cancel ? "original" : "last");
    }

    [Fact]
    public async Task Clipboard_PartialMoveDoesNotRepublishFolderWithAReplacedChild()
    {
        var first = Path.Combine(_temp.RootPath, "a");
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "b")).FullName;
        var last = Path.Combine(_temp.RootPath, "c");
        File.WriteAllText(first, "one");
        File.WriteAllText(Path.Combine(folder, "child1"), "inside");
        File.WriteAllText(Path.Combine(folder, "child2"), "inside");
        File.WriteAllText(last, "last");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "out")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new([first, folder, last], FileOperationKind.Move, 7));
        var transfers = new ClipboardTransfers(clipboard, new CrossVolumeMoveTestOps(_ops, _ => { }));
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        using var cancel = new CancellationTokenSource();
        var saved = Path.Combine(_temp.RootPath, "saved");

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is not { BatchCurrentTarget: 2, Phase: FileOperationPhase.RemovingOriginals, ItemsProcessed: 1 })
                return;
            var child = Directory.GetFiles(folder).Single();
            File.Move(child, saved);
            File.WriteAllText(child, "replacement");
            cancel.Cancel();
        }, cancel.Token);

        result.BatchResult!.Items.Select(item => item.Status).Should().Equal(
            BatchItemStatus.Succeeded, BatchItemStatus.Partial, BatchItemStatus.NotStarted);
        failed.Should().BeFalse();
        clipboard.Read().Snapshot!.Paths.Should().Equal(last);
        File.ReadAllText(saved).Should().Be("inside");
        File.ReadAllText(Directory.GetFiles(folder).Single()).Should().Be("replacement");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clipboard_PartialMoveClearsInvalidatedUnstartedAndHiddenMarksAndPreservesNewMarks(bool updateFails)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var a = Path.Combine(src, "a");
        var b = Path.Combine(src, "b");
        var c = Path.Combine(src, "c");
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        var hidden = Path.Combine(sub, "d");
        File.WriteAllText(a, "first");
        File.WriteAllText(b, "second");
        File.WriteAllText(c, "third");
        File.WriteAllText(hidden, "hidden");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        using var session = new NavigationSession(src, DirectoryReader.Read,
            tabs: new TabSnapshot([], [new(dest, "dest")]));
        session.Resize(20);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(NavigationCommand.Home);
        if (session.Left.IsParentSelected)
            await session.ExecuteAsync(NavigationCommand.Down); // sub
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("sub");
        await session.ExecuteAsync(NavigationCommand.Expand);
        await session.ExecuteAsync(NavigationCommand.Down); // d
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("d");
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Collapse);
        await session.ExecuteAsync(NavigationCommand.Down); // a
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Down); // b
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Down); // c
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        session.Left.HiddenMarkCount.Should().Be(1);
        session.Left.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().BeEquivalentTo(a, b, c, hidden);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);

        var clipboard = new TestClipboard(new([a, b, c, hidden], FileOperationKind.Move, 5)) { Busy = updateFails };
        var transfers = new ClipboardTransfers(clipboard, _ops);
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        using var cancellation = new CancellationTokenSource();

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is not { BatchCurrentTarget: 2, Phase: FileOperationPhase.Moving } || File.Exists(c + ".saved"))
                return;
            File.Move(c, c + ".saved");
            File.WriteAllText(c, "replacement");
            File.Move(hidden, hidden + ".saved");
            File.WriteAllText(hidden, "hidden-replacement");
            cancellation.Cancel();
        }, cancellation.Token);

        failed.Should().Be(updateFails);
        result.BatchResult!.Items.Select(item => item.Status).Should().Equal(
            BatchItemStatus.Succeeded, BatchItemStatus.Cancelled, BatchItemStatus.NotStarted, BatchItemStatus.NotStarted);
        result.RefreshPlan!.InvalidatedMarkPaths.Should().BeEquivalentTo(c, hidden);

        session.ApplyBatchMarkReconciliation(result.BatchResult);
        await session.RefreshAfterOperationAsync(FileOperationWorkflow.BuildRefreshPlan(result, preview.Batch.Anchor)!);

        session.Left.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().Equal(b);
        if (!updateFails)
            clipboard.Read().Snapshot!.Paths.Should().Equal(b);
    }

    [Fact]
    public async Task Clipboard_PartialMovePreservesMarkPlacedOnReplacementAfterStart()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var a = Path.Combine(src, "a");
        var b = Path.Combine(src, "b");
        var c = Path.Combine(src, "c");
        File.WriteAllText(a, "first");
        File.WriteAllText(b, "second");
        File.WriteAllText(c, "third");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        using var session = new NavigationSession(src, DirectoryReader.Read,
            tabs: new TabSnapshot([], [new(dest, "dest")]));
        session.Resize(20);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(NavigationCommand.MarkAll);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);

        var clipboard = new TestClipboard(new([a, b, c], FileOperationKind.Move, 5));
        var transfers = new ClipboardTransfers(clipboard, _ops);
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        using var cancellation = new CancellationTokenSource();

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is not { BatchCurrentTarget: 2, Phase: FileOperationPhase.Moving } || File.Exists(c + ".saved"))
                return;
            File.Move(c, c + ".saved");
            File.WriteAllText(c, "replacement");
            cancellation.Cancel();
        }, cancellation.Token);

        failed.Should().BeFalse();
        // User toggles c off and marks the replacement after the paste started.
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        await session.ExecuteAsync(NavigationCommand.End); // c
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);

        session.ApplyBatchMarkReconciliation(result.BatchResult!);
        await session.RefreshAfterOperationAsync(FileOperationWorkflow.BuildRefreshPlan(result, preview.Batch.Anchor)!);

        session.Left.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().Equal(b, c);
    }

    [Fact]
    public async Task Clipboard_PartialMoveClearsHiddenMarkOfReplacedChildWithoutUnmarkingParent()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var first = Path.Combine(src, "a");
        var folder = Directory.CreateDirectory(Path.Combine(src, "b")).FullName;
        var last = Path.Combine(src, "c");
        File.WriteAllText(first, "one");
        File.WriteAllText(Path.Combine(folder, "child1"), "inside");
        File.WriteAllText(Path.Combine(folder, "child2"), "inside");
        File.WriteAllText(last, "last");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "out")).FullName;
        using var session = new NavigationSession(src, DirectoryReader.Read,
            tabs: new TabSnapshot([], [new(dest, "out")]));
        session.Resize(20);
        await session.StartAsync(action => action(), () => { });
        await session.ExecuteAsync(NavigationCommand.Home);
        if (session.Left.IsParentSelected)
            await session.ExecuteAsync(NavigationCommand.Down); // b (directory first)
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("b");
        await session.ExecuteAsync(NavigationCommand.ToggleMark); // mark parent b
        await session.ExecuteAsync(NavigationCommand.Expand);
        await session.ExecuteAsync(NavigationCommand.Down); // child1
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Down); // child2
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Collapse);
        session.Left.HiddenMarkCount.Should().Be(2);
        session.Left.GetMarksSnapshot().Select(mark => mark.NormalizedPath).Should().BeEquivalentTo(
            folder, Path.Combine(folder, "child1"), Path.Combine(folder, "child2"));
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        var clipboard = new TestClipboard(new([first, folder, last], FileOperationKind.Move, 7));
        var transfers = new ClipboardTransfers(clipboard, new CrossVolumeMoveTestOps(_ops, _ => { }));
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        using var cancel = new CancellationTokenSource();
        string? replacedChild = null;
        var saved = Path.Combine(_temp.RootPath, "saved");

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is not { BatchCurrentTarget: 2, Phase: FileOperationPhase.RemovingOriginals, ItemsProcessed: 1 })
                return;
            replacedChild = Directory.GetFiles(folder).Single();
            File.Move(replacedChild, saved);
            File.WriteAllText(replacedChild, "replacement");
            cancel.Cancel();
        }, cancel.Token);

        failed.Should().BeFalse();
        replacedChild.Should().NotBeNull();
        result.RefreshPlan!.InvalidatedMarkPaths.Should().Contain(replacedChild!);

        session.ApplyBatchMarkReconciliation(result.BatchResult!);
        await session.RefreshAfterOperationAsync(FileOperationWorkflow.BuildRefreshPlan(result, preview.Batch.Anchor)!);

        var remainingMarks = session.Left.GetMarksSnapshot().Select(mark => mark.NormalizedPath).ToList();
        remainingMarks.Should().Contain(folder).And.NotContain(replacedChild!);
    }

    [Fact]
    public async Task Clipboard_MoveWithDifferentDriveLetterCaseRewritesOpenSourceAndNestedTabs()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(src, "folder")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
        File.WriteAllText(Path.Combine(nested, "data.txt"), "hello");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "out")).FullName;
        var flippedFolder = (char.IsUpper(folder[0]) ? char.ToLowerInvariant(folder[0]) : char.ToUpperInvariant(folder[0])) + folder[1..];

        using var session = new NavigationSession(folder, DirectoryReader.Read,
            tabs: new TabSnapshot([new(folder, "folder"), new(nested, "nested")], [new(dest, "out")]));
        session.Resize(20);
        await session.StartAsync(action => action(), () => { });
        // Ensure the nested tab is materialized and loaded before moving.
        await session.ExecuteAsync(NavigationCommand.NextTab);
        await session.ExecuteAsync(NavigationCommand.PreviousTab);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);

        var clipboard = new TestClipboard(new([flippedFolder], FileOperationKind.Move, 9));
        var transfers = new ClipboardTransfers(clipboard, _ops);
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        var (result, failed) = transfers.Execute(preview, _ => { }, default);

        failed.Should().BeFalse();
        result.Succeeded.Should().BeTrue();
        await session.RefreshAfterOperationAsync(FileOperationWorkflow.BuildRefreshPlan(result, preview.Batch.Anchor)!);

        var expectedRoot = Path.Combine(dest, "folder");
        var expectedNested = Path.Combine(expectedRoot, "nested");
        session.Left.Path.Should().Be(expectedRoot);
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        await session.ExecuteAsync(NavigationCommand.NextTab);
        session.Left.Path.Should().Be(expectedNested);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clipboard_PartialMoveOfFirstFolderUpdatesOrClearsCutList(bool replaceRemainingChild)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        var child1 = Path.Combine(folder, "child1");
        var child2 = Path.Combine(folder, "child2");
        File.WriteAllText(child1, "one");
        File.WriteAllText(child2, "two");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "out")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var initialPaths = replaceRemainingChild ? new[] { folder } : new[] { folder, child1 };
        var clipboard = new TestClipboard(new(initialPaths, FileOperationKind.Move, 5));
        var transfers = new ClipboardTransfers(clipboard, new CrossVolumeMoveTestOps(_ops, _ => { }));
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        preview.Validation.Targets.Should().ContainSingle().Which.SourcePath.Should().Be(folder);
        using var cancel = new CancellationTokenSource();
        var saved = Path.Combine(_temp.RootPath, "saved");
        string? replaced = null;

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is not { BatchCurrentTarget: 1, Phase: FileOperationPhase.RemovingOriginals, ItemsProcessed: 1 })
                return;
            if (replaceRemainingChild)
            {
                replaced = Directory.GetFiles(folder).Single();
                File.Move(replaced, saved);
                File.WriteAllText(replaced, "replacement");
            }
            cancel.Cancel();
        }, cancel.Token);

        failed.Should().BeFalse();
        result.BatchResult!.SucceededCount.Should().Be(0);
        result.BatchResult.PartialCount.Should().Be(1);
        result.DeletedCount.Should().Be(1);
        if (replaceRemainingChild)
        {
            clipboard.Read().Status.Should().Be(FileClipboardStatus.NoFiles);
            result.RefreshPlan!.InvalidatedMarkPaths.Should().Contain(replaced!);
        }
        else
        {
            var updated = clipboard.Read().Snapshot!;
            updated.Version.Should().NotBe(5);
            updated.Kind.Should().Be(FileOperationKind.Move);
            updated.Paths.Should().Equal(folder);
        }
    }

    [Theory]
    [InlineData(FileOperationKind.Copy)]
    [InlineData(FileOperationKind.Move)]
    public async Task Clipboard_FolderAndChildWithDifferentFolderCasingCollapseToOneTarget(FileOperationKind kind)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(src, "Folder")).FullName;
        var sample = Path.Combine(folder, "sample.txt");
        File.WriteAllText(sample, "inside");
        var foldedChild = Path.Combine(src, "folder", "sample.txt");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new([folder, foldedChild], kind, 11));
        var transfers = new ClipboardTransfers(clipboard, _ops);

        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;

        preview.Clipboard.Paths.Should().Equal(folder, foldedChild);
        preview.Validation.IsValid.Should().BeTrue();
        preview.Validation.Targets.Should().ContainSingle().Which.SourcePath.Should().Be(folder);
        var (result, failed) = transfers.Execute(preview, _ => { }, default);
        failed.Should().BeFalse();
        result.Succeeded.Should().BeTrue();
        File.ReadAllText(Path.Combine(dest, "Folder", "sample.txt")).Should().Be("inside");
        File.Exists(Path.Combine(dest, "sample.txt")).Should().BeFalse();
        File.Exists(sample).Should().Be(kind == FileOperationKind.Copy);
        clipboard.Read().Status.Should().Be(kind == FileOperationKind.Copy ? FileClipboardStatus.Success : FileClipboardStatus.NoFiles);
    }

    [Fact]
    public async Task Clipboard_MissingSourceWithDifferentDriveLetterCaseClearsHiddenMarkAndPreservesNewMark()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        var hidden = Path.Combine(sub, "d");
        File.WriteAllText(hidden, "hidden");
        var flippedSrc = FlipDriveLetter(src);
        var flippedHidden = FlipDriveLetter(hidden);
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        using var session = new NavigationSession(src, DirectoryReader.Read,
            tabs: new TabSnapshot([], [new(dest, "dest")]));
        session.Resize(20);
        await session.StartAsync(action => action(), () => { });
        await MarkHiddenSubEntryAsync(session);
        session.Left.HiddenMarkCount.Should().Be(1);

        // Missing file reported with flipped drive letter case clears the hidden mark.
        await session.ExecuteAsync(NavigationCommand.SwitchPane);
        var clipboard = new TestClipboard(new([flippedHidden], FileOperationKind.Move, 14));
        var transfers = new ClipboardTransfers(clipboard, _ops);
        File.Delete(hidden);
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        preview.Validation.IsValid.Should().BeFalse();
        preview.Validation.InvalidatedSourcePaths.Should().Contain(flippedHidden);
        preview.ReconcileInvalidatedMarks(session);
        session.Left.MarkCount.Should().Be(0);

        // Open the same folder with a flipped drive letter in the right pane, mark in both,
        // cut from the left pane, then re-mark in the right pane after the cut.
        File.WriteAllText(hidden, "replacement");
        using var dual = new NavigationSession(src, DirectoryReader.Read,
            tabs: new TabSnapshot([], [new(flippedSrc, "flipped")]));
        dual.Resize(20);
        await dual.StartAsync(action => action(), () => { });
        await MarkHiddenSubEntryAsync(dual); // left pane (before Cut)
        var dualClipboard = new TestClipboard(new([flippedHidden], FileOperationKind.Move, 20));
        var dualTransfers = new ClipboardTransfers(dualClipboard, _ops);
        var cutVersion = dualClipboard.Version;
        await dual.ExecuteAsync(NavigationCommand.SwitchPane);
        await MarkHiddenSubEntryAsync(dual); // right pane (before Cut)
        await dual.ExecuteAsync(NavigationCommand.SwitchPane);
        var published = dualTransfers.Publish(FileOperationWorkflow.PlanClipboard(dual, FileOperationKind.Move)!.Prepare(),
            cutVersion, default);
        published.Status.Should().Be(FileClipboardStatus.Success);
        // Re-mark the replacement in the right pane after Cut (higher mark ID than Cut boundary).
        await dual.ExecuteAsync(NavigationCommand.SwitchPane);
        await dual.ExecuteAsync(NavigationCommand.Expand);
        await dual.ExecuteAsync(NavigationCommand.Down);
        await dual.ExecuteAsync(NavigationCommand.ToggleMark);
        await dual.ExecuteAsync(NavigationCommand.ToggleMark);
        await dual.ExecuteAsync(NavigationCommand.Collapse);
        // Keep the published clipboard version so the Cut boundary applies across both drive letter cases.
        File.Delete(hidden);
        var afterCutPreview = (await dualTransfers.PrepareAsync(PasteDestination.Capture(dual)!, default)).Preview!;
        afterCutPreview.Validation.InvalidatedSourcePaths.Should().Contain(hidden);
        afterCutPreview.ReconcileInvalidatedMarks(dual);
        dual.Left.MarkCount.Should().Be(0);
        dual.Right.HiddenMarkCount.Should().Be(1);
    }

    private static string FlipDriveLetter(string path) =>
        (char.IsUpper(path[0]) ? char.ToLowerInvariant(path[0]) : char.ToUpperInvariant(path[0])) + path[1..];

    private static async Task MarkHiddenSubEntryAsync(NavigationSession session)
    {
        await session.ExecuteAsync(NavigationCommand.Home);
        if (session.Active.IsParentSelected)
            await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.Expand);
        await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.ToggleMark);
        await session.ExecuteAsync(NavigationCommand.Collapse);
    }

    [Fact]
    public async Task Clipboard_CancelledMoveSkipsRemainingChecksAndWarningAfterClipboardChanged()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var files = Enumerable.Range(0, 5).Select(i => Path.Combine(src, $"f{i}")).ToArray();
        foreach (var file in files)
            File.WriteAllText(file, "content");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "out")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new(files, FileOperationKind.Move, 5));
        var identityCalls = 0;
        var countingOps = new CountingIdentityOps(_ops, () => identityCalls++);
        var transfers = new ClipboardTransfers(clipboard, countingOps);
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        using var cancel = new CancellationTokenSource();
        var callsBeforeCancel = 0;

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is not { BatchCurrentTarget: 2, Phase: FileOperationPhase.Moving })
                return;
            callsBeforeCancel = identityCalls;
            clipboard.Publish([Path.Combine(src, "external")], FileOperationKind.Copy);
            cancel.Cancel();
        }, cancel.Token);

        failed.Should().BeFalse();
        result.BatchResult!.Items[0].Status.Should().Be(BatchItemStatus.Succeeded);
        identityCalls.Should().Be(callsBeforeCancel);
        clipboard.Read().Snapshot!.Paths.Should().Equal(Path.Combine(src, "external"));
    }

    [Fact]
    public async Task Clipboard_CancelledMoveIgnoresUnreadableSourceIfClipboardChangedDuringCheck()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var a = Path.Combine(src, "a");
        var b = Path.Combine(src, "b");
        File.WriteAllText(a, "one");
        File.WriteAllText(b, "two");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "out")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new([a, b], FileOperationKind.Move, 5));
        var moved = false;
        var ops = new CountingIdentityOps(_ops, () => { }, (path, isDir) =>
        {
            if (!moved || path != b)
                return _ops.GetSourceIdentity(path, isDir);
            clipboard.Publish([Path.Combine(src, "external")], FileOperationKind.Copy);
            return null;
        });
        var transfers = new ClipboardTransfers(clipboard, ops);
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        using var cancel = new CancellationTokenSource();

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress is { BatchCurrentTarget: 2, Phase: FileOperationPhase.Moving })
            {
                moved = true;
                cancel.Cancel();
            }
        }, cancel.Token);

        failed.Should().BeFalse();
        result.BatchResult!.Items.Select(i => i.Status).Should().Equal(BatchItemStatus.Succeeded, BatchItemStatus.Cancelled);
        clipboard.Read().Snapshot!.Paths.Should().Equal(Path.Combine(src, "external"));
    }

    [Theory]
    [InlineData(FileClipboardStatus.Success, false)]
    [InlineData(FileClipboardStatus.Busy, false)]
    [InlineData(FileClipboardStatus.Success, true)]
    [InlineData(FileClipboardStatus.Cleared, false)]
    [InlineData(FileClipboardStatus.Cleared, true)]
    public async Task Clipboard_CancellationAfterOneMoveRetriesOnlyRemainingOriginals(FileClipboardStatus update, bool replace)
    {
        var first = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "a")).FullName;
        var child = Path.Combine(first, "nested");
        var second = Path.Combine(_temp.RootPath, "b");
        File.WriteAllText(child, "one");
        File.WriteAllText(second, "two");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        var clipboard = new TestClipboard(new([second, child, first], FileOperationKind.Move, 5))
        {
            Busy = update == FileClipboardStatus.Busy,
            FailAfterClear = update == FileClipboardStatus.Cleared
        };
        var transfers = new ClipboardTransfers(clipboard, _ops);
        var preview = (await transfers.PrepareAsync(destination, default)).Preview!;
        using var cancel = new CancellationTokenSource();

        var (result, failed) = transfers.Execute(preview, progress =>
        {
            if (progress.BatchCurrentTarget == 2 && progress.Phase == FileOperationPhase.Moving)
                cancel.Cancel();
        }, cancel.Token);

        failed.Should().Be(update != FileClipboardStatus.Success);
        transfers.CanRestoreCut.Should().Be(update == FileClipboardStatus.Cleared);
        if (update == FileClipboardStatus.Cleared)
        {
            clipboard.Read().Status.Should().Be(FileClipboardStatus.NoFiles);
            clipboard.FailAfterClear = false;
            transfers.RestoreCut(default).Status.Should().Be(FileClipboardStatus.Success);
            transfers.CanRestoreCut.Should().BeFalse();
            clipboard.Read().Snapshot!.Kind.Should().Be(FileOperationKind.Move);
        }
        result.BatchResult!.SucceededCount.Should().Be(1);
        result.Cancelled.Should().BeTrue();
        File.ReadAllText(Path.Combine(dest, "a", "nested")).Should().Be("one");
        Directory.Exists(first).Should().BeFalse();
        File.ReadAllText(second).Should().Be("two");
        if (update != FileClipboardStatus.Busy)
            clipboard.Read().Snapshot!.Paths.Should().Equal(second);
        clipboard.Busy = false;
        Directory.CreateDirectory(first);
        File.WriteAllText(child, "replacement");
        if (replace)
        {
            File.Move(second, second + ".saved");
            File.WriteAllText(second, "new");
        }

        var retry = (await transfers.PrepareAsync(destination, default)).Preview!;
        retry.Batch.EffectiveTargets.Should().ContainSingle().Which.SourcePath.Should().Be(second);
        retry.Validation.IsValid.Should().Be(!replace);
        if (!replace)
        {
            transfers.Execute(retry, _ => { }, default).Result.Succeeded.Should().BeTrue();
            File.ReadAllText(Path.Combine(dest, "b")).Should().Be("two");
            clipboard.Read().Status.Should().Be(FileClipboardStatus.NoFiles);
        }
        else
            File.ReadAllText(second).Should().Be("new");
        File.ReadAllText(child).Should().Be("replacement");
    }

    [Theory]
    [InlineData("unchanged", false)]
    [InlineData("replace", false)]
    [InlineData("recreate", false)]
    [InlineData("replace", true)]
    [InlineData("recreate", true)]
    public async Task Clipboard_PartialCrossVolumeFolderRetainsOnlyRemainingContentsForRetry(string change, bool afterReview)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        File.WriteAllText(Path.Combine(src, "first"), "one");
        File.WriteAllText(Path.Combine(src, "second"), "two");
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "other")).FullName;
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new([src], FileOperationKind.Move, 7));
        var transfers = new ClipboardTransfers(clipboard, new CrossVolumeMoveTestOps(_ops, _ => { }));
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;
        using var cancel = new CancellationTokenSource();

        var (result, _) = transfers.Execute(preview, progress =>
        {
            if (progress is { Phase: FileOperationPhase.RemovingOriginals, ItemsProcessed: 1 })
                cancel.Cancel();
        }, cancel.Token);

        result.BatchResult!.PartialCount.Should().Be(1);
        clipboard.Read().Snapshot!.Paths.Should().Equal(src);
        var left = Directory.GetFiles(src).Should().ContainSingle().Which;
        var remainingText = File.ReadAllText(left);
        Directory.GetFiles(Path.Combine(dest, "folder")).Should().HaveCount(2);
        using var next = new NavigationSession(other, DirectoryReader.Read);
        await next.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(next)!;
        var retry = (await transfers.PrepareAsync(destination, default)).Preview!;
        retry.Validation.IsValid.Should().BeTrue();
        if (change != "unchanged")
        {
            var changed = left;
            if (change == "replace")
                File.Move(left, Path.Combine(_temp.RootPath, "saved"));
            else
                changed = result.RefreshPlan!.DeletedPaths!.Single();
            File.WriteAllText(changed, "new");

            if (afterReview)
                transfers.Execute(retry, _ => { }, default).Result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
            var blocked = (await transfers.PrepareAsync(destination, default)).Preview!;
            blocked.Validation.Issues.Should().Contain(issue => issue.ErrorCode == FileOperationErrorCode.VerificationMismatch);
            Directory.GetFileSystemEntries(other).Should().BeEmpty();
            File.ReadAllText(changed).Should().Be("new");
            clipboard.Read().Snapshot!.Paths.Should().Equal(src);
            return;
        }

        transfers.Execute(retry, _ => { }, default).Result.Succeeded.Should().BeTrue();
        File.ReadAllText(Directory.GetFiles(Path.Combine(other, "folder")).Should().ContainSingle().Which)
            .Should().Be(remainingText);
        Directory.Exists(src).Should().BeFalse();
    }

    [Fact]
    public void Clipboard_CrossVolumeRetryRejectsNewChildDiscoveredByTheCopyScan()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        var dest = Path.Combine(_temp.RootPath, "first");
        var retry = Path.Combine(_temp.RootPath, "retry");
        var added = Path.Combine(src, "new");
        File.WriteAllText(Path.Combine(src, "original"), "one");
        using var cancel = new CancellationTokenSource();
        var partial = MoveEngine.ExecuteCrossVolumeMove(src, dest, true, progress =>
        {
            if (progress is { Phase: FileOperationPhase.RemovingOriginals, ItemsProcessed: 1 })
                cancel.Cancel();
        }, cancel.Token);
        var remainder = partial.MoveRemainder.Should().BeOfType<MoveRemainder>().Which;
        remainder.Verify(default).Should().BeNull();

        var result = MoveEngine.ExecuteCrossVolumeMove(src, retry, true, progress =>
        {
            if (progress.Phase == FileOperationPhase.Scanning && !File.Exists(added))
                File.WriteAllText(added, "new");
        }, default, remainder: remainder);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        Directory.Exists(retry).Should().BeFalse();
        File.ReadAllText(added).Should().Be("new");
    }

    [Fact]
    public async Task Clipboard_ConflictsAndIdentityChangesBlockWholeBatch()
    {
        var a = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "one")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "two")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(a, "inside")).FullName;
        var file = Path.Combine(a, "same");
        var other = Path.Combine(b, "same");
        File.WriteAllText(file, "one");
        File.WriteAllText(other, "two");
        using var session = new NavigationSession(dest, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        var clipboard = new TestClipboard(new([file, other], FileOperationKind.Move, 1));
        var transfers = new ClipboardTransfers(clipboard, _ops);

        (await transfers.PrepareAsync(destination, default)).Preview!.Validation.Issues.Should()
            .Contain(issue => issue.Kind == BatchConflictKind.DuplicateDestination);
        clipboard.Publish([a], FileOperationKind.Move);
        (await transfers.PrepareAsync(destination, default)).Preview!.Validation.Issues.Should()
            .Contain(issue => issue.ErrorCode == FileOperationErrorCode.DestinationInsideSource);
        clipboard.Publish([file, b], FileOperationKind.Move);
        var preview = (await transfers.PrepareAsync(destination, default)).Preview!;
        Directory.Move(b, b + ".saved");
        Directory.CreateDirectory(b);
        var (result, _) = transfers.Execute(preview, _ => { }, default);
        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        Directory.GetFileSystemEntries(dest).Should().BeEmpty();
        File.ReadAllText(file).Should().Be("one");
        (await transfers.PrepareAsync(destination, default)).Preview!.Validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Clipboard_CutDoesNotAdoptAReplacementBeforeFirstPaste()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "source")).FullName;
        var path = Path.Combine(folder, "file");
        File.WriteAllText(path, "original");
        using var source = new NavigationSession(folder, DirectoryReader.Read);
        await source.StartAsync(action => action(), () => { });
        var clipboard = new TestClipboard(new([], FileOperationKind.Copy, 10));
        var transfers = new ClipboardTransfers(clipboard, _ops);
        var cut = FileOperationWorkflow.PlanClipboard(source, FileOperationKind.Move)!.Prepare();
        transfers.Publish(cut, clipboard.Version, default).Status.Should().Be(FileClipboardStatus.Success);
        File.ReadAllText(path).Should().Be("original");
        File.Move(path, path + ".saved");
        File.WriteAllText(path, "replacement");
        using var dest = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        await dest.StartAsync(action => action(), () => { });

        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(dest)!, default)).Preview!;

        preview.Validation.Issues.Should().ContainSingle().Which.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        File.ReadAllText(path).Should().Be("replacement");
    }

    [Fact]
    public async Task Clipboard_DoesNotClearNewerCutOfTheSamePathsDuringExecution()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "from")).FullName;
        var file = Path.Combine(dir, "note");
        File.WriteAllText(file, "original");
        var clipboard = new TestClipboard(new([file], FileOperationKind.Move, 1));
        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var transfers = new ClipboardTransfers(clipboard, _ops);
        var preview = (await transfers.PrepareAsync(PasteDestination.Capture(session)!, default)).Preview!;

        var (result, failed) = transfers.Execute(preview, _ =>
        {
            if (clipboard.Read().Snapshot!.Version == 1)
                clipboard.Publish([file], FileOperationKind.Move);
        }, default);

        result.Succeeded.Should().BeTrue();
        failed.Should().BeFalse();
        clipboard.Read().Snapshot!.Version.Should().Be(2);
        clipboard.Read().Snapshot!.Paths.Should().Equal(file);
        File.ReadAllText(Path.Combine(_temp.RootPath, "note")).Should().Be("original");
    }

    [Fact]
    public async Task Clipboard_SameDirectoryAndMissingSourceNeverStartAMove()
    {
        var file = Path.Combine(_temp.RootPath, "item");
        File.WriteAllText(file, "original");
        var clipboard = new TestClipboard(new([file], FileOperationKind.Move, 1));
        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        await session.StartAsync(action => action(), () => { });
        var destination = PasteDestination.Capture(session)!;
        var transfers = new ClipboardTransfers(clipboard, _ops);

        var same = (await transfers.PrepareAsync(destination, default)).Preview!;

        same.Validation.Issues.Should().Contain(issue => issue.ErrorCode == FileOperationErrorCode.SameObject);
        File.ReadAllText(file).Should().Be("original");
        File.Move(file, file + ".saved");
        var missing = (await transfers.PrepareAsync(destination, default)).Preview!;
        missing.Validation.Issues.Should().ContainSingle().Which.ErrorCode.Should().Be(FileOperationErrorCode.NotFound);
        clipboard.Read().Snapshot!.Version.Should().Be(1);
    }

    private sealed class CountingIdentityOps(
        IFileOperations inner,
        Action onGetIdentity,
        Func<string, bool, FileIdentityToken?>? overrideIdentity = null) : IFileOperations
    {
        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory)
        {
            onGetIdentity();
            return overrideIdentity is not null ? overrideIdentity(path, isDirectory) : inner.GetSourceIdentity(path, isDirectory);
        }
        public PathProbeKind ProbePath(string path) => inner.ProbePath(path);
        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string sourcePath,
            bool expectedIsDirectory, string destinationPath, CancellationToken token) =>
            inner.ValidateTransferTarget(kind, sourcePath, expectedIsDirectory, destinationPath, token);
        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => inner.Rename(s, n, d, t);
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => inner.CreateEmptyFile(p, f, t);
        public FileOperationResult CreateDirectory(string p, string f, CancellationToken t) => inner.CreateDirectory(p, f, t);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, CancellationToken t) => inner.Copy(s, d, r, t);
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, CancellationToken t) => inner.Move(s, d, r, t);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, bool? dir, FileIdentityToken? id, CancellationToken t) => inner.Copy(s, d, r, dir, id, t);
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, bool? dir, FileIdentityToken? id, CancellationToken t) => inner.Move(s, d, r, dir, id, t);
        public FileOperationResult PrepareDeletion(string p, bool d, FileOperationKind k, CancellationToken t) => inner.PrepareDeletion(p, d, k, t);
        public FileOperationResult DeletePermanently(DeletionTarget target, Action<FileOperationProgress> r, CancellationToken t) => inner.DeletePermanently(target, r, t);
    }

    private sealed class TestClipboard(FileClipboardSnapshot initial) : IFileClipboard
    {
        private FileClipboardSnapshot? _current = initial;
        public uint Version => _current?.Version ?? 1;
        public bool Busy { get; set; }
        public bool FailAfterClear { get; set; }
        public FileClipboardResult RestoreCut(uint emptyVersion, IReadOnlyList<string> remaining) =>
            _current is null ? Publish(remaining, FileOperationKind.Move, emptyVersion) : new(FileClipboardStatus.Changed);
        public FileClipboardResult Read(uint? expectedVersion = null) =>
            expectedVersion is > 0 && Version != expectedVersion.Value
                ? new(FileClipboardStatus.Changed, ObservedVersion: Version)
                : _current is null
                    ? new(FileClipboardStatus.NoFiles, ObservedVersion: Version)
                    : new(FileClipboardStatus.Success, _current);

        public FileClipboardResult Publish(IReadOnlyList<string> paths, FileOperationKind kind, uint expectedVersion) =>
            Version == expectedVersion ? Publish(paths, kind) : new(FileClipboardStatus.Changed);

        public FileClipboardResult Publish(IReadOnlyList<string> paths, FileOperationKind kind)
        {
            _current = new(paths, kind, (_current?.Version ?? 0) + 1);
            return Read();
        }

        public FileClipboardResult UpdateCut(FileClipboardSnapshot expected, IReadOnlyList<string> remaining)
        {
            if (Busy)
                return new(FileClipboardStatus.Busy);
            if (_current is null || !expected.Matches(_current))
                return new(FileClipboardStatus.Changed);
            if (FailAfterClear)
            {
                _current = null;
                return new(FileClipboardStatus.Cleared, ObservedVersion: Version);
            }
            if (remaining.Count > 0)
                return Publish(remaining, FileOperationKind.Move);

            _current = null;
            return new(FileClipboardStatus.Success);
        }
    }

    private static BatchOperationSnapshot CreateSnapshot(
        FileOperationKind kind,
        string srcDir,
        string? dstDir,
        params (string Path, bool IsDirectory)[] items)
    {
        var entries = items.Select(i => new DirectoryEntry(Path.GetFileName(i.Path), i.IsDirectory)).ToArray();
        var listing = new DirectoryListing([.. entries]);
        var posted = new Queue<Action>();
        using var session = new NavigationSession(srcDir, (_, _) => listing);
        session.Resize(20);
        session.StartAsync(posted.Enqueue, () => { }).GetAwaiter().GetResult();
        while (posted.Count > 0) posted.Dequeue()();
        session.ExecuteAsync(NavigationCommand.MarkAll).GetAwaiter().GetResult();

        return kind is FileOperationKind.Copy or FileOperationKind.Move
            ? FileOperationWorkflow.PlanTransfer(session, kind).Batch!.Prepare() with { BaseDestinationDirectory = dstDir }
            : FileOperationWorkflow.PlanDeletion(session, kind, recycleAvailable: true).Batch!.Prepare();
    }

    public void Dispose() => _temp.Dispose();

    private sealed class InterceptingFileOperations(
        FileSystemOperations inner,
        Action<string, string> onAfterCopy) : IFileOperations
    {
        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory) => inner.GetSourceIdentity(path, isDirectory);
        public PathProbeKind ProbePath(string path) => inner.ProbePath(path);
        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string sourcePath, bool expectedIsDirectory, string destinationPath, CancellationToken token) =>
            inner.ValidateTransferTarget(kind, sourcePath, expectedIsDirectory, destinationPath, token);
        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => inner.Rename(s, n, d, t);
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => inner.CreateEmptyFile(p, f, t);
        public FileOperationResult CreateDirectory(string p, string f, CancellationToken t) => inner.CreateDirectory(p, f, t);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, CancellationToken t) =>
            Copy(s, d, r, null, null, t);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, bool? expectedIsDirectory, FileIdentityToken? expectedSource, CancellationToken t)
        {
            var res = inner.Copy(s, d, r, expectedIsDirectory, expectedSource, t);
            onAfterCopy(s, d);
            return res;
        }
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, CancellationToken t) => inner.Move(s, d, r, t);
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, bool? isDirectory, FileIdentityToken? identity, CancellationToken t) =>
            inner.Move(s, d, r, isDirectory, identity, t);
        public FileOperationResult PrepareDeletion(string p, bool d, FileOperationKind k, CancellationToken t) => inner.PrepareDeletion(p, d, k, t);
        public FileOperationResult DeletePermanently(DeletionTarget target, Action<FileOperationProgress> r, CancellationToken t) => inner.DeletePermanently(target, r, t);
    }

    private sealed class CrossVolumeMoveTestOps(FileSystemOperations inner, Action<string> beforeVerification) : IFileOperations
    {
        public FileIdentityToken? GetSourceIdentity(string path, bool isDirectory) => inner.GetSourceIdentity(path, isDirectory);
        public PathProbeKind ProbePath(string path) => inner.ProbePath(path);
        public TransferPrecheckResult ValidateTransferTarget(FileOperationKind kind, string sourcePath, bool expectedIsDirectory, string destinationPath, CancellationToken token) =>
            inner.ValidateTransferTarget(kind, sourcePath, expectedIsDirectory, destinationPath, token);
        public FileOperationResult Rename(string s, string n, bool d, CancellationToken t) => inner.Rename(s, n, d, t);
        public FileOperationResult CreateEmptyFile(string p, string f, CancellationToken t) => inner.CreateEmptyFile(p, f, t);
        public FileOperationResult CreateDirectory(string p, string f, CancellationToken t) => inner.CreateDirectory(p, f, t);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, CancellationToken t) => inner.Copy(s, d, r, t);
        public FileOperationResult Copy(string s, string d, Action<FileOperationProgress> r, bool? isDirectory, FileIdentityToken? identity, CancellationToken t) =>
            inner.Copy(s, d, r, isDirectory, identity, t);
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, CancellationToken t) =>
            Move(s, d, r, false, null, t);
        public FileOperationResult Move(string s, string d, Action<FileOperationProgress> r, bool? expectedIsDirectory, FileIdentityToken? expectedSource, CancellationToken t)
        {
            return MoveEngine.ExecuteCrossVolumeMove(
                s,
                d,
                expectedIsDirectory ?? false,
                r,
                t,
                beforeVerificationHook: _ => beforeVerification(s));
        }
        public FileOperationResult PrepareDeletion(string p, bool d, FileOperationKind k, CancellationToken t) => inner.PrepareDeletion(p, d, k, t);
        public FileOperationResult DeletePermanently(DeletionTarget target, Action<FileOperationProgress> r, CancellationToken t) => inner.DeletePermanently(target, r, t);
    }
}
