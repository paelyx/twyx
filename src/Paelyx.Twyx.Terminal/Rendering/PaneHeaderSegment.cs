namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct PaneHeaderSegment(int Offset, string Text, bool IsSorted = false);
