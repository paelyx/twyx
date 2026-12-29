using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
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
    [InlineData(KeyCode.N | KeyCode.CtrlMask, KeyCode.Null)]
    [InlineData((KeyCode)'т' | KeyCode.CtrlMask, (KeyCode)'n')]
    public void HandleMainWindowKeyDown_CtrlNTriggersOnlyNewFileAcrossLayouts(KeyCode code, KeyCode baseLayout)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, helpCount, navs, files) = Dispatch(key, TestSettings.DefaultBindings);

        key.Handled.Should().BeTrue();
        quitCount.Should().Be(0);
        helpCount.Should().Be(0);
        navs.Should().BeEmpty();
        files.Should().Equal(FileCommand.NewFile);
    }

    [Theory]
    [InlineData(KeyCode.N | KeyCode.AltMask, KeyCode.Null, NavigationCommand.SortByName)]
    [InlineData((KeyCode)'т' | KeyCode.AltMask, (KeyCode)'n', NavigationCommand.SortByName)]
    [InlineData(KeyCode.T | KeyCode.AltMask, KeyCode.Null, NavigationCommand.SortByType)]
    [InlineData((KeyCode)'е' | KeyCode.AltMask, (KeyCode)'t', NavigationCommand.SortByType)]
    [InlineData(KeyCode.D | KeyCode.AltMask, KeyCode.Null, NavigationCommand.SortByDate)]
    [InlineData((KeyCode)'в' | KeyCode.AltMask, (KeyCode)'d', NavigationCommand.SortByDate)]
    [InlineData(KeyCode.S | KeyCode.AltMask, KeyCode.Null, NavigationCommand.SortBySize)]
    [InlineData((KeyCode)'ы' | KeyCode.AltMask, (KeyCode)'s', NavigationCommand.SortBySize)]
    [InlineData(KeyCode.R | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.Refresh)]
    [InlineData((KeyCode)'к' | KeyCode.CtrlMask, (KeyCode)'r', NavigationCommand.Refresh)]
    [InlineData(KeyCode.CursorUp | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.BranchUp)]
    [InlineData(KeyCode.CursorDown | KeyCode.CtrlMask, KeyCode.Null, NavigationCommand.BranchDown)]
    public void HandleMainWindowKeyDown_AltSortCtrlRefreshAndBranchKeysDispatchOnlyNavigation(
        KeyCode code, KeyCode baseLayout, NavigationCommand expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, helpCount, navs, files) = Dispatch(key, TestSettings.DefaultBindings);

        key.Handled.Should().BeTrue();
        quitCount.Should().Be(0);
        helpCount.Should().Be(0);
        navs.Should().Equal(expected);
        files.Should().BeEmpty();
    }

    [Fact]
    public void HandleMainWindowKeyDown_F1TriggersShowKeybindingsInPaneAndDriveSelector()
    {
        var key = new Key(KeyCode.F1);
        var (quitCount, helpCount, navs, files) = Dispatch(key, TestSettings.DefaultBindings);

        key.Handled.Should().BeTrue();
        quitCount.Should().Be(0);
        helpCount.Should().Be(1);
        navs.Should().BeEmpty();
        files.Should().BeEmpty();

        var driveHelp = 0;
        var driveKey = new Key(KeyCode.F1);
        TerminalApp.HandleMainWindowKeyDown(
            driveKey,
            TestSettings.DefaultBindings,
            AllCommands,
            hasCoordinator: true,
            () => { },
            _ => { },
            _ => { },
            isSelectingDrive: true,
            onShowKeybindings: () => driveHelp++);
        driveKey.Handled.Should().BeTrue();
        driveHelp.Should().Be(1);
    }

    [Theory]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask, KeyCode.Null)]
    [InlineData((KeyCode)'й' | KeyCode.CtrlMask, (KeyCode)'q')]
    public void HandleMainWindowKeyDown_CtrlQRequestsQuitAcrossLayouts(KeyCode code, KeyCode baseLayout)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, helpCount, navs, files) = Dispatch(key, TestSettings.DefaultBindings);

        key.Handled.Should().BeTrue();
        quitCount.Should().Be(1);
        helpCount.Should().Be(0);
        navs.Should().BeEmpty();
        files.Should().BeEmpty();
    }

    [Theory]
    [InlineData(KeyCode.Q, KeyCode.Null)]
    [InlineData((KeyCode)'й', (KeyCode)'q')]
    [InlineData(KeyCode.T | KeyCode.CtrlMask, KeyCode.Null)]
    [InlineData(KeyCode.S | KeyCode.CtrlMask, KeyCode.Null)]
    [InlineData(KeyCode.N | KeyCode.CtrlMask | KeyCode.ShiftMask, KeyCode.Null)]
    [InlineData(KeyCode.N | KeyCode.CtrlMask | KeyCode.AltMask, KeyCode.Null)]
    [InlineData(KeyCode.N | KeyCode.AltMask | KeyCode.ShiftMask, KeyCode.Null)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask | KeyCode.ShiftMask, KeyCode.Null)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask | KeyCode.AltMask, KeyCode.Null)]
    public void HandleMainWindowKeyDown_IgnoresFormerShortcutsAndExtraModifiers(KeyCode code, KeyCode baseLayout)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var (quitCount, helpCount, navs, files) = Dispatch(key, TestSettings.DefaultBindings);

        key.Handled.Should().BeFalse();
        quitCount.Should().Be(0);
        helpCount.Should().Be(0);
        navs.Should().BeEmpty();
        files.Should().BeEmpty();
    }

    [Fact]
    public void HandleMainWindowKeyDown_RemappedNavigationQuitAndFileCommandsRemoveOldTriggers()
    {
        var bindings = TestSettings.WithKeybindings("""
            {
              "moveDown": "J",
              "quit": "F10",
              "copy": "Q",
              "move": "Ctrl+S"
            }
            """, out var warning);
        warning.Should().BeNull();

        // Old triggers no longer work
        var oldDown = new Key(KeyCode.CursorDown);
        Dispatch(oldDown, bindings).Navs.Should().BeEmpty();
        oldDown.Handled.Should().BeFalse();

        var oldQuit = new Key(KeyCode.Q | KeyCode.CtrlMask);
        Dispatch(oldQuit, bindings).QuitCount.Should().Be(0);
        oldQuit.Handled.Should().BeFalse();

        // New triggers work
        var jKey = new Key(KeyCode.J);
        var (_, _, jNav, _) = Dispatch(jKey, bindings);
        jKey.Handled.Should().BeTrue();
        jNav.Should().Equal(NavigationCommand.Down);

        var f10Key = new Key(KeyCode.F10);
        var (f10Quit, _, _, _) = Dispatch(f10Key, bindings);
        f10Key.Handled.Should().BeTrue();
        f10Quit.Should().Be(1);

        var qKey = new Key(KeyCode.Q);
        var (qQuit, _, qNav, qFiles) = Dispatch(qKey, bindings);
        qKey.Handled.Should().BeTrue();
        qQuit.Should().Be(0);
        qNav.Should().BeEmpty();
        qFiles.Should().Equal(FileCommand.Copy);

        var ctrlSKey = new Key(KeyCode.S | KeyCode.CtrlMask);
        var (sQuit, _, sNav, sFiles) = Dispatch(ctrlSKey, bindings);
        ctrlSKey.Handled.Should().BeTrue();
        sQuit.Should().Be(0);
        sNav.Should().BeEmpty();
        sFiles.Should().Equal(FileCommand.Move);
    }

    [Fact]
    public void HandleMainWindowKeyDown_DriveSelectionModeInterceptsNavigationLettersAndEscBeforeFileCommands()
    {
        var quitCount = 0;
        var navs = new List<NavigationCommand>();
        var files = new List<FileCommand>();
        var beginSides = new List<PaneSide>();
        var moves = new List<int>();
        var confirms = 0;
        var letters = new List<char>();
        var cancels = 0;

        void Send(Key key, bool selecting = true) => TerminalApp.HandleMainWindowKeyDown(
            key,
            TestSettings.DefaultBindings,
            AllCommands,
            hasCoordinator: true,
            () => quitCount++,
            navs.Add,
            files.Add,
            isSelectingDrive: selecting,
            onBeginDriveSelection: beginSides.Add,
            onMoveDriveSelection: moves.Add,
            onConfirmDriveSelection: () => confirms++,
            onConfirmDriveLetter: letters.Add,
            onCancelDriveSelection: () => cancels++);

        // Alt+1 / Alt+2 enter or switch side
        Send(new Key(KeyCode.D1 | KeyCode.AltMask), selecting: false);
        Send(new Key(KeyCode.D2 | KeyCode.AltMask), selecting: true);
        beginSides.Should().Equal(PaneSide.Left, PaneSide.Right);

        // Arrows, Enter, and physical letter (EN & RU)
        Send(new Key(KeyCode.CursorLeft));
        Send(new Key(KeyCode.CursorRight));
        moves.Should().Equal(-1, 1);

        Send(new Key(KeyCode.Enter));
        confirms.Should().Be(1);

        Send(new Key(KeyCode.E));
        Send(new Key((KeyCode)'у') { BaseLayoutKeyCode = (KeyCode)'e' });
        letters.Should().Equal('E', 'E');

        // Modified letters, Tab, F2, Delete, Ctrl+N are swallowed without triggering normal commands
        foreach (var blocked in new[]
        {
            new Key(KeyCode.E | KeyCode.ShiftMask),
            new Key(KeyCode.E | KeyCode.CtrlMask),
            new Key(KeyCode.N | KeyCode.CtrlMask),
            new Key(KeyCode.Tab),
            new Key(KeyCode.F2),
            new Key(KeyCode.Delete)
        })
        {
            Send(blocked);
            blocked.Handled.Should().BeTrue();
        }

        navs.Should().BeEmpty();
        files.Should().BeEmpty();

        // First Esc cancels drive selection, NOT CancelOperation
        Send(new Key(KeyCode.Esc));
        cancels.Should().Be(1);
        files.Should().BeEmpty();

        // Second Esc (outside selection) triggers CancelOperation
        Send(new Key(KeyCode.Esc), selecting: false);
        files.Should().Equal(FileCommand.CancelOperation);

        // Ctrl+Q always quits even during drive selection
        Send(new Key(KeyCode.Q | KeyCode.CtrlMask), selecting: true);
        quitCount.Should().Be(1);
    }

    [Fact]
    public void HandleMainWindowKeyDown_HiddenDriveBarIgnoresDriveSelectorAndKeepsListInputActive()
    {
        var navs = new List<NavigationCommand>();
        var beginSides = new List<PaneSide>();
        var confirms = 0;

        void Send(Key key, bool selecting = false) => TerminalApp.HandleMainWindowKeyDown(
            key,
            TestSettings.DefaultBindings,
            AllCommands,
            hasCoordinator: true,
            () => { },
            navs.Add,
            _ => { },
            isSelectingDrive: selecting,
            onBeginDriveSelection: beginSides.Add,
            onConfirmDriveSelection: () => confirms++,
            canSelectDrive: false);

        var alt2 = new Key(KeyCode.D2 | KeyCode.AltMask);
        Send(alt2);
        alt2.Handled.Should().BeTrue();
        beginSides.Should().BeEmpty();

        Send(new Key(KeyCode.Tab), selecting: true);
        Send(new Key(KeyCode.CursorDown), selecting: true);
        Send(new Key(KeyCode.Enter), selecting: true);
        confirms.Should().Be(0);
        navs.Should().Equal(NavigationCommand.SwitchPane, NavigationCommand.Down, NavigationCommand.Open);

        var positions = new List<int>();
        var filterTexts = new List<string>();
        var digit1 = new Key(KeyCode.D1) { BaseLayoutKeyCode = KeyCode.D1, AssociatedText = "1" };
        TerminalApp.HandleMainWindowKeyDown(
            digit1,
            TestSettings.DefaultBindings,
            AllCommands,
            hasCoordinator: true,
            () => { },
            navs.Add,
            _ => { },
            isSelectingDrive: true,
            canSelectDrive: false,
            typeToFilter: true,
            onFilterText: filterTexts.Add,
            onSelectDriveByPosition: positions.Add);
        positions.Should().BeEmpty();
        filterTexts.Should().Equal("1");
    }

    [Fact]
    public void HandleMainWindowKeyDown_DriveSelectionMode_SelectsPositions1To9AndSwallowsZeroAndModifiedDigits()
    {
        var positions = new List<int>();
        var beginSides = new List<PaneSide>();
        var moves = new List<int>();
        var letters = new List<char>();
        var confirms = 0;
        var cancels = 0;
        var filterTexts = new List<string>();
        var fileCommands = new List<FileCommand>();

        void Send(Key key) => TerminalApp.HandleMainWindowKeyDown(
            key,
            TestSettings.DefaultBindings,
            AllCommands,
            hasCoordinator: true,
            () => { },
            _ => { },
            fileCommands.Add,
            isSelectingDrive: true,
            onBeginDriveSelection: beginSides.Add,
            onMoveDriveSelection: moves.Add,
            onConfirmDriveSelection: () => confirms++,
            onConfirmDriveLetter: letters.Add,
            onCancelDriveSelection: () => cancels++,
            typeToFilter: true,
            onFilterText: filterTexts.Add,
            onSelectDriveByPosition: positions.Add);

        // Unmodified digits 1..9 dispatch positional selection (including BaseLayoutKeyCode mapping)
        for (var i = 1; i <= 9; i++)
        {
            var code = (KeyCode)((uint)KeyCode.D0 + i);
            var key = new Key(code) { BaseLayoutKeyCode = code, AssociatedText = i.ToString() };
            Send(key);
            key.Handled.Should().BeTrue();
        }

        positions.Should().Equal(1, 2, 3, 4, 5, 6, 7, 8, 9);

        // 0, Shift+digits, Ctrl+digits, Alt+3, AltGr+2 are swallowed without selecting or filtering
        foreach (var blocked in new[]
        {
            new Key(KeyCode.D0) { BaseLayoutKeyCode = KeyCode.D0, AssociatedText = "0" },
            new Key(KeyCode.D1 | KeyCode.ShiftMask) { BaseLayoutKeyCode = KeyCode.D1, AssociatedText = "!" },
            new Key(KeyCode.D2 | KeyCode.CtrlMask) { BaseLayoutKeyCode = KeyCode.D2 },
            new Key(KeyCode.D3 | KeyCode.AltMask) { BaseLayoutKeyCode = KeyCode.D3 },
            new AltGrKey('2')
        })
        {
            Send(blocked);
            blocked.Handled.Should().BeTrue();
        }

        positions.Should().HaveCount(9);
        filterTexts.Should().BeEmpty();
        moves.Should().BeEmpty();
        letters.Should().BeEmpty();
        confirms.Should().Be(0);
        cancels.Should().Be(0);
        fileCommands.Should().BeEmpty();

        // Alt+1 and Alt+2 still switch selector side
        Send(new Key(KeyCode.D1 | KeyCode.AltMask));
        Send(new Key(KeyCode.D2 | KeyCode.AltMask));
        beginSides.Should().Equal(PaneSide.Left, PaneSide.Right);
    }

    [Fact]
    public void HandleMainWindowKeyDown_DriveSelectionMode_RespectsRemappedConfirmAndCancelAlongsideDigits()
    {
        var bindings = TestSettings.WithKeybindings("""
            {
              "driveConfirm": "F4",
              "driveCancel": "F8"
            }
            """, out var warning);
        warning.Should().BeNull();

        var positions = new List<int>();
        var confirms = 0;
        var cancels = 0;
        var fileCommands = new List<FileCommand>();

        void Send(Key key) => TerminalApp.HandleMainWindowKeyDown(
            key,
            bindings,
            AllCommands,
            hasCoordinator: true,
            () => { },
            _ => { },
            fileCommands.Add,
            isSelectingDrive: true,
            onConfirmDriveSelection: () => confirms++,
            onCancelDriveSelection: () => cancels++,
            onSelectDriveByPosition: positions.Add);

        Send(new Key(KeyCode.D2));
        Send(new Key(KeyCode.Enter)); // old confirm no longer triggers
        Send(new Key(KeyCode.Esc));   // old cancel no longer triggers or cancels operation
        positions.Should().Equal(2);
        confirms.Should().Be(0);
        cancels.Should().Be(0);
        fileCommands.Should().BeEmpty();

        Send(new Key(KeyCode.F4));
        Send(new Key(KeyCode.F8));
        confirms.Should().Be(1);
        cancels.Should().Be(1);
    }

    private static (int QuitCount, int HelpCount, List<NavigationCommand> Navs, List<FileCommand> Files) Dispatch(
        Key key,
        CommandKeyBindings bindings)
    {
        var quitCount = 0;
        var helpCount = 0;
        var navs = new List<NavigationCommand>();
        var files = new List<FileCommand>();

        TerminalApp.HandleMainWindowKeyDown(
            key,
            bindings,
            AllCommands,
            hasCoordinator: true,
            () => quitCount++,
            navs.Add,
            files.Add,
            onShowKeybindings: () => helpCount++);

        return (quitCount, helpCount, navs, files);
    }

    [Theory]
    [InlineData(KeyCode.D | KeyCode.CtrlMask, KeyCode.Null, false, FileCommand.ShowFavorites)]
    [InlineData((KeyCode)'в' | KeyCode.CtrlMask, (KeyCode)'d', false, FileCommand.ShowFavorites)]
    [InlineData(KeyCode.D | KeyCode.CtrlMask | KeyCode.ShiftMask, KeyCode.Null, false, FileCommand.AddFavorite)]
    [InlineData((KeyCode)'в' | KeyCode.CtrlMask | KeyCode.ShiftMask, (KeyCode)'d', true, FileCommand.AddFavorite)]
    public void HandleMainWindowKeyDown_FavoritesWorkAcrossEnRuWithoutCoordinatorAndRespectDriveSelector(
        KeyCode code,
        KeyCode baseLayout,
        bool filterActive,
        FileCommand expected)
    {
        var available = new HashSet<FileCommand> { FileCommand.ShowFavorites, FileCommand.AddFavorite };
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var files = new List<FileCommand>();

        TerminalApp.HandleMainWindowKeyDown(
            key,
            TestSettings.DefaultBindings,
            available,
            hasCoordinator: false,
            () => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(),
            files.Add,
            isSelectingDrive: false,
            isFilterActive: filterActive);

        key.Handled.Should().BeTrue();
        files.Should().Equal(expected);

        var driveKey = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var driveFiles = new List<FileCommand>();
        TerminalApp.HandleMainWindowKeyDown(
            driveKey,
            TestSettings.DefaultBindings,
            available,
            hasCoordinator: false,
            () => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(),
            driveFiles.Add,
            isSelectingDrive: true);

        driveKey.Handled.Should().BeTrue();
        driveFiles.Should().BeEmpty();
    }
}
