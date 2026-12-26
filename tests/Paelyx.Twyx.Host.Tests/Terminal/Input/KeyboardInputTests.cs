using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal.Input;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Input;

public class KeyboardInputTests
{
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
    public void IsQuit_RequiresCtrlPhysicalQ(KeyCode code, KeyCode baseLayoutCode, bool expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayoutCode };

        KeyboardInput.IsQuit(key).Should().Be(expected);
        KeyboardInput.GetNavigationCommand(key).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.CursorUp, NavigationCommand.Up)]
    [InlineData(KeyCode.CursorDown, NavigationCommand.Down)]
    [InlineData(KeyCode.Home, NavigationCommand.Home)]
    [InlineData(KeyCode.End, NavigationCommand.End)]
    [InlineData(KeyCode.PageUp, NavigationCommand.PageUp)]
    [InlineData(KeyCode.PageDown, NavigationCommand.PageDown)]
    [InlineData(KeyCode.Tab, NavigationCommand.SwitchPane)]
    [InlineData(KeyCode.Enter, NavigationCommand.Open)]
    [InlineData(KeyCode.CursorRight, NavigationCommand.Expand)]
    [InlineData(KeyCode.CursorLeft, NavigationCommand.Collapse)]
    [InlineData(KeyCode.Backspace, NavigationCommand.Parent)]
    public void GetNavigationCommand_MapsUnmodifiedNavigationKeysAndRejectsShiftAndAlt(KeyCode code, NavigationCommand expected)
    {
        KeyboardInput.GetNavigationCommand(new Key(code)).Should().Be(expected);
        KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.ShiftMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.AltMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.CtrlMask | KeyCode.ShiftMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.CtrlMask | KeyCode.AltMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.ShiftMask | KeyCode.AltMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.CtrlMask | KeyCode.ShiftMask | KeyCode.AltMask)).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.CursorUp, NavigationCommand.BranchUp)]
    [InlineData(KeyCode.CursorDown, NavigationCommand.BranchDown)]
    [InlineData(KeyCode.R, NavigationCommand.Refresh)]
    [InlineData(KeyCode.CursorRight, null)]
    [InlineData(KeyCode.CursorLeft, null)]
    [InlineData(KeyCode.Enter, null)]
    [InlineData(KeyCode.Home, null)]
    [InlineData(KeyCode.End, null)]
    [InlineData(KeyCode.PageUp, null)]
    [InlineData(KeyCode.PageDown, null)]
    [InlineData(KeyCode.Tab, null)]
    [InlineData(KeyCode.Backspace, null)]
    public void GetNavigationCommand_MapsCtrlNavigationAndRefreshAcrossLayouts(KeyCode code, NavigationCommand? expected)
    {
        KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.CtrlMask)).Should().Be(expected);
        var ruCtrlR = new Key((KeyCode)'к' | KeyCode.CtrlMask) { BaseLayoutKeyCode = (KeyCode)'r' };
        KeyboardInput.GetNavigationCommand(ruCtrlR).Should().Be(NavigationCommand.Refresh);
    }

    [Theory]
    [InlineData(KeyCode.N, (KeyCode)'т', (KeyCode)'n', NavigationCommand.SortByName)]
    [InlineData(KeyCode.T, (KeyCode)'е', (KeyCode)'t', NavigationCommand.SortByType)]
    [InlineData(KeyCode.D, (KeyCode)'в', (KeyCode)'d', NavigationCommand.SortByDate)]
    [InlineData(KeyCode.S, (KeyCode)'ы', (KeyCode)'s', NavigationCommand.SortBySize)]
    public void GetNavigationCommand_MapsCtrlSortKeysAcrossLayoutsAndRejectsOtherModifiers(
        KeyCode enKey, KeyCode ruChar, KeyCode ruBase, NavigationCommand expected)
    {
        KeyboardInput.GetNavigationCommand(new Key(enKey | KeyCode.CtrlMask)).Should().Be(expected);

        var ruCtrl = new Key(ruChar | KeyCode.CtrlMask) { BaseLayoutKeyCode = ruBase };
        KeyboardInput.GetNavigationCommand(ruCtrl).Should().Be(expected);

        // Unmodified, Alt, Shift, Ctrl+Alt, Ctrl+Shift, Alt+Shift, Ctrl+Alt+Shift must NOT map to sort
        KeyboardInput.GetNavigationCommand(new Key(enKey)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(enKey | KeyCode.AltMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(enKey | KeyCode.ShiftMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(enKey | KeyCode.CtrlMask | KeyCode.AltMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(enKey | KeyCode.CtrlMask | KeyCode.ShiftMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(enKey | KeyCode.AltMask | KeyCode.ShiftMask)).Should().BeNull();
        KeyboardInput.GetNavigationCommand(new Key(enKey | KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask)).Should().BeNull();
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
    public void GetDriveSelectorSide_MapsAlt1AndAlt2AcrossLayoutsAndRejectsOtherModifiers(
        KeyCode code, KeyCode baseLayout, PaneSide? expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };

        KeyboardInput.GetDriveSelectorSide(key).Should().Be(expected);
        KeyboardInput.GetNavigationCommand(key).Should().BeNull();
    }

    [Theory]
    [InlineData(KeyCode.E, KeyCode.Null, 'E')]
    [InlineData((KeyCode)'у', (KeyCode)'e', 'E')]
    [InlineData(KeyCode.E | KeyCode.ShiftMask, KeyCode.Null, null)]
    [InlineData(KeyCode.E | KeyCode.CtrlMask, KeyCode.Null, null)]
    [InlineData(KeyCode.E | KeyCode.AltMask, KeyCode.Null, null)]
    [InlineData(KeyCode.D1, KeyCode.Null, null)]
    public void GetDriveLetter_MapsUnmodifiedPhysicalLettersAcrossLayouts(
        KeyCode code, KeyCode baseLayout, char? expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayout };
        KeyboardInput.GetDriveLetter(key).Should().Be(expected);
    }

    [Fact]
    public void IsReserved_ReservesAlt1AndAlt2WithoutReservingPlainLetters()
    {
        KeyboardInput.IsReserved(new KeyGesture(KeyCode.D1, Alt: true)).Should().BeTrue();
        KeyboardInput.IsReserved(new KeyGesture(KeyCode.D2, Alt: true)).Should().BeTrue();
        KeyboardInput.IsReserved(new KeyGesture(KeyCode.D1, Ctrl: true)).Should().BeFalse();
        KeyboardInput.IsReserved(new KeyGesture(KeyCode.N, Alt: true)).Should().BeFalse();
        KeyboardInput.IsReserved(new KeyGesture(KeyCode.E)).Should().BeFalse();
    }
}
