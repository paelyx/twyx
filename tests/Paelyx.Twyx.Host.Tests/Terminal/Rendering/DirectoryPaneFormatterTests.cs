using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Terminal.Rendering;
using Xunit;
using static Paelyx.Twyx.Terminal.Rendering.DirectoryPaneFormatter;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class DirectoryPaneFormatterTests
{
    [Theory]
    [InlineData("folder", true, 2, " \\")]
    [InlineData("folder", true, 3, " …\\")]
    [InlineData("文字", false, 3, " … ")]
    [InlineData("文字", false, 4, " 文…")]
    [InlineData("文字", false, 5, " 文字")]
    [InlineData("文", true, 6, " 文\\  ")]
    [InlineData("e\u0301abc", false, 3, " e\u0301…")]
    [InlineData("👩‍💻abc", false, 4, " 👩‍💻…")]
    public void Entry_ClipsWholeGraphemesAndFillsSelectedRow(
        string name, bool directory, int width, string expected)
    {
        var entry = new DirectoryEntry(name, directory);

        Entry(entry, width, selected: true).Should().Be(expected);
        Entry(entry, width, selected: false).Should().Be(expected.Trim());
    }

    [Fact]
    public void Entry_FormatsTreeIndentationMarkersAndInlineBranchStates()
    {
        var expanded = new PaneEntry("root", new("Папка3", true), Depth: 0, BranchState.Expanded);
        var nestedExpanded = new PaneEntry(@"root\Папка3", new("Проекты", true), Depth: 1, BranchState.Expanded);
        var nestedFile = new PaneEntry(@"root\Папка3\Проекты", new("план.txt", false), Depth: 2);
        var loading = new PaneEntry("root", new("Папка3", true), Depth: 0, BranchState.Loading);
        var empty = new PaneEntry("root", new("Пустая", true), Depth: 0, BranchState.Empty);
        var denied = new PaneEntry("root", new("Закрытая", true), Depth: 0, BranchState.Collapsed, DirectoryReadError.AccessDenied);
        var failed = new PaneEntry("root", new("Сбой", true), Depth: 0, BranchState.Collapsed, DirectoryReadError.ReadFailed);

        Entry(expanded, 20, selected: false).Should().Be("▾ Папка3\\");
        Entry(nestedExpanded, 20, selected: false).Should().Be("  ▾ Проекты\\");
        Entry(nestedFile, 20, selected: false).Should().Be("    план.txt");
        Entry(loading, 30, selected: false).Should().Be("▾ Папка3\\  Loading…");
        Entry(empty, 40, selected: false).Should().Be("▾ Пустая\\  Directory is empty");
        Entry(denied, 30, selected: false).Should().Be("Закрытая\\  Access denied");
        Entry(failed, 40, selected: false).Should().Be("Сбой\\  Could not read directory");
    }

    [Theory]
    [InlineData("A", 0, 4, "A\\", " A\\ ")]
    [InlineData("A", 0, 5, "▾ A\\", " ▾ A\\")]
    [InlineData("X", 1, 6, "  X\\", "   X\\ ")]
    [InlineData("X", 1, 7, "  ▾ X\\", "   ▾ X\\")]
    public void Entry_DropsExpandedMarkerWhenTooNarrowForNameAndSuffix(
        string name, int depth, int width, string expectedUnselected, string expectedSelected)
    {
        var entry = new PaneEntry("root", new(name, true), Depth: depth, BranchState.Expanded);

        Entry(entry, width, selected: false).Should().Be(expectedUnselected);
        Entry(entry, width, selected: true).Should().Be(expectedSelected);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(10)]
    [InlineData(18)]
    public void Entry_ClampsDeepIndentationAndWideGlyphsWithoutOverflow(int width)
    {
        var entries = new[]
        {
            new PaneEntry("root", new("Папка-文字-👩‍💻-e\u0301", true), Depth: 8, BranchState.Expanded),
            new PaneEntry("root", new("Папка-文字-👩‍💻-e\u0301", true), Depth: 8, BranchState.Loading),
            new PaneEntry("root", new("Папка-文字-👩‍💻-e\u0301", true), Depth: 8, BranchState.Collapsed, DirectoryReadError.AccessDenied),
            new PaneEntry("root", new("файл-文字-👩‍💻.txt", false), Depth: 12)
        };

        foreach (var entry in entries)
        {
            var unselected = Entry(entry, width, selected: false);
            var selected = Entry(entry, width, selected: true);

            TerminalText.MeasureColumns(unselected).Should().BeLessThanOrEqualTo(width - 1,
                $"Unselected '{unselected}' exceeded {width - 1} cols");
            TerminalText.MeasureColumns(selected).Should().Be(width);
        }
    }

    [Theory]
    [InlineData(1, "…")]
    [InlineData(2, "…x")]
    [InlineData(3, "…x")]
    [InlineData(4, "…文x")]
    public void Title_KeepsEndOfPath(int width, string expected)
    {
        var pane = new DirectoryNavigation(@"C:\文x").Left;

        Title(pane, width).Should().Be(expected);
    }

    [Fact]
    public void Status_LoadingHidesOldListingAndFailedOpenChangesOnlyTitle()
    {
        var navigation = new DirectoryNavigation("root");
        var pane = navigation.Left;
        Status(pane).Should().Be("Loading…");
        navigation.InitialRead.Complete(new DirectoryListing([new("folder", true)]));
        var request = navigation.Execute(NavigationCommand.Open, 5)!;

        Title(pane, 40).Should().Be(request.Path);
        Status(pane).Should().Be("Loading…");
        request.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        Title(pane, 40).Should().Be("Access denied");
        Title(pane, 5).Should().Be("Acce…");
        Status(pane).Should().BeNull();
    }

    [Theory]
    [InlineData(null, "Directory is empty")]
    [InlineData(DirectoryReadError.AccessDenied, "Access denied")]
    [InlineData(DirectoryReadError.ReadFailed, "Could not read directory")]
    public void Status_ReportsInitialErrorOrEmptyDirectory(DirectoryReadError? error, string expected)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(error is { } failure ? DirectoryListing.Failure(failure) : new DirectoryListing([]));

        Title(navigation.Left, 40).Should().Be("root");
        Status(navigation.Left).Should().Be(expected);
    }
}
