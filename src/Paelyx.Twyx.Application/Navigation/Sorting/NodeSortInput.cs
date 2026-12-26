using Paelyx.Twyx.Application.Navigation.Tree;

namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal readonly record struct NodeSortInput(
    BranchNode Node,
    DirectoryListing Listing,
    int[] ChildIndices);
