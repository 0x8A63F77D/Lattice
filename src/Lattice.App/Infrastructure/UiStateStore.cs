using System.Text.Json;
using System.Text.Json.Serialization;
using Lattice.Core;

namespace Lattice.App.Infrastructure;

/// <summary>Persisted rail list/group override (maps to F# RailOverride in the shell).</summary>
public enum RailGroupingMode { Auto, Flat, Grouped }

/// <summary>Persisted app theme (design 2d/1f). System follows the OS.</summary>
public enum AppTheme { Light, Dark, System }

/// <summary>Persisted UI language (#147). System follows the OS UI language;
/// English/Chinese force that language on next launch. Applied at startup only
/// (x:Static resource lookups are read once at load), so a change takes effect
/// on restart. English and Chinese are shown by their endonyms in every locale.</summary>
public enum AppLanguage { System, English, Chinese }

/// <summary>
/// Persists per-user UI preferences (density, column visibility/widths) in JSON.
/// Defaults and disposal on error: safe fallback for UI state (unlike the host registry).
/// Load always succeeds; Save returns false on I/O failures, never throws.
/// </summary>
public sealed class UiStateStore
{
    private static readonly UiStateJsonContext JsonContext = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        // allowIntegerValues: false — a numeric enum token (e.g. corrupt/hand-edited
        // "railGrouping":999) must fail deserialization rather than materialize an
        // out-of-range enum value. Load's catch below then falls back to defaults.
        // Out-of-range values would otherwise reach the exhaustive switches in
        // ShellViewModel.MapOverride / ThemePreference.Apply / ThemeLabelConverter /
        // LanguageCulture.Resolve / LanguageLabelConverter and throw
        // SwitchExpressionException at startup (Codex P2).
        Converters =
        {
            new JsonStringEnumConverter<RailGroupingMode>(namingPolicy: null, allowIntegerValues: false),
            new JsonStringEnumConverter<AppTheme>(namingPolicy: null, allowIntegerValues: false),
            new JsonStringEnumConverter<AppLanguage>(namingPolicy: null, allowIntegerValues: false),
        },
    });

    public string Path { get; }

    /// <summary>Uses default path: &lt;ApplicationData&gt;/Lattice/ui-state.json.</summary>
    public UiStateStore()
        : this(System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(LatticeConfig.DefaultPath)!, "ui-state.json"))
    {
    }

    /// <summary>Accepts custom path for testing.</summary>
    public UiStateStore(string path)
    {
        Path = path;
    }

    /// <summary>Loads UI state. Missing or corrupt file yields defaults.</summary>
    public UiState Load()
    {
        try
        {
            if (!File.Exists(Path))
                return UiState.Default;

            using FileStream stream = File.OpenRead(Path);
            UiState state = JsonSerializer.Deserialize(stream, JsonContext.UiState)
                ?? throw new JsonException($"State file deserialized to null: {Path}");
            // Normalize: syntactically valid JSON may carry null dicts (hand-edited or
            // older-version file) — same pattern as LatticeConfig.Load for Hosts.
            return state with
            {
                ColumnVisibility = state.ColumnVisibility ?? new(),
                ColumnWidths = state.ColumnWidths ?? new(),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Corrupt or unreadable: safe fallback to defaults.
            return UiState.Default;
        }
    }

    /// <summary>Read-modify-write: loads the current state fresh, applies
    /// <paramref name="mutate"/>, saves the result, and returns the state it
    /// attempted to save. The fresh load is the point: a caller that instead
    /// mutates its own cached snapshot and calls <see cref="Save"/> can clobber
    /// a preference another consumer saved since that snapshot was loaded — the
    /// second writer's stale copy of the first writer's fields wins (Codex P2,
    /// PR #45). Every consumer with more than one write site must funnel
    /// through here rather than cache-mutate-Save.</summary>
    public UiState Update(Func<UiState, UiState> mutate)
    {
        UiState updated = mutate(Load());
        Save(updated); // best-effort: a failed save costs only persistence
        return updated;
    }

    /// <summary>Same read-modify-write as <see cref="Update"/>, but REPORTS whether the save
    /// landed. Most preferences can treat persistence as best-effort; one that also changed
    /// state outside this file (#187 writes an OS login record) cannot — it has to know, so it
    /// can put the two back in agreement rather than leave them split (Codex P2, PR #188).</summary>
    public bool TryUpdate(Func<UiState, UiState> mutate) => Save(mutate(Load()));

    /// <summary>Saves UI state. Returns false on write failure, never throws.</summary>
    public bool Save(UiState state)
    {
        try
        {
            string dir = System.IO.Path.GetDirectoryName(Path)!;
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(dir);
            else
                Directory.CreateDirectory(dir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            string tmp = Path + ".tmp";
            File.Delete(tmp); // no-op if missing; race-free under the single-threaded contract
            using (FileStream stream = OperatingSystem.IsWindows()
                ? File.Create(tmp)
                : new FileStream(tmp, new FileStreamOptions
                {
                    Mode = FileMode.Create,
                    Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                }))
                JsonSerializer.Serialize(stream, state, JsonContext.UiState);
            File.Move(tmp, Path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Per-user UI state: density mode, column visibility, column widths, rail
/// list/group override, Healthy-group expand state, app theme, and host scope.
/// Load-mutate-save DTO — not thread-safe; UI-thread use only.
/// </summary>
public sealed record UiState(
    bool CompactDensity,
    Dictionary<string, bool> ColumnVisibility,
    Dictionary<string, double> ColumnWidths,
    RailGroupingMode RailGrouping = RailGroupingMode.Auto,
    bool RailHealthyExpanded = false,
    AppTheme Theme = AppTheme.System,
    Guid? ScopeHostId = null,
    // Close-to-tray preference (issue #92). null (and JSON-missing, i.e. every
    // pre-#92 ui-state.json) means "platform default", resolved by
    // TrayResidencyDefaults — never a hard-coded bool here, so older files load
    // unchanged and get the right per-platform behavior with no migration.
    // Appended LAST with a default so positional deserialization stays back-compat.
    bool? ExitOnClose = null,
    // UI language (#147). Appended LAST with a default: a pre-#147 ui-state.json
    // (JSON-missing "language") loads as System — follow the OS — with no migration.
    AppLanguage Language = AppLanguage.System,
    // Start-minimized flag for the login registration (#187), default FALSE — opt-in, like
    // the login item itself. There is deliberately NO StartAtLogin member here: the OS record
    // is the single source of truth for "is Lattice registered", so the toggle reads the
    // record (IStartupRegistration.IsRegistered) rather than a copy that can drift out of
    // agreement with it — see StartupPreference. This one remains persisted because it must
    // survive an off/on cycle, during which no record exists to carry it. Appended LAST with
    // a default, so every pre-#187 ui-state.json loads unchanged.
    bool StartMinimized = false)
{
    /// <summary>Factory default: standard density, all columns visible, auto widths.
    /// Fresh instance per call — the dictionaries are mutable, so a shared
    /// singleton would leak load-mutate edits into later default loads.</summary>
    public static UiState Default => new(false, [], []);
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(UiState))]
internal partial class UiStateJsonContext : JsonSerializerContext;
