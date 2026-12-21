namespace PandaBench.Core;

/// <summary>
/// Canonical constants and operational defaults for PandaBench.
/// </summary>
public static class BenchmarkDefaults
{
    public const string ToolVersion = "0.2.0";
    public const string SuiteId = "pandabench-v1";
    public const int SchemaVersion = 1;

    // Official runs must be patient enough for local large reasoning models (120B+ MoE / dense).
    public const int SlowModelMinimumTokensPerSecond = 3;
    public const int SlowModelReasoningBudgetCharacters = 80_000;
    public const int SlowModelOutputBudgetCharacters = 30_000;
    public const int EstimatedCharactersPerGeneratedToken = 4;
    public const int PromptReadSafetySeconds = 1_200;
    public const int StreamInterChunkIdleTimeoutSeconds = 150;
    public const int OfficialRequestTimeoutSeconds = 14_400;
    public const int ModelListTimeoutSeconds = 30;

    public const int DefaultMaxTokens = -1;
    public const int DefaultStructuredTaskMaxTokens = 16_384;
    public const int DefaultSeed = 12345;
    public const string DefaultServerUrl = "http://127.0.0.1:1234";
    public const int DefaultServerCrashRetries = 5;
    public const int DefaultRulerHeadroomTokens = 4096;
    public const string DefaultArchiveFolderName = "BenchmarkArchive";
    public const string RepositoryArchiveFolderName = "archive";

    public static TimeSpan OfficialRequestTimeout => TimeSpan.FromSeconds(OfficialRequestTimeoutSeconds);
    public static TimeSpan ModelListTimeout => TimeSpan.FromSeconds(ModelListTimeoutSeconds);

    public static string ResolveDataRoot(string? explicitDataRoot = null, string? currentDirectory = null)
        => BenchmarkPathResolver.ResolveDataRoot(explicitDataRoot, currentDirectory);
}
