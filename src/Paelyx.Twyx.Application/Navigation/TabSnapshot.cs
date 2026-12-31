using System.Collections.Immutable;

namespace Paelyx.Twyx.Application.Navigation;

public sealed class TabSnapshot(IEnumerable<PaneTab> left, IEnumerable<PaneTab> right)
{
    public static TabSnapshot Empty { get; } = new([], []);

    public ImmutableArray<PaneTab> Left { get; } = [.. left];
    public ImmutableArray<PaneTab> Right { get; } = [.. right];

    public bool HasSameTabs(TabSnapshot other) =>
        Left.SequenceEqual(other.Left) && Right.SequenceEqual(other.Right);
}
