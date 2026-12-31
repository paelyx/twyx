using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Rendering;
using Xunit;
using static Paelyx.Twyx.Terminal.Rendering.DirectoryPaneFormatter;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class DirectoryPaneFormatterTests
{
    private static string Entry(PaneEntry entry, int width, bool selected, TimeZoneInfo? timeZone = null)
    {
        var layout = PaneColumnLayout.Create(width);
        var cachedUtcMinute = long.MinValue;
        var cachedDate = "";
        var parts = FormatRowParts(entry, layout, timeZone, ref cachedUtcMinute, ref cachedDate);
        return BuildRow(parts, layout, selected);
    }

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
        var entry = new PaneEntry("", new(name, directory));

        Entry(entry, width, selected: true).Should().Be(expected);
        Entry(entry, width, selected: false).Should().Be(expected.Trim());
    }

    [Fact]
    public void Entry_FormatsTreeIndentationMarkersAndInlineBranchStates()
    {
        var expanded = new PaneEntry("root", new("Folder3", true), Depth: 0, BranchState.Expanded);
        var nestedExpanded = new PaneEntry(@"root\Folder3", new("Projects", true), Depth: 1, BranchState.Expanded);
        var nestedFile = new PaneEntry(@"root\Folder3\Projects", new("plan.txt", false), Depth: 2);
        var loading = new PaneEntry("root", new("Folder3", true), Depth: 0, BranchState.Loading);
        var empty = new PaneEntry("root", new("Empty", true), Depth: 0, BranchState.Empty);
        var denied = new PaneEntry("root", new("Private", true), Depth: 0, BranchState.Collapsed, DirectoryReadError.AccessDenied);
        var failed = new PaneEntry("root", new("Failed", true), Depth: 0, BranchState.Collapsed, DirectoryReadError.ReadFailed);

        Entry(expanded, 20, selected: false).Should().Be("▾ Folder3\\");
        Entry(nestedExpanded, 20, selected: false).Should().Be("  ▾ Projects\\");
        Entry(nestedFile, 20, selected: false).Should().Be("    plan.txt");
        Entry(loading, 30, selected: false).Should().Be("▾ Folder3\\  Loading…");
        Entry(empty, 40, selected: false).Should().Be("▾ Empty\\  Directory is empty");
        Entry(denied, 30, selected: false).Should().Be("Private\\  Access denied");
        Entry(failed, 40, selected: false).Should().Be("Failed\\  Could not read directory");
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
            new PaneEntry("root", new("Folder-文字-👩‍💻-e\u0301", true), Depth: 8, BranchState.Expanded),
            new PaneEntry("root", new("Folder-文字-👩‍💻-e\u0301", true), Depth: 8, BranchState.Loading),
            new PaneEntry("root", new("Folder-文字-👩‍💻-e\u0301", true), Depth: 8, BranchState.Collapsed, DirectoryReadError.AccessDenied),
            new PaneEntry("root", new("file-文字-👩‍💻.txt", false), Depth: 12)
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
    [InlineData(NavigationCommand.Open, 80, "1 marked · 1 hidden")]
    [InlineData(NavigationCommand.Refresh, 120, "1 marked · 1 hidden")]
    [InlineData(NavigationCommand.Open, 42, "M1 H1")]
    [InlineData(NavigationCommand.Refresh, 42, "M1 H1")]
    public void Header_FilterWithErrorKeepsHiddenParentWarning(NavigationCommand command, int width, string badge)
    {
        var nav = new DirectoryNavigation(@"C:\files");
        nav.InitialRead.Complete(new([new("src", true)]));
        var pane = nav.Left;
        nav.Execute(NavigationCommand.ToggleMark, 1);
        nav.Execute(NavigationCommand.Expand, 1).ReadRequest!.Complete(new([new("rep1", true), new("rep2", true)]));
        pane.AppendFilterText("re", 1);
        var read = command == NavigationCommand.Refresh
            ? pane.PrepareFullRefresh().Single(r => r.Path == pane.Path)
            : nav.Execute(command, 1).ReadRequest!;
        read.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));

        var header = Header(pane, width, "Ctrl+R", filterInHeader: true);

        header.Title.Should().Contain("Access denied").And.Contain("re · 2");
        var segment = header.Columns.Should().ContainSingle().Which;
        segment.Text.Trim().Should().Be(badge);
        segment.Offset.Should().BeGreaterThan(TerminalText.MeasureColumns(header.Title) + 2);
    }

    [Theory]
    [InlineData(1, "…")]
    [InlineData(2, "…x")]
    [InlineData(3, "…x")]
    [InlineData(4, "…文x")]
    public void Title_KeepsEndOfPath(int width, string expected)
    {
        var pane = new DirectoryNavigation(@"C:\文x").Left;

        Header(pane, width + 4).Title.Should().Be(expected);
    }

    [Fact]
    public void Status_LoadingHidesOldListingAndFailedOpenChangesOnlyTitle()
    {
        var navigation = new DirectoryNavigation("root");
        var pane = navigation.Left;
        Status(pane).Should().Be("Loading…");
        navigation.InitialRead.Complete(new DirectoryListing([new("folder", true)]));
        var request = navigation.Execute(NavigationCommand.Open, 5).ReadRequest!;

        Header(pane, 40).Title.Should().Be(request.Path);
        Status(pane).Should().Be("Loading…");
        request.Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        Header(pane, 40).Title.Should().Be("Access denied");
        Header(pane, 9).Title.Should().Be("Acce…");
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

        Header(navigation.Left, 40).Title.Should().Be("root");
        Status(navigation.Left).Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(0L, "0 B")]
    [InlineData(1L, "1 B")]
    [InlineData(740L, "740 B")]
    [InlineData(999L, "999 B")]
    [InlineData(1_000L, "1 KB")]
    [InlineData(1_001L, "1 KB")]
    [InlineData(1_005L, "1.01 KB")]
    [InlineData(1_500L, "1.5 KB")]
    [InlineData(2_400L, "2.4 KB")]
    [InlineData(999_999L, "1000 KB")]
    [InlineData(1_000_000L, "1 MB")]
    [InlineData(1_000_001L, "1 MB")]
    [InlineData(999_999_999L, "1000 MB")]
    [InlineData(1_000_000_000L, "1000 MB")]
    [InlineData(1_000_000_001L, "1 GB")]
    [InlineData(1_500_000_000L, "1.5 GB")]
    public void FormatSize_UsesDecimalThresholdsBeforeRoundingAndTrimsTrailingZeros(long? bytes, string expected)
    {
        FormatSize(bytes).Should().Be(expected);
    }

    [Theory]
    [InlineData("notes.txt", false, "txt")]
    [InlineData("archive.tar.gz", false, "gz")]
    [InlineData("Report.PDF", false, "PDF")]
    [InlineData(".env.local", false, "local")]
    [InlineData(".gitignore", false, "")]
    [InlineData("README", false, "")]
    [InlineData("name.", false, "")]
    [InlineData("docs.v2", true, "")]
    public void FormatType_UsesCommonExtensionRuleAndPreservesCase(string name, bool isDirectory, string expected)
    {
        FormatType(new DirectoryEntry(name, isDirectory)).Should().Be(expected);
    }

    [Fact]
    public void FormatDate_ConvertsUtcTimestampToLocalDate()
    {
        var utc = new DateTimeOffset(2026, 12, 26, 22, 30, 0, TimeSpan.Zero);
        var plusFive = TimeZoneInfo.CreateCustomTimeZone("UTC+5", TimeSpan.FromHours(5), "UTC+5", "UTC+5");
        var minusFive = TimeZoneInfo.CreateCustomTimeZone("UTC-5", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");

        FormatDate(utc, plusFive).Should().Be("2026-12-27");
        FormatDate(utc, minusFive).Should().Be("2026-12-26");
        FormatDate(default, plusFive).Should().Be("");
    }

    [Fact]
    public void Entry_AlignsColumnsAcrossWidthsAndHidesTypeThenDateThenSizeOnNarrowPanes()
    {
        var utc = TimeZoneInfo.Utc;
        var created = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
        var file = new PaneEntry(@"D:\Work", new DirectoryEntry("notes.txt", false, created, 740));
        var dir = new PaneEntry(@"D:\Work", new DirectoryEntry("docs.v2", true, created, null));

        // Wide pane: Name + Type + Date + Size
        var wideLayout = PaneColumnLayout.Create(56);
        wideLayout.ShowType.Should().BeTrue();
        wideLayout.ShowDate.Should().BeTrue();
        wideLayout.ShowSize.Should().BeTrue();

        var wideFile = Entry(file, 56, selected: true, timeZone: utc);
        var wideDir = Entry(dir, 56, selected: true, timeZone: utc);
        TerminalText.MeasureColumns(wideFile).Should().Be(56);
        TerminalText.MeasureColumns(wideDir).Should().Be(56);
        wideFile.Substring(wideLayout.TypeX, 3).Should().Be("txt");
        wideFile.Substring(wideLayout.DateX, 10).Should().Be("2026-12-26");
        wideFile.Substring(wideLayout.SizeX, wideLayout.SizeWidth).Should().Be("    740 B");
        wideDir.Substring(wideLayout.TypeX, wideLayout.TypeWidth).Trim().Should().BeEmpty();
        wideDir.Substring(wideLayout.DateX, 10).Should().Be("2026-12-26");
        wideDir.Substring(wideLayout.SizeX, wideLayout.SizeWidth).Trim().Should().BeEmpty();

        // Medium pane: Type hidden, Date + Size visible
        var noType = PaneColumnLayout.Create(46);
        noType.ShowType.Should().BeFalse();
        noType.ShowDate.Should().BeTrue();
        noType.ShowSize.Should().BeTrue();
        var mediumFile = Entry(file, 46, selected: false, timeZone: utc);
        mediumFile.Should().Contain("2026-12-26").And.Contain("740 B");

        // Narrower pane: Type & Date hidden, Size visible
        var sizeOnly = PaneColumnLayout.Create(34);
        sizeOnly.ShowType.Should().BeFalse();
        sizeOnly.ShowDate.Should().BeFalse();
        sizeOnly.ShowSize.Should().BeTrue();
        var sizeFile = Entry(file, 34, selected: false, timeZone: utc);
        sizeFile.Should().NotContain("2026-12-26").And.Contain("740 B");

        // Very narrow pane: only Name visible
        var nameOnly = PaneColumnLayout.Create(24);
        nameOnly.ShowType.Should().BeFalse();
        nameOnly.ShowDate.Should().BeFalse();
        nameOnly.ShowSize.Should().BeFalse();
        Entry(file, 24, selected: false, timeZone: utc).Should().Be("notes.txt");
    }

    [Theory]
    [InlineData(20)]
    [InlineData(28)]
    [InlineData(38)]
    [InlineData(42)]
    [InlineData(51)]
    [InlineData(64)]
    public void Entry_WideUnicodeInNameAndTypeAlignsColumnsWithoutOverflow(int width)
    {
        var utc = TimeZoneInfo.Utc;
        var created = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
        var unicodeFile = new PaneEntry("root", new DirectoryEntry("отчёт-文字-👩‍💻.текст文字", false, created, 1_500_000_000), Depth: 2);

        var unselected = Entry(unicodeFile, width, selected: false, timeZone: utc);
        var selected = Entry(unicodeFile, width, selected: true, timeZone: utc);

        TerminalText.MeasureColumns(unselected).Should().BeLessThanOrEqualTo(width - 1);
        TerminalText.MeasureColumns(selected).Should().Be(width);
    }

    [Fact]
    public void Header_AlignsWithColumnsShowsSortArrowAndPrioritizesErrors()
    {
        var navigation = new DirectoryNavigation(@"D:\Work");
        navigation.InitialRead.Complete(new DirectoryListing([new("folder", true)]));
        var pane = navigation.Left;

        var defaultHeader = Header(pane, 60);
        defaultHeader.Title.Should().Be(@"D:\Work");
        defaultHeader.Columns.Select(c => c.Text).Should().Equal(" Name ↑ ", " Type ", " Date ", " Size ");

        navigation.Execute(NavigationCommand.SortBySize, 10);
        var sizeHeader = Header(pane, 60);
        sizeHeader.Columns.Select(c => c.Text).Should().Equal(" Name ", " Type ", " Date ", " Size ↓ ");

        // On narrow pane where Type is hidden, sorting by Type still surfaces active sort label
        navigation.Execute(NavigationCommand.SortByType, 10);
        var narrowTypeHeader = Header(pane, 36);
        narrowTypeHeader.Columns.Select(c => c.Text).Should().Equal(" Type ↑ ", " Size ");

        // Error takes priority over headers on constrained width
        navigation.Execute(NavigationCommand.Open, 10).ReadRequest!.Complete(DirectoryListing.Failure(DirectoryReadError.ReadFailed));
        var errorHeader = Header(pane, 30);
        errorHeader.Title.Should().Be("Could not read directory");
        errorHeader.Columns.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1_234_560_000_000L, "1234.6 GB")]
    [InlineData(12_345_678_900_000L, " 12346 GB")]
    [InlineData(999_999_499_999_999L, "999999 GB")]
    [InlineData(999_999_500_000_000L, "   1e6 GB")]
    [InlineData(1_234_567_000_000_000L, "1.23e6 GB")]
    [InlineData(long.MaxValue, "9.22e9 GB")]
    public void Entry_PreservesSizeUnitForTerabyteFilesInWidePane(long sizeBytes, string expectedSizeCell)
    {
        var utc = TimeZoneInfo.Utc;
        var created = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
        var entry = new PaneEntry(@"D:\Images", new DirectoryEntry("disk.img", false, created, sizeBytes));
        var layout = PaneColumnLayout.Create(90);

        var selected = Entry(entry, 90, selected: true, timeZone: utc);
        var unselected = Entry(entry, 90, selected: false, timeZone: utc);

        TerminalText.MeasureColumns(selected).Should().Be(90);
        TerminalText.MeasureColumns(unselected).Should().BeLessThanOrEqualTo(89);
        selected.Substring(layout.SizeX, layout.SizeWidth).Should().Be(expectedSizeCell);
        unselected.Should().EndWith(expectedSizeCell.TrimStart());
        unselected.Should().NotContain("…");
    }

    [Fact]
    public void Header_ShowsMarkedAndHiddenCountsInFullOnWideAndCompactOnNarrowPanes()
    {
        var nav = new DirectoryNavigation(@"D:\Work");
        nav.InitialRead.Complete(new DirectoryListing([new("Sub", true), new("a.txt", false), new("b.txt", false)]));
        var pane = nav.Left;

        // Expand Sub, mark child, collapse Sub, mark a.txt -> 2 marked, 1 hidden
        nav.Execute(NavigationCommand.Expand, 10).ReadRequest!.Complete(new DirectoryListing([new("child.txt", false)]));
        nav.Execute(NavigationCommand.Down, 10); // child.txt
        nav.Execute(NavigationCommand.ToggleMark, 10);
        nav.Execute(NavigationCommand.Up, 10); // Sub
        nav.Execute(NavigationCommand.Collapse, 10);
        nav.Execute(NavigationCommand.Down, 10); // a.txt
        nav.Execute(NavigationCommand.ToggleMark, 10);

        pane.MarkCount.Should().Be(2);
        pane.HiddenMarkCount.Should().Be(1);

        var wide = Header(pane, 100);
        wide.Columns.Select(c => c.Text).Should().Contain(" 2 marked · 1 hidden ");

        var medium = Header(pane, 45);
        medium.Columns.Select(c => c.Text).Should().Contain(" M2 H1 ");

        var narrow = Header(pane, 16);
        narrow.Columns.Select(c => c.Text).Should().Contain(" M2 H1 ");

        pane.PrepareFullRefresh().Single().Complete(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        var error = Header(pane, 24, "Ctrl+R");
        error.Title.Should().StartWith("Access");
        error.Columns.Select(c => c.Text).Should().Contain(" M2 H1 ");

        pane.PrepareFullRefresh().Single().Complete(new DirectoryListing([new("Sub", true), new("a.txt", false)]));
        pane.RefreshError.Should().BeNull();
        Header(pane, 24).Columns.Select(c => c.Text).Should().Contain(" M2 H1 ");
    }
}
