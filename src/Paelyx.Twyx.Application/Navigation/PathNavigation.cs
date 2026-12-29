using Paelyx.Twyx.Application.Navigation.Sorting;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

// One dialog owns one request at a time. A new edit supersedes even a result already queued for the UI.
public sealed class PathNavigation : IDisposable
{
    private readonly DirectoryPane _pane;
    private readonly ReadDirectory _read;
    private readonly ProbePath _probe;
    private readonly Action<Action> _post;
    private readonly Func<bool> _isCurrent;
    private readonly Func<long> _operationRefreshVersion;
    private readonly Action _onChanged;
    private readonly Lock _lifetime = new();
    private readonly SemaphoreSlim _suggestionSlot = new(1, 1);
    private CancellationTokenSource? _pending;
    private DirectoryNames? _cache;
    private bool _disposed;

    internal PathNavigation(DirectoryPane pane, ReadDirectory read, ProbePath probe, Action<Action> post,
        Func<bool> isCurrent, Func<long> operationRefreshVersion, Action onChanged)
    {
        _pane = pane;
        BasePath = pane.Path;
        _read = read;
        _probe = probe;
        _post = post;
        _isCurrent = isCurrent;
        _operationRefreshVersion = operationRefreshVersion;
        _onChanged = onChanged;
    }

    public string BasePath { get; }

    public Task SuggestAsync(string input, TimeSpan delay, Action<string, string[]> show) =>
        RunAsync(delay, token => Suggest(Unquote(input), token), result => show(result.Prefix, result.Names),
            onFailure: () => show("", []), slot: _suggestionSlot);

    public Task SubmitAsync(string input, Action<PathNavigationError?> completed) =>
        SubmitCoreAsync(input, directoryOnly: false, completed);

    public Task SubmitDirectoryAsync(string input, Action<PathNavigationError?> completed) =>
        SubmitCoreAsync(input, directoryOnly: true, completed);

    private Task SubmitCoreAsync(string input, bool directoryOnly, Action<PathNavigationError?> completed)
    {
        var path = directoryOnly ? input : Unquote(input);
        var sort = _pane.Sort;
        var version = _operationRefreshVersion();
        return RunAsync(TimeSpan.Zero, token => Prepare(path, sort, directoryOnly, token), result =>
        {
            if (!_isCurrent() || _pane.Sort != sort || (!Path.IsPathRooted(path) && _pane.Path != BasePath))
            {
                completed(PathNavigationError.PaneChanged);
                return;
            }

            // Operation refreshes update the old tree. Recheck before replacing it with a stale snapshot.
            if (_operationRefreshVersion() != version)
            {
                _ = SubmitCoreAsync(input, directoryOnly, completed);
                return;
            }

            if (result.Error is null)
            {
                _pane.ApplyPath(result.Path!, result.Listing!, result.FileIndex);
                _onChanged();
            }

            completed(result.Error);
        }, onFailure: () => completed(PathNavigationError.ReadFailed));
    }

    private static string Unquote(string input) =>
        input is ['"', .., '"'] ? input[1..^1] : input;

    private string? Resolve(string input)
    {
        var path = input.Replace('/', '\\');
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path))
            return null;

        var resolved = PathComparison.ResolveSegments(Path.Combine(BasePath, path));
        if (resolved is [var drive, ':', ..] && char.IsAsciiLetterLower(drive))
            return char.ToUpperInvariant(drive) + resolved[1..];

        return resolved;
    }

    private (string Prefix, string[] Names) Suggest(string input, CancellationToken token)
    {
        var start = input.LastIndexOfAny(['\\', '/']) + 1;
        var prefix = input[..start];
        var parent = start == 0 ? BasePath : Resolve(prefix);
        if (parent is null || string.IsNullOrWhiteSpace(input))
            return (prefix, []);

        var cache = _cache;
        if (cache?.Path != parent)
        {
            var listing = _read(parent, token);
            if (listing.Error is not null)
                return (prefix, []);

            var names = new List<string>();
            foreach (var entry in listing.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                    names.Add(entry.Name);
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            token.ThrowIfCancellationRequested();
            _cache = cache = new DirectoryNames(parent, names.ToArray());
        }

        var segment = input[start..];
        var matches = new List<string>();
        foreach (var name in cache.Names)
        {
            token.ThrowIfCancellationRequested();
            if (name.StartsWith(segment, StringComparison.OrdinalIgnoreCase))
                matches.Add(name);
        }

        return (prefix, matches.ToArray());
    }

    private PreparedPath Prepare(string input, PaneSort sort, bool directoryOnly, CancellationToken token)
    {
        if (directoryOnly && (string.IsNullOrWhiteSpace(input) || !Path.IsPathFullyQualified(input.Replace('/', '\\'))))
            return new(PathNavigationError.InvalidPath);

        var path = Resolve(input);
        if (path is null)
            return new(PathNavigationError.InvalidPath);

        var (target, storedPath) = _probe(path, token);
        token.ThrowIfCancellationRequested();
        path = storedPath ?? path;
        string? file = null;
        switch (target)
        {
            case PathTarget.File:
                if (directoryOnly)
                    return new(PathNavigationError.NotADirectory);
                if (Path.EndsInDirectorySeparator(input) || PathComparison.GetParentPath(path) is not { } parent)
                    return new(PathNavigationError.InvalidPath);
                file = PathComparison.GetEntryName(path);
                path = parent;
                break;
            case PathTarget.Directory:
                break;
            case PathTarget.NotFound:
                return new(PathNavigationError.NotFound);
            case PathTarget.AccessDenied:
                return new(PathNavigationError.AccessDenied);
            default:
                return new(PathNavigationError.ReadFailed);
        }

        var listing = _read(path, token);
        if (listing.Error is { } error)
            return new(error == DirectoryReadError.AccessDenied ? PathNavigationError.AccessDenied : PathNavigationError.ReadFailed);

        listing = DirectoryEntrySorter.Sort(listing, sort, token);
        if (file is null)
            return new(null, path, listing);

        if (listing.FindEntryIndex(file) is not int index || listing.Entries[index].IsDirectory)
            return new(PathNavigationError.NotFound);

        return new(null, path, listing, index);
    }

    private async Task RunAsync<T>(TimeSpan delay, Func<CancellationToken, T> work, Action<T> apply,
        Action onFailure, SemaphoreSlim? slot = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancelPending();
        _pending = new CancellationTokenSource();
        var token = _pending.Token;
        Action publish;
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token).ConfigureAwait(false);

            // A synchronous network read may outlive cancellation. Only the latest edit
            // waits for the slot, while Enter can still start a fresh read immediately.
            if (slot is not null)
                await slot.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var result = await Task.Run(() => work(token), token).ConfigureAwait(false);
                publish = () => apply(result);
            }
            finally
            {
                slot?.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An unexpected reader failure must not leave the dialog waiting for a response.
            publish = onFailure;
        }

        lock (_lifetime)
        {
            if (token.IsCancellationRequested)
                return;

            _post(() =>
            {
                if (!token.IsCancellationRequested)
                    publish();
            });
        }
    }

    private void CancelPending()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            _disposed = true;
            CancelPending();
        }
    }

    private sealed record DirectoryNames(string Path, string[] Names);
    private sealed record PreparedPath(PathNavigationError? Error, string? Path = null, DirectoryListing? Listing = null, int? FileIndex = null);
}
