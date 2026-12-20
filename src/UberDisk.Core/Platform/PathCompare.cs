namespace UberDisk.Core.Platform;

/// <summary>
/// How paths and file names are compared: ignoring case on Windows, where the file system does, and exactly
/// elsewhere, where "Photos" and "photos" are two different folders.
/// </summary>
public static class PathCompare
{
    /// <summary>For dictionaries, sets and sorting keyed by path or name.</summary>
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>For <see cref="string.Equals(string, string, StringComparison)"/> on paths or names.</summary>
    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
