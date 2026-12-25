using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Terminal;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

public class DestinationAndRunnerTests
{
    private static PathProbeKind StubProbe(string path)
    {
        var norm = PathComparison.Normalize(path);
        return norm.ToUpperInvariant() switch
        {
            @"D:\WORK" => PathProbeKind.Directory,
            @"D:\WORK\ПРОЕКТЫ" => PathProbeKind.Directory,
            @"D:\WORK\ПРОЕКТЫ\АРХИВ.ZIP" => PathProbeKind.File,
            @"D:\WORK\ПРОЕКТЫ\FOLDER" => PathProbeKind.Directory,
            @"D:\WORK\ПРОЕКТЫ\FOLDER\SUB" => PathProbeKind.Directory,
            @"E:\BACKUP" => PathProbeKind.Directory,
            @"E:\BACKUP\2026" => PathProbeKind.Directory,
            @"E:\BACKUP\EXISTING.ZIP" => PathProbeKind.File,
            _ => PathProbeKind.Missing
        };
    }

    [Theory]
    [InlineData(@"E:\Backup\архив.zip", @"E:\Backup\архив.zip")]
    [InlineData("копия.zip", @"E:\Backup\копия.zip")]
    [InlineData(@"2026\копия.zip", @"E:\Backup\2026\копия.zip")]
    [InlineData("2026", @"E:\Backup\2026\архив.zip")]
    [InlineData(@"2026\", @"E:\Backup\2026\архив.zip")]
    [InlineData(@"E:\Backup\2026", @"E:\Backup\2026\архив.zip")]
    public void DestinationPathResolver_ResolvesValidInputsAccordingToTable(string input, string expected)
    {
        var result = DestinationPathResolver.Resolve(
            @"D:\Work\Проекты\архив.zip",
            @"E:\Backup",
            input,
            StubProbe);

        result.IsValid.Should().BeTrue();
        result.ResolvedPath.Should().Be(expected);
    }

    [Theory]
    [InlineData("", FileOperationErrorCode.InvalidPath)]
    [InlineData("bad\0path", FileOperationErrorCode.InvalidPath)]
    [InlineData("file. ", FileOperationErrorCode.InvalidPath)]
    [InlineData("C:name.zip", FileOperationErrorCode.InvalidPath)]
    [InlineData(@"\name.zip", FileOperationErrorCode.InvalidPath)]
    [InlineData(@"missing\", FileOperationErrorCode.ParentNotFound)]
    [InlineData(@"missing\copy.zip", FileOperationErrorCode.ParentNotFound)]
    [InlineData("existing.zip", FileOperationErrorCode.NameAlreadyExists)]
    [InlineData(@"D:\Work\Проекты\архив.zip", FileOperationErrorCode.SameObject)]
    public void DestinationPathResolver_RejectsInvalidAmbiguousMissingAndConflictingPaths(
        string input,
        FileOperationErrorCode expectedError)
    {
        var result = DestinationPathResolver.Resolve(
            @"D:\Work\Проекты\архив.zip",
            @"E:\Backup",
            input,
            StubProbe);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be(expectedError);
    }

    [Theory]
    [InlineData(@"item", @"E:\dir.\item")]
    [InlineData(@"sub\..\item", @"E:\dir.\item")]
    [InlineData(@"..\dir \item", @"E:\dir \item")]
    [InlineData(@"E:\dir.\.\item", @"E:\dir.\item")]
    [InlineData(@"\\server\share\dir.\item", @"\\server\share\dir.\item")]
    public void DestinationPathResolver_PreservesExistingNames(string input, string expected)
    {
        var result = DestinationPathResolver.Resolve(@"D:\src", @"E:\dir.", input,
            path => path == Path.GetDirectoryName(expected) ? PathProbeKind.Directory : PathProbeKind.Missing);

        result.ResolvedPath.Should().Be(expected);
    }

    [Fact]
    public void DestinationPathResolver_CancellationDuringProbeSkipsAllRemainingLookups()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = new List<string>();
        var resolve = () => DestinationPathResolver.Resolve(@"D:\src", @"E:\dir", "item", path =>
        {
            calls.Add(path);
            cancellation.Cancel();
            return PathProbeKind.Missing;
        }, cancellation.Token);

        resolve.Should().Throw<OperationCanceledException>();
        calls.Should().Equal(@"E:\dir\item");
    }

    [Fact]
    public void DestinationPathResolver_RejectsFolderInsideItself()
    {
        var result = DestinationPathResolver.Resolve(
            @"D:\Work\Проекты\Folder",
            @"D:\Work\Проекты\Folder\Sub",
            @"D:\Work\Проекты\Folder\Sub\Copy",
            StubProbe);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be(FileOperationErrorCode.DestinationInsideSource);
    }

    [Theory]
    [InlineData(MoveStopReason.DestinationMissing, "a destination item is missing")]
    [InlineData(MoveStopReason.DestinationChanged, "no longer matches")]
    [InlineData(MoveStopReason.VerificationFailed, "could not be verified")]
    [InlineData(MoveStopReason.VerifiedFileRemovalFailed, "matched its copy")]
    public void PartialMove_ReportsFailureWithoutPromisingDestinationIsIntact(MoveStopReason reason, string expected)
    {
        var result = FileOperationResult.Failure(FileOperationKind.Move, FileOperationErrorCode.PartialCompletion,
            sourcePath: @"D:\empty-src", targetPath: @"E:\empty-dst") with { MoveStopReason = reason };

        var (_, message) = OperationProgressFormatter.FormatErrorDialog(result);

        message.Should().Contain(expected).And.NotContain("preserved");
    }

    [Fact]
    public async Task FileOperationRunner_RunsOneOperationAtATimeAndSupportsCancellation()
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
    public async Task FileOperationRunner_RemainsBusyUntilUiProcessesCompletionCallback()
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

        // Worker finished and queued callback, but UI has NOT run it yet -> runner MUST still report busy!
        runner.IsRunning.Should().BeTrue();
        runner.TryStart(FileOperationKind.Copy, (_, _) => FileOperationResult.Success(FileOperationKind.Copy), out _)
            .Should().BeFalse();

        // Drain UI callback -> now completion is delivered and runner becomes idle!
        while (queued.Count > 0)
            queued.Dequeue()();

        runner.IsRunning.Should().BeFalse();
        completions.Should().ContainSingle().Which.Should().Be((firstId, FileOperationKind.Move));

        // Now a second operation can start cleanly!
        runner.TryStart(FileOperationKind.Copy, (_, _) => FileOperationResult.Success(FileOperationKind.Copy), out var secondId)
            .Should().BeTrue();
        secondId.Should().BeGreaterThan(firstId);
        await Task.Delay(50);
    }

    [Fact]
    public void OperationProgressFormatter_FormatsStrictlyEnglishAndPreservesCyrillicPaths()
    {
        var result = FileOperationResult.Failure(
            FileOperationKind.Move,
            FileOperationErrorCode.AccessDenied,
            detail: "Отказано в доступе (не должно попадать в UI)",
            sourcePath: @"D:\Документы\отчёт.txt",
            targetPath: @"E:\Архив\отчёт.txt",
            win32Error: 5,
            failedPhase: FileOperationPhase.Moving);

        var (title, body) = OperationProgressFormatter.FormatErrorDialog(result);

        title.Should().Be("Move Failed");
        body.Should().Contain("Access denied");
        body.Should().Contain("Phase: Moving");
        body.Should().Contain("System error code: 5");
        body.Should().Contain(@"D:\Документы\отчёт.txt");
        body.Should().Contain(@"E:\Архив\отчёт.txt");
        body.Should().NotContain("Отказано в доступе");
    }

    [Fact]
    public void OperationProgressFormatter_UsesCustomCancelKeyAndDegradesOnNarrowBorder()
    {
        CommandKeyBindings.TryBuild(
            new Dictionary<string, string?> { ["cancelOperation"] = "F10" },
            out var customBindings,
            out _).Should().BeTrue();

        var progress = new FileOperationProgress(
            FileOperationKind.Copy,
            FileOperationPhase.Copying,
            CurrentItemName: "archive.zip",
            BytesProcessed: 600 * 1024 * 1024,
            TotalBytes: 1000 * 1024 * 1024,
            ItemsProcessed: 0,
            TotalItems: 1,
            IsIndeterminate: false,
            CanCancel: true,
            BytesPerSecond: 84 * 1024 * 1024);

        var wide = OperationProgressFormatter.FormatProgress(progress, customBindings!, maxColumns: 100, spinnerTick: 0);
        wide.Should().Contain("Copy");
        wide.Should().Contain("archive.zip");
        wide.Should().Contain("60%");
        wide.Should().Contain("84 MB/s");
        wide.Should().Contain("F10 Cancel");

        var narrow = OperationProgressFormatter.FormatProgress(progress, customBindings!, maxColumns: 35, spinnerTick: 0);
        TerminalText.MeasureColumns(narrow).Should().BeLessThanOrEqualTo(35);
        narrow.Should().NotContain("84 MB/s");
        narrow.Should().NotContain("archive.zip");
        narrow.Should().Contain("60%");
    }
}
