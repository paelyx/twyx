using System.Drawing;

namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct SideTopBarLayout(
    Rectangle DriveBounds,
    Rectangle SeparatorBounds,
    int SeparatorX,
    Rectangle TabBounds)
{
    public bool HasSeparator => SeparatorBounds.Width > 0 && SeparatorX >= 0;
}
