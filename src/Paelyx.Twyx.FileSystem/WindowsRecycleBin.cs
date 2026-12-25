using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

public sealed class WindowsRecycleBin : IRecycleBin
{
    private static readonly Guid IidIShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid IidITransferSource = new("00adb003-bde9-45c6-8e29-d09f9353e108");
    private static readonly Guid BhidTransfer = new("d5e346a1-f753-4932-b403-4574800e2498");

    private const uint SigdnFileSysPath = 0x80058000;
    private const int CopyEngineEUserCancelled = unchecked((int)0x80270000);
    private const int ErrorAccessDenied = 5;

    public FileOperationResult Recycle(string targetPath, CancellationToken token) =>
        RecycleInternal(targetPath, token, out _);

    internal static FileOperationResult RecycleInternal(
        string targetPath,
        CancellationToken token,
        out RecycledItemHandle? recycledHandle,
        Func<string, string, string, bool, (FileOperationResult Result, RecycledItemHandle? Handle)>? shellInvoker = null)
    {
        recycledHandle = null;
        token.ThrowIfCancellationRequested();

        var displayTarget = Win32PathHelper.ToDisplayPath(targetPath);

        // Check UNC / network paths BEFORE touching the disk or network!
        if (displayTarget.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Recycle,
                FileOperationErrorCode.RecycleBinUnavailable,
                sourcePath: displayTarget,
                failedPhase: FileOperationPhase.Recycling);
        }

