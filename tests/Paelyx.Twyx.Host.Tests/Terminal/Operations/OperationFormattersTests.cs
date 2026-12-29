using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Operations;

public class OperationFormattersTests
{
    [Theory]
    [InlineData(MoveStopReason.DestinationMissing, "a destination item is missing")]
    [InlineData(MoveStopReason.DestinationChanged, "no longer matches")]
    [InlineData(MoveStopReason.VerificationFailed, "could not be verified")]
    [InlineData(MoveStopReason.VerifiedFileRemovalFailed, "matched its copy")]
    public void PartialMove_ReportsFailureWithoutPromisingDestinationIsIntact(MoveStopReason reason, string expected)
    {
        var result = FileOperationResult.Failure(
                FileOperationKind.Move,
                FileOperationErrorCode.PartialCompletion,
                sourcePath: @"D:\empty-src",
                targetPath: @"E:\empty-dst") with
        {
            MoveStopReason = reason
        };

        var (_, message) = OperationMessageFormatter.FormatErrorDialog(result);

        message.Should().Contain(expected).And.NotContain("preserved");
    }

    [Fact]
    public void FormatErrorDialog_FormatsStrictlyEnglishAndPreservesCyrillicPaths()
    {
        var result = FileOperationResult.Failure(
            FileOperationKind.Move,
            FileOperationErrorCode.AccessDenied,
            sourcePath: @"D:\Документы\отчёт.txt",
            targetPath: @"E:\Архив\отчёт.txt",
            win32Error: 5,
            failedPhase: FileOperationPhase.Moving);

        var (title, body) = OperationMessageFormatter.FormatErrorDialog(result);

        title.Should().Be("Move Failed");
        body.Should().Contain("Access denied");
        body.Should().Contain("Phase: Moving");
        body.Should().Contain("System error code: 5");
        body.Should().Contain(@"D:\Документы\отчёт.txt");
        body.Should().Contain(@"E:\Архив\отчёт.txt");
        body.Should().NotContain("Отказано в доступе");
    }

    [Fact]
    public void FormatErrorDialog_ExplainsUnsupportedDirectoryStreamsForCopy()
    {
        var result = FileOperationResult.Failure(FileOperationKind.Copy, FileOperationErrorCode.UnsupportedDirectoryStreams);

        var (_, message) = OperationMessageFormatter.FormatErrorDialog(result);

        message.Should().Contain("alternate data streams cannot be copied");
    }

    [Fact]
    public void Wrap_PreservesGraphemesEmptyLinesAndColumnBoundaries()
    {
        TerminalText.Wrap("abcd\r\n\n界e\u0301аб", 3).Should().Equal("abc", "d", "", "界e\u0301", "аб");
    }

