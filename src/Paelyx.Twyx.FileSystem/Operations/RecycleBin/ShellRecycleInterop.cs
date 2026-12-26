using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Operations.Delete;

namespace Paelyx.Twyx.FileSystem.Operations.RecycleBin;

internal static class ShellRecycleInterop
{
    private static readonly Guid IidIShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid IidITransferSource = new("00adb003-bde9-45c6-8e29-d09f9353e108");
    private static readonly Guid BhidTransfer = new("d5e346a1-f753-4932-b403-4574800e2498");

    private const uint SigdnFileSysPath = 0x80058000;
    private const int CopyEngineEUserCancelled = unchecked((int)0x80270000);

    public static (FileOperationResult Result, RecycledItemHandle? Handle) RecycleOnSta(
        string shellPath,
        DeletionTarget target,
        string parentDir)
    {
        var displayTarget = target.Path;
        try
        {
            var hr = SHCreateItemFromParsingName(shellPath, 0, in IidIShellItem, out var item);
            if (hr < 0 || item is null)
                return (Unavailable(displayTarget, hr), null);

            hr = item.GetParent(out var parent);
            if (hr < 0 || parent is null)
                return (Unavailable(displayTarget, hr), null);

            hr = parent.BindToHandler(0, in BhidTransfer, in IidITransferSource, out var transferObj);
            if (hr < 0 || transferObj is not ITransferSource transferSource)
                return (Unavailable(displayTarget, hr), null);

            var sink = new StrictRecycleAdviseSink();
            var adviseHr = transferSource.Advise(sink, out var cookie);
            IShellItem? recycledItem = null;
            try
            {
                if (DeletionTargetValidator.Verify(target, FileOperationKind.Recycle) is { } failure)
                    return (failure, null);

                // Flags = 0 (TSF_NORMAL): NEVER pass TSF_DELETE_RECYCLE_IF_POSSIBLE.
                hr = transferSource.RecycleItem(item, parent, flags: 0, out recycledItem);
            }
            finally
            {
                if (adviseHr >= 0)
                    transferSource.Unadvise(cookie);
            }

            if (hr >= 0 && recycledItem is not null && !ReparsePointInspector.Inspect(displayTarget).Exists)
            {
                recycledItem.GetDisplayName(SigdnFileSysPath, out var binPath);
                var handle = new RecycledItemHandle(displayTarget, binPath);

                var success = FileOperationResult.Success(
                    FileOperationKind.Recycle,
                    sourcePath: displayTarget,
                    refreshPlan: new OperationRefreshPlan(
                        [parentDir],
                        SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                        DeletedPath: target.IsDirectory ? displayTarget : null));
                return (success, handle);
            }

            return (Unavailable(displayTarget, sink.LastFailureHr ?? hr), null);
        }
        catch (COMException ex)
        {
            return (Unavailable(displayTarget, ex.HResult), null);
        }
    }

    public static bool RestoreOnSta(string recycledFileSystemPath, string originalParent, string originalName)
    {
        if (SHCreateItemFromParsingName(recycledFileSystemPath, 0, in IidIShellItem, out var recycledItem) < 0 ||
            recycledItem is null)
            return false;

        if (SHCreateItemFromParsingName(originalParent, 0, in IidIShellItem, out var destParent) < 0 ||
            destParent is null)
            return false;

        if (recycledItem.GetParent(out var binParent) < 0 || binParent is null)
            return false;

        if (binParent.BindToHandler(0, in BhidTransfer, in IidITransferSource, out var obj) < 0 ||
            obj is not ITransferSource binSource)
            return false;

        var hr = binSource.MoveItem(recycledItem, destParent, originalName, 0, out _);
        return hr >= 0;
    }

    private static FileOperationResult Unavailable(string displayTarget, int hr) =>
        FileOperationResult.Failure(
            FileOperationKind.Recycle,
            FileOperationErrorCode.RecycleBinUnavailable,
            sourcePath: displayTarget,
            win32Error: hr,
            failedPhase: FileOperationPhase.Recycling);

