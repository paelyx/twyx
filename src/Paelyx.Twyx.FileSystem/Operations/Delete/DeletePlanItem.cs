using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Delete;

internal readonly record struct DeletePlanItem(
    string FullPath,
    string ParentPath,
    bool IsDirectory,
    FileObjectId ExpectedId,
    FileObjectId ExpectedParentId);
