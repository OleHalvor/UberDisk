using System.Runtime.InteropServices;
using UberDisk.Core.Model;

namespace UberDisk.Core.Deleting;

/// <summary>Moves one item to the Recycle Bin. Gets only absolute paths that passed <see cref="DeleteSafety"/>.</summary>
public interface IRecycler
{
    /// <summary>Returns normally when the shell reported success; throws otherwise. Must touch nothing but <paramref name="path"/>.</summary>
    void Recycle(string path, bool isDirectory);
}

public enum DeleteOutcome { Deleted, Blocked, Failed, StillThere }

public sealed record DeleteResult(DeleteOutcome Outcome, DeleteBlock Block = DeleteBlock.None, string? Error = null)
{
    public string Message => Outcome switch
    {
        DeleteOutcome.Deleted when OperatingSystem.IsLinux() => "Moved to the Trash.",
        DeleteOutcome.Deleted => "Moved to the Recycle Bin.",
        DeleteOutcome.Blocked => DeleteSafety.Explain(Block),
        DeleteOutcome.StillThere => "It's still there (the delete was cancelled or only partly done). The chart wasn't changed; rescan the folder to see what's left.",
        _ => "Couldn't delete: " + Error,
    };
}

/// <summary>
/// Runs a confirmed delete: one last check, one Recycle Bin call for exactly the confirmed path, a check that it is
/// gone, then the segment is taken out of the tree.
/// </summary>
public sealed class Deleter
{
    private readonly IRecycler _recycler;
    public Deleter(IRecycler recycler) => _recycler = recycler;

    /// <param name="confirmedPath">The path shown in the confirmation the user accepted.</param>
    /// <param name="currentTree">The tree on screen now for the plan's drive.</param>
    /// <param name="treeLock">Held while the tree is changed (the scan coordinator's lock), or null.</param>
    public DeleteResult Execute(DeletePlan plan, string confirmedPath, DirNode? currentTree, bool scanRunning, object? treeLock = null)
    {
        var block = DeleteSafety.Recheck(plan, confirmedPath, currentTree, scanRunning);
        if (block != DeleteBlock.None) return new DeleteResult(DeleteOutcome.Blocked, block);

        try { _recycler.Recycle(plan.Path, plan.IsDirectory); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new DeleteResult(DeleteOutcome.Failed, Error: ex.Message);
        }

        if (File.Exists(plan.Path) || Directory.Exists(plan.Path))
            return new DeleteResult(DeleteOutcome.StillThere);

        if (treeLock != null) { lock (treeLock) Detach(plan); }
        else Detach(plan);
        return new DeleteResult(DeleteOutcome.Deleted);
    }

    private static void Detach(DeletePlan plan)
    {
        if (plan.Node.Parent is { } parent && DeleteSafety.IsAttached(plan.Node, plan.Tree))
            parent.RemoveChild(plan.Node);
    }
}

/// <summary>
/// The Windows shell's Recycle Bin (SHFileOperation, FO_DELETE with FOF_ALLOWUNDO). If an item is too big for the
/// Recycle Bin, Windows asks before deleting it for good (FOF_WANTNUKEWARNING) instead of doing it silently. An item
/// only administrators may delete (in Program Files) brings up Windows' administrator prompt, as in Explorer.
/// </summary>
public sealed class ShellRecycler : IRecycler
{
    private readonly IntPtr _owner;
    public ShellRecycler(IntPtr ownerWindow) => _owner = ownerWindow;

