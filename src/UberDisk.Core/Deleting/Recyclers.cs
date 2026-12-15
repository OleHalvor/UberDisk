namespace UberDisk.Core.Deleting;

/// <summary>Picks the recycler for the current operating system.</summary>
public static class Recyclers
{
    /// <summary>
    /// The Recycle Bin on Windows (<paramref name="ownerWindow"/> owns its dialogs), the freedesktop Trash on Linux.
    /// Throws <see cref="PlatformNotSupportedException"/> elsewhere.
    /// </summary>
    public static IRecycler CreateDefault(IntPtr ownerWindow) =>
        OperatingSystem.IsWindows() ? new ShellRecycler(ownerWindow)
        : OperatingSystem.IsLinux() ? new FreedesktopTrash()
        : throw new PlatformNotSupportedException("Deleting to a trash is supported on Windows and Linux only.");
}
