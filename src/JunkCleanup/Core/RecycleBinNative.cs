using System.Runtime.InteropServices;

namespace JunkCleanup.Core;

/// <summary>Shell API wrappers: move batches of files to the Recycle Bin, query and empty it.</summary>
internal static class RecycleBinNative
{
    // IFileOperation flags (shobjidl_core.h / shellapi.h).
    private const uint FOF_SILENT = 0x0004;
    private const uint FOF_NOCONFIRMATION = 0x0010;
    private const uint FOF_NOCONFIRMMKDIR = 0x0200;
    private const uint FOF_NOERRORUI = 0x0400;
    private const uint FOF_NO_CONNECTED_ELEMENTS = 0x2000;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;
    private const uint FOFX_ADDUNDORECORD = 0x20000000;
    private const uint RecycleFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR | FOF_NOERRORUI |
                                      FOF_NO_CONNECTED_ELEMENTS | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD;

    /// <summary>_TRANSFER_SOURCE_FLAGS: the shell is going to recycle the item. Absent = it is about to destroy it.</summary>
    private const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x80;

    private const int S_OK = 0;
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_ABORT = unchecked((int)0x80004004);
    private const int ERROR_CANCELLED = unchecked((int)0x800704C7);

    /// <summary>
    /// Returned when something was left in place because the Recycle Bin could not take it (a drive without a bin,
    /// an item larger than the bin): the shell would have destroyed it for good, which is never done on its own.
    /// </summary>
    public const int NotRecyclable = E_ABORT;

