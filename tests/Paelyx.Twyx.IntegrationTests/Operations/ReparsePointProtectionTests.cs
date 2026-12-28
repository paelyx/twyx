using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Delete;
using Paelyx.Twyx.FileSystem.Operations.Move;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class ReparsePointProtectionTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

    [Theory]
    [InlineData(0x9000001Au, true)] // CLOUD
    [InlineData(0x9000F01Au, true)] // CLOUD_F
    [InlineData(0x80000017u, true)] // WOF
    [InlineData(0xA0000003u, false)] // MOUNT_POINT
    [InlineData(0xA000000Cu, false)] // SYMLINK
    [InlineData(0u, false)]
    public void ReparseEntry_RequiresKnownTransparentTag(uint tag, bool supported)
    {
        var entry = new Win32FindDataW
        {
            dwFileAttributes = Win32Constants.FileAttributeReparsePoint,
            dwReserved0 = tag
        };

        ReparsePointInspector.IsUnsupportedReparseEntry(in entry).Should().Be(!supported);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReparseHandle_RejectsMissingPathOrLookupWithoutTag(bool replaceWithDirectory)
    {
        var target = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "target")).FullName;
        var junction = Path.Combine(_temp.RootPath, "junction");
        _temp.CreateJunction(junction, target);
        FileIdentity.TryGet(junction, out var id).Should().BeTrue();
        Directory.Delete(junction);
        if (replaceWithDirectory)
            Directory.CreateDirectory(junction);

        DirectoryGuard.IsSupported(junction, id).Should().BeFalse();
    }

    [Fact]
    public void VerifiedDelete_RejectsJunctionEvenWhenIdentityMatchesPlan()
    {
        var target = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "target")).FullName;
        var junction = Path.Combine(_temp.RootPath, "junction");
        _temp.CreateJunction(junction, target);
        FileIdentity.TryGet(junction, out var id).Should().BeTrue();
        FileIdentity.TryGet(_temp.RootPath, out var parentId).Should().BeTrue();
        var item = new DeletePlanItem(junction, _temp.RootPath, true, id, parentId);

        var deleted = VerifiedItemDeleter.TryDelete(item, out var error, out _, out var invalidated);

        deleted.Should().BeFalse();
        invalidated.Should().BeFalse();
        error.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);
        Directory.Exists(junction).Should().BeTrue();
        Directory.Exists(target).Should().BeTrue();
    }

    [Fact]
    public void Operations_RejectDirectoryJunctionWithoutTouchingJunctionOrTarget()
    {
        var target = Path.Combine(_temp.RootPath, "real-target");
        var junction = Path.Combine(_temp.RootPath, "my-junction");
        Directory.CreateDirectory(target);
        var payload = Path.Combine(target, "precious.txt");
        File.WriteAllText(payload, "do not touch");

        _temp.CreateJunction(junction, target);

        _ops.Copy(junction, Path.Combine(_temp.RootPath, "j-copy"), _ => { }, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.Move(junction, Path.Combine(_temp.RootPath, "j-move"), _ => { }, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.Rename(junction, "j-renamed", isDirectory: true, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.PrepareDeletion(junction, true, FileOperationKind.DeletePermanently, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        _ops.PrepareDeletion(junction, true, FileOperationKind.Recycle, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        Directory.Exists(junction).Should().BeTrue();
        File.ReadAllText(payload).Should().Be("do not touch");
    }

    [Theory]
    [InlineData("junction", false, 2)]
    [InlineData("directory", false, 2)]
    [InlineData("junction", false, 3)]
    [InlineData("directory", false, 3)]
    [InlineData("file", false, 3)]
    [InlineData("junction", true, 3)]
    [InlineData("directory", true, 3)]
    [InlineData("file", true, 3)]
    public void Transfer_RejectsSubstitutionBeforeTraversalOrAfterLastScanReport(string replacement, bool move, int replaceAfterItems)
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "other")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dest")).FullName;
        var target = Path.Combine(dest, "copy");
        var sample = Path.Combine(sub, "sample");
        File.WriteAllText(sample, "first");
        File.WriteAllText(Path.Combine(other, "sample"), "other");

        void Replace(FileOperationProgress progress)
        {
            if (progress.Phase != FileOperationPhase.Scanning || progress.TotalItems != replaceAfterItems)
                return;

            if (replacement == "file")
            {
                File.Move(sample, sample + ".old");
                File.WriteAllText(sample, "other");
                return;
            }

            Directory.Move(sub, sub + ".old");
            if (replacement == "junction")
                _temp.CreateJunction(sub, other);
            else
                Directory.Move(other, sub);
        }

        var result = move
            ? MoveEngine.ExecuteCrossVolumeMove(src, target, true, Replace, CancellationToken.None)
            : _ops.Copy(src, target, Replace, CancellationToken.None);

        result.SourceInvalidated.Should().BeFalse();
        result.ErrorCode.Should().Be(replacement == "junction"
            ? FileOperationErrorCode.UnsupportedReparsePoint
            : FileOperationErrorCode.VerificationMismatch);
        Directory.EnumerateFileSystemEntries(dest).Should().BeEmpty();
        File.ReadAllText(replacement == "file" ? sample + ".old" : Path.Combine(sub + ".old", "sample")).Should().Be("first");
        File.ReadAllText(sample).Should().Be("other");
    }

    [Fact]
    public void Copy_PinsSourceDirectoriesWhileTransferringFile()
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        var dest = Path.Combine(_temp.RootPath, "copy");
        File.WriteAllText(Path.Combine(sub, "file"), "first");
        var attempted = false;
        var moved = false;

        var result = _ops.Copy(src, dest, progress =>
        {
            if (progress.Phase != FileOperationPhase.Copying || attempted)
                return;
            attempted = true;
            try
            {
                Directory.Move(sub, sub + ".old");
                moved = true;
            }
            catch (IOException)
            {
                // Windows refuses the rename while the directory is open without shared delete.
            }
        }, CancellationToken.None);

        attempted.Should().BeTrue();
        moved.Should().BeFalse();
        result.Succeeded.Should().BeTrue();
        File.ReadAllText(Path.Combine(dest, "sub", "file")).Should().Be("first");
        Directory.Move(sub, sub + ".old");
    }

    [Fact]
    public void Copy_RejectsJunctionAboveDestinationParentInsideSource()
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var inside = Directory.CreateDirectory(Path.Combine(src, "inside")).FullName;
        var alias = Path.Combine(_temp.RootPath, "alias");
        _temp.CreateJunction(alias, src);

        var result = _ops.Copy(src, Path.Combine(alias, "inside", "copy"), _ => { }, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);
        Directory.EnumerateFileSystemEntries(inside).Should().BeEmpty();
    }

    [Theory]
    [InlineData("sub")]
    [InlineData(@"parent\sub")]
    public void Delete_RejectsJunctionAncestorAtPreparationAndBeforeFirstDeletion(string relative)
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var moved = src + ".moved";
        var sub = Path.Combine(src, relative);
        Directory.CreateDirectory(Path.Combine(sub, "empty"));
        File.WriteAllText(Path.Combine(sub, "file"), "keep");
        var prepared = _ops.PrepareDeletion(sub, true, FileOperationKind.DeletePermanently, CancellationToken.None);

        var result = DeleteEngine.ExecuteDeletePermanently(prepared.PreparedDeletion!, _ => { }, CancellationToken.None, () =>
        {
            Directory.Move(src, moved);
            _temp.CreateJunction(src, moved);
        });

        result.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);
        result.DeletedCount.Should().Be(0);
        var retry = _ops.PrepareDeletion(sub, true, FileOperationKind.DeletePermanently, CancellationToken.None);
        retry.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);
        retry.PreparedDeletion.Should().BeNull();
        Directory.Exists(Path.Combine(moved, relative, "empty")).Should().BeTrue();
        File.ReadAllText(Path.Combine(moved, relative, "file")).Should().Be("keep");
    }

    [Theory]
    [InlineData(false, "junction")]
    [InlineData(true, "junction")]
    [InlineData(false, "replacement")]
    [InlineData(true, "replacement")]
    [InlineData(false, "extra")]
    public void Transfer_RejectsChangesInsideStagingBeforePublication(bool move, string change)
    {
        var src = Path.Combine(_temp.RootPath, "src");
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "other")).FullName;
        var target = Path.Combine(_temp.RootPath, "copy");
        File.WriteAllText(Path.Combine(src, "top"), "first");
        File.WriteAllText(Path.Combine(sub, "test"), "second");
        string? modified = null;

        void Replace(FileOperationProgress progress)
        {
            if (progress.Phase != FileOperationPhase.Copying || modified is not null ||
                progress.CurrentItemName != (change == "junction" ? "top" : "test"))
                return;

            var staging = Directory.EnumerateDirectories(_temp.RootPath, "~twyx-*.tmp").Single();
            if (change == "junction")
            {
                modified = Path.Combine(staging, "sub");
                Directory.Move(modified, Path.Combine(_temp.RootPath, "saved"));
                _temp.CreateJunction(modified, other);
            }
            else
            {
                modified = Path.Combine(staging, change == "replacement" ? "top" : "extra");
                if (change == "replacement")
                    File.Move(modified, Path.Combine(_temp.RootPath, "saved"));
                File.WriteAllText(modified, "foreign");
            }
        }

        var result = move
            ? MoveEngine.ExecuteCrossVolumeMove(src, target, true, Replace, CancellationToken.None)
            : _ops.Copy(src, target, Replace, CancellationToken.None);

        modified.Should().NotBeNull();
        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        result.CleanupFailedPath.Should().NotBeNull();
        Directory.Exists(target).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(other).Should().BeEmpty();
        if (change != "junction")
            File.ReadAllText(modified!).Should().Be("foreign");
        File.ReadAllText(Path.Combine(src, "top")).Should().Be("first");
        File.ReadAllText(Path.Combine(sub, "test")).Should().Be("second");
    }

    [Theory]
    [InlineData("")]
    [InlineData("child")]
    public void CreateAndRename_RejectJunctionInParentChain(string relative)
    {
        var target = Path.Combine(_temp.RootPath, "target");
        var real = Directory.CreateDirectory(Path.Combine(target, relative)).FullName;
        var original = Path.Combine(real, "old");
        File.WriteAllText(original, "keep");
        var alias = Path.Combine(_temp.RootPath, "alias");
        _temp.CreateJunction(alias, target);
        var parent = Path.Combine(alias, relative);

        _ops.CreateEmptyFile(parent, "file", CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);
        _ops.CreateDirectory(parent, "folder", CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);
        _ops.Rename(Path.Combine(parent, "old"), "new", false, CancellationToken.None)
            .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

        Directory.EnumerateFileSystemEntries(real).Should().Equal(original);
        File.ReadAllText(original).Should().Be("keep");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossVolumeMove_StopsBeforeDeletingThroughJunctionAppearingDuringRemoval(bool replaceDestination)
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        var dst = Path.Combine(_temp.RootPath, "dst");
        var saved = Path.Combine(_temp.RootPath, "saved");
        File.WriteAllText(Path.Combine(src, "first"), "one");
        File.WriteAllText(Path.Combine(sub, "second"), "two");
        var replaced = false;

        var result = MoveEngine.ExecuteCrossVolumeMove(src, dst, isDirectory: true, progress =>
        {
            if (replaced || progress.Phase != FileOperationPhase.RemovingOriginals || progress.ItemsProcessed != 1)
                return;

            replaced = true;
            var targetSub = replaceDestination ? Path.Combine(dst, "sub") : sub;
            Directory.Move(targetSub, saved);
            _temp.CreateJunction(targetSub, saved);
        }, CancellationToken.None);

        replaced.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.MoveStopReason.Should().Be(MoveStopReason.VerificationFailed);
        result.DeletedCount.Should().Be(1);
        File.ReadAllText(Path.Combine(saved, "second")).Should().Be("two");
        File.ReadAllText(Path.Combine(replaceDestination ? sub : Path.Combine(dst, "sub"), "second")).Should().Be("two");
    }

    [Fact]
    public void CrossVolumeMove_StopsBeforeRemovingNestedDirectoryThroughJunction()
    {
        var src = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "src")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        Directory.CreateDirectory(Path.Combine(sub, "nested"));
        var dst = Path.Combine(_temp.RootPath, "dst");
        var saved = Path.Combine(_temp.RootPath, "saved");
        File.WriteAllText(Path.Combine(src, "first"), "one");
        var replaced = false;

        var result = MoveEngine.ExecuteCrossVolumeMove(src, dst, isDirectory: true, progress =>
        {
            if (replaced || progress.Phase != FileOperationPhase.RemovingOriginals || progress.ItemsProcessed != 1)
                return;

            replaced = true;
            Directory.Move(sub, saved);
            _temp.CreateJunction(sub, saved);
        }, CancellationToken.None);

        replaced.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.MoveStopReason.Should().Be(MoveStopReason.RemovalFailed);
        result.DeletedCount.Should().Be(1);
        Directory.Exists(Path.Combine(saved, "nested")).Should().BeTrue();
        Directory.Exists(Path.Combine(dst, "sub", "nested")).Should().BeTrue();
    }

    [Fact]
    public void CrossVolumeMove_StopsWhenSourceParentBecomesJunctionBeforeVerification()
    {
        var parent = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "parent")).FullName;
        var src = Directory.CreateDirectory(Path.Combine(parent, "src")).FullName;
        var dst = Path.Combine(_temp.RootPath, "dst");
        var saved = Path.Combine(_temp.RootPath, "saved");
        File.WriteAllText(Path.Combine(src, "file"), "one");

        var result = MoveEngine.ExecuteCrossVolumeMove(
            src,
            dst,
            isDirectory: true,
            _ => { },
            CancellationToken.None,
            beforeVerificationHook: _ =>
            {
                Directory.Move(parent, saved);
                _temp.CreateJunction(parent, saved);
            });

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        result.MoveStopReason.Should().Be(MoveStopReason.SourceChanged);
        result.DeletedCount.Should().Be(0);
        File.ReadAllText(Path.Combine(saved, "src", "file")).Should().Be("one");
        File.ReadAllText(Path.Combine(dst, "file")).Should().Be("one");
    }

    public void Dispose() => _temp.Dispose();
}