    private sealed class StrictRecycleAdviseSink : ITransferAdviseSink
    {
        public int? LastFailureHr { get; private set; }

        public int UpdateProgress(ulong ullSizeCurrent, ulong ullSizeTotal, int nFilesCurrent, int nFilesTotal, int nFoldersCurrent, int nFoldersTotal) => 0;
        public int UpdateTransferState(uint ts) => 0;
        public int ConfirmOverwrite(IShellItem psiSource, IShellItem psiDestParent, string pszName) => CopyEngineEUserCancelled;
        public int ConfirmEncryptLoss(IShellItem psiSource) => CopyEngineEUserCancelled;

        public int FileFailure(IShellItem psi, string? pszItem, int hrError, nint pszRename, uint cchRename)
        {
            LastFailureHr = hrError;
            return CopyEngineEUserCancelled;
        }

        public int SubStreamFailure(IShellItem psi, string pszStreamName, int hrError)
        {
            LastFailureHr = hrError;
            return CopyEngineEUserCancelled;
        }

        public int PropertyFailure(IShellItem psi, nint pkey, int hrError) => 0;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        nint pbc,
        in Guid riid,
        out IShellItem ppv);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint pbc, in Guid bhid, in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00adb003-bde9-45c6-8e29-d09f9353e108")]
    private interface ITransferSource
    {
        [PreserveSig] int Advise(ITransferAdviseSink psink, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetProperties(nint pproparray);
        [PreserveSig] int OpenItem(IShellItem psi, uint flags, in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int MoveItem(IShellItem psi, IShellItem psiParentDst, [MarshalAs(UnmanagedType.LPWStr)] string pszNameDst, uint flags, out IShellItem ppsiNew);
        [PreserveSig] int RecycleItem(IShellItem psiSource, IShellItem psiParentDest, uint flags, out IShellItem ppsiNewDest);
        [PreserveSig] int RemoveItem(IShellItem psiSource, uint flags);
        [PreserveSig] int RenameItem(IShellItem psiSource, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, uint flags, out IShellItem ppsiNewDest);
        [PreserveSig] int LinkItem(IShellItem psiSource, IShellItem psiParentDest, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, uint flags, out IShellItem ppsiNewDest);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiSource, out IShellItem ppsiNew);
        [PreserveSig] int GetDefaultDestinationName(IShellItem psiSource, IShellItem psiParentDest, [MarshalAs(UnmanagedType.LPWStr)] out string ppszDestinationName);
        [PreserveSig] int EnterFolder(IShellItem psiChildFolder);
        [PreserveSig] int LeaveFolder(IShellItem psiChildFolder);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("d594d0d8-8da7-457b-b3b4-ce5dbaac0b88")]
    private interface ITransferAdviseSink
    {
        [PreserveSig] int UpdateProgress(ulong ullSizeCurrent, ulong ullSizeTotal, int nFilesCurrent, int nFilesTotal, int nFoldersCurrent, int nFoldersTotal);
        [PreserveSig] int UpdateTransferState(uint ts);
        [PreserveSig] int ConfirmOverwrite(IShellItem psiSource, IShellItem psiDestParent, [MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int ConfirmEncryptLoss(IShellItem psiSource);
        // Shell owns the optional cchRename-character buffer. We cancel without reading or writing it.
        [PreserveSig] int FileFailure(IShellItem psi, [MarshalAs(UnmanagedType.LPWStr)] string? pszItem, int hrError, nint pszRename, uint cchRename);
        [PreserveSig] int SubStreamFailure(IShellItem psi, [MarshalAs(UnmanagedType.LPWStr)] string pszStreamName, int hrError);
        [PreserveSig] int PropertyFailure(IShellItem psi, nint pkey, int hrError);
    }
}
