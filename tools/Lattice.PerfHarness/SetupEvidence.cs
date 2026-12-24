using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Lattice.PerfHarness;

internal sealed record SetupFile(string Path, long Bytes, string Sha256);
internal sealed record CompilerPack(string Package, string RestoreSha512, string PackageSha256, SetupFile Compiler, SetupFile[] StockProfiles);
internal sealed record SetupArtifact(string ExecutableSha256, long ExecutableBytes, long PublishDirectoryBytes,
    string ManifestSha256);

internal static class SetupEvidence
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void Write(string path, object value)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, overwrite: true);
    }

    public static SetupFile DescribeFile(string file, string name)
    {
        using var stream = File.OpenRead(file);
        return new(name, stream.Length, Convert.ToHexStringLower(SHA256.HashData(stream)));
    }

    public static async Task<int> Execute(string command, string[] args, string repo, string prefix, CancellationToken ct)
    {
        Write(prefix + ".command.json", new { command, arguments = args, workingDirectory = repo });
        await using var tool = new ToolProcess(command, args, repo, prefix);
        await tool.WaitAsync(ct);
        return tool.Process.ExitCode;
    }

    public static async Task<string> Capture(string command, string[] args, string repo, string prefix, CancellationToken ct)
    {
        int exitCode = await Execute(command, args, repo, prefix, ct);
        if (exitCode != 0) throw new IOException($"{command} exited {exitCode}. See {prefix}.stderr.log.");
        return (await File.ReadAllTextAsync(prefix + ".stdout.log", ct)).Trim();
    }

    // Resolve from THIS restore, not the first matching directory in a shared package cache.
    public static CompilerPack ReadCompilerPack(string assets, string rid)
    {
        using var restore = JsonDocument.Parse(File.ReadAllText(assets));
        string id = $"runtime.{rid}.Microsoft.DotNet.ILCompiler/{SetupDefinition.Runtime}";
        JsonElement library = restore.RootElement.GetProperty("libraries").GetProperty(id);
        string relative = library.GetProperty("path").GetString()!;
        string compilerName = OperatingSystem.IsWindows() ? "ilc.exe" : "ilc";
        string compiler = restore.RootElement.GetProperty("packageFolders").EnumerateObject()
            .Select(f => Path.Combine(f.Name, relative, "tools", compilerName)).First(File.Exists);
        string package = Path.GetDirectoryName(Path.GetDirectoryName(compiler))!;
        string packageId = id.Split('/')[0].ToLowerInvariant();
        string archive = Path.Combine(package, $"{packageId}.{SetupDefinition.Runtime}.nupkg");
        using var inventoryStream = typeof(SetupEvidence).Assembly.GetManifestResourceStream("Lattice.PerfHarness.ilcompiler-inventory.json")
            ?? throw new InvalidDataException("Missing embedded official compiler pack inventory.");
        using var inventory = JsonDocument.Parse(inventoryStream);
        string expected = inventory.RootElement.EnumerateArray().Single(p => p.GetProperty("package").GetString() == packageId
            && p.GetProperty("version").GetString() == SetupDefinition.Runtime).GetProperty("sha256").GetString()!;
        return VerifyArchive(id, archive, expected, library.GetProperty("sha512").GetString()!, compilerName);
    }

    internal static CompilerPack VerifyArchive(string id, string archivePath, string expectedSha256, string restoreSha512, string compilerName)
    {
        using var archiveStream = File.OpenRead(archivePath);
        string actual = Convert.ToHexStringLower(SHA256.HashData(archiveStream));
        if (actual != expectedSha256) throw new InvalidDataException($"Unexpected compiler package SHA-256 for {id}: {actual}");
        string package = Path.GetDirectoryName(archivePath)!;
        archiveStream.Position = 0;
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);
        SetupFile VerifyFile(string name)
        {
            var entry = archive.GetEntry(name) ?? throw new InvalidDataException($"Compiler package lacks {name}.");
            string path = Path.Combine(package, name.Replace('/', Path.DirectorySeparatorChar));
            var file = DescribeFile(path, path);
            using var stream = entry.Open();
            if (file.Sha256 != Convert.ToHexStringLower(SHA256.HashData(stream)))
                throw new InvalidDataException($"Extracted package file differs from archive: {name}");
            return file;
        }
        // The SDK glob is top-level mibc/*.mibc. A loose cache file is never a stock input.
        var stock = archive.Entries.Where(e => e.FullName.StartsWith("mibc/", StringComparison.Ordinal)
                && !e.FullName["mibc/".Length..].Contains('/') && e.FullName.EndsWith(".mibc", StringComparison.OrdinalIgnoreCase))
            .Select(e => VerifyFile(e.FullName)).OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        string mibc = Path.Combine(package, "mibc");
        string[] extracted = Directory.Exists(mibc) ? Directory.GetFiles(mibc, "*.mibc") : [];
        if (!extracted.Order(StringComparer.Ordinal).SequenceEqual(stock.Select(f => f.Path), StringComparer.Ordinal))
            throw new InvalidDataException("Extra or missing stock profile in the extracted compiler cache.");
        return new(id, restoreSha512, actual, VerifyFile($"tools/{compilerName}"), stock);
    }

    public static string? SaveCompilerResponse(string artifacts, string row)
    {
        var source = Directory.EnumerateFiles(artifacts, "Lattice.ilc.rsp", SearchOption.AllDirectories).SingleOrDefault();
        if (source is null) return null;
        string dest = Path.Combine(row, "Lattice.ilc.rsp");
        File.Copy(source, dest);
        return dest;
    }

    public static void VerifyJit(SetupDefinition setup, string publish, string row)
    {
        string configFile = Path.Combine(publish, "Lattice.runtimeconfig.json");
        File.Copy(configFile, Path.Combine(row, "Lattice.runtimeconfig.json"));
        using var config = JsonDocument.Parse(File.ReadAllText(configFile));
        var runtime = config.RootElement.GetProperty("runtimeOptions");
        var properties = runtime.GetProperty("configProperties");
        if (!runtime.GetProperty("includedFrameworks").EnumerateArray().Any(f =>
                f.GetProperty("name").GetString() == "Microsoft.NETCore.App" && f.GetProperty("version").GetString() == SetupDefinition.Runtime)
            || !properties.GetProperty("System.Runtime.TieredPGO").GetBoolean()
            || !properties.GetProperty("System.Runtime.TieredCompilation").GetBoolean()
            || !properties.GetProperty("System.Runtime.TieredCompilation.QuickJit").GetBoolean()
            || !properties.GetProperty("System.Diagnostics.Tracing.EventSource.IsSupported").GetBoolean()
            || properties.GetProperty("System.GC.Server").GetBoolean()
            || !properties.GetProperty("System.GC.Concurrent").GetBoolean())
            throw new InvalidDataException("Published runtime configuration differs from the selected setup.");

        using var assembly = File.OpenRead(Path.Combine(publish, "Lattice.dll"));
        using var pe = new PEReader(assembly);
        var header = pe.PEHeaders.CorHeader ?? throw new InvalidDataException("Missing managed product assembly header.");
        if ((header.ManagedNativeHeaderDirectory.Size > 0) != setup.ReadyToRun)
            throw new InvalidDataException("ReadyToRun header presence in Lattice.dll differs from the selected setup.");
    }

    public static SetupArtifact RecordArtifact(string publish, string row, string executable)
    {
        var files = Directory.EnumerateFiles(publish, "*", SearchOption.AllDirectories)
            .Select(file => DescribeFile(file, Path.GetRelativePath(publish, file).Replace('\\', '/')))
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        var manifest = Path.Combine(row, "publish-manifest.json");
        Write(manifest, files);
        var app = files.Single(f => f.Path == Path.GetFileName(executable));
        return new(app.Sha256, app.Bytes, files.Sum(f => f.Bytes), DescribeFile(manifest, manifest).Sha256);
    }
}
