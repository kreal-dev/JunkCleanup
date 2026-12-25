namespace JunkCleanup.Core;

/// <summary>
/// Last line of defence: refuses to treat critical folders (or anything that holds one) as cleanable roots, follows
/// junctions and symbolic links to see where a root really is, and refuses to delete anything that does not live
/// underneath one of the roots that were scanned.
/// </summary>
public static class PathGuard
{
    private static readonly Lazy<GuardedFolders> Guarded = new(GuardedFolders.ForThisMachine);

    /// <summary>How paths compare on this platform: Windows paths ignore case. (The Linux app has its own PathGuard.)</summary>
    public static StringComparison Comparison => StringComparison.OrdinalIgnoreCase;
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static bool IsAllowedRoot(string root) => IsAllowedRoot(root, Guarded.Value);

    internal static bool IsAllowedRoot(string root, GuardedFolders guarded)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;

        string lexical, real;
        try
        {
            lexical = Normalize(root);
            real = RealPath(lexical);
        }
        catch
        {
            return false; // malformed, or a loop of links
        }

        if (!IsAllowedLocation(lexical, guarded)) return false;
        if (real.Equals(lexical, Comparison)) return true;

        // The root is, or sits behind, a junction or a symbolic link: it is judged by where it really is as well.
        // A link may lead to another cache folder, never into the user's own files.
        if (!IsAllowedLocation(real, guarded)) return false;
        return !IsInside(real, guarded.Personal);
    }

    /// <summary>Not a drive root ("C:\"), not a protected folder, and not a folder that holds a protected one.</summary>
    private static bool IsAllowedLocation(string full, GuardedFolders guarded)
    {
        if (Path.GetPathRoot(full) is { Length: > 0 } driveRoot && Normalize(driveRoot).Equals(full, Comparison)) return false;
        if (guarded.Protected.Contains(full)) return false;
        return !guarded.Protected.Any(p => IsInside(p, [full]));
    }

    /// <summary>
    /// The path with every junction and symbolic link along it resolved. Parts that do not exist are kept as written,
    /// and so are mounted volumes (a folder that is another disk has no other path).
    /// </summary>
    public static string RealPath(string path)
    {
        var full = Normalize(path);
        var resolved = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(resolved)) return full;

        var pending = Split(full[resolved.Length..]);
        var hops = 0;
        while (pending.Count > 0)
        {
            var next = Path.Combine(resolved, pending[0]);
            pending.RemoveAt(0);

            var target = LinkTarget(next);
            if (target is null)
            {
                resolved = next;
                continue;
            }

            if (++hops > 40) throw new IOException("Too many levels of links: " + path);

            // A relative link is relative to the folder that holds it.
            var absolute = Normalize(Path.GetFullPath(target, resolved));
            var root = Path.GetPathRoot(absolute);
            if (string.IsNullOrEmpty(root))
            {
                resolved = next;
                continue;
            }

            pending.InsertRange(0, Split(absolute[root.Length..]));
            resolved = root;
        }

        return Path.TrimEndingDirectorySeparator(resolved);
    }

    private static List<string> Split(string relative)
        => [.. relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>Where a junction or a symbolic link points, or null for anything else (plain folders, cloud placeholders).</summary>
    private static string? LinkTarget(string path)
    {
        string? target;
        try
        {
            target = new DirectoryInfo(path).LinkTarget;
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrEmpty(target)) return null;

        // Junctions are stored as NT paths: "\??\D:\Caches". A mounted volume ("\??\Volume{guid}\") is not followed.
        if (target.StartsWith(@"\??\", StringComparison.Ordinal) || target.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            target = target[4..];
            if (target.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + target[4..];
            if (target.Length < 2 || target[1] != ':') return null;
        }

        return target;
    }

    public static bool IsInside(string path, IEnumerable<string> roots)
    {
        string full;
        try
        {
            full = Normalize(path);
        }
        catch
        {
            return false;
        }

        foreach (var root in roots)
        {
            string r;
            try { r = Normalize(root); } catch { continue; }
            if (full.Length > r.Length + 1 &&
                full.StartsWith(r, StringComparison.OrdinalIgnoreCase) &&
                full[r.Length] == Path.DirectorySeparatorChar)
            {
                return true;
            }
        }

        return false;
    }

    public static string Normalize(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

}

/// <summary>The folders the guard knows about, each both as written and as its real path (they may be links themselves).</summary>
internal sealed class GuardedFolders
{
    /// <summary>Never cleanable as a whole: system folders, the profile and the parents of every cache.</summary>
    public HashSet<string> Protected { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The user's own files: a root that is a link must not lead anywhere inside them either.</summary>
    public HashSet<string> Personal { get; } = new(StringComparer.OrdinalIgnoreCase);

    public GuardedFolders AddProtected(string? path)
    {
        Add(Protected, path);
        return this;
    }

    public GuardedFolders AddPersonal(string? path)
    {
        Add(Protected, path);
        Add(Personal, path);
        return this;
    }

    private static void Add(HashSet<string> set, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            set.Add(PathGuard.Normalize(path));
            set.Add(PathGuard.RealPath(path));
        }
        catch
        {
            // malformed or a loop of links: the written form, if it got in, is enough
        }
    }

    public static GuardedFolders ForThisMachine()
    {
        var set = new GuardedFolders();

        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.System));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        set.AddProtected(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        set.AddPersonal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        set.AddPersonal(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        set.AddPersonal(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        set.AddPersonal(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        set.AddPersonal(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            set.AddProtected(Path.GetDirectoryName(profile)); // C:\Users
            set.AddProtected(Path.Combine(profile, "AppData"));
            set.AddProtected(Path.Combine(profile, "AppData", "LocalLow"));
            set.AddPersonal(Path.Combine(profile, "Downloads"));
            set.AddPersonal(Path.Combine(profile, "OneDrive"));
        }

        return set;
    }
}
