namespace Paelyx.Twyx.Application.Favorites;

public sealed class FavoritesRunner(
    IFavoritesStore store,
    Action<Action> post,
    Func<Action, Task>? schedule = null) : IDisposable
{
    private readonly IFavoritesStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly Action<Action> _post = post ?? throw new ArgumentNullException(nameof(post));
    private readonly Func<Action, Task> _schedule = schedule ?? Task.Run;
    private readonly Lock _gate = new();
    private readonly Queue<WorkItem> _queue = new();

    private Favorite[] _favorites = [];
    private string? _loadedVersion;
    private bool _loaded;
    private bool _workerRunning;
    private Task? _workerTask;
    private volatile bool _uiDetached;
    private bool _disposed;

    public bool EnqueueLoad(bool forceReload, Action<FavoriteMutationOutcome> onCompleted) =>
        Enqueue(new WorkItem(FavoriteMutationKind.Load, null, null, forceReload, onCompleted));

    public bool EnqueueAdd(string path, Action<FavoriteMutationOutcome> onCompleted) =>
        Enqueue(new WorkItem(FavoriteMutationKind.Add, path, null, ForceReload: false, onCompleted));

    public bool EnqueueRename(string path, string newName, Action<FavoriteMutationOutcome> onCompleted) =>
        Enqueue(new WorkItem(FavoriteMutationKind.Rename, path, newName, ForceReload: false, onCompleted));

    public bool EnqueueRemove(string path, Action<FavoriteMutationOutcome> onCompleted) =>
        Enqueue(new WorkItem(FavoriteMutationKind.Remove, path, null, ForceReload: false, onCompleted));

    public void DetachUi() => _uiDetached = true;

    private bool Enqueue(WorkItem item)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;

            _queue.Enqueue(item);
            if (_workerRunning)
                return true;

            _workerRunning = true;
            _workerTask = _schedule(ProcessQueue);
            return true;
        }
    }

    private void ProcessQueue()
    {
        while (true)
        {
            WorkItem item;
            lock (_gate)
            {
                if (_queue.Count == 0)
                {
                    _workerRunning = false;
                    return;
                }

                item = _queue.Dequeue();
            }

            var outcome = Execute(item);
            if (_uiDetached || item.OnCompleted is null)
                continue;

            var callback = item.OnCompleted;
            _post(() =>
            {
                if (!_uiDetached)
                    callback(outcome);
            });
        }
    }

    private FavoriteMutationOutcome Execute(WorkItem item)
    {
        switch (item.Kind)
        {
            case FavoriteMutationKind.Load:
                if (_loaded && !item.ForceReload)
                    return new(FavoriteMutationKind.Load, Changed: false, _favorites);

                return LoadFromStore(FavoriteMutationKind.Load);

            case FavoriteMutationKind.Add:
                if (!FavoriteTargetResolver.TryCanonicalizePath(item.Path, out var canonicalPath))
                    return new(FavoriteMutationKind.Add, Changed: false, _favorites, Error: FavoriteError.InvalidPath);

                if (!_loaded && LoadFromStore(FavoriteMutationKind.Add) is { Error: not null } addLoadFailure)
                    return addLoadFailure;

                var addResult = FavoriteListState.Add(_favorites, canonicalPath);
                if (!addResult.Changed)
                {
                    if (addResult.Error != FavoriteError.AlreadyExists)
                        return addResult;

                    // Revalidate before reporting a duplicate in case another session deleted the entry.
                    if (LoadFromStore(FavoriteMutationKind.Add) is { Error: not null } refreshFailure)
                        return refreshFailure;

                    addResult = FavoriteListState.Add(_favorites, canonicalPath);
                    if (!addResult.Changed)
                        return addResult;
                }

                return PersistMutation(addResult);

            case FavoriteMutationKind.Rename:
                if (FavoriteNameValidator.Validate(item.Name) is { } validationError)
                    return new(FavoriteMutationKind.Rename, Changed: false, _favorites, Error: validationError);

                if (!_loaded && LoadFromStore(FavoriteMutationKind.Rename) is { Error: not null } renameLoadFailure)
                    return renameLoadFailure;

                var renameResult = FavoriteListState.Rename(_favorites, item.Path!, item.Name!);
                if (!renameResult.Changed)
                    return renameResult;

                return PersistMutation(renameResult);

            case FavoriteMutationKind.Remove:
                if (!_loaded && LoadFromStore(FavoriteMutationKind.Remove) is { Error: not null } removeLoadFailure)
                    return removeLoadFailure;

                var removeResult = FavoriteListState.Remove(_favorites, item.Path!);
                if (!removeResult.Changed)
                    return removeResult;

                return PersistMutation(removeResult);

            default:
                throw new ArgumentOutOfRangeException(nameof(item));
        }
    }

    private FavoriteMutationOutcome LoadFromStore(FavoriteMutationKind kind)
    {
        FavoriteStoreLoadResult load;
        try
        {
            load = _store.Load();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new(kind, Changed: false, _favorites, Error: FavoriteError.IoError, Detail: ex.Message);
        }

        if (load.Error is not null || load.Favorites is null)
            return new(kind, Changed: false, _favorites, Error: load.Error ?? FavoriteError.IoError, Detail: load.Detail);

        _favorites = [.. load.Favorites];
        _loadedVersion = load.Version;
        _loaded = true;
        return new(kind, Changed: false, _favorites);
    }

    private FavoriteMutationOutcome PersistMutation(FavoriteMutationOutcome candidate)
    {
        FavoriteStoreSaveResult save;
        try
        {
            save = _store.Save(candidate.Favorites, _loadedVersion);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new(candidate.Kind, Changed: false, _favorites, Entry: candidate.Entry, Error: FavoriteError.IoError, Detail: ex.Message);
        }

        if (!save.Succeeded)
        {
            if (save.Error == FavoriteError.Conflict)
            {
                _loaded = false;
                _loadedVersion = null;
            }

            return new(candidate.Kind, Changed: false, _favorites, Entry: candidate.Entry, Error: save.Error, Detail: save.Detail);
        }

        _favorites = [.. candidate.Favorites];
        _loadedVersion = save.Version ?? _loadedVersion;
        return candidate;
    }

    public void Dispose()
    {
        Task? pending;
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _uiDetached = true;
            pending = _workerTask;
        }

        pending?.GetAwaiter().GetResult();
    }

    private sealed record WorkItem(
        FavoriteMutationKind Kind,
        string? Path,
        string? Name,
        bool ForceReload,
        Action<FavoriteMutationOutcome>? OnCompleted);
}
