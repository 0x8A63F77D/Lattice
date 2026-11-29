using System.Text.Json;

namespace Lattice.PerfHarness;

public sealed class ConfigIsolation : IDisposable
{
    private static readonly string[] Names = ["config.json", "ui-state.json"];
    private readonly string _configDirectory;
    private readonly string _backupDirectory;
    private bool _disposed;

    private ConfigIsolation(string configDirectory, string backupDirectory) =>
        (_configDirectory, _backupDirectory) = (configDirectory, backupDirectory);

    // Caller holds the per-user harness lock and has refused a running Lattice process.
    // No product file may be touched until the durable ready journal has been renamed.
    public static ConfigIsolation Begin(string configDirectory, string backupDirectory)
    {
        ValidateDirectories(configDirectory, backupDirectory);
        Recover(configDirectory, backupDirectory);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(backupDirectory);
        else Directory.CreateDirectory(backupDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(configDirectory);
        var present = new Dictionary<string, bool>();
        var attributes = new Dictionary<string, FileAttributes>();
        foreach (string name in Names)
        {
            string path = Path.Combine(configDirectory, name);
            present[name] = File.Exists(path);
            if (present[name])
            {
                attributes[name] = File.GetAttributes(path);
                string copy = Path.Combine(backupDirectory, name);
                File.Copy(path, copy);
                MakeWritable(copy);
                using var stream = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite);
                stream.Flush(flushToDisk: true);
            }
        }
        var journal = new Journal(Path.GetFullPath(configDirectory), present, attributes);
        string pending = Path.Combine(backupDirectory, "pending.json");
        using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(stream, journal);
            stream.Flush(flushToDisk: true);
        }
        File.Move(pending, Path.Combine(backupDirectory, "ready.json"));
        var isolation = new ConfigIsolation(configDirectory, backupDirectory);
        try
        {
            // Attributes are durable before a readonly original is made replaceable.
            foreach (string name in Names.Where(n => present[n])) MakeWritable(Path.Combine(configDirectory, name));
            return isolation;
        }
        catch { isolation.Dispose(); throw; }
    }

    public static void Recover(string configDirectory, string backupDirectory)
    {
        ValidateDirectories(configDirectory, backupDirectory);
        if (!Directory.Exists(backupDirectory)) return;
        string ready = Path.Combine(backupDirectory, "ready.json");
        if (File.Exists(ready))
        {
            Journal journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(ready))
                ?? throw new InvalidDataException("Invalid measurement backup journal; refusing to overwrite configuration.");
            if (!string.Equals(journal.ConfigDirectory, Path.GetFullPath(configDirectory),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                || journal.Present.Count != Names.Length || Names.Any(n => !journal.Present.ContainsKey(n)))
                throw new InvalidDataException("Backup belongs to another config directory or has an invalid inventory.");
            // Check every backup before restoring either file; a damaged journal is never
            // silently replaced with a backup of the synthetic measurement configuration.
            foreach (string name in Names)
                if (journal.Present[name] && !File.Exists(Path.Combine(backupDirectory, name)))
                    throw new InvalidDataException($"Missing original backup: {name}");
            Directory.CreateDirectory(configDirectory);
            foreach (string name in Names)
            {
                string path = Path.Combine(configDirectory, name);
                if (journal.Present[name])
                {
                    MakeWritable(path + ".perf-restore");
                    File.Copy(Path.Combine(backupDirectory, name), path + ".perf-restore", overwrite: true);
                    MakeWritable(path);
                    File.Move(path + ".perf-restore", path, overwrite: true);
                    if (journal.Attributes?.TryGetValue(name, out FileAttributes original) == true)
                        File.SetAttributes(path, original);
                }
                else { MakeWritable(path); File.Delete(path); }
            }
            // Repeating recovery after a kill during the loop above is idempotent.
            File.Delete(ready);
        }
        // No ready journal means backup preparation was interrupted before product writes.
        // Delete only our named files; unexpected contents cause failure, never recursive loss.
        foreach (string name in Names.Append("pending.json"))
        {
            string path = Path.Combine(backupDirectory, name);
            MakeWritable(path);
            File.Delete(path);
        }
        Directory.Delete(backupDirectory);
    }

    private static void MakeWritable(string path)
    {
        if (!File.Exists(path)) return;
        FileAttributes attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    private static void ValidateDirectories(string configDirectory, string backupDirectory)
    {
        string config = Path.GetFullPath(configDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string backup = Path.GetFullPath(backupDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (config.StartsWith(backup, StringComparison.OrdinalIgnoreCase)
            || backup.StartsWith(config, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Configuration and backup directories must be separate.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        Recover(_configDirectory, _backupDirectory);
        _disposed = true;
    }

    // Optional for recovery of v1 journals, whose backup copies retain original attributes.
    private sealed record Journal(string ConfigDirectory, Dictionary<string, bool> Present,
        Dictionary<string, FileAttributes>? Attributes = null);
}
