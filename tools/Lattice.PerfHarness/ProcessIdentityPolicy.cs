namespace Lattice.PerfHarness;

public static class ProcessIdentityPolicy
{
    public static bool Matches(string target, string? candidate, bool ignoreCase, Func<string, string?> normalize) =>
        candidate is not null && normalize(target) is { } normalizedTarget
            && normalize(candidate) is { } normalizedCandidate && string.Equals(normalizedTarget, normalizedCandidate,
            ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static bool StartedDuringRun(DateTime start, DateTime runStart, TimeSpan precision) => start >= runStart - precision;

    public static string? NormalizePath(string path) => NormalizePath(path, ReadLink);

    public static string? NormalizePath(string path, Func<string, (bool IsLink, FileSystemInfo? Target)> readLink)
    {
        try
        {
            var resolving = new HashSet<string>(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            return Resolve(Path.GetFullPath(path));

            string? Resolve(string full)
            {
                string resolved = Path.GetPathRoot(full)!;
                foreach (string part in full[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                {
                    resolved = Path.Combine(resolved, part);
                    var entry = readLink(resolved);
                    if (entry.IsLink)
                    {
                        // A dangling/unresolvable link is unknown identity, never a lexical match.
                        if (entry.Target is null || !entry.Target.Exists) return null;
                        if (!resolving.Add(resolved)) return null;
                        // ResolveLinkTarget follows the final component, but its absolute
                        // target can still have linked parents (for example macOS /var).
                        string? target = Resolve(entry.Target.FullName);
                        resolving.Remove(resolved);
                        if (target is null) return null;
                        resolved = target;
                    }
                }
                return resolved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (bool IsLink, FileSystemInfo? Target) ReadLink(string path)
    {
        FileSystemInfo entry = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return entry.LinkTarget is null ? (false, null) : (true, entry.ResolveLinkTarget(returnFinalTarget: true));
    }
}
