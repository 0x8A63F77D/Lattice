using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public sealed class ConfigIsolationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Lattice.PerfHarness.Tests", Guid.NewGuid().ToString("N"));
    private string Config => Path.Combine(_root, "config");
    private string Backup => Path.Combine(_root, "backup");

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Restores_exact_original_bytes_and_absence_after_exception(bool configExists, bool uiExists)
    {
        Directory.CreateDirectory(Config);
        byte[] original = [0, 255, 10, 13, 123];
        if (configExists) File.WriteAllBytes(Path.Combine(Config, "config.json"), original);
        if (uiExists) File.WriteAllBytes(Path.Combine(Config, "ui-state.json"), original);
        Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using var isolation = ConfigIsolation.Begin(Config, Backup);
            File.WriteAllText(Path.Combine(Config, "config.json"), "measurement");
            File.WriteAllText(Path.Combine(Config, "ui-state.json"), "measurement");
            throw new InvalidOperationException("launch failed");
        }));
        Verify("config.json", configExists, original);
        Verify("ui-state.json", uiExists, original);
        Assert.False(Directory.Exists(Backup));
    }

    [Fact]
    public void Next_start_recovers_backup_left_by_killed_process_before_taking_new_backup()
    {
        Directory.CreateDirectory(Config);
        File.WriteAllText(Path.Combine(Config, "config.json"), "real hosts");
        // No Dispose: reproduces the durable state left when the harness is killed.
        _ = ConfigIsolation.Begin(Config, Backup);
        File.WriteAllText(Path.Combine(Config, "config.json"), "fake hosts");
        File.WriteAllText(Path.Combine(Config, "ui-state.json"), "fake UI");
        using (ConfigIsolation.Begin(Config, Backup))
        {
            Assert.Equal("real hosts", File.ReadAllText(Path.Combine(Config, "config.json")));
            Assert.False(File.Exists(Path.Combine(Config, "ui-state.json")));
            File.WriteAllText(Path.Combine(Config, "config.json"), "second run");
        }
        Assert.Equal("real hosts", File.ReadAllText(Path.Combine(Config, "config.json")));
        ConfigIsolation.Recover(Config, Backup); // repeated recovery is harmless
    }

    private void Verify(string name, bool exists, byte[] bytes)
    {
        string path = Path.Combine(Config, name);
        Assert.Equal(exists, File.Exists(path));
        if (exists) Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void Windows_readonly_original_is_durably_backed_up_and_its_attributes_are_restored()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Config);
        string path = Path.Combine(Config, "config.json");
        File.WriteAllText(path, "original readonly hosts");
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        using (ConfigIsolation.Begin(Config, Backup))
        {
            File.WriteAllText(path, "fake hosts");
            Assert.True(File.Exists(Path.Combine(Backup, "ready.json")));
        }
        Assert.Equal("original readonly hosts", File.ReadAllText(path));
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        Assert.False(Directory.Exists(Backup));
    }

    [Fact]
    public void Windows_recovery_accepts_the_same_directory_with_different_casing()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Config);
        File.WriteAllText(Path.Combine(Config, "config.json"), "real hosts");
        _ = ConfigIsolation.Begin(Config, Backup);
        File.WriteAllText(Path.Combine(Config, "config.json"), "fake hosts");
        ConfigIsolation.Recover(Config.ToUpperInvariant(), Backup);
        Assert.Equal("real hosts", File.ReadAllText(Path.Combine(Config, "config.json")));
        Assert.False(Directory.Exists(Backup));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            foreach (string path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
    }
}
