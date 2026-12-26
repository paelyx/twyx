namespace Paelyx.Twyx.FileSystem.Interop;

internal readonly record struct FileObjectId(
    uint VolumeSerialNumber,
    uint FileIndexHigh,
    uint FileIndexLow,
    uint Attributes);