        // Shell APIs normalize away trailing dots/spaces and could target a neighbor file (e.g. "a" instead of "a.").
        // Refuse before invoking Shell.
        if (Win32PathHelper.HasAmbiguousTrailingDotOrSpace(displayTarget))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Recycle,
                FileOperationErrorCode.RecycleBinUnavailable,
                sourcePath: displayTarget,
                failedPhase: FileOperationPhase.Recycling);
        }

        var parentDir = PathComparison.GetParentPath(displayTarget);
        if (string.IsNullOrEmpty(parentDir))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Recycle,
                FileOperationErrorCode.InvalidPath,
                sourcePath: displayTarget,
                failedPhase: FileOperationPhase.Recycling);
        }

        var inspection = ReparsePointInspector.Inspect(displayTarget);
        if (!inspection.Exists)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Recycle,
                inspection.Win32Error == ErrorAccessDenied
                    ? FileOperationErrorCode.AccessDenied
                    : FileOperationErrorCode.NotFound,
                sourcePath: displayTarget,
                win32Error: inspection.Win32Error,
                failedPhase: FileOperationPhase.Recycling);
        }

        if (inspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Recycle,
                FileOperationErrorCode.UnsupportedReparsePoint,
                sourcePath: displayTarget,
                failedPhase: FileOperationPhase.Recycling);
        }

        var shellPath = Win32PathHelper.ToShellPath(displayTarget);
        if (shellInvoker is not null)
        {
            var custom = shellInvoker(shellPath, displayTarget, parentDir, inspection.IsDirectory);
            recycledHandle = custom.Handle;
            return custom.Result;
        }

        // Run COM ITransferSource::RecycleItem on a dedicated background STA thread.
        FileOperationResult? staResult = null;
        RecycledItemHandle? staHandle = null;

        var staThread = new Thread(() =>
        {
            staResult = ExecuteOnSta(shellPath, displayTarget, parentDir, inspection.IsDirectory, out staHandle);
        })
        {
            IsBackground = true,
            Name = "Twyx.RecycleBin.STA"
        };

        if (OperatingSystem.IsWindows())
            staThread.SetApartmentState(ApartmentState.STA);

        staThread.Start();
        staThread.Join();

        recycledHandle = staHandle;
        return staResult ?? FileOperationResult.Failure(
            FileOperationKind.Recycle,
            FileOperationErrorCode.RecycleBinUnavailable,
            sourcePath: displayTarget,
            failedPhase: FileOperationPhase.Recycling);
    }

    private static FileOperationResult ExecuteOnSta(
        string shellPath,
        string displayTarget,
        string parentDir,
        bool isDirectory,
        out RecycledItemHandle? handle)
    {
        handle = null;
        try
        {
            var hr = SHCreateItemFromParsingName(shellPath, 0, in IidIShellItem, out var item);
            if (hr < 0 || item is null)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Recycle,
                    FileOperationErrorCode.RecycleBinUnavailable,
                    sourcePath: displayTarget,
                    win32Error: hr,
                    failedPhase: FileOperationPhase.Recycling);
            }

            hr = item.GetParent(out var parent);
            if (hr < 0 || parent is null)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Recycle,
                    FileOperationErrorCode.RecycleBinUnavailable,
                    sourcePath: displayTarget,
                    win32Error: hr,
                    failedPhase: FileOperationPhase.Recycling);
            }

            hr = parent.BindToHandler(0, in BhidTransfer, in IidITransferSource, out var transferObj);
            if (hr < 0 || transferObj is not ITransferSource transferSource)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Recycle,
                    FileOperationErrorCode.RecycleBinUnavailable,
                    sourcePath: displayTarget,
                    win32Error: hr,
                    failedPhase: FileOperationPhase.Recycling);
            }

            var sink = new StrictRecycleAdviseSink();
            var adviseHr = transferSource.Advise(sink, out var cookie);
            IShellItem? recycledItem = null;
            try
            {
                // Flags = 0 (TSF_NORMAL): NEVER pass TSF_DELETE_RECYCLE_IF_POSSIBLE!
                hr = transferSource.RecycleItem(item, parent, flags: 0, out recycledItem);
            }
            finally
            {
                if (adviseHr >= 0)
                    transferSource.Unadvise(cookie);
            }

            if (hr >= 0 && recycledItem is not null && !ReparsePointInspector.Inspect(displayTarget).Exists)
            {
                string? binPath = null;
                recycledItem.GetDisplayName(SigdnFileSysPath, out binPath);
                handle = new RecycledItemHandle(displayTarget, binPath);

                return FileOperationResult.Success(
                    FileOperationKind.Recycle,
                    sourcePath: displayTarget,
                    refreshPlan: new OperationRefreshPlan(
                        [parentDir],
                        SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                        DeletedPath: isDirectory ? displayTarget : null));
            }

            var effectiveHr = sink.LastFailureHr ?? hr;
            return FileOperationResult.Failure(
                FileOperationKind.Recycle,
                FileOperationErrorCode.RecycleBinUnavailable,
                sourcePath: displayTarget,
                win32Error: effectiveHr,
                failedPhase: FileOperationPhase.Recycling);
        }
        catch (COMException ex)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Recycle,
                FileOperationErrorCode.RecycleBinUnavailable,
                sourcePath: displayTarget,
                win32Error: ex.HResult,
                failedPhase: FileOperationPhase.Recycling);
        }
    }

    internal static bool TryRestoreRecycledItem(RecycledItemHandle handle)
    {
        if (string.IsNullOrEmpty(handle.RecycledFileSystemPath))
            return false;

        var originalParent = PathComparison.GetParentPath(handle.OriginalPath);
        var originalName = Path.GetFileName(Path.TrimEndingDirectorySeparator(handle.OriginalPath));
        if (string.IsNullOrEmpty(originalParent) || string.IsNullOrEmpty(originalName))
            return false;

        var restored = false;
        var sta = new Thread(() =>
        {
            if (SHCreateItemFromParsingName(handle.RecycledFileSystemPath, 0, in IidIShellItem, out var recycledItem) < 0 ||
                recycledItem is null)
                return;

            if (SHCreateItemFromParsingName(originalParent, 0, in IidIShellItem, out var destParent) < 0 ||
                destParent is null)
                return;

            if (recycledItem.GetParent(out var binParent) < 0 || binParent is null)
                return;

            if (binParent.BindToHandler(0, in BhidTransfer, in IidITransferSource, out var obj) < 0 ||
                obj is not ITransferSource binSource)
                return;

            var hr = binSource.MoveItem(recycledItem, destParent, originalName, 0, out _);
            restored = hr >= 0;
        })
        {
            IsBackground = true
        };

        if (OperatingSystem.IsWindows())
            sta.SetApartmentState(ApartmentState.STA);

        sta.Start();
        sta.Join();
        return restored;
    }

    internal sealed record RecycledItemHandle(string OriginalPath, string? RecycledFileSystemPath);

    private sealed class StrictRecycleAdviseSink : ITransferAdviseSink
    {
        public int? LastFailureHr { get; private set; }

        public int UpdateProgress(ulong ullSizeCurrent, ulong ullSizeTotal, int nFilesCurrent, int nFilesTotal, int nFoldersCurrent, int nFoldersTotal) => 0;
        public int UpdateTransferState(uint ts) => 0;
        public int ConfirmOverwrite(IShellItem psiSource, IShellItem psiDestParent, string pszName) => CopyEngineEUserCancelled;
        public int ConfirmEncryptLoss(IShellItem psiSource) => CopyEngineEUserCancelled;

        public int FileFailure(IShellItem psi, string? pszItem, int hrError, string? pszRename, uint cchRename)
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
        [PreserveSig] int FileFailure(IShellItem psi, [MarshalAs(UnmanagedType.LPWStr)] string? pszItem, int hrError, [MarshalAs(UnmanagedType.LPWStr)] string? pszRename, uint cchRename);
        [PreserveSig] int SubStreamFailure(IShellItem psi, [MarshalAs(UnmanagedType.LPWStr)] string pszStreamName, int hrError);
        [PreserveSig] int PropertyFailure(IShellItem psi, nint pkey, int hrError);
    }
}