    [Fact]
    public void FormatErrorDialog_KeepsRemainingPathsSeparateFromSummary()
    {
        var result = FileOperationResult.Failure(
            FileOperationKind.Move,
            FileOperationErrorCode.PartialCompletion,
            remainingPaths: [@"D:\first", @"D:\last"]);
        var (_, message) = OperationMessageFormatter.FormatErrorDialog(result);

        message.Should().Contain("Remaining original items (2)").And.NotContain(@"D:\");
    }

    [Fact]
    public void FormatProgress_UsesCustomCancelKeyAndDegradesOnNarrowBorder()
    {
        var customBindings = TestSettings.WithKeybindings("""{ "cancelOperation": "F10" }""", out var warning);
        warning.Should().BeNull();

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

        var wide = OperationProgressFormatter.FormatProgress(progress, customBindings, maxColumns: 100, spinnerTick: 0);
        wide.Should().Contain("Copy");
        wide.Should().Contain("archive.zip");
        wide.Should().Contain("60%");
        wide.Should().Contain("84 MB/s");
        wide.Should().Contain("F10 Cancel");

        var hiddenHints = OperationProgressFormatter.FormatProgress(progress, customBindings, maxColumns: 100, spinnerTick: 0, showKeyHints: false);
        hiddenHints.Should().Contain("archive.zip").And.Contain("60%").And.NotContain("F10 Cancel");

        var disabledCancel = TestSettings.WithKeybindings("""{ "cancelOperation": null }""", out _);
        OperationProgressFormatter.FormatProgress(progress, disabledCancel, maxColumns: 100, spinnerTick: 0)
            .Should().Contain("60%").And.NotContain("Cancel");

        var narrow = OperationProgressFormatter.FormatProgress(progress, customBindings, maxColumns: 35, spinnerTick: 0);
        TerminalText.MeasureColumns(narrow).Should().BeLessThanOrEqualTo(35);
        narrow.Should().NotContain("84 MB/s");
        narrow.Should().NotContain("archive.zip");
        narrow.Should().Contain("60%");
    }

    [Fact]
    public void FormatProgress_ReflectsActualFilterClearAndCancelBindings()
    {
        var allCommands = Enum.GetValues<FileCommand>().ToHashSet();
        var progress = new FileOperationProgress(
            FileOperationKind.Copy,
            FileOperationPhase.Copying,
            CurrentItemName: "data.bin",
            BytesProcessed: 50,
            TotalBytes: 100,
            ItemsProcessed: 0,
            TotalItems: 1,
            IsIndeterminate: false,
            CanCancel: true);

        // Default: Esc clears filter first, then cancels operation
        var defaults = TestSettings.DefaultBindings;
        OperationProgressFormatter.FormatProgress(progress, defaults, maxColumns: 100, spinnerTick: 0, showKeyHints: true, isFilterActive: true)
            .Should().Contain("Esc Clear filter").And.NotContain("Esc Cancel");
        MainWindowInputResolver.Resolve(new Key(KeyCode.Esc), defaults, allCommands, true, false, true, isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.FilterClear);
        OperationProgressFormatter.FormatProgress(progress, defaults, maxColumns: 100, spinnerTick: 0, showKeyHints: true, isFilterActive: false)
            .Should().Contain("Esc Cancel").And.NotContain("Clear filter");

        // Rebound filterClear to F10: active filter must advertise F10 Clear filter, NOT Esc Cancel
        var rebound = TestSettings.WithKeybindings("""{ "filterClear": "F10" }""", out var warning);
        warning.Should().BeNull();
        OperationProgressFormatter.FormatProgress(progress, rebound, maxColumns: 100, spinnerTick: 0, showKeyHints: true, isFilterActive: true)
            .Should().Contain("F10 Clear filter").And.NotContain("Esc Cancel");
        MainWindowInputResolver.Resolve(new Key(KeyCode.F10), rebound, allCommands, true, false, true, isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.FilterClear);
        MainWindowInputResolver.Resolve(new Key(KeyCode.Esc), rebound, allCommands, true, false, true, isFilterActive: true, typeToFilter: true)
            .Kind.Should().Be(MainWindowResolutionKind.Unhandled);

        // Secondary binding: primary F10 is advertised
        var multi = TestSettings.WithKeybindings("""{ "filterClear": ["F10", "Esc"] }""", out var multiWarning);
        multiWarning.Should().BeNull();
        OperationProgressFormatter.FormatProgress(progress, multi, maxColumns: 100, spinnerTick: 0, showKeyHints: true, isFilterActive: true)
            .Should().Contain("F10 Clear filter").And.NotContain("Esc Cancel");

        // Disabled filterClear: hide action hint while filter is active
        var disabled = TestSettings.WithKeybindings("""{ "filterClear": null }""", out var disabledWarning);
        disabledWarning.Should().BeNull();
        OperationProgressFormatter.FormatProgress(progress, disabled, maxColumns: 100, spinnerTick: 0, showKeyHints: true, isFilterActive: true)
            .Should().NotContain("Cancel").And.NotContain("Clear filter");
    }
}
