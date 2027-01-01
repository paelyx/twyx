using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Input;

public class KeyboardInputTests
{
    private static readonly HashSet<FileCommand> EmptyCommands = [];

    private static NavigationCommand? ResolveNavigation(CommandKeyBindings bindings, Key key) =>
        MainWindowInputResolver.Resolve(key, bindings, EmptyCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true).Navigation;

    [Theory]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask, KeyCode.Null, true)]
    [InlineData(KeyCode.A | KeyCode.CtrlMask, KeyCode.Null, false)]
    [InlineData((KeyCode)'й' | KeyCode.CtrlMask, (KeyCode)'q', true)]
    [InlineData((KeyCode)'й' | KeyCode.CtrlMask, KeyCode.Q, true)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask, KeyCode.A, false)]
    [InlineData(KeyCode.Q, KeyCode.Null, false)]
    [InlineData((KeyCode)'й', (KeyCode)'q', false)]
    [InlineData(KeyCode.Q | KeyCode.ShiftMask, KeyCode.Q, false)]
    [InlineData(KeyCode.Q | KeyCode.AltMask, KeyCode.Q, false)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask | KeyCode.ShiftMask, KeyCode.Q, false)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask | KeyCode.AltMask, KeyCode.Q, false)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask, KeyCode.Q, false)]
    public void QuitDefault_RequiresCtrlPhysicalQAcrossLayouts(KeyCode code, KeyCode baseLayoutCode, bool expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayoutCode };
        var bindings = TestSettings.DefaultBindings;

        var matched = bindings.TryGetAction(InputContext.Pane, key, out var action) && action == KeyAction.Quit;
        matched.Should().Be(expected);
        if (expected)
            ResolveNavigation(bindings, key).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.CursorUp, NavigationCommand.Up, NavigationCommand.ToggleMarkAndRetreat)]
    [InlineData(KeyCode.CursorDown, NavigationCommand.Down, NavigationCommand.ToggleMarkAndAdvance)]
    [InlineData(KeyCode.Home, NavigationCommand.Home, null)]
    [InlineData(KeyCode.End, NavigationCommand.End, null)]
    [InlineData(KeyCode.PageUp, NavigationCommand.PageUp, null)]
    [InlineData(KeyCode.PageDown, NavigationCommand.PageDown, null)]
    [InlineData(KeyCode.Tab, NavigationCommand.SwitchPane, null)]
    [InlineData(KeyCode.Enter, NavigationCommand.Open, null)]
    [InlineData(KeyCode.CursorRight, NavigationCommand.Expand, null)]
    [InlineData(KeyCode.CursorLeft, NavigationCommand.Collapse, NavigationCommand.CollapseAll)]
    [InlineData(KeyCode.Backspace, NavigationCommand.Parent, null)]
    public void DefaultBindings_MapUnmodifiedNavigationKeysAndRejectExtraModifiers(
        KeyCode code,
        NavigationCommand expected,
        NavigationCommand? expectedWithShift)
    {
        var bindings = TestSettings.DefaultBindings;

        var expectedWithAlt = code == KeyCode.Home ? NavigationCommand.GoToTabHome : (NavigationCommand?)null;
        var expectedWithCtrlAlt = code switch
        {
            KeyCode.CursorLeft => NavigationCommand.PreviousTab,
            KeyCode.CursorRight => NavigationCommand.NextTab,
            _ => (NavigationCommand?)null
        };

        ResolveNavigation(bindings, new Key(code)).Should().Be(expected);
        ResolveNavigation(bindings, new Key(code | KeyCode.ShiftMask)).Should().Be(expectedWithShift);
        ResolveNavigation(bindings, new Key(code | KeyCode.AltMask)).Should().Be(expectedWithAlt);
        ResolveNavigation(bindings, new Key(code | KeyCode.CtrlMask | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(code | KeyCode.CtrlMask | KeyCode.AltMask)).Should().Be(expectedWithCtrlAlt);
        ResolveNavigation(bindings, new Key(code | KeyCode.ShiftMask | KeyCode.AltMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(code | KeyCode.CtrlMask | KeyCode.ShiftMask | KeyCode.AltMask)).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.CursorUp, NavigationCommand.BranchUp)]
    [InlineData(KeyCode.CursorDown, NavigationCommand.BranchDown)]
    [InlineData(KeyCode.R, NavigationCommand.Refresh)]
    [InlineData(KeyCode.CursorRight, NavigationCommand.OpenInRightPane)]
    [InlineData(KeyCode.CursorLeft, NavigationCommand.OpenInLeftPane)]
    [InlineData(KeyCode.Enter, null)]
    [InlineData(KeyCode.Home, null)]
    [InlineData(KeyCode.End, null)]
    [InlineData(KeyCode.PageUp, null)]
    [InlineData(KeyCode.PageDown, null)]
    [InlineData(KeyCode.Tab, null)]
    [InlineData(KeyCode.Backspace, null)]
    public void DefaultBindings_MapCtrlNavigationAndRefreshAcrossLayouts(KeyCode code, NavigationCommand? expected)
    {
        var bindings = TestSettings.DefaultBindings;

        ResolveNavigation(bindings, new Key(code | KeyCode.CtrlMask)).Should().Be(expected);

        var ruCtrlR = new Key((KeyCode)'к' | KeyCode.CtrlMask) { BaseLayoutKeyCode = (KeyCode)'r' };
        ResolveNavigation(bindings, ruCtrlR).Should().Be(NavigationCommand.Refresh);
    }

    [Theory]
    [InlineData(KeyCode.N, (KeyCode)'т', (KeyCode)'n', NavigationCommand.SortByName)]
    [InlineData(KeyCode.T, (KeyCode)'е', (KeyCode)'t', NavigationCommand.SortByType)]
    [InlineData(KeyCode.D, (KeyCode)'в', (KeyCode)'d', NavigationCommand.SortByDate)]
    [InlineData(KeyCode.S, (KeyCode)'ы', (KeyCode)'s', NavigationCommand.SortBySize)]
    public void DefaultBindings_MapAltSortKeysAcrossLayoutsAndRejectOtherModifiers(
        KeyCode enKey, KeyCode ruChar, KeyCode ruBase, NavigationCommand expected)
    {
        var bindings = TestSettings.DefaultBindings;

        ResolveNavigation(bindings, new Key(enKey | KeyCode.AltMask)).Should().Be(expected);

        var ruAlt = new Key(ruChar | KeyCode.AltMask) { BaseLayoutKeyCode = ruBase };
        ResolveNavigation(bindings, ruAlt).Should().Be(expected);

        // Unmodified, Ctrl, Shift, Ctrl+Alt, Ctrl+Shift, Alt+Shift, Ctrl+Alt+Shift must NOT map to sort
        ResolveNavigation(bindings, new Key(enKey)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask | KeyCode.AltMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.AltMask | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask)).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.P, (KeyCode)'з', (KeyCode)'p', NavigationCommand.PinTab)]
    [InlineData(KeyCode.W, (KeyCode)'ц', (KeyCode)'w', NavigationCommand.CloseTab)]
    public void DefaultBindings_MapAltTabKeysAcrossLayoutsAndRejectOtherModifiersAndAltGr(
        KeyCode enKey, KeyCode ruChar, KeyCode ruBase, NavigationCommand expected)
    {
        var bindings = TestSettings.DefaultBindings;

        ResolveNavigation(bindings, new Key(enKey | KeyCode.AltMask)).Should().Be(expected);
        ResolveNavigation(bindings, new Key(ruChar | KeyCode.AltMask) { BaseLayoutKeyCode = ruBase }).Should().Be(expected);

        // Also active in Filter context, inactive in DriveSelector context.
        MainWindowInputResolver.Resolve(new Key(enKey | KeyCode.AltMask), bindings, EmptyCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true, isFilterActive: true)
            .Navigation.Should().Be(expected);
        MainWindowInputResolver.Resolve(new Key(enKey | KeyCode.AltMask), bindings, EmptyCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true)
            .Navigation.Should().BeNull();

        // AltGr printable key never triggers tab commands.
        ResolveNavigation(bindings, new AltGrKey((char)enKey)).Should().BeNull();

        // Other modifier combinations do not match.
        ResolveNavigation(bindings, new Key(enKey)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask | KeyCode.AltMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.AltMask | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask)).Should().BeNull();
    }

    [Theory]
    [InlineData((KeyCode)'[', (KeyCode)'х', NavigationCommand.HistoryBack)]
    [InlineData((KeyCode)']', (KeyCode)'ъ', NavigationCommand.HistoryForward)]
    public void DefaultBindings_MapAltBracketsToHistoryAcrossLayoutsAndRejectOtherModifiersAndAltGr(
        KeyCode enKey, KeyCode ruChar, NavigationCommand expected)
    {
        var bindings = TestSettings.DefaultBindings;

        ResolveNavigation(bindings, new Key(enKey | KeyCode.AltMask)).Should().Be(expected);
        ResolveNavigation(bindings, new Key(ruChar | KeyCode.AltMask) { BaseLayoutKeyCode = enKey }).Should().Be(expected);

        MainWindowInputResolver.Resolve(new Key(enKey | KeyCode.AltMask), bindings, EmptyCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true, isFilterActive: true)
            .Navigation.Should().Be(expected);
        MainWindowInputResolver.Resolve(new Key(enKey | KeyCode.AltMask), bindings, EmptyCommands, hasCoordinator: true, isSelectingDrive: true, canSelectDrive: true)
            .Navigation.Should().BeNull();

        ResolveNavigation(bindings, new AltGrKey((char)enKey)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.ShiftMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.CtrlMask | KeyCode.AltMask)).Should().BeNull();
        ResolveNavigation(bindings, new Key(enKey | KeyCode.AltMask | KeyCode.ShiftMask)).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.D1 | KeyCode.AltMask, KeyCode.Null, PaneSide.Left)]
    [InlineData(KeyCode.D2 | KeyCode.AltMask, KeyCode.Null, PaneSide.Right)]
    [InlineData((KeyCode)'!' | KeyCode.AltMask, KeyCode.D1, PaneSide.Left)]
    [InlineData((KeyCode)'"' | KeyCode.AltMask, KeyCode.D2, PaneSide.Right)]
    [InlineData(KeyCode.D1, KeyCode.Null, null)]
    [InlineData(KeyCode.D1 | KeyCode.CtrlMask, KeyCode.Null, null)]
    [InlineData(KeyCode.D1 | KeyCode.ShiftMask, KeyCode.Null, null)]
    [InlineData(KeyCode.D1 | KeyCode.AltMask | KeyCode.CtrlMask, KeyCode.Null, null)]
    [InlineData(KeyCode.D1 | KeyCode.AltMask | KeyCode.ShiftMask, KeyCode.Null, null)]
    [InlineData(KeyCode.D2 | KeyCode.AltMask | KeyCode.CtrlMask, KeyCode.Null, null)]
    [InlineData(KeyCode.D2 | KeyCode.AltMask | KeyCode.ShiftMask, KeyCode.Null, null)]
    public void DefaultBindings_MapAlt1AndAlt2ToDriveSelectorAcrossLayouts(
        KeyCode code, KeyCode baseLayout, PaneSide? expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var bindings = TestSettings.DefaultBindings;

        PaneSide? resolvedSide = bindings.TryGetAction(InputContext.Pane, key, out var action)
            ? KeyActionCatalog.GetDescriptor(action).DriveSide
            : null;
        resolvedSide.Should().Be(expected);
        ResolveNavigation(bindings, key).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.E, KeyCode.Null, 'E')]
    [InlineData((KeyCode)'у', (KeyCode)'e', 'E')]
    [InlineData(KeyCode.E | KeyCode.ShiftMask, KeyCode.Null, null)]
    [InlineData(KeyCode.E | KeyCode.CtrlMask, KeyCode.Null, null)]
    [InlineData(KeyCode.E | KeyCode.AltMask, KeyCode.Null, null)]
    [InlineData(KeyCode.D1, KeyCode.Null, null)]
    public void DefaultBindings_MapUnmodifiedPhysicalDriveLettersInDriveSelectorContext(
        KeyCode code, KeyCode baseLayout, char? expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        var bindings = TestSettings.DefaultBindings;

        char? resolved = bindings.TryGetAction(InputContext.DriveSelector, key, out var action)
            ? KeyActionCatalog.GetDescriptor(action).DriveLetter
            : null;
        resolved.Should().Be(expected);
    }
}
