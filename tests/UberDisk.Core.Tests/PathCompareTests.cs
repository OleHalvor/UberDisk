using UberDisk.Core.Duplicates;
using UberDisk.Core.Model;

namespace UberDisk.Core.Tests;

public class PathCompareTests
{
    [LinuxFact]
    public void FindChildDir_is_case_sensitive_on_linux()
    {
        var root = new DirNode("/r", null);
        var a = new DirNode("Photos", root);
        var b = new DirNode("photos", root);
        root.PublishChildren(new Node[] { a, b });
        Assert.Same(b, root.FindChildDir("photos"));
        Assert.Same(a, root.FindChildDir("Photos"));
    }

    [LinuxFact]
    public void HashCache_keeps_paths_differing_only_in_case_apart()
    {
        var c = new HashCache();
        c.Put("/x/A", 1, 1, "q", null);
        c.Put("/x/a", 1, 1, "Q", null);
        Assert.Equal("q", c.Get("/x/A", 1, 1)!.Quick);
        Assert.Equal("Q", c.Get("/x/a", 1, 1)!.Quick);
    }
}
