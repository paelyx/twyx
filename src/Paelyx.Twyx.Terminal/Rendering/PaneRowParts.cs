namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct PaneRowParts(
    string Name,
    string Type,
    string Date,
    string Size,
    int NameStart = 0,
    int NameLength = -1)
{
    public int EffectiveNameLength => NameLength < 0 ? Name.Length - NameStart : NameLength;
}
