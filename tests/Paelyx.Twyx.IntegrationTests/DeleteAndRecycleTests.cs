using System.Diagnostics;
using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests;

public class DeleteAndRecycleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"twyx-del-{Guid.NewGuid():N}");
    private readonly FileSystemOperations _ops = new();
    private readonly WindowsRecycleBin _recycleBin = new();

    public DeleteAndRecycleTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Recycle_MovesUniqueTempFileAndFolderToWindowsRecycleBinAndCanBeRestored()
    {
        var file = Path.Combine(_root, $"recycle-test-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "recoverable payload");

        var fileResult = WindowsRecycleBin.RecycleInternal(file, CancellationToken.None, out var fileHandle);
        fileResult.Succeeded.Should().BeTrue(fileResult.Detail);
        File.Exists(file).Should().BeFalse();
        fileHandle.Should().NotBeNull();
        fileHandle!.RecycledFileSystemPath.Should().Contain("$Recycle.Bin");

        // Prove recoverability by restoring ONLY our test object, then deleting it cleanly
        WindowsRecycleBin.TryRestoreRecycledItem(fileHandle).Should().BeTrue();
        File.ReadAllText(file).Should().Be("recoverable payload");
        File.Delete(file);

        // Also test a folder with content
        var dir = Path.Combine(_root, $"recycle-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "inside.txt"), "folder payload");

        var dirResult = WindowsRecycleBin.RecycleInternal(dir, CancellationToken.None, out var dirHandle);
        dirResult.Succeeded.Should().BeTrue(dirResult.Detail);
        Directory.Exists(dir).Should().BeFalse();
        dirHandle.Should().NotBeNull();

        WindowsRecycleBin.TryRestoreRecycledItem(dirHandle!).Should().BeTrue();
        File.ReadAllText(Path.Combine(dir, "inside.txt")).Should().Be("folder payload");
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void Recycle_RejectsUncPathWithRecycleBinUnavailable()
    {
        var result = _recycleBin.Recycle(@"\\server\share\nonexistent.txt", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().BeOneOf(FileOperationErrorCode.NotFound, FileOperationErrorCode.RecycleBinUnavailable);
    }

    [Fact]
    public void DeletePermanently_RemovesNestedTreeReportsProgressAndStopsSafelyOnCancel()
    {
        var dir = Path.Combine(_root, "perm-tree");
        Directory.CreateDirectory(Path.Combine(dir, "a", "b"));
        Directory.CreateDirectory(Path.Combine(dir, "empty"));
        File.WriteAllText(Path.Combine(dir, "a", "f1.txt"), "1");
        File.WriteAllText(Path.Combine(dir, "a", "b", "f2.txt"), "2");

        var progress = new List<FileOperationProgress>();
        var result = _ops.DeletePermanently(dir, progress.Add, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Detail);
        result.DeletedCount.Should().Be(6); // 2 files + 4 dirs (b, a, empty, perm-tree)
        Directory.Exists(dir).Should().BeFalse();
        progress.Should().Contain(p => p.Phase == FileOperationPhase.Deleting && p.TotalItems == 6);

        // Interrupt mid-tree
        var cancelDir = Path.Combine(_root, "cancel-tree");
        Directory.CreateDirectory(cancelDir);
        for (var i = 0; i < 6; i++)
            File.WriteAllText(Path.Combine(cancelDir, $"f{i}.txt"), "x");

        using var cts = new CancellationTokenSource();
        var cancelled = _ops.DeletePermanently(cancelDir, p =>
        {
            if (p.Phase == FileOperationPhase.Deleting && p.ItemsProcessed >= 2)
                cts.Cancel();
        }, cts.Token);

        cancelled.Succeeded.Should().BeFalse();
        cancelled.Cancelled.Should().BeTrue();
        cancelled.ErrorCode.Should().Be(FileOperationErrorCode.PartialCompletion);
        cancelled.DeletedCount.Should().Be(2);
        cancelled.StoppedPath.Should().NotBeNullOrEmpty();
        Directory.Exists(cancelDir).Should().BeTrue();
    }

    [Fact]
    public void DeletePermanently_RejectsReadOnlyBeforeDeletingAnything()
    {
        var dir = Path.Combine(_root, "ro-tree");
        Directory.CreateDirectory(dir);
        var normal = Path.Combine(dir, "normal.txt");
        var ro = Path.Combine(dir, "protected.txt");
        File.WriteAllText(normal, "keep");
        File.WriteAllText(ro, "ro");
        File.SetAttributes(ro, FileAttributes.ReadOnly);

        var result = _ops.DeletePermanently(dir, _ => { }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.ReadOnlyProtected);
        result.SourcePath.Should().Be(ro);
        File.Exists(normal).Should().BeTrue(); // nothing was deleted!
        File.Exists(ro).Should().BeTrue();

        File.SetAttributes(ro, FileAttributes.Normal);
    }

    [Fact]
    public void Operations_RejectDirectoryJunctionWithoutTouchingJunctionOrTarget()
    {
        var target = Path.Combine(_root, "real-target");
        var junction = Path.Combine(_root, "my-junction");
        Directory.CreateDirectory(target);
        var payload = Path.Combine(target, "precious.txt");
        File.WriteAllText(payload, "do not touch");

        // Creating a directory junction requires no elevation on Windows
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using (var proc = Process.Start(psi)!)
        {
            proc.WaitForExit();
            proc.ExitCode.Should().Be(0);
        }

        try
        {
            _ops.Copy(junction, Path.Combine(_root, "j-copy"), _ => { }, CancellationToken.None)
                .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

            _ops.Move(junction, Path.Combine(_root, "j-move"), _ => { }, CancellationToken.None)
                .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

            _ops.Rename(junction, "j-renamed", isDirectory: true, CancellationToken.None)
                .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

            _ops.DeletePermanently(junction, _ => { }, CancellationToken.None)
                .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

            _recycleBin.Recycle(junction, CancellationToken.None)
                .ErrorCode.Should().Be(FileOperationErrorCode.UnsupportedReparsePoint);

            // Both junction and real target remain intact!
            Directory.Exists(junction).Should().BeTrue();
            File.ReadAllText(payload).Should().Be("do not touch");
        }
        finally
        {
            if (Directory.Exists(junction))
                Directory.Delete(junction, recursive: false);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
    }
}
