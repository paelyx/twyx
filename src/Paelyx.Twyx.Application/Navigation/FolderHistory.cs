using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class FolderHistory
{
    public const int DefaultCapacity = 100;

    private readonly int _capacity;
    private readonly List<Visit> _entries = [];
    private long _nextId = 1;
    private int _index = -1;

    public FolderHistory(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    public bool HasEntries => _index >= 0;
    public int Count => _entries.Count;
    public long? CurrentVisitId => _index >= 0 ? _entries[_index].Id : null;
    public FolderHistoryEntry? Current => _index >= 0 ? _entries[_index].Entry : null;

    public void Reset(string path)
    {
        _entries.Clear();
        _entries.Add(new Visit(_nextId++, FolderHistoryEntry.ForPath(path)));
        _index = 0;
    }

    public void RecordVisit(FolderHistoryEntry leavingEntry, string nextPath)
    {
        if (_index < 0)
        {
            Reset(nextPath);
            return;
        }

        if (AreSameRoot(_entries[_index].Entry.Path, nextPath))
            return;

        _entries[_index] = _entries[_index] with { Entry = leavingEntry };

        if (_index + 1 < _entries.Count)
            _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);

        while (_entries.Count >= _capacity)
        {
            _entries.RemoveAt(0);
            _index--;
        }

        _entries.Add(new Visit(_nextId++, FolderHistoryEntry.ForPath(nextPath)));
        _index = _entries.Count - 1;
    }

    public bool TryStep(int delta, long? fromVisitId, out long targetId, out FolderHistoryEntry targetEntry)
    {
        targetId = 0;
        targetEntry = default;
        if (_index < 0 || delta == 0)
            return false;

        var baseIndex = fromVisitId is long id ? FindIndexById(id) : _index;
        if (baseIndex < 0)
            baseIndex = _index;

        var nextIndex = baseIndex + delta;
        if (nextIndex < 0 || nextIndex >= _entries.Count)
            return false;

        var target = _entries[nextIndex];
        targetId = target.Id;
        targetEntry = target.Entry;
        return true;
    }

    public bool CompleteStep(long targetId, FolderHistoryEntry leavingEntry)
    {
        var targetIndex = FindIndexById(targetId);
        if (targetIndex < 0)
            return false;

        if (_index >= 0 && _index != targetIndex)
            _entries[_index] = _entries[_index] with { Entry = leavingEntry };

        _index = targetIndex;
        return true;
    }

    public bool RemoveVisit(long visitId)
    {
        var index = FindIndexById(visitId);
        if (index < 0 || index == _index)
            return false;

        _entries.RemoveAt(index);
        if (index < _index)
            _index--;

        return true;
    }

    public void SyncCurrentPath(string path)
    {
        if (_index < 0)
        {
            Reset(path);
            return;
        }

        var current = _entries[_index];
        _entries[_index] = current with { Entry = current.Entry with { Path = path } };
    }

    public void SyncVisitPath(long visitId, string path)
    {
        var index = FindIndexById(visitId);
        if (index < 0)
            return;

        var visit = _entries[index];
        _entries[index] = visit with { Entry = visit.Entry with { Path = path } };
    }

    public static bool AreSameRoot(string left, string right) =>
        string.Equals(NormalizeRootKey(left), NormalizeRootKey(right), StringComparison.Ordinal);

    private static string NormalizeRootKey(string path) =>
        PathComparison.NormalizeDriveKey(PathComparison.Normalize(path));

    private int FindIndexById(long visitId)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Id == visitId)
                return i;
        }

        return -1;
    }

    private readonly record struct Visit(long Id, FolderHistoryEntry Entry);
}
