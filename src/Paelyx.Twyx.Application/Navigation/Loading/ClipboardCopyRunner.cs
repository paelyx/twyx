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

    private readonly TimeSpan _timeout = busyTimeout ?? DefaultBusyTimeout;
    public ClipboardDispatcher Queue { get; } = new(post, schedule, timeProvider);

    public bool Enqueue(ClipboardCopyRequest request)
    {
        var enqueued = Queue.CurrentClipboardTime;
        var expectedVersion = writer.Version;
        return Queue.Enqueue(_ =>
        {
            var remaining = _timeout - (Queue.CurrentClipboardTime - enqueued);
            return remaining <= TimeSpan.Zero
                ? ClipboardWriteResult.Busy
                : Queue.RunClipboard(() => writer.WriteText(request.Text, remaining, expectedVersion));
        }, result => onCompleted(new ClipboardCopyOutcome(request.Kind, result)),
            ClipboardWriteResult.Unavailable, publication: _ => null);
    }

    public void Dispose() => Queue.Dispose();
}
