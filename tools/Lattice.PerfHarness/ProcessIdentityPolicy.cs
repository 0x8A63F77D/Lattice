namespace Lattice.PerfHarness;

public static class ProcessIdentityPolicy
{
    public static bool Matches(string target, string? candidate, bool ignoreCase, Func<string, string> normalize) =>
        candidate is not null && string.Equals(normalize(target), normalize(candidate),
            ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static bool StartedDuringRun(DateTime start, DateTime runStart, TimeSpan precision) => start >= runStart - precision;

    public static string NormalizePath(string path)
    {
        string full = Path.GetFullPath(path);
        string resolved = Path.GetPathRoot(full)!;
        foreach (string part in full[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, part);
            FileSystemInfo entry = Directory.Exists(resolved) ? new DirectoryInfo(resolved) : new FileInfo(resolved);
            if (entry.LinkTarget is not null) resolved = entry.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }
        return resolved;
    }
}
