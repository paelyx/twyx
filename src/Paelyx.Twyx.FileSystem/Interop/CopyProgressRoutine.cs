namespace Paelyx.Twyx.FileSystem.Interop;

internal delegate uint CopyProgressRoutine(
    long totalFileSize,
    long totalBytesTransferred,
    long streamSize,
    long streamBytesTransferred,
    uint dwStreamNumber,
    uint dwCallbackReason,
    nint hSourceFile,
    nint hDestinationFile,
    nint lpData);
