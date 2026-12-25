using System.Diagnostics;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public class DeleteAndRecycleTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();
    private DeletionTarget Prepare(string path, bool directory = false, FileOperationKind kind = FileOperationKind.DeletePermanently)
    {
        var result = _ops.PrepareDeletion(path, directory, kind, CancellationToken.None);
        result.Succeeded.Should().BeTrue();
        return result.PreparedDeletion!;
    }

    [Fact]
    public void Win32PathHelper_PreservesVerbatimTrailingDotAndSpaceSegments()
    {
        var dir = _temp.RootPath;
        Win32PathHelper.ToExtendedPath(Path.Combine(dir, "a")).Should().Be($@"\\?\{dir}\a");
        Win32PathHelper.ToExtendedPath(Path.Combine(dir, "a.")).Should().Be($@"\\?\{dir}\a.");
        Win32PathHelper.ToExtendedPath(Path.Combine(dir, "a ")).Should().Be($@"\\?\{dir}\a ");
        Win32PathHelper.ToExtendedPath($@"{dir}\dir.\a.").Should().Be($@"\\?\{dir}\dir.\a.");
    }

    [Theory]
    [InlineData("dir.")]
    [InlineData("dir ")]
    public async Task Navigation_OpenExpandAndCreateFolderUseSameExactDirectory(string name)
    {
        var plain = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "dir")).FullName;
        File.WriteAllText(Path.Combine(plain, "plain-only"), "");
        var exact = Path.Combine(_temp.RootPath, name);
        var extended = Win32PathHelper.ToExtendedPath(exact);
        Directory.CreateDirectory(extended);
        File.WriteAllText(Path.Combine(extended, "exact-only"), "");

        using var session = new NavigationSession(_temp.RootPath, DirectoryReader.Read);
        session.Resize(10);
        await session.StartAsync(action => action(), () => { });
        if (session.Active.SelectedEntry!.Value.Entry.Name != name)
            await session.ExecuteAsync(NavigationCommand.Down);
        await session.ExecuteAsync(NavigationCommand.Expand);
        session.Active.EntryAt(session.Active.Cursor!.Value + 1).FullPath.Should().Be(Path.Combine(exact, "exact-only"));
        await session.ExecuteAsync(NavigationCommand.Open);
        var selected = session.Active.SelectedEntry!.Value;
        selected.FullPath.Should().Be(Path.Combine(exact, "exact-only"));
        var result = _ops.CreateDirectory(selected.ParentPath, "created", CancellationToken.None);
        result.Succeeded.Should().BeTrue();
        await session.RefreshAfterOperationAsync(result.RefreshPlan! with { OriginAnchor = session.Active.CaptureAnchor() });

        session.Active.SelectedEntry!.Value.FullPath.Should().Be(Path.Combine(exact, "created"));
        Directory.Exists(Path.Combine(extended, "created")).Should().BeTrue();
        Directory.GetFileSystemEntries(plain).Should().Equal(Path.Combine(plain, "plain-only"));
    }

    [Fact]
    public void DeleteAndRename_TargetExactVerbatimNeighborWithoutTouchingSiblings()
    {
        var baseDir = _temp.RootPath;
        var filePlain = Path.Combine(baseDir, "a");
        var fileDot = Path.Combine(baseDir, "a.");
        var fileSpace = Path.Combine(baseDir, "a ");

        File.WriteAllText(@"\\?\" + filePlain, "plain");
        File.WriteAllText(@"\\?\" + fileDot, "dot");
        File.WriteAllText(@"\\?\" + fileSpace, "space");
        _temp.TrackVerbatimEntry(@"\\?\" + fileDot);
        _temp.TrackVerbatimEntry(@"\\?\" + fileSpace);

        // Deleting "a." MUST delete ONLY "a." and leave "a" and "a " intact!
        var delDot = _ops.DeletePermanently(Prepare(fileDot), _ => { }, CancellationToken.None);
        delDot.Succeeded.Should().BeTrue();
        File.Exists(@"\\?\" + fileDot).Should().BeFalse();
        File.ReadAllText(@"\\?\" + filePlain).Should().Be("plain");
        File.ReadAllText(@"\\?\" + fileSpace).Should().Be("space");

        // Folder with trailing dot and file with trailing dot: rename targets exact file!
        var dotDir = Path.Combine(baseDir, "dir.");
        var nestedDot = Path.Combine(dotDir, "b.");
        Directory.CreateDirectory(@"\\?\" + dotDir);
        File.WriteAllText(@"\\?\" + nestedDot, "nested-dot");
        _temp.TrackVerbatimEntry(@"\\?\" + dotDir);
        _temp.TrackVerbatimEntry(@"\\?\" + nestedDot);

        var renameResult = _ops.Rename(nestedDot, "b_clean.txt", isDirectory: false, CancellationToken.None);
        renameResult.Succeeded.Should().BeTrue();
        File.Exists(@"\\?\" + nestedDot).Should().BeFalse();
        File.ReadAllText(@"\\?\" + Path.Combine(dotDir, "b_clean.txt")).Should().Be("nested-dot");
        _temp.TrackVerbatimEntry(@"\\?\" + Path.Combine(dotDir, "b_clean.txt"));

        // Recycle Bin refuses trailing dot/space path before invoking Shell!
        var shellCalled = false;
        var recycleSpace = WindowsRecycleBin.RecycleInternal(new DeletionTarget(fileSpace, false, 0, 0), CancellationToken.None, out _, (_, _, _, _) =>
        {
            shellCalled = true;
            return (FileOperationResult.Success(FileOperationKind.Recycle), null);
        });
        shellCalled.Should().BeFalse();
        recycleSpace.Succeeded.Should().BeFalse();
        recycleSpace.ErrorCode.Should().Be(FileOperationErrorCode.RecycleBinUnavailable);
        File.ReadAllText(@"\\?\" + fileSpace).Should().Be("space");
    }

    [Fact]
    public void Recycle_RejectsUncPathImmediatelyWithoutTouchingNetworkOrShell()
    {
        var shellCalled = false;
        var result = WindowsRecycleBin.RecycleInternal(
            new DeletionTarget(@"\\nonexistent-twyx-host\share\file.txt", false, 0, 0),
            CancellationToken.None,
            out _,
            (_, _, _, _) =>
            {
                shellCalled = true;
                return (FileOperationResult.Success(FileOperationKind.Recycle), null);
            });

        shellCalled.Should().BeFalse();
        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.RecycleBinUnavailable);
    }

    [Fact(Skip = "Opt-in host Recycle Bin test; run explicitly in an isolated environment where Recycle Bin is enabled.")]
    public void Recycle_RealHostRecycleBinMovesAndRestoresUniqueTempItems()
    {
        var file = Path.Combine(_temp.RootPath, $"recycle-test-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "recoverable payload");

        var fileResult = WindowsRecycleBin.RecycleInternal(Prepare(file, kind: FileOperationKind.Recycle), CancellationToken.None, out var fileHandle);
        fileResult.Succeeded.Should().BeTrue();
        File.Exists(file).Should().BeFalse();
        fileHandle.Should().NotBeNull();
        fileHandle!.RecycledFileSystemPath.Should().Contain("$Recycle.Bin");

        WindowsRecycleBin.TryRestoreRecycledItem(fileHandle).Should().BeTrue();
        File.ReadAllText(file).Should().Be("recoverable payload");
    }

    [Fact]
    public void DeletePermanently_RemovesNestedTreeReportsProgressAndStopsSafelyOnCancel()
    {
        var dir = Path.Combine(_temp.RootPath, "perm-tree");
        Directory.CreateDirectory(Path.Combine(dir, "a", "b"));
        Directory.CreateDirectory(Path.Combine(dir, "empty"));
        File.WriteAllText(Path.Combine(dir, "a", "f1.txt"), "1");
        File.WriteAllText(Path.Combine(dir, "a", "b", "f2.txt"), "2");

        var progress = new List<FileOperationProgress>();
        var result = _ops.DeletePermanently(Prepare(dir, true), progress.Add, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.DeletedCount.Should().Be(6);
        result.RefreshPlan!.AffectedDirectories.Should().Equal(_temp.RootPath);
        result.RefreshPlan.DeletedPath.Should().Be(dir);
        result.RefreshPlan.DeletedPaths.Should().BeNull();
        Directory.Exists(dir).Should().BeFalse();
        progress.Should().Contain(p => p.Phase == FileOperationPhase.Deleting && p.TotalItems == 6);

        var cancelDir = Path.Combine(_temp.RootPath, "cancel-tree");
        Directory.CreateDirectory(cancelDir);
        for (var i = 0; i < 6; i++)
            File.WriteAllText(Path.Combine(cancelDir, $"f{i}.txt"), "x");

        using var cts = new CancellationTokenSource();
        var cancelled = _ops.DeletePermanently(Prepare(cancelDir, true), p =>
        {
            if (p.Phase == FileOperationPhase.Deleting && p.ItemsProcessed >= 2)
                cts.Cancel();
        }, cts.Token);

        cancelled.Succeeded.Should().BeFalse();
        cancelled.Cancelled.Should().BeTrue();
        cancelled.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        cancelled.DeletedCount.Should().Be(2);
        cancelled.StoppedPath.Should().NotBeNullOrEmpty();
        cancelled.RefreshPlan!.AffectedDirectories.Should().Contain(cancelDir);
        Directory.Exists(cancelDir).Should().BeTrue();
    }

    [Theory]
    [InlineData(FileOperationKind.DeletePermanently, true)]
    [InlineData(FileOperationKind.DeletePermanently, false)]
    [InlineData(FileOperationKind.Recycle, true)]
    [InlineData(FileOperationKind.Recycle, false)]
    public void Deletion_RejectsReplacementAfterConfirmationBeforeScanningOrShell(FileOperationKind kind, bool directory)
    {
        var path = Path.Combine(_temp.RootPath, "item");
        File.WriteAllText(path, "original");
        var target = Prepare(path, kind: kind);
        File.Move(path, path + ".old");
        if (directory)
            Directory.CreateDirectory(path);
        var replacement = directory ? Path.Combine(path, "child") : path;
        File.WriteAllText(replacement, "keep");

        var result = kind == FileOperationKind.Recycle
            ? WindowsRecycleBin.RecycleInternal(target, CancellationToken.None, out _, (_, _, _, _) => throw new InvalidOperationException())
            : _ops.DeletePermanently(target, _ => throw new InvalidOperationException(), CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        result.RefreshPlan!.AffectedDirectories.Should().Contain(_temp.RootPath);
        File.ReadAllText(replacement).Should().Be("keep");
    }

    [Fact]
    public void PrepareDeletion_RejectsDirectoryWhenPanelShowsFile()
    {
        var path = Directory.CreateDirectory(Path.Combine(_temp.RootPath, "folder")).FullName;
        var result = _ops.PrepareDeletion(path, false, FileOperationKind.DeletePermanently, CancellationToken.None);

        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        result.PreparedDeletion.Should().BeNull();
    }

    [Fact]
    public void DeletePermanently_StopsWithoutDeletingWhenFileReplacedBetweenScanAndDelete()
    {
        var target = Path.Combine(_temp.RootPath, "swap-me.txt");
        File.WriteAllText(target, "original");

        var result = DeleteEngine.ExecuteDeletePermanently(
            Prepare(target),
            _ => { },
            CancellationToken.None,
            beforeDeleteHookForTest: () =>
            {
                File.Delete(target);
                File.WriteAllText(target, "brand new replacement");
            });

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.VerificationMismatch);
        File.ReadAllText(target).Should().Be("brand new replacement");
    }

    [Fact]
    public void DeletePermanently_StopsWithoutDeletingWhenParentSwappedForJunctionBetweenScanAndDelete()
    {
        var tree = Path.Combine(_temp.RootPath, "tree-swap");
        var sub = Path.Combine(tree, "sub");
        Directory.CreateDirectory(sub);
        var childFile = Path.Combine(sub, "victim.txt");
        File.WriteAllText(childFile, "original");

        var outside = Path.Combine(_temp.RootPath, "outside-precious");
        Directory.CreateDirectory(outside);
        var outsideVictim = Path.Combine(outside, "victim.txt");
        File.WriteAllText(outsideVictim, "precious outside file");

        var result = DeleteEngine.ExecuteDeletePermanently(
            Prepare(tree, true),
            _ => { },
            CancellationToken.None,
            beforeDeleteHookForTest: () =>
            {
                // Remove real sub and replace it with a junction pointing outside!
                File.Delete(childFile);
                Directory.Delete(sub);
                using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{sub}\" \"{outside}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                })!;
                proc.WaitForExit();
                _temp.TrackJunction(sub);
            });

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);
        File.ReadAllText(outsideVictim).Should().Be("precious outside file");
    }

    [Fact]
    public void DeletePermanently_RejectsReadOnlyBeforeDeletingAnything()
    {
        var dir = Path.Combine(_temp.RootPath, "ro-tree");
        Directory.CreateDirectory(dir);
        var normal = Path.Combine(dir, "normal.txt");
        var ro = Path.Combine(dir, "protected.txt");
        File.WriteAllText(normal, "keep");
        File.WriteAllText(ro, "ro");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        _temp.TrackReadOnlyFile(ro);

        var result = _ops.DeletePermanently(Prepare(dir, true), _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.ReadOnlyProtected);
        result.SourcePath.Should().Be(ro);
        File.Exists(normal).Should().BeTrue();
        File.Exists(ro).Should().BeTrue();
    }

    [Fact]
    public void Operations_RejectDirectoryJunctionWithoutTouchingJunctionOrTarget()
    {
        var target = Path.Combine(_temp.RootPath, "real-target");
        var junction = Path.Combine(_temp.RootPath, "my-junction");
        Directory.CreateDirectory(target);
        var payload = Path.Combine(target, "precious.txt");
        File.WriteAllText(payload, "do not touch");

        using (var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!)
        {
            proc.WaitForExit();
            proc.ExitCode.Should().Be(0);
        }

        _temp.TrackJunction(junction);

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

    public void Dispose() => _temp.Dispose();
}
