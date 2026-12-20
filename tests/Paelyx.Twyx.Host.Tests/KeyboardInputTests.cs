using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

public class KeyboardInputTests
{
    [Theory]
    [InlineData(KeyCode.Q, KeyCode.Null, true)]
    [InlineData(KeyCode.A, KeyCode.Null, false)]
    [InlineData((KeyCode)'й', (KeyCode)'q', true)]
    [InlineData((KeyCode)'й', KeyCode.Q, true)]
    [InlineData(KeyCode.Q, KeyCode.A, false)]
    [InlineData(KeyCode.Q | KeyCode.ShiftMask, KeyCode.Q, false)]
    [InlineData(KeyCode.Q | KeyCode.CtrlMask, KeyCode.Q, false)]
    [InlineData(KeyCode.Q | KeyCode.AltMask, KeyCode.Q, false)]
    public void IsQuit_RequiresUnmodifiedPhysicalQ(KeyCode code, KeyCode baseLayoutCode, bool expected)
    {
        var key = new Key(code) { BaseLayoutKeyCode = baseLayoutCode };

        Assert.Equal(expected, KeyboardInput.IsQuit(key));
        Assert.Null(KeyboardInput.GetNavigationCommand(key));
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
    [InlineData(KeyCode.CursorRight, NavigationCommand.Open)]
    [InlineData(KeyCode.Backspace, NavigationCommand.Parent)]
    [InlineData(KeyCode.CursorLeft, null)]
    public void GetNavigationCommand_MapsOnlyUnmodifiedNavigationKeys(KeyCode code, object? expected)
    {
        Assert.Equal(expected, KeyboardInput.GetNavigationCommand(new Key(code)));
        Assert.Null(KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.ShiftMask)));
        Assert.Null(KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.CtrlMask)));
        Assert.Null(KeyboardInput.GetNavigationCommand(new Key(code | KeyCode.AltMask)));
    }
}
