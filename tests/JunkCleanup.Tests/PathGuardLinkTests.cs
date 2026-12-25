using System.Diagnostics;
using JunkCleanup.Core;

namespace JunkCleanup.Tests;

/// <summary>
/// A root that is a junction or a symbolic link, or sits behind one, is judged by where it really is. Everything
/// happens in a made-up profile under the temp folder; the guard is given that profile's folders.
/// </summary>
public sealed class PathGuardLinkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "JunkCleanupTests", "links-" + Guid.NewGuid().ToString("N"));
    private readonly string _profile;
    private readonly string _local;
    private readonly string _documents;
    private readonly string _otherDisk;
    private readonly GuardedFolders _guarded;

    public PathGuardLinkTests()
    {
        _profile = Path.Combine(_root, "Users", "me");
        _local = Path.Combine(_profile, "AppData", "Local");
        _documents = Path.Combine(_profile, "Documents");
        _otherDisk = Path.Combine(_root, "D");
        Directory.CreateDirectory(_local);
        Directory.CreateDirectory(Path.Combine(_documents, "Taxes"));
        Directory.CreateDirectory(Path.Combine(_otherDisk, "Caches", "npm"));
        File.WriteAllBytes(Path.Combine(_documents, "Taxes", "2025.pdf"), new byte[100]);

        _guarded = new GuardedFolders()
            .AddProtected(_profile)
            .AddProtected(Path.Combine(_profile, "AppData"))
            .AddProtected(_local)
            .AddPersonal(_documents);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true); // links are removed, never followed
        }
        catch
        {
            // best effort
        }
    }

    private bool Allowed(string root) => PathGuard.IsAllowedRoot(root, _guarded);

    /// <summary>A junction needs no privilege, unlike a symbolic link.</summary>
    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "mklink /J failed: " + process.StandardError.ReadToEnd());
    }

    [Fact]
    public void Plain_cache_folders_are_allowed()
    {
        var pip = Path.Combine(_local, "pip", "cache");
        Directory.CreateDirectory(pip);
        Assert.True(Allowed(pip));
        Assert.Equal(pip, PathGuard.RealPath(pip), ignoreCase: true);
    }

    [Fact]
    public void A_junction_to_a_personal_folder_is_refused()
    {
        var link = Path.Combine(_local, "pip");
        Junction(link, _documents);
        Assert.Equal(_documents, PathGuard.RealPath(link), ignoreCase: true);
        Assert.False(Allowed(link));
    }

    [Fact]
    public void A_junction_into_a_personal_folder_is_refused()
    {
        var link = Path.Combine(_local, "pip");
        Junction(link, Path.Combine(_documents, "Taxes"));
        Assert.False(Allowed(link));
    }

    [Fact]
    public void A_root_behind_a_junction_is_judged_by_where_it_really_is()
    {
        // The pattern's literal segments: %LOCALAPPDATA%\Vendor\Taxes, where Vendor is the link.
        Junction(Path.Combine(_local, "Vendor"), _documents);
        var root = Path.Combine(_local, "Vendor", "Taxes");
        Assert.Equal(Path.Combine(_documents, "Taxes"), PathGuard.RealPath(root), ignoreCase: true);
        Assert.False(Allowed(root));
    }

    [Fact]
    public void A_junction_to_a_cache_on_another_disk_is_allowed()
    {
        var link = Path.Combine(_local, "npm-cache");
        var target = Path.Combine(_otherDisk, "Caches", "npm");
        Junction(link, target);
        Assert.Equal(target, PathGuard.RealPath(link), ignoreCase: true);
        Assert.True(Allowed(link));
    }

    [Fact]
    public void A_junction_to_a_drive_root_is_refused()
    {
        var link = Path.Combine(_local, "disk");
        Junction(link, Path.GetPathRoot(_root)!);
        Assert.False(Allowed(link));
    }

    [Fact]
    public void A_junction_to_a_protected_folder_or_one_holding_it_is_refused()
    {
        Junction(Path.Combine(_local, "self"), _local);
        Junction(Path.Combine(_local, "users"), Path.Combine(_root, "Users"));
        Assert.False(Allowed(Path.Combine(_local, "self")));
        Assert.False(Allowed(Path.Combine(_local, "users")));
    }

    [Fact]
    public void A_folder_holding_a_protected_one_is_refused()
    {
        Assert.False(Allowed(Path.Combine(_root, "Users")));
        Assert.False(Allowed(_root));
        Assert.True(Allowed(Path.Combine(_otherDisk, "Caches")));
    }

    [Fact]
    public void A_personal_folder_that_is_itself_a_link_is_protected_at_both_ends()
    {
        // Pictures moved to another disk, a junction left in the profile.
        var moved = Path.Combine(_otherDisk, "Pictures");
        Directory.CreateDirectory(Path.Combine(moved, "2025"));
        var pictures = Path.Combine(_profile, "Pictures");
        Junction(pictures, moved);
        _guarded.AddPersonal(pictures);

        Assert.False(Allowed(pictures));
        Assert.False(Allowed(moved));
        Assert.False(Allowed(_otherDisk)); // holds it

        Junction(Path.Combine(_local, "thumbs"), Path.Combine(moved, "2025"));
        Assert.False(Allowed(Path.Combine(_local, "thumbs")));
    }

    [Fact]
    public void Links_in_a_loop_are_refused()
    {
        var a = Path.Combine(_local, "a");
        var b = Path.Combine(_local, "b");
        Directory.CreateDirectory(b);
        Junction(a, b);
        Directory.Delete(b);
        Junction(b, a);
        Assert.False(Allowed(a));
        Assert.False(Allowed(Path.Combine(a, "cache")));
    }

    [Fact]
    public void A_symbolic_link_is_judged_like_a_junction()
    {
        var absolute = Path.Combine(_local, "abs");
        var relative = Path.Combine(_local, "rel");
        try
        {
            Directory.CreateSymbolicLink(absolute, _documents);
            Directory.CreateSymbolicLink(relative, Path.Combine("..", "..", "Documents", "Taxes"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // no privilege to create symbolic links here (no Developer Mode, not elevated)
        }

        Assert.False(Allowed(absolute));
        Assert.Equal(Path.Combine(_documents, "Taxes"), PathGuard.RealPath(relative), ignoreCase: true);
        Assert.False(Allowed(relative));
    }

    [Fact]
    public void A_target_does_not_offer_a_root_that_leads_into_the_real_documents_folder()
    {
        // Read-only: the root is resolved and judged, nothing is scanned or deleted.
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(documents) || !Directory.Exists(documents)) return;

        var link = Path.Combine(_root, "cache");
        Junction(link, documents);
        var target = new CleanupTarget
        {
            Id = "test", Category = TargetCategory.Custom, Glyph = "x", RootPatterns = [link, Path.Combine(_otherDisk, "Caches")],
        };

        Assert.False(PathGuard.IsAllowedRoot(link));
        Assert.Equal([Path.Combine(_otherDisk, "Caches")], target.ResolveRoots());
    }
}
