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

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
