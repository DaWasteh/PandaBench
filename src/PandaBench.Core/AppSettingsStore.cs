using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

public enum ThemePreference
{
    System,
    Hell,
    Dunkel
}

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = BenchmarkDefaults.SchemaVersion;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public ThemePreference Theme { get; init; } = ThemePreference.System;
    public string ServerUrl { get; init; } = BenchmarkDefaults.DefaultServerUrl;
    public string SuiteProfile { get; init; } = "full";
    public int MaxTokens { get; init; } = BenchmarkDefaults.DefaultMaxTokens;
    public int TimeoutSeconds { get; init; } = BenchmarkDefaults.OfficialRequestTimeoutSeconds;
    public int Seed { get; init; } = BenchmarkDefaults.DefaultSeed;
    public string ReasoningEffort { get; init; } = "default";
    public int? ReasoningBudgetTokens { get; init; }
    public string? ReasoningSweepCsv { get; init; }
    public int? MaxContextCapTokens { get; init; }
    public string? KvSweepCsv { get; init; }
    public bool AbortOnLoop { get; init; } = true;
    public bool AbortOnReasoningLoop { get; init; } = true;
    public int RulerHeadroomTokens { get; init; } = BenchmarkDefaults.DefaultRulerHeadroomTokens;
    public string? ServerApiKey { get; init; }
    public string? AutoTunerUrl { get; init; }
    public string? AutoTunerToken { get; init; }
    public string? LastSelectedModel { get; init; }
    public Dictionary<string, double>? OverviewColumnWidths { get; init; }
}

/// <summary>
/// Atomically loads and saves user preferences under <c>&lt;DataRoot&gt;/settings.json</c>.
/// Corrupt or unreadable settings fall back gracefully to safe defaults.
/// </summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new ThemePreferenceJsonConverter() }
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _path;

    public AppSettingsStore(string? path = null)
    {
        _path = Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? DefaultFilePath : path);
    }

    public string FilePath => _path;

    public static string DefaultFilePath =>
        Path.Combine(BenchmarkPathResolver.ResolveDataRoot(), "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new AppSettings();
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path, Encoding.UTF8), JsonOptions);
            if (settings is null
                || settings.SchemaVersion <= 0
                || settings.SchemaVersion > AppSettings.CurrentSchemaVersion
                || !Enum.IsDefined(settings.Theme))
            {
                return new AppSettings();
            }

            return new AppSettings
            {
                SchemaVersion = settings.SchemaVersion,
                Theme = settings.Theme,
                ServerUrl = string.IsNullOrWhiteSpace(settings.ServerUrl) ? BenchmarkDefaults.DefaultServerUrl : settings.ServerUrl.Trim(),
                SuiteProfile = string.IsNullOrWhiteSpace(settings.SuiteProfile) ? "full" : settings.SuiteProfile.Trim(),
                MaxTokens = settings.MaxTokens == 0 ? BenchmarkDefaults.DefaultMaxTokens : settings.MaxTokens,
                TimeoutSeconds = settings.TimeoutSeconds > 0 ? settings.TimeoutSeconds : BenchmarkDefaults.OfficialRequestTimeoutSeconds,
                Seed = settings.Seed,
                ReasoningEffort = ReasoningLevel.Normalize(settings.ReasoningEffort),
                ReasoningBudgetTokens = settings.ReasoningBudgetTokens is >= 0 ? settings.ReasoningBudgetTokens : null,
                ReasoningSweepCsv = NormalizeReasoningSweepCsv(settings.ReasoningSweepCsv),
                MaxContextCapTokens = settings.MaxContextCapTokens is > 0 ? settings.MaxContextCapTokens : null,
                KvSweepCsv = NormalizeKvSweepCsv(settings.KvSweepCsv),
                AbortOnLoop = settings.AbortOnLoop,
                AbortOnReasoningLoop = settings.AbortOnReasoningLoop,
                RulerHeadroomTokens = settings.RulerHeadroomTokens > 0 ? settings.RulerHeadroomTokens : BenchmarkDefaults.DefaultRulerHeadroomTokens,
                ServerApiKey = string.IsNullOrWhiteSpace(settings.ServerApiKey) ? null : settings.ServerApiKey.Trim(),
                AutoTunerUrl = string.IsNullOrWhiteSpace(settings.AutoTunerUrl) ? null : settings.AutoTunerUrl.Trim(),
                AutoTunerToken = string.IsNullOrWhiteSpace(settings.AutoTunerToken) ? null : settings.AutoTunerToken.Trim(),
                LastSelectedModel = string.IsNullOrWhiteSpace(settings.LastSelectedModel) ? null : settings.LastSelectedModel.Trim(),
                OverviewColumnWidths = NormalizeColumnWidths(settings.OverviewColumnWidths)
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public bool TrySave(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var directory = Path.GetDirectoryName(_path);
        var temporaryPath = _path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions), Utf8NoBom);
            File.Move(temporaryPath, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch
            {
                // Best-effort cleanup only.
            }
        }
    }

    private sealed class ThemePreferenceJsonConverter : JsonConverter<ThemePreference>
    {
        public override ThemePreference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException("Expected string theme value.");
            }

            var value = (reader.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            return value switch
            {
                "system" => ThemePreference.System,
                "hell" or "light" => ThemePreference.Hell,
                "dunkel" or "dark" => ThemePreference.Dunkel,
                _ => throw new JsonException($"Unknown theme preference '{value}'.")
            };
        }

        public override void Write(Utf8JsonWriter writer, ThemePreference value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }

    private static string? NormalizeReasoningSweepCsv(string? csv)
    {
        var parsed = ReasoningLevel.ParseSweepCsv(csv);
        return parsed.Count > 0 ? string.Join(",", parsed) : null;
    }

    private static string? NormalizeKvSweepCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return null;
        }

        var tokens = csv.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unique = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tokens)
        {
            var trimmed = raw.Trim().ToLowerInvariant();
            var norm = trimmed is "auto" or "default"
                ? "default"
                : (RuntimeKeys.NormalizeKvType(trimmed) ?? trimmed);
            if (!string.IsNullOrWhiteSpace(norm) && seen.Add(norm))
            {
                unique.Add(norm);
            }
        }

        return unique.Count > 0 ? string.Join(",", unique) : null;
    }

    private static Dictionary<string, double>? NormalizeColumnWidths(Dictionary<string, double>? widths)
    {
        if (widths is null || widths.Count == 0)
        {
            return null;
        }

        var normalized = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, value) in widths)
        {
            if (string.IsNullOrWhiteSpace(key) || !double.IsFinite(value) || value < 40.0 || value > 2400.0)
            {
                continue;
            }

            normalized[key.Trim()] = Math.Round(value, 1);
        }

        return normalized.Count > 0 ? normalized : null;
    }
}
