namespace Paelyx.Twyx.FileSystem;

internal readonly record struct FileObjectId(uint VolumeSerialNumber, uint FileIndexHigh, uint FileIndexLow, uint Attributes);
