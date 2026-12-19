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
    }
}
