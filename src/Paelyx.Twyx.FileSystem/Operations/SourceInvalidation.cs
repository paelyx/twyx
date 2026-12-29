using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem.Operations;

internal static class SourceInvalidation
{
    // The operation root owns all covered marks. A changed descendant only invalidates its own subtree.
    public static FileOperationResult WithInvalidatedSource(this FileOperationResult failure, string? path, bool isRoot)
    {
        if (path is null)
            return failure;
        if (isRoot)
            return failure with { SourceInvalidated = true };

        var plan = failure.RefreshPlan ?? new OperationRefreshPlan([]);
        return failure with { RefreshPlan = plan with { InvalidatedMarkPaths = [path] } };
    }
}
