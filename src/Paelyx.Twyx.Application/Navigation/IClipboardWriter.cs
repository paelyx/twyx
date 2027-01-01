namespace Paelyx.Twyx.Application.Navigation;

public interface IClipboardWriter
{
    uint Version { get; }
    ClipboardWriteResult WriteText(string text, TimeSpan busyWait, uint expectedVersion);
}
