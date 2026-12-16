using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Host;

internal static class KeyboardInput
{
    public static bool IsQuit(Key key)
    {
        if (key.IsShift || key.IsCtrl || key.IsAlt)
            return false;

        return key.BaseLayoutKeyCode == KeyCode.Null
            ? key.KeyCode == KeyCode.Q
            : key.BaseLayoutKeyCode is (KeyCode)'q' or KeyCode.Q;
    }
}
