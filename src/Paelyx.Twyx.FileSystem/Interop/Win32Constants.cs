namespace Paelyx.Twyx.FileSystem.Interop;

internal static class Win32Constants
{
    public static readonly nint InvalidHandleValue = new(-1);

    // Error codes
    public const int ErrorInvalidFunction = 1;
    public const int ErrorFileNotFound = 2;
    public const int ErrorPathNotFound = 3;
    public const int ErrorAccessDenied = 5;
    public const int ErrorNotSameDevice = 17;
    public const int ErrorNoMoreFiles = 18;
    public const int ErrorSharingViolation = 32;
    public const int ErrorHandleEof = 38;
    public const int ErrorNotSupported = 50;
    public const int ErrorFileExists = 80;
    public const int ErrorInvalidParameter = 87;
    public const int ErrorAlreadyExists = 183;
    public const int ErrorNoAssociation = 1155;
    public const int ErrorRequestAborted = 1235;

    // Access & sharing rights
    public const uint GenericRead = 0x80000000;
    public const uint DeleteAccess = 0x00010000;
    public const uint FileTraverse = 0x00000020;
    public const uint FileReadAttributes = 0x00000080;
    public const uint FileWriteAttributes = 0x00000100;
    public const uint FileShareRead = 0x00000001;
    public const uint FileShareWrite = 0x00000002;
    public const uint FileShareDelete = 0x00000004;
    public const uint FileShareAll = FileShareRead | FileShareWrite | FileShareDelete;

    // Creation disposition & flags
    public const uint OpenExisting = 3;
    public const uint FileFlagBackupSemantics = 0x02000000;
    public const uint FileFlagOpenReparsePoint = 0x00200000;
    public const uint FileFlagSequentialScan = 0x08000000;

    // File attributes
    public const uint FileAttributeReadOnly = 0x00000001;
    public const uint FileAttributeDirectory = 0x00000010;
    public const uint FileAttributeNormal = 0x00000080;
    public const uint FileAttributeReparsePoint = 0x00000400;

    // Find & stream flags
    public const int FindExInfoBasic = 1;
    public const int FindExSearchNameMatch = 0;
    public const int FindStreamInfoStandard = 0;
    public const uint FileNamedStreams = 0x00040000;

    // Reparse tags
    public const uint IoReparseTagWof = 0x80000017;
    public const uint IoReparseTagCloudBase = 0x9000001A;
    public const uint IoReparseTagCloudMask = 0xFFFF0FFF;

    // CopyFileEx flags & callbacks
    public const uint CopyFileFailIfExists = 0x00000001;
    public const uint ProgressContinue = 0;
    public const uint ProgressCancel = 1;
}