    private static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    private const uint SHERB_NOCONFIRMATION = 0x1;
    private const uint SHERB_NOPROGRESSUI = 0x2;
    private const uint SHERB_NOSOUND = 0x4;

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        // The order is the vtable: nothing may be added, removed or moved. Shell items travel as raw pointers.
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr dialog);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int SetOwnerWindow(IntPtr hwnd);
        [PreserveSig] int ApplyPropertiesToItem(IntPtr item);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
        [PreserveSig] int RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IFileOperationProgressSink? sink);
        [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int MoveItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);
        [PreserveSig] int MoveItems(IntPtr items, IntPtr destination);
        [PreserveSig] int CopyItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? copyName, IFileOperationProgressSink? sink);
        [PreserveSig] int CopyItems(IntPtr items, IntPtr destination);
        [PreserveSig] int DeleteItem(IntPtr item, IFileOperationProgressSink? sink);
        [PreserveSig] int DeleteItems(IntPtr items);
        [PreserveSig] int NewItem(IntPtr destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? templateName, IFileOperationProgressSink? sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hrRename, IntPtr newlyCreated);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hrMove, IntPtr newlyCreated);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hrCopy, IntPtr newlyCreated);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int hrDelete, IntPtr newlyCreated);
        [PreserveSig] int PreNewItem(uint flags, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostNewItem(uint flags, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName,
            [MarshalAs(UnmanagedType.LPWStr)] string? templateName, uint attributes, int hrNew, IntPtr newItem);
        [PreserveSig] int UpdateProgress(uint workTotal, uint workSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    /// <summary>
    /// Lets an item go only when the shell is about to recycle it. For an item it would destroy instead (too large for
    /// the bin, a drive without one) PreDeleteItem fails, which cancels that delete and everything queued after it.
    /// </summary>
    private sealed class RecycleOnlySink : IFileOperationProgressSink
    {
        public bool Refused { get; private set; }

        public int PreDeleteItem(uint flags, IntPtr item)
        {
            if ((flags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0) return S_OK;
            Refused = true;
            return E_ABORT;
        }

        public int StartOperations() => S_OK;
        public int FinishOperations(int hrResult) => S_OK;
        public int PreRenameItem(uint flags, IntPtr item, string? newName) => S_OK;
        public int PostRenameItem(uint flags, IntPtr item, string? newName, int hrRename, IntPtr newlyCreated) => S_OK;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr destination, string? newName) => S_OK;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr destination, string? newName, int hrMove, IntPtr newlyCreated) => S_OK;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr destination, string? newName) => S_OK;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr destination, string? newName, int hrCopy, IntPtr newlyCreated) => S_OK;
        public int PostDeleteItem(uint flags, IntPtr item, int hrDelete, IntPtr newlyCreated) => S_OK;
        public int PreNewItem(uint flags, IntPtr destination, string? newName) => S_OK;
        public int PostNewItem(uint flags, IntPtr destination, string? newName, string? templateName, uint attributes, int hrNew, IntPtr newItem) => S_OK;
        public int UpdateProgress(uint workTotal, uint workSoFar) => S_OK;
        public int ResetTimer() => S_OK;
        public int PauseTimer() => S_OK;
        public int ResumeTimer() => S_OK;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IntPtr item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    /// <summary>
    /// Moves the given paths to the Recycle Bin in one shell operation. Returns 0 on success, otherwise a failure code.
    /// Nothing is ever destroyed for good here: what the bin cannot take stays where it is (<see cref="NotRecyclable"/>).
    /// </summary>
    public static int MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return S_OK;

        // Drives that never have a bin are not handed to the shell at all (it would be asked once per file).
        var recyclable = paths.Where(HasRecycleBin).ToList();
        if (recyclable.Count == 0) return NotRecyclable;

        var hr = RecycleOnStaThread(recyclable);
        return hr != S_OK ? hr : recyclable.Count < paths.Count ? NotRecyclable : S_OK;
    }

    /// <summary>False for network, removable and optical drives, which have no Recycle Bin: a delete there is final.</summary>
    internal static bool HasRecycleBin(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false; // \\server\share
            return HasRecycleBin(new DriveInfo(root).DriveType);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Fixed disks have a bin. Unknown kinds and RAM disks are left to the shell, which is asked item by item.</summary>
    internal static bool HasRecycleBin(DriveType type)
        => type is not (DriveType.Network or DriveType.Removable or DriveType.CDRom or DriveType.NoRootDirectory);

    /// <summary>The shell's file operation needs a single-threaded apartment; cleaning runs on pool threads.</summary>
    internal static int RecycleOnStaThread(IReadOnlyList<string> paths)
    {
        var hr = E_FAIL;
        var thread = new Thread(() =>
        {
            try
            {
                hr = Recycle(paths);
            }
            catch (Exception ex)
            {
                hr = ex.HResult < 0 ? ex.HResult : E_FAIL; // the shell is unavailable: nothing was deleted
            }
        })
        {
            IsBackground = true,
            Name = "Recycle Bin",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return hr;
    }

    private static int Recycle(IReadOnlyList<string> paths)
    {
        var type = Type.GetTypeFromCLSID(CLSID_FileOperation, throwOnError: true)!;
        var operation = (IFileOperation)Activator.CreateInstance(type)!;
        try
        {
            var hr = operation.SetOperationFlags(RecycleFlags);
            if (hr < 0) return hr;

            var sink = new RecycleOnlySink();
            var queued = 0;
            foreach (var path in paths)
            {
                var iid = IID_IShellItem;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item) < 0 || item == IntPtr.Zero) continue; // gone already
                try
                {
                    if (operation.DeleteItem(item, sink) >= 0) queued++;
                }
                finally
                {
                    Marshal.Release(item);
                }
            }

            if (queued == 0) return S_OK;

            hr = operation.PerformOperations();
            if (sink.Refused) return NotRecyclable;
            if (hr < 0) return hr;
            return operation.GetAnyOperationsAborted(out var aborted) >= 0 && aborted ? ERROR_CANCELLED : S_OK;
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
        }
    }

    public static (long Bytes, long Items) Query()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        var hr = SHQueryRecycleBinW(null, ref info);
        return hr == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    public static bool Empty()
    {
        var hr = SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        return hr == 0;
    }
}
