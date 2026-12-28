using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Operations;

public sealed record TransferRequestPlan(
    PaneSelectionAnchor Anchor,
    string SourcePath,
    string BaseDestinationDirectory);
