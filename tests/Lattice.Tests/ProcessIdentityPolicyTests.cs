using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class ProcessIdentityPolicyTests
{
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
