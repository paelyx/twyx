namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct PaneHeaderLayout(string Title, IReadOnlyList<PaneHeaderSegment> Columns)
{
    public static PaneHeaderLayout Empty { get; } = new("", []);
}
