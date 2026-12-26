namespace Paelyx.Twyx.Application.Navigation.Loading;

internal sealed class DriveLoader(
    ReadDrives readDrives,
    Action<Action> post,
    Action<DriveListing> onLoaded) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _lifetime = new();
    private Task? _inFlight;
    private bool _disposed;

    public Task RefreshAsync()
    {
        lock (_lifetime)
        {
            if (_disposed)
                return Task.CompletedTask;

            if (_inFlight is { } active)
                return active;

            var token = _cancellation.Token;
            _inFlight = Task.Run(() => Load(token));
            return _inFlight;
        }
    }

    private void Load(CancellationToken token)
    {
        DriveListing listing;
        try
        {
            token.ThrowIfCancellationRequested();
            listing = readDrives(token);
            if (!listing.Failed)
                listing = Normalize(listing);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            listing = DriveListing.Failure;
        }

        lock (_lifetime)
        {
            _inFlight = null;
            if (_disposed || token.IsCancellationRequested)
                return;

            post(() =>
            {
                if (!token.IsCancellationRequested)
                    onLoaded(listing);
            });
        }
    }

    private static DriveListing Normalize(DriveListing listing)
    {
        if (listing.Drives.IsEmpty)
            return DriveListing.Empty;

        var normalized = new List<DriveEntry>(listing.Drives.Length);
        var seen = new HashSet<char>();
        foreach (var drive in listing.Drives)
        {
            if (!char.IsAsciiLetter(drive.Letter) || string.IsNullOrWhiteSpace(drive.RootPath))
                continue;

            var letter = char.ToUpperInvariant(drive.Letter);
            if (seen.Add(letter))
                normalized.Add(new DriveEntry(letter, drive.RootPath));
        }

        if (normalized.Count == 0)
            return DriveListing.Empty;

        normalized.Sort(static (a, b) => a.Letter.CompareTo(b.Letter));
        return new DriveListing([.. normalized]);
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            if (_disposed)
                return;

            _disposed = true;
            _inFlight = null;
        }

        try
        {
            _cancellation.Cancel();
        }
        finally
        {
            _cancellation.Dispose();
        }
    }
}
