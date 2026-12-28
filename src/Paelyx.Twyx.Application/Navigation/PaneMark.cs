using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct PaneMark(long Id, string NormalizedPath, bool IsDirectory)
{
    public string ParentPath => PathComparison.GetParentPath(NormalizedPath) ?? "";
    public string Name => PathComparison.GetEntryName(NormalizedPath);
}
