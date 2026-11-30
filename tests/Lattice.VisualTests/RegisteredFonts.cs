using System.Runtime.InteropServices;

namespace Lattice.VisualTests;

internal enum FontRole { LatinPinned, LatinRuntime, Cjk, Probe }

internal sealed record RegisteredFont(string Family, FontRole Role, OSPlatform[] RequiredOn, string Source);

/// <summary>RULING #206 and plan section 4.1. Adding a face changes data, never band logic.</summary>
internal static class RegisteredFonts
{
    internal static readonly RegisteredFont[] All =
    [
        new("Inter", FontRole.LatinPinned, [OSPlatform.Windows, OSPlatform.Linux, OSPlatform.OSX],
            "embedded (Avalonia.Fonts.Inter, harness default)"),
        new("Helvetica", FontRole.LatinRuntime, [OSPlatform.OSX], "system"),
        // Unpinned main CI readouts, run 46262557964 (2026-11-29); plan D3.
        new("Segoe UI", FontRole.LatinRuntime, [OSPlatform.Windows], "system (Windows runtime default)"),
        new("DejaVu Sans", FontRole.LatinRuntime, [OSPlatform.Linux], "system (Ubuntu runtime default)"),
        new("PingFang SC", FontRole.Cjk, [OSPlatform.OSX], "system (PingFang.ttc member)"),
        new("Microsoft YaHei", FontRole.Cjk, [OSPlatform.Windows], "system (msyh.ttc member)"),
        new("Microsoft YaHei UI", FontRole.Cjk, [OSPlatform.Windows], "system (msyh.ttc member), distinct face"),
        // Debian's system TTC exposes this family name rather than the standalone Noto Sans SC.
        new("Noto Sans CJK SC", FontRole.Cjk, [OSPlatform.Linux], "system (fonts-noto-cjk, installed by CI)"),
    ];
}
