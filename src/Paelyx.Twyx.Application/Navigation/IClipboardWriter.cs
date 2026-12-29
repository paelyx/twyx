namespace Paelyx.Twyx.Application.Navigation;

public interface IClipboardWriter
{
    ClipboardWriteResult WriteText(string text, TimeSpan busyWait);
}
