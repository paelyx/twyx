using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Sorting;

namespace Paelyx.Twyx.Host.Tests.Infrastructure;

internal static class DirectoryReadRequestExtensions
{
    public static bool Complete(this DirectoryReadRequest request, DirectoryListing listing)
    {
        var sorted = DirectoryEntrySorter.SortAndResolve(listing, request.Sort, request.SelectionTarget, out var selectedIndex);
        return request.Complete(sorted, request.Sort, selectedIndex);
    }
}
