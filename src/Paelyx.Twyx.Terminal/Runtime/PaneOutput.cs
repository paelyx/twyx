using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class PaneOutput : AnsiOutput
{
    private readonly ScreenChanges _changes = new();

    public override void Write(IOutputBuffer buffer)
    {
        try
        {
            _changes.Filter(buffer);
            base.Write(buffer);
        }
        catch
        {
            // Terminal.Gui may retry after a partial write. Redraw everything on retry.
            _changes.Invalidate();
            throw;
        }
    }
}
