using Paelyx.Twyx.Application.Navigation;
using Xunit;
using static Paelyx.Twyx.Terminal.DirectoryPaneRenderer;

namespace Paelyx.Twyx.Host.Tests;

public class DirectoryPaneRendererTests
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
    public void FormatEntry_ClipsWholeGraphemesAndFillsSelectedRow(
        string name, bool directory, int width, string expected)
    {
        var entry = new DirectoryEntry(name, directory);

        Assert.Equal(expected, FormatEntry(entry, width, selected: true));
        Assert.Equal(expected.Trim(), FormatEntry(entry, width, selected: false));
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