    public void Recycle(string path, bool isDirectory)
    {
        if (!Path.IsPathFullyQualified(path) || DeleteSafety.CheckPath(path, Path.GetPathRoot(path)!) != DeleteBlock.None)
            throw new ArgumentException("Refusing an unsafe path.", nameof(path));
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Recycle Bin is Windows only.");

        const uint FO_DELETE = 3;
        const ushort FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400,
            FOF_WANTNUKEWARNING = 0x4000;
        var op = new SHFILEOPSTRUCTW
        {
            hwnd = _owner,
            wFunc = FO_DELETE,
            pFrom = path + "\0\0", // exactly one item: double-null-terminated list
            pTo = null,
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_NOERRORUI),
        };
        int rc = SHFileOperationW(ref op);
        if (op.fAnyOperationsAborted) throw new OperationCanceledException("Cancelled.");
        if (rc == 0) return;
        if (IsAccessDenied(rc))
        {
            // A folder only administrators may change (Program Files). Ask the way Explorer does: Windows shows
            // its administrator prompt and, once approved, moves the item to the Recycle Bin itself.
            RecycleElevated(path, _owner);
            return;
        }
        throw new IOException(Explain(rc));
    }

    // SHFileOperation's own codes (DE_*), which overlap Win32 codes with other meanings, and plain Win32 ones.
    private const int ERROR_ACCESS_DENIED = 5, ERROR_SHARING_VIOLATION = 0x20, DE_ACCESSDENIEDSRC = 0x78,
        DE_PATHTOODEEP = 0x79, DE_INVALIDFILES = 0x7C, DE_FILENAMETOOLONG = 0x81;

    internal static bool IsAccessDenied(int rc) => rc is ERROR_ACCESS_DENIED or DE_ACCESSDENIEDSRC;

    /// <summary>What a failed Recycle Bin call means, in words.</summary>
    internal static string Explain(int rc) => rc switch
    {
        ERROR_ACCESS_DENIED or DE_ACCESSDENIEDSRC =>
            "Windows needs administrator rights to delete this. Delete it in Explorer, or start UberDisk as administrator.",
        ERROR_SHARING_VIOLATION => "It's in use by another program. Close that program and try again.",
        DE_PATHTOODEEP or DE_FILENAMETOOLONG => "The path is too long for the Recycle Bin. Delete it in Explorer.",
        DE_INVALIDFILES => "Windows no longer finds it. Rescan the folder.",
        _ => $"Windows couldn't move it to the Recycle Bin (error 0x{rc:X}).",
    };

    /// <summary>
    /// The same single-item move to the Recycle Bin through IFileOperation, which can ask for administrator rights
    /// (FOFX_SHOWELEVATIONPROMPT). FOFX_RECYCLEONDELETE keeps it a Recycle Bin move: it never deletes for good
    /// without Windows asking first. Throws when the user says no at the prompt or Windows still refuses.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RecycleElevated(string path, IntPtr owner)
    {
        const uint FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400, FOF_WANTNUKEWARNING = 0x4000,
            FOFX_SHOWELEVATIONPROMPT = 0x00040000, FOFX_RECYCLEONDELETE = 0x00080000;
        const int HR_CANCELLED = unchecked((int)0x800704C7), HR_ACCESS_DENIED = unchecked((int)0x80070005),
            COPYENGINE_E_USER_CANCELLED = unchecked((int)0x80270000);

        IFileOperation? op = null;
        IShellItem? item = null;
        try
        {
            op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClsid, throwOnError: true)!)!;
            op.SetOperationFlags(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_NOERRORUI |
                                 FOFX_SHOWELEVATIONPROMPT | FOFX_RECYCLEONDELETE);
            if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
            var iid = typeof(IShellItem).GUID;
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
            if (hr != 0 || item == null) throw new IOException(Explain(DE_INVALIDFILES));
            op.DeleteItem(item, IntPtr.Zero);
            hr = op.PerformOperations();
            if (hr == HR_CANCELLED || hr == COPYENGINE_E_USER_CANCELLED || (hr >= 0 && op.GetAnyOperationsAborted()))
                throw new OperationCanceledException("Cancelled.");
            if (hr == HR_ACCESS_DENIED) throw new IOException(Explain(ERROR_ACCESS_DENIED));
            if (hr < 0) throw new IOException($"Windows couldn't move it to the Recycle Bin (error 0x{hr:X8}).");
        }
        catch (COMException ex)
        {
            if (ex.HResult == HR_CANCELLED || ex.HResult == COPYENGINE_E_USER_CANCELLED) throw new OperationCanceledException("Cancelled.");
            throw new IOException(ex.HResult == HR_ACCESS_DENIED
                ? Explain(ERROR_ACCESS_DENIED)
                : $"Windows couldn't move it to the Recycle Bin (error 0x{ex.HResult:X8}).");
        }
        catch (Exception ex) when (ex is InvalidCastException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException(Explain(ERROR_ACCESS_DENIED));
        }
        finally
        {
            if (item != null) Marshal.ReleaseComObject(item);
            if (op != null) Marshal.ReleaseComObject(op);
        }
    }

    private static readonly Guid FileOperationClsid = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    /// <summary>IFileOperation from shobjidl_core.h. Every method is listed, in order: the order is the contract.</summary>
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        uint Advise(IntPtr sink);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        void MoveItems(IntPtr items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? copyName, IntPtr sink);
        void CopyItems(IntPtr items, IShellItem destination);
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        [PreserveSig] int PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW op);
}
