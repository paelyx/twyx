namespace Paelyx.Twyx.Application.Operations;

public sealed record DeletionTarget(string Path, bool IsDirectory, uint VolumeSerialNumber, ulong FileIndex);
