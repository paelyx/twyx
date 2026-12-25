using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Move;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class MoveOperationTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Fact]
    public void Move_SameVolumeMovesFileAndDirectoryWithoutOverwrite()
    {
        var srcFile = Path.Combine(_temp.RootPath, "doc.txt");
        var dstDir = Path.Combine(_temp.RootPath, "dest");
        Directory.CreateDirectory(dstDir);
        File.WriteAllText(srcFile, "hello");

        var dstFile = Path.Combine(dstDir, "doc.txt");
        var result = _ops.Move(srcFile, dstFile, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.Exists(srcFile).Should().BeFalse();
        File.ReadAllText(dstFile).Should().Be("hello");

        var conflictSrc = Path.Combine(_temp.RootPath, "other.txt");
        File.WriteAllText(conflictSrc, "other");
        var conflict = _ops.Move(conflictSrc, dstFile, _ => { }, CancellationToken.None);
        conflict.Succeeded.Should().BeFalse();
        conflict.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(conflictSrc).Should().Be("other");
        File.ReadAllText(dstFile).Should().Be("hello");
    }

    [Fact]
    public void Move_PreCancelledTokenDoesNotMoveSource()
    {
        var src = Path.Combine(_temp.RootPath, "cancel-before-move.txt");
        var dst = Path.Combine(_temp.RootPath, "moved.txt");
        File.WriteAllText(src, "stay");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        FluentActions.Invoking(() => _ops.Move(src, dst, _ => { }, cts.Token))
            .Should().Throw<OperationCanceledException>();

        File.ReadAllText(src).Should().Be("stay");
        File.Exists(dst).Should().BeFalse();
    }

    [Fact]
    public void CrossVolumeMove_VerifiesAndDeletesOriginalsIncludingAlternateDataStreamsAndEmptyFiles()
    {
        var srcDir = Path.Combine(_temp.RootPath, "xvol-src");
        var emptySub = Path.Combine(srcDir, "empty");
        Directory.CreateDirectory(emptySub);
        var file = Path.Combine(srcDir, "data.txt");
        File.WriteAllText(file, "main stream payload");
        File.WriteAllText(file + ":meta", "ads metadata");
        File.WriteAllBytes(Path.Combine(srcDir, "zero.bin"), []);

        var dstDir = Path.Combine(_temp.RootPath, "xvol-dst");
        var phases = new List<FileOperationPhase>();
        var result = MoveEngine.ExecuteCrossVolumeMove(srcDir, dstDir, isDirectory: true, p => phases.Add(p.Phase), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        Directory.Exists(srcDir).Should().BeFalse();
        Directory.Exists(Path.Combine(dstDir, "empty")).Should().BeTrue();
        File.ReadAllText(Path.Combine(dstDir, "data.txt")).Should().Be("main stream payload");
        File.ReadAllText(Path.Combine(dstDir, "data.txt") + ":meta").Should().Be("ads metadata");
        File.ReadAllBytes(Path.Combine(dstDir, "zero.bin")).Should().BeEmpty();
        phases.Should().Contain(FileOperationPhase.Verifying);
        phases.Should().Contain(FileOperationPhase.RemovingOriginals);
    }

    [Fact]
    public void CrossVolumeMove_RejectsDirectoryWithAlternateDataStreamBeforeWriting()
    {
        var srcDir = Path.Combine(_temp.RootPath, "dir-with-ads");
        Directory.CreateDirectory(srcDir);
        File.WriteAllText(srcDir + ":folderstream", "important folder metadata");

        var dstDir = Path.Combine(_temp.RootPath, "dir-with-ads-dst");
        var result = MoveEngine.ExecuteCrossVolumeMove(srcDir, dstDir, isDirectory: true, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedDirectoryStreams);
        Directory.Exists(srcDir).Should().BeTrue();
        Directory.Exists(dstDir).Should().BeFalse();
        File.ReadAllText(srcDir + ":folderstream").Should().Be("important folder metadata");
    }

    [Fact]
    public void CrossVolumeMove_PreservesOriginalEmptyFolderIfDestinationCopyDisappearsBeforeCleanup()
    {
        var srcDir = Path.Combine(_temp.RootPath, "empty-src");
        Directory.CreateDirectory(srcDir);
        var dstDir = Path.Combine(_temp.RootPath, "empty-dst");

        var result = MoveEngine.ExecuteCrossVolumeMove(
            srcDir,
            dstDir,
            isDirectory: true,
            _ => { },
            CancellationToken.None,
            beforeVerificationHook: _ => Directory.Delete(dstDir));

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.MoveStopReason.Should().Be(MoveStopReason.DestinationMissing);
        result.StoppedPath.Should().Be(dstDir);
        Directory.Exists(srcDir).Should().BeTrue();
    }

    [Fact]
    public void CrossVolumeMove_DetectsModifiedDataWithSameSizeAndTimestampAndPreservesBoth()
    {
        var src = Path.Combine(_temp.RootPath, "tamper.bin");
        var dst = Path.Combine(_temp.RootPath, "tamper-dst.bin");
        File.WriteAllText(src, "AAAA-BBBB-CCCC");
        var originalTime = File.GetLastWriteTimeUtc(src);

        var result = MoveEngine.ExecuteCrossVolumeMove(
            src,
            dst,
            isDirectory: false,
            _ => { },
            CancellationToken.None,
            beforeVerificationHook: _ =>
            {
                File.WriteAllText(src, "XXXX-YYYY-ZZZZ");
                File.SetLastWriteTimeUtc(src, originalTime);
            });

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.MoveStopReason.Should().Be(MoveStopReason.VerificationFailed);
        File.ReadAllText(src).Should().Be("XXXX-YYYY-ZZZZ");
        File.ReadAllText(dst).Should().Be("AAAA-BBBB-CCCC");
        result.RemainingPaths.Should().Contain(src);
    }

    [Fact]
    public void CrossVolumeMove_DetectsReplacedFileIdentityAndPreservesBoth()
    {
        var src = Path.Combine(_temp.RootPath, "replace.txt");
        var dst = Path.Combine(_temp.RootPath, "replace-dst.txt");
        File.WriteAllText(src, "same-content");

        var result = MoveEngine.ExecuteCrossVolumeMove(
            src,
            dst,
            isDirectory: false,
            _ => { },
            CancellationToken.None,
            beforeVerificationHook: _ =>
            {
                File.Delete(src);
                File.WriteAllText(src, "same-content");
            });

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        File.Exists(src).Should().BeTrue();
        File.Exists(dst).Should().BeTrue();
    }

    [Fact]
    public void CrossVolumeMove_PreservesNewlyAppearedFileInSourceDirectory()
    {
        var srcDir = Path.Combine(_temp.RootPath, "newfile-src");
        Directory.CreateDirectory(srcDir);
        var origFile = Path.Combine(srcDir, "orig.txt");
        File.WriteAllText(origFile, "original");

        var dstDir = Path.Combine(_temp.RootPath, "newfile-dst");
        var lateFile = Path.Combine(srcDir, "appeared-later.txt");

        var result = MoveEngine.ExecuteCrossVolumeMove(
            srcDir,
            dstDir,
            isDirectory: true,
            _ => { },
            CancellationToken.None,
            beforeVerificationHook: _ => File.WriteAllText(lateFile, "brand new"));

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.DeletedCount.Should().Be(0);
        result.MoveStopReason.Should().Be(MoveStopReason.SourceChanged);
        File.ReadAllText(origFile).Should().Be("original");
        File.ReadAllText(lateFile).Should().Be("brand new");
        File.ReadAllText(Path.Combine(dstDir, "orig.txt")).Should().Be("original");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossVolumeMove_ChecksEntireDestinationBeforeFirstRemoval(bool replace)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var dst = Path.Combine(_temp.RootPath, "dst");
        File.WriteAllText(Path.Combine(src, "first"), "one");
        File.WriteAllText(Path.Combine(src, "last"), "two");

        var result = MoveEngine.ExecuteCrossVolumeMove(src, dst, true, _ => { }, CancellationToken.None, snapshot =>
        {
            var last = snapshot.Files[^1].DestinationPath;
            File.Move(last, Path.Combine(_temp.RootPath, "saved"));
            if (replace)
                File.WriteAllText(last, "two");
        });

        result.MoveStopReason.Should().Be(replace ? MoveStopReason.DestinationChanged : MoveStopReason.DestinationMissing);
        result.DeletedCount.Should().Be(0);
        File.ReadAllText(Path.Combine(src, "first")).Should().Be("one");
        File.ReadAllText(Path.Combine(src, "last")).Should().Be("two");
    }

    [Fact]
    public void CrossVolumeMove_LeavesNewFileWhenItAppearsAfterFirstRemoval()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var dst = Path.Combine(_temp.RootPath, "dst");
        File.WriteAllText(Path.Combine(src, "original"), "one");
        var late = Path.Combine(src, "late");

        var result = MoveEngine.ExecuteCrossVolumeMove(src, dst, true, p =>
        {
            if (p.Phase == FileOperationPhase.RemovingOriginals && p.ItemsProcessed == 1)
                File.WriteAllText(late, "two");
        }, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.DeletedCount.Should().Be(1);
        result.MoveStopReason.Should().Be(MoveStopReason.RemovalFailed);
        File.ReadAllText(late).Should().Be("two");
        File.ReadAllText(Path.Combine(dst, "original")).Should().Be("one");
    }

    [Fact]
    public void CrossVolumeMove_RejectsReadOnlyBeforeAnyChangesAndHandlesLockedAndCancelledCleanup()
    {
        var roSrc = Path.Combine(_temp.RootPath, "ro.txt");
        var roDst = Path.Combine(_temp.RootPath, "ro-dst.txt");
        File.WriteAllText(roSrc, "protected");
        File.SetAttributes(roSrc, FileAttributes.ReadOnly);
        _temp.TrackReadOnlyFile(roSrc);

        var roResult = MoveEngine.ExecuteCrossVolumeMove(roSrc, roDst, isDirectory: false, _ => { }, CancellationToken.None);
        roResult.Succeeded.Should().BeFalse();
        roResult.ErrorCode.Should().Be(FileOperationErrorCode.ReadOnlyProtected);
        File.Exists(roDst).Should().BeFalse();

        var lockSrc = Path.Combine(_temp.RootPath, "locked.txt");
        var lockDst = Path.Combine(_temp.RootPath, "locked-dst.txt");
        File.WriteAllText(lockSrc, "locked-data");
        FileStream? locker = null;
        try
        {
            var lockResult = MoveEngine.ExecuteCrossVolumeMove(
                lockSrc,
                lockDst,
                isDirectory: false,
                _ => { },
                CancellationToken.None,
                beforeVerificationHook: _ => locker = new FileStream(lockSrc, FileMode.Open, FileAccess.ReadWrite, FileShare.None));

            lockResult.Succeeded.Should().BeFalse();
            lockResult.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
            File.Exists(lockSrc).Should().BeTrue();
            File.ReadAllText(lockDst).Should().Be("locked-data");
        }
        finally
        {
            locker?.Dispose();
        }

        var cancelSrc = Path.Combine(_temp.RootPath, "cancel.bin");
        var cancelDst = Path.Combine(_temp.RootPath, "cancel-dst.bin");
        File.WriteAllBytes(cancelSrc, new byte[512 * 1024]);
        using var cts = new CancellationTokenSource();

        var cancelResult = MoveEngine.ExecuteCrossVolumeMove(
            cancelSrc,
            cancelDst,
            isDirectory: false,
            p =>
            {
                if (p.Phase == FileOperationPhase.Verifying)
                    cts.Cancel();
            },
            cts.Token);

        cancelResult.Succeeded.Should().BeFalse();
        cancelResult.Cancelled.Should().BeTrue();
        cancelResult.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        File.Exists(cancelSrc).Should().BeTrue();
        File.Exists(cancelDst).Should().BeTrue();
    }

    [Fact]
    public void Move_RejectsReplacementAfterValidation()
    {
        var src = Path.Combine(_temp.RootPath, "source");
        var target = Path.Combine(_temp.RootPath, "target");
        File.WriteAllText(src, "original");

        var result = _ops.Move(src, target, progress =>
        {
            if (progress.Phase != FileOperationPhase.Moving)
                return;
            File.Move(src, src + ".saved");
            File.WriteAllText(src, "replacement");
        }, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        File.Exists(target).Should().BeFalse();
        File.ReadAllText(src).Should().Be("replacement");
        File.ReadAllText(src + ".saved").Should().Be("original");
    }

    [Fact]
    public void CrossVolumeMove_RejectsSourceReplacementDuringHandoff()
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var dst = Path.Combine(_temp.RootPath, "dst");
        File.WriteAllText(src, "original");
        FileIdentity.TryGet(src, out var expected).Should().BeTrue();
        File.Move(src, src + ".saved");
        File.WriteAllText(src, "replacement");

        var result = MoveEngine.ExecuteCrossVolumeMove(src, dst, false, _ => { }, CancellationToken.None,
            expectedSource: expected);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        File.Exists(dst).Should().BeFalse();
        File.ReadAllText(src).Should().Be("replacement");
        File.ReadAllText(src + ".saved").Should().Be("original");
    }

    public void Dispose() => _temp.Dispose();
}
