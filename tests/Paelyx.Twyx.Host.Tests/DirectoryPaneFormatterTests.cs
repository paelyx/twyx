using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal;
using Xunit;
using static Paelyx.Twyx.Terminal.DirectoryPaneFormatter;

namespace Paelyx.Twyx.Host.Tests;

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

        Assert.Equal(expected, Entry(entry, width, selected: true));
        Assert.Equal(expected.Trim(), Entry(entry, width, selected: false));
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

        Assert.Equal("▾ Папка3\\", Entry(expanded, 20, selected: false));
        Assert.Equal("  ▾ Проекты\\", Entry(nestedExpanded, 20, selected: false));
        Assert.Equal("    план.txt", Entry(nestedFile, 20, selected: false));
        Assert.Equal("▾ Папка3\\  Loading…", Entry(loading, 30, selected: false));
        Assert.Equal("▾ Пустая\\  Directory is empty", Entry(empty, 40, selected: false));
        Assert.Equal("Закрытая\\  Access denied", Entry(denied, 30, selected: false));
        Assert.Equal("Сбой\\  Could not read directory", Entry(failed, 40, selected: false));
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

        Assert.Equal(expectedUnselected, Entry(entry, width, selected: false));
        Assert.Equal(expectedSelected, Entry(entry, width, selected: true));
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

            Assert.True(TerminalText.MeasureColumns(unselected) <= width - 1,
                $"Unselected '{unselected}' exceeded {width - 1} cols");
            Assert.Equal(width, TerminalText.MeasureColumns(selected));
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

        Assert.Equal(expected, Title(pane, width));
    }

    [Fact]
    public void Status_LoadingHidesOldListingAndFailedOpenChangesOnlyTitle()
    {
        var navigation = new DirectoryNavigation("root");
        var pane = navigation.Left;
        Assert.Equal("Loading…", Status(pane));
        navigation.InitialRead.Complete(new DirectoryListing([new("folder", true)]));
        var request = navigation.Execute(NavigationCommand.Open, 5)!;

        Assert.Equal(request.Path, Title(pane, 40));
        Assert.Equal("Loading…", Status(pane));
        request.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        Assert.Equal("Access denied", Title(pane, 40));
        Assert.Equal("Acce…", Title(pane, 5));
        Assert.Null(Status(pane));
    }

    [Theory]
    [InlineData(null, "Directory is empty")]
    [InlineData(DirectoryReadError.AccessDenied, "Access denied")]
    [InlineData(DirectoryReadError.ReadFailed, "Could not read directory")]
    public void Status_ReportsInitialErrorOrEmptyDirectory(DirectoryReadError? error, string expected)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead.Complete(error is { } failure ? DirectoryListing.Failure(failure) : new DirectoryListing([]));

        Assert.Equal("root", Title(navigation.Left, 40));
        Assert.Equal(expected, Status(navigation.Left));
    }
}
