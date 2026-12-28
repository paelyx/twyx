using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Operations;

public sealed record TransferRequestPlan(
    FileOperationKind Kind,
    PaneSelectionAnchor Anchor,
    string SourcePath,
    bool SourceIsDirectory,
    string BaseDestinationDirectory);
