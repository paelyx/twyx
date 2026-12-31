namespace Paelyx.Twyx.Application.Navigation.Loading;

public sealed class ClipboardCopyRunner(
    IClipboardWriter writer,
    Action<Action> post,
    Action<ClipboardCopyOutcome> onCompleted,
    Func<Action, Task>? schedule = null,
    TimeProvider? timeProvider = null,
    TimeSpan? busyTimeout = null) : IDisposable
{
    public static readonly TimeSpan DefaultBusyTimeout = TimeSpan.FromMilliseconds(240);

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _timeout = busyTimeout ?? DefaultBusyTimeout;
    public ClipboardDispatcher Queue { get; } = new(post, schedule);

    public bool Enqueue(ClipboardCopyRequest request)
    {
        var start = _clock.GetTimestamp();
        return Queue.Enqueue(_ =>
        {
            var remaining = _timeout - _clock.GetElapsedTime(start);
            return remaining <= TimeSpan.Zero ? ClipboardWriteResult.Busy : writer.WriteText(request.Text, remaining);
        }, result => onCompleted(new ClipboardCopyOutcome(request.Kind, result)),
            ClipboardWriteResult.Unavailable, result => result == ClipboardWriteResult.Success);
    }

    public void Dispose() => Queue.Dispose();
}
