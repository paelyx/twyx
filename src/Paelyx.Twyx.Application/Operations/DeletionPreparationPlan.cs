using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Operations;

public sealed record DeletionPreparationPlan(
    FileOperationKind Kind,
    PaneSelectionAnchor Anchor,
    string SourcePath,
    bool SourceIsDirectory);
