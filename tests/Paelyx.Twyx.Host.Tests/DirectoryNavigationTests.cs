using Xunit;
using static Paelyx.Twyx.Host.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests;

public class DirectoryNavigationTests
{
    [Fact]
    public void InitialRead_SharesListingAndKeepsPaneSelectedWhileLoading()
    {
        var navigation = new DirectoryNavigation("root");
        var request = navigation.InitialRead();
        var listing = new DirectoryListing([new("folder", true)]);

        Assert.Same(navigation.Left, navigation.Active);
        Assert.Equal("root", request.Path);
        Assert.Null(navigation.Execute(Open, 5));
        navigation.Execute(SwitchPane, 5);
        request.Complete(listing);

        Assert.Same(navigation.Right, navigation.Active);
        Assert.Same(listing, navigation.Left.Listing);
        Assert.Same(listing, navigation.Right.Listing);
        Assert.Equal((0, 0), Position(navigation.Left));
        Assert.Equal((0, 0), Position(navigation.Right));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Access denied")]
    public void InitialRead_WithoutEntriesHasNoCursor(string? error)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead().Complete(new DirectoryListing([], error));

        navigation.Execute(End, 1);
        navigation.Execute(PageDown, 1);
        Assert.Null(navigation.Execute(Open, 1));

        Assert.Equal(error, navigation.Active.Listing!.Error);
        Assert.Null(navigation.Active.LoadingPath);
        Assert.Null(navigation.Active.Cursor);
        Assert.Equal(0, navigation.Active.Top);
    }

    [Theory]
    [InlineData(5, 0, 0, 0)]
    [InlineData(5, 1, 5, 5)]
    [InlineData(5, 2, 10, 7)]
    [InlineData(5, 3, 11, 7)]
    [InlineData(1, 1, 1, 1)]
    [InlineData(20, 1, 11, 0)]
    [InlineData(0, 1, 0, 0)]
    public void PageDown_MovesByViewportAndClampsLastPage(int rows, int pages, int cursor, int top)
    {
        var data = new Builder().WithDirectories(12).WithExpectedPosition(cursor, top);
        var navigation = Prepare(data);

        for (var i = 0; i < pages; i++)
            navigation.Execute(PageDown, rows);

        Assert.Equal(data.Expected, Position(navigation.Active));
    }

    [Fact]
    public void PageCommands_PreserveScreenRowUntilPartialPage()
    {
        var navigation = Prepare(new Builder().WithDirectories(12));
        navigation.Execute(Down, 5);
        navigation.Execute(Down, 5);

        navigation.Execute(PageDown, 5);
        Assert.Equal((7, 5), Position(navigation.Active));
        navigation.Execute(PageDown, 5);
        Assert.Equal((11, 7), Position(navigation.Active));
        navigation.Execute(PageUp, 5);
        Assert.Equal((6, 2), Position(navigation.Active));
        navigation.Execute(PageUp, 5);
        Assert.Equal((1, 0), Position(navigation.Active));
        navigation.Execute(PageUp, 5);
        Assert.Equal((0, 0), Position(navigation.Active));
    }

    [Fact]
    public void Arrows_StopAtEndsAndScrollOnlyWhenNecessary()
    {
        var navigation = Prepare(new Builder().WithDirectories(4));
        navigation.Execute(End, 2);
        navigation.Execute(Down, 2);
        Assert.Equal((3, 2), Position(navigation.Active));
        navigation.Execute(Up, 2);
        Assert.Equal((2, 2), Position(navigation.Active));
        navigation.Execute(Up, 2);
        Assert.Equal((1, 1), Position(navigation.Active));
        navigation.Execute(Home, 2);
        navigation.Execute(Up, 2);
        Assert.Equal((0, 0), Position(navigation.Active));
        navigation.Execute(Down, 1);
        Assert.Equal((1, 1), Position(navigation.Active));
    }

    [Fact]
    public void Resize_RepositionsBothPanesWithoutLosingTheirCursors()
    {
        var navigation = Prepare(new Builder().WithDirectories(12));
        navigation.Execute(End, 5);
        navigation.Execute(SwitchPane, 5);
        navigation.Execute(Down, 5);
        navigation.Execute(SwitchPane, 5);
        Assert.Equal((11, 7), Position(navigation.Active));

        navigation.Resize(0);
        Assert.Equal((11, 7), Position(navigation.Left));
        navigation.Resize(1);
        Assert.Equal((11, 11), Position(navigation.Left));
        Assert.Equal((1, 1), Position(navigation.Right));
        navigation.Resize(8);
        Assert.Equal((11, 4), Position(navigation.Left));
        Assert.Equal((1, 1), Position(navigation.Right));
    }

