namespace Lattice.PerfHarness;

public static class LoginRegistrationPaths
{
    // Mirrors the product's pure LoginItemPolicy.ConfigHome; a source-linked
    // product policy in Lattice.Tests checks this copy against the real behavior.
    public static string ConfigHome(string? xdgConfigHome, string homeDirectory) =>
        !string.IsNullOrWhiteSpace(xdgConfigHome) && Path.IsPathRooted(xdgConfigHome)
            ? xdgConfigHome
            : Path.Combine(homeDirectory, ".config");
}
