using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Application.Operations;

public class FileOperationRunnerTests
{
    [Theory]
    [InlineData(unchecked((int)0x80070005), 5)]
    [InlineData(unchecked((int)0x80131509), unchecked((int)0x80131509))]
    public async Task Runner_ExtractsOnlyWin32ErrorCodes(int hresult, int expected)
    {
        var done = new TaskCompletionSource<FileOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runner = new FileOperationRunner(action => action(), _ => { }, (_, result) => done.SetResult(result));

        runner.TryStart(FileOperationKind.Copy, (_, _) => throw new IOException("Failure", hresult), out _)
            .Should().BeTrue();

        var result = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        result.Win32Error.Should().Be(expected);
    }

    [Fact]
    public async Task Runner_RunsOneOperationAtATimeAndSupportsCancellation()
    {
        var startedGate = new ManualResetEventSlim(false);
        var releaseGate = new ManualResetEventSlim(false);
        var completedTcs = new TaskCompletionSource<FileOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progressEvents = new List<FileOperationProgress?>();

        using var runner = new FileOperationRunner(
            post: action => action(),
            onProgress: p => progressEvents.Add(p),
            onCompleted: (_, r) => completedTcs.TrySetResult(r),
            initialDelay: TimeSpan.FromMilliseconds(10),
            throttleInterval: TimeSpan.FromMilliseconds(10));

        var started = runner.TryStart(FileOperationKind.Copy, (report, token) =>
        {
            startedGate.Set();
            report(new FileOperationProgress(FileOperationKind.Copy, FileOperationPhase.Copying, "a.bin", 50, 100));
            releaseGate.Wait(token);
            token.ThrowIfCancellationRequested();
            return FileOperationResult.Success(FileOperationKind.Copy);
        }, out var opId);

        started.Should().BeTrue();
        opId.Should().BeGreaterThan(0);
        startedGate.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Second operation is rejected while first is running
        runner.TryStart(FileOperationKind.Move, (_, _) => FileOperationResult.Success(FileOperationKind.Move), out _)
            .Should().BeFalse();

        runner.RequestCancel().Should().BeTrue();
        var result = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        result.Cancelled.Should().BeTrue();
        runner.IsRunning.Should().BeFalse();
        progressEvents.Should().Contain(p => p != null && p.Phase == FileOperationPhase.Cancelling);
    }

    [Fact]
    public async Task Runner_RemainsBusyUntilUiProcessesCompletionCallback()
    {
        var queued = new Queue<Action>();
        var workerDone = new ManualResetEventSlim(false);
        var completions = new List<(long Id, FileOperationKind Kind)>();

        using var runner = new FileOperationRunner(
            post: action =>
            {
                queued.Enqueue(action);
                workerDone.Set();
            },
            onProgress: _ => { },
            onCompleted: (id, r) => completions.Add((id, r.Kind)),
            initialDelay: TimeSpan.FromSeconds(5));

        runner.TryStart(FileOperationKind.Move, (_, _) => FileOperationResult.Success(FileOperationKind.Move), out var firstId)
            .Should().BeTrue();

        workerDone.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Worker finished and queued callback, but UI has NOT run it yet -> runner MUST still report busy.
        runner.IsRunning.Should().BeTrue();
        runner.TryStart(FileOperationKind.Copy, (_, _) => FileOperationResult.Success(FileOperationKind.Copy), out _)
            .Should().BeFalse();

        // Drain UI callback -> now completion is delivered and runner becomes idle.
        while (queued.Count > 0)
            queued.Dequeue()();

        runner.IsRunning.Should().BeFalse();
        completions.Should().ContainSingle().Which.Should().Be((firstId, FileOperationKind.Move));

        // Now a second operation can start cleanly.
        runner.TryStart(FileOperationKind.Copy, (_, _) => FileOperationResult.Success(FileOperationKind.Copy), out var secondId)
            .Should().BeTrue();
        secondId.Should().BeGreaterThan(firstId);
        await Task.Delay(50);
    }

    [Fact]
    public void Runner_CancelBeforePreparedDeletionReachesUiTurnsResultIntoCancelled()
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

        var prepared = new DeletionTarget(@"C:\Work\doc.txt", false, 1, 99);
        runner.TryStart(
            FileOperationKind.DeletePermanently,
            (_, _) => new FileOperationResult(FileOperationKind.DeletePermanently, Succeeded: true, SourcePath: prepared.Path, PreparedDeletion: prepared),
            out _).Should().BeTrue();

        workerDone.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        runner.RequestCancel().Should().BeTrue();

        while (queued.Count > 0)
            queued.Dequeue()();

        delivered.Should().NotBeNull();
        delivered!.Cancelled.Should().BeTrue();
        delivered.Succeeded.Should().BeFalse();
        delivered.ErrorCode.Should().Be(FileOperationErrorCode.Cancelled);
        delivered.PreparedDeletion.Should().BeNull();
    }
}