    [Fact]
    public void Open_ConcurrentReadsCompleteInReverseOrderOnTheirOriginalPanes()
    {
        var navigation = Prepare(new Builder().WithDirectories(3));
        var left = navigation.Execute(Open, 1)!;
        navigation.Execute(Down, 1);
        Assert.Null(navigation.Execute(Open, 1));
        Assert.Equal((0, 0), Position(navigation.Left));
        navigation.Execute(SwitchPane, 1);
        navigation.Execute(End, 1);
        var right = navigation.Execute(Open, 1)!;
        navigation.Execute(SwitchPane, 1);
        Assert.Equal(Path.Combine("root", "dir0"), left.Path);
        Assert.Equal(Path.Combine("root", "dir2"), right.Path);

        var rightListing = new DirectoryListing([new("file", false)]);
        right.Complete(rightListing);
        Assert.Same(navigation.Left, navigation.Active);
        Assert.Equal(left.Path, navigation.Left.LoadingPath);
        Assert.Equal("root", navigation.Left.Path);
        Assert.Equal(right.Path, navigation.Right.Path);
        Assert.Same(rightListing, navigation.Right.Listing);
        Assert.Equal((0, 0), Position(navigation.Right));

        navigation.Execute(SwitchPane, 1);
        left.Complete(new DirectoryListing([]));
        Assert.Same(navigation.Right, navigation.Active);
        Assert.Equal(left.Path, navigation.Left.Path);
        Assert.Null(navigation.Left.Cursor);
        Assert.Empty(navigation.Left.Listing!.Entries);
        Assert.Same(rightListing, navigation.Right.Listing);
        Assert.Null(navigation.Execute(Open, 1));
        Assert.Null(navigation.Right.LoadingPath);
    }

    [Theory]
    [InlineData("Access denied")]
    [InlineData("Could not read directory")]
    public void Open_FailurePreservesSelectionAndAllowsRetry(string error)
    {
        var navigation = Prepare(new Builder().WithDirectories(3));
        var pane = navigation.Left;
        var listing = pane.Listing;
        navigation.Execute(End, 1);
        var request = navigation.Execute(Open, 1)!;

        request.Complete(new DirectoryListing([], error));
        navigation.Execute(SwitchPane, 1);
        navigation.Execute(Down, 1);
        Assert.Equal(error, pane.OpenError);
        Assert.Equal("root", pane.Path);
        Assert.Same(listing, pane.Listing);
        Assert.Equal((2, 2), Position(pane));

        navigation.Execute(SwitchPane, 1);
        var retry = navigation.Execute(Open, 1)!;
        Assert.Null(pane.OpenError);
        Assert.Equal(request.Path, retry.Path);
        retry.Complete(new DirectoryListing([new("file", false)]));
        Assert.Equal(request.Path, pane.Path);
        Assert.Equal((0, 0), Position(pane));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\share\")]
    public void Parent_AtRootDoesNotStartRead(string root)
    {
        var navigation = new DirectoryNavigation(root);
        navigation.InitialRead().Complete(new DirectoryListing([new("folder", true)]));

        Assert.Null(navigation.Execute(Parent, 1));
        Assert.Null(navigation.Active.LoadingPath);
        Assert.Equal(root, navigation.Active.Path);
        Assert.Equal((0, 0), Position(navigation.Active));
    }

    [Fact]
    public void Parent_SelectsChildInOriginalPaneEvenAfterSwitch()
    {
        var navigation = new DirectoryNavigation(@"C:\Work\Child\");
        Assert.Null(navigation.Execute(Parent, 1));
        navigation.InitialRead().Complete(new DirectoryListing([], "Access denied"));

        var request = navigation.Execute(Parent, 1)!;
        Assert.Equal(@"C:\Work", request.Path);
        Assert.Null(navigation.Execute(Parent, 1));
        navigation.Execute(SwitchPane, 1);
        request.Complete(new DirectoryListing([new("other", true), new("child", true)]));

        Assert.Same(navigation.Right, navigation.Active);
        Assert.Equal(@"C:\Work\Child\", navigation.Right.Path);
        Assert.Equal(request.Path, navigation.Left.Path);
        Assert.Equal((1, 1), Position(navigation.Left));
    }

    [Fact]
    public void Parent_FailedReadPreservesPositionAndRetryHandlesMissingChild()
    {
        var navigation = new DirectoryNavigation(@"C:\Child");
        var listing = new DirectoryListing([new("first", false), new("second", false)]);
        navigation.InitialRead().Complete(listing);
        navigation.Execute(End, 1);

        navigation.Execute(Parent, 1)!.Complete(new DirectoryListing([], "Access denied"));
        Assert.Equal("Access denied", navigation.Active.OpenError);
        Assert.Equal(@"C:\Child", navigation.Active.Path);
        Assert.Same(listing, navigation.Active.Listing);
        Assert.Equal((1, 1), Position(navigation.Active));

        navigation.Execute(Parent, 1)!.Complete(new DirectoryListing([new("other", true), new("Child", false)]));
        Assert.Null(navigation.Active.OpenError);
        Assert.Equal(@"C:\", navigation.Active.Path);
        Assert.Equal((0, 0), Position(navigation.Active));
    }

    private static (int? Cursor, int Top) Position(DirectoryPane pane) => (pane.Cursor, pane.Top);

    private static DirectoryNavigation Prepare(Builder data)
    {
        var navigation = new DirectoryNavigation("root");
        navigation.InitialRead().Complete(new DirectoryListing([.. data.Entries]));
        return navigation;
    }

    private sealed class Builder
    {
        public List<DirectoryEntry> Entries { get; } = [];
        public (int? Cursor, int Top) Expected { get; private set; }

        public Builder WithDirectories(int count)
        {
            for (var i = 0; i < count; i++)
                Entries.Add(new DirectoryEntry($"dir{i}", true));
            return this;
        }

        public Builder WithExpectedPosition(int cursor, int top)
        {
            Expected = (cursor, top);
            return this;
        }
    }
}
