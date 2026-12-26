using Paelyx.Twyx.Application.Navigation.Tree;

namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal readonly record struct NodeSortResult(
    BranchNode Node,
    DirectoryListing Listing,
    int[] NewChildIndices);
