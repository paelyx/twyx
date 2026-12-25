using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public class MoveOperationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"twyx-move-{Guid.NewGuid():N}");
    private readonly List<string> _extraRoots = [];
    private readonly FileSystemOperations _ops = new();

    public MoveOperationTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Move_SameVolumeMovesFileAndDirectoryWithoutOverwrite()
    {
        var srcFile = Path.Combine(_root, "doc.txt");
        var dstDir = Path.Combine(_root, "dest");
        Directory.CreateDirectory(dstDir);
        File.WriteAllText(srcFile, "hello");

        var dstFile = Path.Combine(dstDir, "doc.txt");
        var result = _ops.Move(srcFile, dstFile, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Detail);
        File.Exists(srcFile).Should().BeFalse();
        File.ReadAllText(dstFile).Should().Be("hello");

        // Conflict preserves both
        var conflictSrc = Path.Combine(_root, "other.txt");
        File.WriteAllText(conflictSrc, "other");
        var conflict = _ops.Move(conflictSrc, dstFile, _ => { }, CancellationToken.None);
        conflict.Succeeded.Should().BeFalse();
        conflict.ErrorCode.Should().Be(FileOperationErrorCode.NameAlreadyExists);
        File.ReadAllText(conflictSrc).Should().Be("other");
        File.ReadAllText(dstFile).Should().Be("hello");
    }

    [Fact]
    public void CrossVolumeMove_VerifiesAndDeletesOriginalsIncludingAlternateDataStreams()
    {
        var srcDir = Path.Combine(_root, "xvol-src");
        var emptySub = Path.Combine(srcDir, "empty");
        Directory.CreateDirectory(emptySub);
        var file = Path.Combine(srcDir, "data.txt");
        File.WriteAllText(file, "main stream payload");
        File.WriteAllText(file + ":meta", "ads metadata");

        var dstDir = Path.Combine(_root, "xvol-dst");
        var phases = new List<FileOperationPhase>();
        var result = MoveEngine.ExecuteCrossVolumeMove(srcDir, dstDir, isDirectory: true, p => phases.Add(p.Phase), CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Detail);
        Directory.Exists(srcDir).Should().BeFalse();
        Directory.Exists(Path.Combine(dstDir, "empty")).Should().BeTrue();
        File.ReadAllText(Path.Combine(dstDir, "data.txt")).Should().Be("main stream payload");
        File.ReadAllText(Path.Combine(dstDir, "data.txt") + ":meta").Should().Be("ads metadata");
        phases.Should().Contain(FileOperationPhase.Verifying);
        phases.Should().Contain(FileOperationPhase.RemovingOriginals);
    }

    [Fact]
    public void CrossVolumeMove_DetectsModifiedDataWithSameSizeAndTimestampAndPreservesBoth()
    {
        var src = Path.Combine(_root, "tamper.bin");
        var dst = Path.Combine(_root, "tamper-dst.bin");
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
                // Modify content while keeping EXACT same length and LastWriteTimeUtc!
                File.WriteAllText(src, "XXXX-YYYY-ZZZZ");
                File.SetLastWriteTimeUtc(src, originalTime);
            });

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        File.ReadAllText(src).Should().Be("XXXX-YYYY-ZZZZ");
        File.ReadAllText(dst).Should().Be("AAAA-BBBB-CCCC");
        result.RemainingPaths.Should().Contain(src);
    }

    [Fact]
    public void CrossVolumeMove_DetectsReplacedFileIdentityAndPreservesBoth()
    {
        var src = Path.Combine(_root, "replace.txt");
        var dst = Path.Combine(_root, "replace-dst.txt");
        File.WriteAllText(src, "same-content");

        var result = MoveEngine.ExecuteCrossVolumeMove(
            src,
            dst,
            isDirectory: false,
            _ => { },
            CancellationToken.None,
            beforeVerificationHook: _ =>
            {
                // Delete and recreate with identical content -> new FileIndex!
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
        var srcDir = Path.Combine(_root, "newfile-src");
        Directory.CreateDirectory(srcDir);
        var origFile = Path.Combine(srcDir, "orig.txt");
        File.WriteAllText(origFile, "original");

        var dstDir = Path.Combine(_root, "newfile-dst");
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
        File.Exists(origFile).Should().BeFalse(); // verified original was removed
        File.ReadAllText(lateFile).Should().Be("brand new"); // late file untouched!
        File.ReadAllText(Path.Combine(dstDir, "orig.txt")).Should().Be("original"); // copy kept!
    }

    [Fact]
    public void CrossVolumeMove_RejectsReadOnlyBeforeAnyChangesAndHandlesLockedAndCancelledCleanup()
    {
        // 1. ReadOnly rejected before copying anything!
        var roSrc = Path.Combine(_root, "ro.txt");
        var roDst = Path.Combine(_root, "ro-dst.txt");
        File.WriteAllText(roSrc, "protected");
        File.SetAttributes(roSrc, FileAttributes.ReadOnly);

        var roResult = MoveEngine.ExecuteCrossVolumeMove(roSrc, roDst, isDirectory: false, _ => { }, CancellationToken.None);
        roResult.Succeeded.Should().BeFalse();
        roResult.ErrorCode.Should().Be(FileOperationErrorCode.ReadOnlyProtected);
        File.Exists(roDst).Should().BeFalse();
        File.SetAttributes(roSrc, FileAttributes.Normal);

        // 2. Locked source during cleanup -> partial result, both kept
        var lockSrc = Path.Combine(_root, "locked.txt");
        var lockDst = Path.Combine(_root, "locked-dst.txt");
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

        // 3. Cancellation during verification -> stops safely, preserves published copy & original
        var cancelSrc = Path.Combine(_root, "cancel.bin");
        var cancelDst = Path.Combine(_root, "cancel-dst.bin");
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
    public void Move_RealCrossVolumeBetweenAvailableDrivesSucceeds()
    {
        // Only runs real cross-volume if a second writable NTFS drive exists (e.g. F:\ while Temp is on C:\)
        var tempDrive = Path.GetPathRoot(_root)!;
        var secondDrive = Path.GetPathRoot(AppContext.BaseDirectory);
        if (string.IsNullOrEmpty(secondDrive) ||
            string.Equals(tempDrive, secondDrive, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var otherRoot = Path.Combine(secondDrive, $"twyx-xvol-test-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(otherRoot);
            _extraRoots.Add(otherRoot);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        var src = Path.Combine(_root, "cross-drive.bin");
        var payload = new byte[256 * 1024];
        Random.Shared.NextBytes(payload);
        File.WriteAllBytes(src, payload);

        var dst = Path.Combine(otherRoot, "cross-drive.bin");
        var result = _ops.Move(src, dst, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Detail);
        File.Exists(src).Should().BeFalse();
        File.ReadAllBytes(dst).Should().Equal(payload);
    }

    public void Dispose()
    {
        foreach (var dir in _extraRoots.Append(_root))
        {
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
