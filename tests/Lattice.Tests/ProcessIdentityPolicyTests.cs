using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class ProcessIdentityPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unresolved_or_deleted_link_target_cannot_match_even_itself(bool deletedTarget)
    {
        string path = Path.GetFullPath("dangling-target");
        string? Normalize(string value) => ProcessIdentityPolicy.NormalizePath(value,
            part => part == path ? (true, deletedTarget ? new FileInfo(path + ".missing") : null) : (false, null));
        Assert.Null(Normalize(path));
        Assert.False(ProcessIdentityPolicy.Matches(path, path, false, Normalize));
    }

    [Fact]
    public void Unknown_normalized_paths_never_match()
    {
        Assert.False(ProcessIdentityPolicy.Matches("target", "target", false, _ => null));
        Assert.False(ProcessIdentityPolicy.Matches("target", "candidate", false,
            p => p == "target" ? p : null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unreadable_link_resolution_is_unknown_identity(bool denied)
    {
        Assert.Null(ProcessIdentityPolicy.NormalizePath("target", _ =>
            throw (denied ? new UnauthorizedAccessException("denied") : new IOException("unresolvable"))));
    }

    [Fact]
    public void Protected_process_is_logged_and_does_not_prevent_matching_the_next_candidate()
    {
        var log = new List<string>();
        Assert.False(LaunchedProcesses.IsCandidate(() => throw new System.ComponentModel.Win32Exception(5),
            "target", null, log.Add));
        Assert.Single(log);
        Assert.True(LaunchedProcesses.IsCandidate(() => (Path.GetFullPath("target"), DateTime.UtcNow),
            "target", null, log.Add));
    }

    [Fact]
    public void Mac_aliases_and_case_are_resolved_before_comparison()
    {
        string Resolve(string p) => p.StartsWith("/var/", StringComparison.Ordinal) || p.StartsWith("/tmp/", StringComparison.Ordinal)
            ? "/private" + p : p;
        Assert.True(ProcessIdentityPolicy.Matches("/var/tmp/Lattice", "/private/var/tmp/LATTICE", true, Resolve));
        Assert.False(ProcessIdentityPolicy.Matches("/var/tmp/Lattice", "/private/var/tmp/Other", true, Resolve));
        Assert.False(ProcessIdentityPolicy.Matches("/tmp/Lattice", "/private/tmp/LATTICE", false, Resolve));
    }

    [Fact]
    public void Linux_start_tick_rounding_accepts_new_target_but_excludes_older_ticks()
    {
        DateTime now = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        TimeSpan precision = TimeSpan.FromMilliseconds(10);
        Assert.True(ProcessIdentityPolicy.StartedDuringRun(now.AddMilliseconds(-9), now, precision));
        Assert.False(ProcessIdentityPolicy.StartedDuringRun(now.AddMilliseconds(-11), now, precision));
    }

    [Fact]
    public void Normalization_resolves_aliases_in_a_link_targets_parent_path()
    {
        string root = Path.Combine(Path.GetTempPath(), "Lattice.Path.Tests", Guid.NewGuid().ToString("N"));
        string physical = Path.Combine(root, "physical");
        string alias = Path.Combine(root, "alias");
        Directory.CreateDirectory(Path.Combine(physical, "real"));
        Directory.CreateDirectory(Path.Combine(alias, "real"));
        try
        {
            // Model /var -> /private/var and a link whose absolute target uses /var.
            (bool, FileSystemInfo?) ReadLink(string path) => path == alias
                ? (true, new DirectoryInfo(physical))
                : path == Path.Combine(physical, "shortcut")
                ? (true, new DirectoryInfo(Path.Combine(alias, "real"))) : (false, null);
            string expected = Path.Combine(physical, "real", "target");
            Assert.Equal(expected, ProcessIdentityPolicy.NormalizePath(Path.Combine(alias, "shortcut", "target"), ReadLink));
            Assert.Equal(expected, ProcessIdentityPolicy.NormalizePath(expected, ReadLink));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Normalization_rejects_cycles_in_link_target_parent_resolution()
    {
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        Assert.Null(ProcessIdentityPolicy.NormalizePath(Path.Combine(root, "target"),
            part => part == root ? (true, new DirectoryInfo(root)) : (false, null)));
    }

    [Fact]
    public void Normalization_resolves_parent_directory_links()
    {
        string root = Path.Combine(Path.GetTempPath(), "Lattice.Path.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "real"));
        File.WriteAllText(Path.Combine(root, "real", "target"), "probe");
        try
        {
            // Junctions require no Windows Developer Mode / symlink privilege.
            if (OperatingSystem.IsWindows())
            {
                using var command = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    ArgumentList = { "/d", "/c", "mklink", "/J", Path.Combine(root, "alias"), Path.Combine(root, "real") },
                })!;
                command.WaitForExit();
                Assert.Equal(0, command.ExitCode);
            }
            else Directory.CreateSymbolicLink(Path.Combine(root, "alias"), Path.Combine(root, "real"));
            Assert.Equal(ProcessIdentityPolicy.NormalizePath(Path.Combine(root, "real", "target")),
                ProcessIdentityPolicy.NormalizePath(Path.Combine(root, "alias", "target")));
        }
        finally
        {
            if (Directory.Exists(Path.Combine(root, "alias"))) Directory.Delete(Path.Combine(root, "alias"));
            Directory.Delete(root, true);
        }
    }
}
