using System.Runtime.InteropServices;

namespace Lattice.VisualTests;

internal enum FontRole { LatinPinned, LatinRuntime, Cjk }

internal sealed record RegisteredFont(string Family, FontRole Role, OSPlatform[] RequiredOn, string Source);

/// <summary>RULING #206 and plan section 4.1. Adding a face changes data, never band logic.</summary>
internal static class RegisteredFonts
{
    // TODO(D1): the owner must choose all platforms (embedded asset) or Linux (system install).
    // This sentinel is deliberately visible in the manifest, not an empty requirement list.
    internal static readonly OSPlatform PendingD1 = OSPlatform.Create("TODO(D1)");

    internal static readonly RegisteredFont[] All =
    [
        new("Inter", FontRole.LatinPinned, [OSPlatform.Windows, OSPlatform.Linux, OSPlatform.OSX],
            "embedded (Avalonia.Fonts.Inter, harness default)"),
        new("Helvetica", FontRole.LatinRuntime, [OSPlatform.OSX], "system"),
        new("PingFang SC", FontRole.Cjk, [OSPlatform.OSX], "system (PingFang.ttc member)"),
        new("Microsoft YaHei", FontRole.Cjk, [OSPlatform.Windows], "system (msyh.ttc member)"),
        new("Microsoft YaHei UI", FontRole.Cjk, [OSPlatform.Windows], "system (msyh.ttc member), distinct face"),
        new("Noto Sans SC", FontRole.Cjk, [PendingD1], "TODO(D1): committed OFL test asset or Linux system font"),
    ];
}
