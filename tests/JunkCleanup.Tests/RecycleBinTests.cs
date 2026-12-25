using JunkCleanup.Core;

namespace JunkCleanup.Tests;

/// <summary>Moving to the Recycle Bin never turns into deleting for good.</summary>
public sealed class RecycleBinTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "JunkCleanupTests", "bin-" + Guid.NewGuid().ToString("N"));

    public RecycleBinTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    private string NewFile(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, new byte[100]);
        return path;
    }

    /// <summary>The same file through the administrative share: a network path, which has no Recycle Bin. Null when unreachable.</summary>
    private static string? OverTheNetwork(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length < 3 || full[1] != ':') return null;
        var unc = $@"\\localhost\{full[0]}$\{full[3..]}";
        try
        {
            return File.Exists(unc) ? unc : null;
        }
        catch
        {
            return null;
        }
    }

    [Theory]
    [InlineData(DriveType.Fixed, true)]
    [InlineData(DriveType.Network, false)]
    [InlineData(DriveType.Removable, false)]
    [InlineData(DriveType.CDRom, false)]
    [InlineData(DriveType.NoRootDirectory, false)]
    public void Only_drives_that_can_have_a_bin_are_handed_to_the_shell(DriveType type, bool expected)
        => Assert.Equal(expected, RecycleBinNative.HasRecycleBin(type));

    [Fact]
    public void Network_paths_have_no_bin()
    {
        Assert.False(RecycleBinNative.HasRecycleBin(@"\\server\share\cache\file.bin"));
        Assert.False(RecycleBinNative.HasRecycleBin(""));
        Assert.True(RecycleBinNative.HasRecycleBin(NewFile("local.bin")));
    }

    [Fact]
    public void Files_and_folders_go_to_the_bin()
    {
        var file = NewFile("one.bin");
        var folder = Path.Combine(_root, "folder");
        Directory.CreateDirectory(Path.Combine(folder, "deep"));
        File.WriteAllBytes(Path.Combine(folder, "deep", "two.bin"), new byte[100]);

        Assert.Equal(0, RecycleBinNative.MoveToRecycleBin([file, folder]));
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_path_that_is_already_gone_is_not_an_error()
    {
        var file = NewFile("kept.bin");
        Assert.Equal(0, RecycleBinNative.MoveToRecycleBin([Path.Combine(_root, "missing.bin"), file]));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_file_on_a_drive_without_a_bin_stays_where_it_is()
    {
        var file = NewFile("network.bin");
        if (OverTheNetwork(file) is not { } unc) return; // no administrative share on this machine

        Assert.Equal(RecycleBinNative.NotRecyclable, RecycleBinNative.MoveToRecycleBin([unc]));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void The_shell_is_stopped_when_it_would_delete_for_good()
    {
        // Past the drive check, straight to the shell: it has no bin for a network path and would destroy the file.
        var file = NewFile("shell.bin");
        if (OverTheNetwork(file) is not { } unc) return; // no administrative share on this machine

        Assert.NotEqual(0, RecycleBinNative.RecycleOnStaThread([unc]));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void A_batch_with_one_unrecyclable_path_still_recycles_the_rest()
    {
        var local = NewFile("local.bin");
        var remote = NewFile("remote.bin");
        if (OverTheNetwork(remote) is not { } unc) return; // no administrative share on this machine

        Assert.Equal(RecycleBinNative.NotRecyclable, RecycleBinNative.MoveToRecycleBin([unc, local]));
        Assert.False(File.Exists(local));
        Assert.True(File.Exists(remote));
    }
}
