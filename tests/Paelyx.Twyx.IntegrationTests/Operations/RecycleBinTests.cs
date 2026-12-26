using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem;
using Paelyx.Twyx.FileSystem.Operations.RecycleBin;
using Paelyx.Twyx.IntegrationTests.Infrastructure;
using Xunit;

namespace Paelyx.Twyx.IntegrationTests.Operations;

public class RecycleBinTests : IDisposable
{
    private readonly TempTestDirectory _temp = new();
    private readonly FileSystemOperations _ops = new();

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

    [Fact]
    public void Recycle_PropagatesShellFailureFromStaToCallerAndPreservesFile()
    {
        var file = Path.Combine(_temp.RootPath, "item.txt");
        File.WriteAllText(file, "keep");
        var prepared = _ops.PrepareDeletion(file, false, FileOperationKind.Recycle, CancellationToken.None);
        prepared.Succeeded.Should().BeTrue();
        var failure = new InvalidCastException("Shell interface unavailable");
        var caller = Environment.CurrentManagedThreadId;
        int? worker = null;
        ApartmentState? apartment = null;

        Action recycle = () => WindowsRecycleBin.RecycleInternal(
            prepared.PreparedDeletion!, CancellationToken.None, out _, (_, _, _, _) =>
            {
                worker = Environment.CurrentManagedThreadId;
                apartment = Thread.CurrentThread.GetApartmentState();
                throw failure;
            });

        recycle.Should().Throw<InvalidCastException>().Which.Should().BeSameAs(failure);
        worker.Should().NotBe(caller);
        apartment.Should().Be(ApartmentState.STA);
        File.ReadAllText(file).Should().Be("keep");
    }

    [Fact(Skip = "Opt-in host Recycle Bin test; run explicitly in an isolated environment where Recycle Bin is enabled.")]
    public void Recycle_RealHostRecycleBinMovesAndRestoresUniqueTempItems()
    {
        var file = Path.Combine(_temp.RootPath, $"recycle-test-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "recoverable payload");

        var prepared = _ops.PrepareDeletion(file, false, FileOperationKind.Recycle, CancellationToken.None);
        prepared.Succeeded.Should().BeTrue();

        var fileResult = WindowsRecycleBin.RecycleInternal(prepared.PreparedDeletion!, CancellationToken.None, out var fileHandle);
        fileResult.Succeeded.Should().BeTrue();
        File.Exists(file).Should().BeFalse();
        fileHandle.Should().NotBeNull();
        fileHandle!.RecycledFileSystemPath.Should().Contain("$Recycle.Bin");

        WindowsRecycleBin.TryRestoreRecycledItem(fileHandle).Should().BeTrue();
        File.ReadAllText(file).Should().Be("recoverable payload");
    }

    public void Dispose() => _temp.Dispose();
}
