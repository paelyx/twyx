using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal;

public class TerminalAppTests
{
    private static readonly HashSet<FileCommand> AllCommands =
    [
        FileCommand.Rename,
        FileCommand.Copy,
        FileCommand.Move,
        FileCommand.NewFolder,
        FileCommand.Recycle,
        FileCommand.DeletePermanently,
        FileCommand.NewFile
    ];

    [Theory]
    [InlineData(KeyCode.N | KeyCode.AltMask, KeyCode.Null)]
    [InlineData((KeyCode)'т' | KeyCode.AltMask, (KeyCode)'n')]
    public void HandleMainWindowKeyDown_AltNTriggersOnlyNewFileAcrossLayouts(KeyCode code, KeyCode baseLayout)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, navs, files) = Dispatch(key, CommandKeyBindings.Default);

        key.Handled.Should().BeTrue();
        quitCount.Should().Be(0);
        navs.Should().BeEmpty();
        files.Should().Equal(FileCommand.NewFile);
    }

    [Theory]
    [InlineData(KeyCode.N | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.SortByName)]
    [InlineData((KeyCode)'т' | KeyCode.CtrlMask, (KeyCode)'n', NavigationCommand.SortByName)]
    [InlineData(KeyCode.T | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.SortByType)]
    [InlineData((KeyCode)'е' | KeyCode.CtrlMask, (KeyCode)'t', NavigationCommand.SortByType)]
    [InlineData(KeyCode.D | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.SortByDate)]
    [InlineData((KeyCode)'в' | KeyCode.CtrlMask, (KeyCode)'d', NavigationCommand.SortByDate)]
    [InlineData(KeyCode.S | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.SortBySize)]
    [InlineData((KeyCode)'ы' | KeyCode.CtrlMask, (KeyCode)'s', NavigationCommand.SortBySize)]
    [InlineData(KeyCode.R | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.Refresh)]
    [InlineData((KeyCode)'к' | KeyCode.CtrlMask, (KeyCode)'r', NavigationCommand.Refresh)]
    [InlineData(KeyCode.CursorUp | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.BranchUp)]
    [InlineData(KeyCode.CursorDown | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.BranchDown)]
    public void HandleMainWindowKeyDown_CtrlSortRefreshAndBranchKeysDispatchOnlyNavigation(
        KeyCode code, KeyCode baseLayout, NavigationCommand expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, navs, files) = Dispatch(key, CommandKeyBindings.Default);

        key.Handled.Should().BeTrue();
        quitCount.Should().Be(0);
        navs.Should().Equal(expected);
        files.Should().BeEmpty();
    }

    [Theory]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask, KeyCode.Null)]
    [InlineData((KeyCode)'й' | KeyCode.CtrlMask, (KeyCode)'q')]
    public void HandleMainWindowKeyDown_CtrlQRequestsQuitAcrossLayouts(KeyCode code, KeyCode baseLayout)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, navs, files) = Dispatch(key, CommandKeyBindings.Default);

        key.Handled.Should().BeTrue();
        quitCount.Should().Be(1);
        navs.Should().BeEmpty();
        files.Should().BeEmpty();
    }

    [Theory]
    [InlineData(KeyCode.Q, KeyCode.Null)]
    [InlineData((KeyCode)'й', (KeyCode)'q')]
    [InlineData(KeyCode.T | KeyCode.AltMask, KeyCode.Null)]
    [InlineData(KeyCode.D | KeyCode.AltMask, KeyCode.Null)]
    [InlineData(KeyCode.S | KeyCode.AltMask, KeyCode.Null)]
    [InlineData(KeyCode.N | KeyCode.CtrlMask | KeyCode.ShiftMask, KeyCode.Null)]
    [InlineData(KeyCode.N | KeyCode.CtrlMask | KeyCode.AltMask, KeyCode.Null)]
    [InlineData(KeyCode.N | KeyCode.AltMask | KeyCode.ShiftMask, KeyCode.Null)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask | KeyCode.ShiftMask, KeyCode.Null)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask | KeyCode.AltMask, KeyCode.Null)]
    public void HandleMainWindowKeyDown_IgnoresFormerShortcutsAndExtraModifiers(KeyCode code, KeyCode baseLayout)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, navs, files) = Dispatch(key, CommandKeyBindings.Default);

        key.Handled.Should().BeFalse();
        quitCount.Should().Be(0);
        navs.Should().BeEmpty();
        files.Should().BeEmpty();
    }

    [Fact]
    public void HandleMainWindowKeyDown_FormerShortcutsCanBeExplicitlyBoundToFileCommands()
    {
        CommandKeyBindings.TryBuild(
            new Dictionary<string, string?> { ["copy"] = "Q", ["move"] = "Alt+S" },
            out var bindings,
            out var error,
            out var warning).Should().BeTrue(error);
        warning.Should().BeNull();

        var qKey = new Key(KeyCode.Q);
        var (qQuit, qNav, qFiles) = Dispatch(qKey, bindings!);
        qKey.Handled.Should().BeTrue();
        qQuit.Should().Be(0);
        qNav.Should().BeEmpty();
        qFiles.Should().Equal(FileCommand.Copy);

        var altSKey = new Key(KeyCode.S | KeyCode.AltMask);
        var (sQuit, sNav, sFiles) = Dispatch(altSKey, bindings!);
        altSKey.Handled.Should().BeTrue();
        sQuit.Should().Be(0);
        sNav.Should().BeEmpty();
        sFiles.Should().Equal(FileCommand.Move);
    }

    private static (int QuitCount, List<NavigationCommand> Navs, List<FileCommand> Files) Dispatch(
        Key key,
        CommandKeyBindings bindings)
    {
        var quitCount = 0;
        var navs = new List<NavigationCommand>();
        var files = new List<FileCommand>();

        TerminalApp.HandleMainWindowKeyDown(
            key,
            bindings,
            AllCommands,
            hasCoordinator: true,
            () => quitCount++,
            navs.Add,
            files.Add);

        return (quitCount, navs, files);
    }
}
