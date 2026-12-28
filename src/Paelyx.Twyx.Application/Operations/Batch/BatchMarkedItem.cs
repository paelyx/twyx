using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Application.Operations.Batch;

public sealed record BatchMarkedItem(
    PaneMark Mark,
    bool IsHidden)
{
    public long MarkId => Mark.Id;
    public string NormalizedPath => Mark.NormalizedPath;
    public bool IsDirectory => Mark.IsDirectory;
}
