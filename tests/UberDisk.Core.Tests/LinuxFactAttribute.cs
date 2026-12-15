namespace UberDisk.Core.Tests;

/// <summary>A <see cref="FactAttribute"/> that only runs on Linux and is skipped elsewhere.</summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "Linux only";
    }
}
