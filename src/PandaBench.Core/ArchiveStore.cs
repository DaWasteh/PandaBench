using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

public sealed record ArchivedItemScore
{
    public string ItemId { get; init; } = string.Empty;
    public string PillarId { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string SubCategory { get; init; } = string.Empty;
    public string Tier { get; init; } = string.Empty;
    public long ScoreBps { get; init; }
    public bool Passed { get; init; }
    public string Status { get; init; } = string.Empty;
    public bool SkippedDueToContextLimit { get; init; }
    public long DurationMs { get; init; }
    public int? PromptTokens { get; init; }
    public int? CompletionTokens { get; init; }
    public int ThinkingChars { get; init; }
    public int EstimatedThinkingTokens { get; init; }
    public int EstimatedAnswerTokens { get; init; }
    public bool ThinkingLoopDetected { get; init; }
    public bool TruncatedInThinking { get; init; }
    public double? GenTokPerSec { get; init; }
    public double? PrefillTokPerSec { get; init; }
    public int RequeryCount { get; init; }
    public string? RequeryNote { get; init; }
}

public sealed record PillarScoreSnapshot
{
    public string PillarId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public long ScoreBps { get; init; }
    public long WilsonLowerBps { get; init; }
    public long WilsonUpperBps { get; init; }
    public int ExecutedItems { get; init; }
    public int PassedItems { get; init; }
    public int SkippedItems { get; init; }
    public int TotalItems { get; init; }
    public long DurationMs { get; init; }
}

public sealed record ArchivedRunRecord
{
    public int SchemaVersion { get; init; } = BenchmarkDefaults.SchemaVersion;
    public string RecordId { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public string ToolVersion { get; init; } = BenchmarkDefaults.ToolVersion;
    public string SuiteId { get; init; } = BenchmarkDefaults.SuiteId;
    public string SuiteManifestSha256 { get; init; } = string.Empty;
    public SuiteProfileKind SuiteProfile { get; init; } = SuiteProfileKind.OfficialFull;
    public bool IsHistoricalImport { get; init; }
    public bool IsComplete { get; init; }
    public bool IsOfficialComparable { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
    public string ModelId { get; init; } = string.Empty;
    public string ModelFamily { get; init; } = string.Empty;
    public string Quant { get; init; } = ModelIdentity.UnknownQuant;
    public string? QuantMethod { get; init; }
    public string ModelGroupKey { get; init; } = string.Empty;
    public string Engine { get; init; } = ServerRuntimeInfo.UnknownValue;
    public string? EngineVersion { get; init; }
    public string Backend { get; init; } = ServerRuntimeInfo.UnknownValue;
    public string KvCacheKey { get; init; } = ServerRuntimeInfo.UnknownValue;
    public string? FlashAttention { get; init; }
    public int? ServerContextSize { get; init; }
    public int? ModelNativeContextSize { get; init; }
    public int? EffectiveMaxContextSize { get; init; }
    public string ContextLimitReason { get; init; } = "unknown";
    public string RequestedReasoningLevel { get; init; } = "default";
    public string EffectiveReasoningLevel { get; init; } = "default";
    public string ReasoningSource { get; init; } = "model_default";
    public int? ReasoningBudgetTokens { get; init; }
    public int Seed { get; init; } = BenchmarkDefaults.DefaultSeed;
    public long CompositeArithmeticBps { get; init; }
    public long CompositeHarmonicBps { get; init; }
    public long CompositeWilsonLowerBps { get; init; }
    public long CompositeWilsonUpperBps { get; init; }
    public Dictionary<string, PillarScoreSnapshot> PillarScores { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public RulerDiagnosticsSummary? RulerDiagnostics { get; init; }
    public CodeHybridDiagnosticsSummary? CodeDiagnostics { get; init; }
    public BfclDiagnosticsSummary? BfclDiagnostics { get; init; }
    public OneShotDiagnosticsSummary? OneShotDiagnostics { get; init; }
    public BidiPerturbDiagnosticsSummary? BidiPerturbDiagnostics { get; init; }
    public AgenticDiagnosticsSummary? AgenticDiagnostics { get; init; }
    public ReasoningAnalyticsSummary ReasoningAnalytics { get; init; } = new();
    public double? MeanPrefillTokPerSec { get; init; }
    public double? MeanGenTokPerSec { get; init; }
    public long TotalDurationMs { get; init; }
    public string RunDirectory { get; init; } = string.Empty;
    public string CampaignId { get; init; } = string.Empty;
    public string CampaignItemLabel { get; init; } = string.Empty;
    public int RequeriedTaskCount { get; init; }
    public int TotalRequeryCount { get; init; }
    public IReadOnlyList<string> RequeryAuditLog { get; init; } = Array.Empty<string>();
    public List<ArchivedItemScore> Items { get; init; } = [];

    public SuiteRecord ToSuiteRecord()
        => new(IsHistoricalImport, IsComplete, ModelGroupKey, CompositeHarmonicBps);
}

/// <summary>
/// Persists and loads compact <see cref="ArchivedRunRecord"/> JSON entries under
/// <c>&lt;ArchiveRoot&gt;/pandabench-v1/</c> using atomic file writes and without duplicating raw prompts.
/// </summary>
public static class ArchiveStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static ArchivedRunRecord ToArchivedRecord(BenchmarkRunResult run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var analytics = run.ReasoningAnalytics;
        if (analytics.ExecutedItemCount == 0 && (run.Pillars.Values.Any(p => p.Items.Count > 0) || run.AllItemsSorted.Count > 0))
        {
            analytics = ReasoningAnalyticsCalculator.EnrichAndSummarize(run);
        }

        var sourceItems = run.AllItemsSorted.Count > 0
            ? run.AllItemsSorted
            : run.Pillars.Values.SelectMany(p => p.Items).ToList();

        var compactItems = sourceItems
            .Select(item => new ArchivedItemScore
            {
                ItemId = item.ItemId,
                PillarId = item.PillarId,
                Category = item.Category,
                SubCategory = item.SubCategory,
                Tier = item.Tier,
                ScoreBps = item.ScoreBps,
                Passed = item.Passed,
                Status = item.Status,
                SkippedDueToContextLimit = item.SkippedDueToContextLimit,
                DurationMs = item.DurationMs,
                PromptTokens = item.PromptTokens,
                CompletionTokens = item.CompletionTokens,
                ThinkingChars = item.ThinkingChars,
                EstimatedThinkingTokens = item.EstimatedThinkingTokens,
                EstimatedAnswerTokens = item.EstimatedAnswerTokens,
                ThinkingLoopDetected = item.ThinkingLoopDetected,
                TruncatedInThinking = item.TruncatedInThinking,
                GenTokPerSec = item.GenTokPerSec,
                PrefillTokPerSec = item.PrefillTokPerSec,
                RequeryCount = item.RequeryCount,
                RequeryNote = item.RequeryNote
            })
            .ToList();

        var pillarSnapshots = new Dictionary<string, PillarScoreSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, p) in run.Pillars)
        {
            pillarSnapshots[key] = new PillarScoreSnapshot
            {
                PillarId = p.PillarId,
                DisplayName = p.DisplayName,
                ScoreBps = p.ScoreBps,
                WilsonLowerBps = p.WilsonLowerBps,
                WilsonUpperBps = p.WilsonUpperBps,
                ExecutedItems = p.ExecutedItems,
                PassedItems = p.PassedItems,
                SkippedItems = p.SkippedItems,
                TotalItems = p.TotalItems,
                DurationMs = p.DurationMs
            };
        }

        var executedItems = sourceItems.Where(i => !i.SkippedDueToContextLimit).ToList();
        var prefillVals = executedItems.Where(i => i.PrefillTokPerSec is > 0).Select(i => i.PrefillTokPerSec!.Value).ToList();
        var genVals = executedItems.Where(i => i.GenTokPerSec is > 0).Select(i => i.GenTokPerSec!.Value).ToList();

        var serverCtx = run.RulerDiagnostics?.ServerContextSize ?? (run.ServerMetadata.ContextSize is > 0 ? run.ServerMetadata.ContextSize : null);
        var modelCtx = run.RulerDiagnostics?.ModelNativeContextSize ?? run.ServerMetadata.EffectiveModelMaxContextSize;
        var effectiveCtx = run.RulerDiagnostics?.EffectiveMaxContextSize ?? run.ServerMetadata.EffectiveTestableContextSize;
        var ctxReason = !string.IsNullOrWhiteSpace(run.RulerDiagnostics?.ContextCeilingReason)
            ? run.RulerDiagnostics.ContextCeilingReason
            : run.ServerMetadata.ContextLimitReason;

        var kvKey = run.ServerMetadata.KvCacheKey;
        if (string.Equals(kvKey, ServerRuntimeInfo.UnknownValue, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(run.OptionsSnapshot.KvSweepOverride)
            && !string.Equals(run.OptionsSnapshot.KvSweepOverride, "default", StringComparison.OrdinalIgnoreCase))
        {
            kvKey = RuntimeKeys.NormalizeKvType(run.OptionsSnapshot.KvSweepOverride) ?? run.OptionsSnapshot.KvSweepOverride.Trim().ToLowerInvariant();
        }

        var totalDurationMs = run.Pillars.Values.Sum(p => p.DurationMs);
        if (totalDurationMs <= 0 && run.CompletedAt > run.StartedAt)
        {
            totalDurationMs = (long)(run.CompletedAt - run.StartedAt).TotalMilliseconds;
        }

        var effectiveLevel = !string.IsNullOrWhiteSpace(analytics.EffectiveReasoningLevel)
            ? ReasoningLevel.Normalize(analytics.EffectiveReasoningLevel)
            : ReasoningLevel.Normalize(run.EffectiveReasoningLevel);

        return new ArchivedRunRecord
        {
            SchemaVersion = BenchmarkDefaults.SchemaVersion,
            RecordId = string.IsNullOrWhiteSpace(run.RecordId) ? Guid.NewGuid().ToString("N") : run.RecordId,
            RunId = run.RunId,
            ToolVersion = run.ToolVersion,
            SuiteId = string.IsNullOrWhiteSpace(run.SuiteId) ? BenchmarkDefaults.SuiteId : run.SuiteId,
            SuiteManifestSha256 = run.SuiteManifestSha256,
            SuiteProfile = run.SuiteProfile,
            IsHistoricalImport = false,
            IsComplete = run.IsComplete,
            IsOfficialComparable = run.IsOfficialComparable,
            StartedAt = run.StartedAt,
            CompletedAt = run.CompletedAt,
            ModelId = run.ModelId,
            ModelFamily = run.ModelIdentity.Family,
            Quant = run.ModelIdentity.Quant,
            QuantMethod = run.ModelIdentity.QuantMethod,
            ModelGroupKey = run.ModelIdentity.GroupKey,
            Engine = run.ServerMetadata.Engine,
            EngineVersion = run.ServerMetadata.EngineVersion,
            Backend = run.ServerMetadata.Backend,
            KvCacheKey = kvKey,
            FlashAttention = run.ServerMetadata.FlashAttention,
            ServerContextSize = serverCtx,
            ModelNativeContextSize = modelCtx,
            EffectiveMaxContextSize = effectiveCtx,
            ContextLimitReason = ctxReason,
            RequestedReasoningLevel = analytics.RequestedReasoningLevel,
            EffectiveReasoningLevel = effectiveLevel,
            ReasoningSource = analytics.ReasoningSource,
            ReasoningBudgetTokens = analytics.ReasoningBudgetTokens,
            Seed = run.Seed,
            CompositeArithmeticBps = run.CompositeArithmeticBps,
            CompositeHarmonicBps = run.CompositeHarmonicBps,
            CompositeWilsonLowerBps = run.CompositeWilsonLowerBps,
            CompositeWilsonUpperBps = run.CompositeWilsonUpperBps,
            PillarScores = pillarSnapshots,
            RulerDiagnostics = run.RulerDiagnostics,
            CodeDiagnostics = run.CodeDiagnostics,
            BfclDiagnostics = run.BfclDiagnostics,
            OneShotDiagnostics = run.OneShotDiagnostics,
            BidiPerturbDiagnostics = run.BidiPerturbDiagnostics,
            AgenticDiagnostics = run.AgenticDiagnostics,
            ReasoningAnalytics = analytics,
            MeanPrefillTokPerSec = prefillVals.Count > 0 ? Math.Round(prefillVals.Average(), 2) : null,
            MeanGenTokPerSec = genVals.Count > 0 ? Math.Round(genVals.Average(), 2) : null,
            TotalDurationMs = totalDurationMs,
            RunDirectory = run.RunDirectory,
            CampaignId = run.OptionsSnapshot.CampaignId,
            CampaignItemLabel = run.OptionsSnapshot.CampaignItemLabel,
            RequeriedTaskCount = run.RequeriedTaskCount > 0 ? run.RequeriedTaskCount : compactItems.Count(i => i.RequeryCount > 0),
            TotalRequeryCount = run.TotalRequeryCount > 0 ? run.TotalRequeryCount : compactItems.Sum(i => i.RequeryCount),
            RequeryAuditLog = run.RequeryAuditLog.Count > 0
                ? run.RequeryAuditLog.ToList()
                : compactItems
                    .Where(i => i.RequeryCount > 0 && !string.IsNullOrWhiteSpace(i.RequeryNote))
                    .Select(i => $"{i.PillarId}/{i.ItemId}: {i.RequeryNote}")
                    .ToList(),
            Items = compactItems
        };
    }

    public static string Save(BenchmarkRunResult run, string archiveRoot)
    {
        var record = ToArchivedRecord(run);
        return SaveRecord(record, archiveRoot);
    }

    public static string SaveOrReplace(ArchivedRunRecord record, string archiveRoot)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(archiveRoot))
        {
            throw new ArgumentException("Archive root is required.", nameof(archiveRoot));
        }

        var fullRoot = Path.GetFullPath(archiveRoot);
        if (Directory.Exists(fullRoot))
        {
            foreach (var file in Directory.EnumerateFiles(fullRoot, "*.json", SearchOption.AllDirectories))
            {
                var fullFile = Path.GetFullPath(file);
                if (IsIgnoredArchiveEntry(fullRoot, fullFile))
                {
                    continue;
                }

                try
                {
                    var json = File.ReadAllText(fullFile, Encoding.UTF8);
                    var existing = JsonSerializer.Deserialize<ArchivedRunRecord>(json, JsonOptions);
                    if (existing is not null
                        && string.Equals(existing.RecordId, record.RecordId, StringComparison.OrdinalIgnoreCase))
                    {
                        WriteAtomicUtf8(fullFile, JsonSerializer.Serialize(record, JsonOptions));
                        return fullFile;
                    }
                }
                catch
                {
                    // Ignore malformed unrelated JSON files when searching for replacement target.
                }
            }
        }

        return SaveRecord(record, archiveRoot);
    }

    public static string SaveRecord(ArchivedRunRecord record, string archiveRoot)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(archiveRoot))
        {
            throw new ArgumentException("Archive root is required.", nameof(archiveRoot));
        }

        var suiteFolder = string.IsNullOrWhiteSpace(record.SuiteId)
            ? BenchmarkDefaults.SuiteId
            : TextUtil.SafeFileNamePart(record.SuiteId);
        var targetDir = Path.Combine(Path.GetFullPath(archiveRoot), suiteFolder);
        Directory.CreateDirectory(targetDir);

        var stamp = record.StartedAt == default
            ? DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss")
            : record.StartedAt.ToUniversalTime().ToString("yyyyMMdd_HHmmss");
        var slug = TextUtil.SafeFileNamePart(
            string.IsNullOrWhiteSpace(record.ModelGroupKey) ? record.ModelId : record.ModelGroupKey);
        var idSuffix = string.IsNullOrWhiteSpace(record.RecordId)
            ? Guid.NewGuid().ToString("N")[..8]
            : (record.RecordId.Length >= 8 ? record.RecordId[..8] : record.RecordId);

        var fileName = $"{stamp}_{slug}_{TextUtil.SafeFileNamePart(idSuffix)}.json";
        var destPath = Path.Combine(targetDir, fileName);
        WriteAtomicUtf8(destPath, JsonSerializer.Serialize(record, JsonOptions));
        return destPath;
    }

    public static IReadOnlyList<ArchivedRunRecord> LoadAll(BenchmarkPathSet paths, List<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var merged = new Dictionary<string, ArchivedRunRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var rec in LoadFromDirectory(paths.ArchiveRoot, warnings))
        {
            merged[rec.RecordId] = rec;
        }

        if (!string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot)
            && !BenchmarkPathResolver.SamePath(paths.ArchiveRoot, paths.RepositoryArchiveRoot)
            && Directory.Exists(paths.RepositoryArchiveRoot))
        {
            foreach (var rec in LoadFromDirectory(paths.RepositoryArchiveRoot, warnings))
            {
                merged.TryAdd(rec.RecordId, rec);
            }
        }

        if (paths.EnableRepositoryArchive
            && !BenchmarkPathResolver.SamePath(paths.ArchiveRoot, paths.LegacyArchiveRoot)
            && (string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot)
                || !BenchmarkPathResolver.SamePath(paths.RepositoryArchiveRoot, paths.LegacyArchiveRoot))
            && Directory.Exists(paths.LegacyArchiveRoot))
        {
            foreach (var rec in LoadFromDirectory(paths.LegacyArchiveRoot, warnings))
            {
                merged.TryAdd(rec.RecordId, rec);
            }
        }

        return merged.Values
            .OrderByDescending(r => r.CompletedAt)
            .ThenBy(r => r.RecordId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Non-destructively imports any missing archived runs and playable One-Shot artifacts
    /// from the tracked Git repository archive (<c>&lt;AssetRoot&gt;/archive</c>) into the
    /// shared per-user data pool (<c>%LOCALAPPDATA%/PandaBench</c>) so standalone EXE starts
    /// from outside the checkout see the exact same benchmark dataset.
    /// </summary>
    public static int SyncRepositorySeedToUserPool(BenchmarkPathSet paths, List<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (!paths.EnableRepositoryArchive
            || string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot)
            || !Directory.Exists(paths.RepositoryArchiveRoot)
            || BenchmarkPathResolver.SamePath(paths.ArchiveRoot, paths.RepositoryArchiveRoot))
        {
            return 0;
        }

        var existingIds = LoadFromDirectory(paths.ArchiveRoot, warnings)
            .Select(r => r.RecordId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var repoRecords = LoadFromDirectory(paths.RepositoryArchiveRoot, warnings);
        var imported = 0;
        foreach (var repoRec in repoRecords)
        {
            if (!existingIds.Contains(repoRec.RecordId))
            {
                try
                {
                    SaveRecord(repoRec, paths.ArchiveRoot);
                    existingIds.Add(repoRec.RecordId);
                    imported++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings?.Add($"Could not seed repository archive record '{repoRec.RecordId}': {ex.Message}");
                }
            }

            if (!string.IsNullOrWhiteSpace(repoRec.RunId))
            {
                TrySyncRepositoryRunSubfolder(paths.RepositoryArchiveRoot, paths.RunsRoot, repoRec.RunId, "oneshot", warnings);
                TrySyncRepositoryRunSubfolder(paths.RepositoryArchiveRoot, paths.RunsRoot, repoRec.RunId, "agentic", warnings);
            }
        }

        return imported;
    }

    private static void TrySyncRepositoryRunSubfolder(
        string repositoryArchiveRoot,
        string userRunsRoot,
        string runId,
        string subFolder,
        List<string>? warnings)
    {
        var sourceDir = Path.Combine(repositoryArchiveRoot, "runs", runId, subFolder);
        if (!Directory.Exists(sourceDir))
        {
            sourceDir = Path.Combine(repositoryArchiveRoot, "Runs", runId, subFolder);
            if (!Directory.Exists(sourceDir))
            {
                return;
            }
        }

        var targetDir = Path.Combine(userRunsRoot, runId, subFolder);
        try
        {
            foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(sourceDir, file);
                var dest = Path.Combine(targetDir, rel);
                var destDir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrWhiteSpace(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                if (!File.Exists(dest))
                {
                    File.Copy(file, dest, overwrite: false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings?.Add($"Could not sync {subFolder} preview artifacts for '{runId}': {ex.Message}");
        }
    }

    public sealed record RepositoryArchiveSyncResult(
        int ExportedRecords,
        int UpdatedRecords,
        int SyncedRunFolders);

    private static readonly HashSet<string> ExcludedPublicRunExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".obj", ".lib", ".olean", ".ilean", ".c",
        ".bat", ".cmd", ".vbs", ".msi", ".pyc", ".pyo", ".so", ".dylib",
        ".a", ".exp", ".ilk"
    };

    private static readonly HashSet<string> ExcludedPublicRunDirSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lake", "node_modules", "__pycache__", ".git", "bin", "obj", "target"
    };

    /// <summary>
    /// Returns a copy of <paramref name="record"/> with local workstation paths stripped so it
    /// is safe to commit to the Git-tracked <c>archive/</c> directory and publish to GitHub Pages.
    /// </summary>
    public static ArchivedRunRecord SanitizeForRepositoryArchive(ArchivedRunRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record with { RunDirectory = string.Empty };
    }

    /// <summary>
    /// Mirrors a completed (or already-tracked) <see cref="ArchivedRunRecord"/> and its public
    /// One-Shot/Agentic showcase artifacts into the Git-tracked repository archive
    /// (<c>&lt;AssetRoot&gt;/archive/</c>). Incomplete mid-run checkpoints that are not already
    /// tracked are skipped so in-progress multi-day runs never pollute <c>git status</c>.
    /// </summary>
    public static bool MirrorRecordToRepositoryArchive(
        ArchivedRunRecord record,
        BenchmarkPathSet paths,
        string? explicitRunDirectory = null,
        List<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(paths);

        if (record.IsHistoricalImport
            || !paths.EnableRepositoryArchive
            || string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot)
            || BenchmarkPathResolver.SamePath(paths.ArchiveRoot, paths.RepositoryArchiveRoot))
        {
            return false;
        }

        try
        {
            var repoRoot = paths.RepositoryArchiveRoot;
            var existingRepo = LoadFromDirectory(repoRoot, warnings);
            var alreadyInRepo = existingRepo.Any(r =>
                string.Equals(r.RecordId, record.RecordId, StringComparison.OrdinalIgnoreCase));

            if (!record.IsComplete && !alreadyInRepo)
            {
                return false;
            }

            SaveOrReplace(SanitizeForRepositoryArchive(record), repoRoot);
            MirrorPublicRunArtifactsToRepository(record, paths, repoRoot, explicitRunDirectory, warnings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            warnings?.Add($"Could not mirror record '{record.RecordId}' to repository archive: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Non-destructively exports completed runs and public showcase/workbench artifacts from the
    /// shared per-user pool (<c>%LOCALAPPDATA%/PandaBench</c>) into the Git-tracked repository
    /// archive (<c>&lt;AssetRoot&gt;/archive/</c>) so completed runs appear directly in VS Code /
    /// <c>git status</c> for commit &amp; push.
    /// </summary>
    public static RepositoryArchiveSyncResult SyncUserPoolToRepositoryArchive(
        BenchmarkPathSet paths,
        List<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (!paths.EnableRepositoryArchive
            || string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot)
            || BenchmarkPathResolver.SamePath(paths.ArchiveRoot, paths.RepositoryArchiveRoot))
        {
            return new RepositoryArchiveSyncResult(0, 0, 0);
        }

        var repoRoot = paths.RepositoryArchiveRoot;
        var userRecords = LoadFromDirectory(paths.ArchiveRoot, warnings);
        if (userRecords.Count == 0)
        {
            return new RepositoryArchiveSyncResult(0, 0, 0);
        }

        var repoById = LoadFromDirectory(repoRoot, warnings)
            .ToDictionary(r => r.RecordId, StringComparer.OrdinalIgnoreCase);

        var exported = 0;
        var updated = 0;
        var syncedRunFolders = 0;

        foreach (var userRec in userRecords)
        {
            if (userRec.IsHistoricalImport || !userRec.IsComplete)
            {
                continue;
            }

            try
            {
                if (!repoById.TryGetValue(userRec.RecordId, out var existingRepoRec))
                {
                    SaveOrReplace(SanitizeForRepositoryArchive(userRec), repoRoot);
                    exported++;
                }
                else if (NeedsRepositoryRecordUpdate(existingRepoRec, userRec))
                {
                    SaveOrReplace(SanitizeForRepositoryArchive(userRec), repoRoot);
                    updated++;
                }

                if (MirrorPublicRunArtifactsToRepository(userRec, paths, repoRoot, explicitRunDirectory: null, warnings) > 0)
                {
                    syncedRunFolders++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                warnings?.Add($"Could not sync record '{userRec.RecordId}' to repository archive: {ex.Message}");
            }
        }

        return new RepositoryArchiveSyncResult(exported, updated, syncedRunFolders);
    }

    internal static int CopyPublicRunSubfolder(string sourceSubDir, string targetSubDir)
    {
        if (string.IsNullOrWhiteSpace(sourceSubDir) || string.IsNullOrWhiteSpace(targetSubDir) || !Directory.Exists(sourceSubDir))
        {
            return 0;
        }

        var fullSource = Path.GetFullPath(sourceSubDir);
        var fullTarget = Path.GetFullPath(targetSubDir);
        if (BenchmarkPathResolver.SamePath(fullSource, fullTarget))
        {
            return 0;
        }

        var copiedCount = 0;
        foreach (var file in Directory.EnumerateFiles(fullSource, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(fullSource, file);
            if (IsExcludedPublicRunEntry(rel, file))
            {
                continue;
            }

            var dest = Path.Combine(fullTarget, rel);
            if (File.Exists(dest) && FileBytesEqual(file, dest))
            {
                continue;
            }

            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            var tmpPath = dest + $".tmp-{Guid.NewGuid():N}";
            try
            {
                File.Copy(file, tmpPath, overwrite: true);
                MoveFileWithRetry(tmpPath, dest);
                copiedCount++;
            }
            finally
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch
                {
                    // Best-effort cleanup only.
                }
            }
        }

        return copiedCount;
    }

    private static int MirrorPublicRunArtifactsToRepository(
        ArchivedRunRecord record,
        BenchmarkPathSet paths,
        string repoRoot,
        string? explicitRunDirectory,
        List<string>? warnings)
    {
        if (string.IsNullOrWhiteSpace(record.RunId))
        {
            return 0;
        }

        var sourceRunDir = ResolveMirrorSourceRunDirectory(record, paths, explicitRunDirectory);
        if (string.IsNullOrWhiteSpace(sourceRunDir) || !Directory.Exists(sourceRunDir))
        {
            return 0;
        }

        var safeRunFolder = TextUtil.SafeFileNamePart(record.RunId);
        var copiedFiles = 0;

        foreach (var subFolder in new[] { "oneshot", "agentic" })
        {
            var srcSub = Path.Combine(sourceRunDir, subFolder);
            if (!Directory.Exists(srcSub))
            {
                continue;
            }

            var dstSub = Path.Combine(repoRoot, "runs", safeRunFolder, subFolder);
            try
            {
                copiedFiles += CopyPublicRunSubfolder(srcSub, dstSub);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings?.Add($"Could not mirror {subFolder} artifacts for '{record.RunId}': {ex.Message}");
            }
        }

        return copiedFiles;
    }

    private static string? ResolveMirrorSourceRunDirectory(
        ArchivedRunRecord record,
        BenchmarkPathSet paths,
        string? explicitRunDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitRunDirectory) && Directory.Exists(explicitRunDirectory))
        {
            return Path.GetFullPath(explicitRunDirectory);
        }

        if (!string.IsNullOrWhiteSpace(record.RunId))
        {
            var userRun = Path.Combine(paths.RunsRoot, record.RunId);
            if (Directory.Exists(userRun))
            {
                return Path.GetFullPath(userRun);
            }
        }

        if (!string.IsNullOrWhiteSpace(record.RunDirectory) && Directory.Exists(record.RunDirectory))
        {
            return Path.GetFullPath(record.RunDirectory);
        }

        return null;
    }

    private static bool IsExcludedPublicRunEntry(string relativePath, string fullPath)
    {
        var fileName = Path.GetFileName(fullPath);
        if (fileName.Contains(".tmp-", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "compile_log.txt", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        if (ExcludedPublicRunExtensions.Contains(ext))
        {
            return true;
        }

        var relDir = Path.GetDirectoryName(relativePath);
        if (!string.IsNullOrWhiteSpace(relDir) && relDir != ".")
        {
            var segments = relDir.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in segments)
            {
                if (ExcludedPublicRunDirSegments.Contains(seg))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool FileBytesEqual(string leftPath, string rightPath)
    {
        try
        {
            var leftInfo = new FileInfo(leftPath);
            var rightInfo = new FileInfo(rightPath);
            if (!leftInfo.Exists || !rightInfo.Exists || leftInfo.Length != rightInfo.Length)
            {
                return false;
            }

            using var left = new FileStream(leftPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var right = new FileStream(rightPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bufLeft = new byte[16 * 1024];
            var bufRight = new byte[16 * 1024];
            while (true)
            {
                var readLeft = left.Read(bufLeft, 0, bufLeft.Length);
                var readRight = right.Read(bufRight, 0, bufRight.Length);
                if (readLeft != readRight)
                {
                    return false;
                }

                if (readLeft == 0)
                {
                    return true;
                }

                if (!bufLeft.AsSpan(0, readLeft).SequenceEqual(bufRight.AsSpan(0, readRight)))
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool NeedsRepositoryRecordUpdate(ArchivedRunRecord repoRec, ArchivedRunRecord userRec)
    {
        if (repoRec.IsComplete != userRec.IsComplete
            || repoRec.IsOfficialComparable != userRec.IsOfficialComparable
            || !string.Equals(repoRec.SuiteManifestSha256, userRec.SuiteManifestSha256, StringComparison.OrdinalIgnoreCase)
            || repoRec.CompositeHarmonicBps != userRec.CompositeHarmonicBps
            || repoRec.CompositeArithmeticBps != userRec.CompositeArithmeticBps
            || repoRec.CompositeWilsonLowerBps != userRec.CompositeWilsonLowerBps
            || repoRec.CompositeWilsonUpperBps != userRec.CompositeWilsonUpperBps
            || repoRec.TotalRequeryCount != userRec.TotalRequeryCount
            || repoRec.RequeriedTaskCount != userRec.RequeriedTaskCount
            || repoRec.Items.Count != userRec.Items.Count)
        {
            return true;
        }

        if (repoRec.PillarScores.Count != userRec.PillarScores.Count)
        {
            return true;
        }

        foreach (var (pillarId, userSnap) in userRec.PillarScores)
        {
            if (!repoRec.PillarScores.TryGetValue(pillarId, out var repoSnap)
                || repoSnap.ScoreBps != userSnap.ScoreBps
                || repoSnap.ExecutedItems != userSnap.ExecutedItems
                || repoSnap.PassedItems != userSnap.PassedItems
                || repoSnap.SkippedItems != userSnap.SkippedItems
                || repoSnap.TotalItems != userSnap.TotalItems)
            {
                return true;
            }
        }

        if ((repoRec.OneShotDiagnostics?.PillarScoreBps ?? 0L) != (userRec.OneShotDiagnostics?.PillarScoreBps ?? 0L)
            || (repoRec.OneShotDiagnostics?.HumanPreferredPillarScoreBps ?? 0L) != (userRec.OneShotDiagnostics?.HumanPreferredPillarScoreBps ?? 0L)
            || (repoRec.OneShotDiagnostics?.HybridPillarScoreBps ?? 0L) != (userRec.OneShotDiagnostics?.HybridPillarScoreBps ?? 0L)
            || (repoRec.OneShotDiagnostics?.ManualReviewedCount ?? 0) != (userRec.OneShotDiagnostics?.ManualReviewedCount ?? 0)
            || !ManualReviewsEqual(repoRec.OneShotDiagnostics?.ManualReviews, userRec.OneShotDiagnostics?.ManualReviews))
        {
            return true;
        }

        if ((repoRec.AgenticDiagnostics?.PillarScoreBps ?? 0L) != (userRec.AgenticDiagnostics?.PillarScoreBps ?? 0L)
            || (repoRec.AgenticDiagnostics?.HumanPreferredPillarScoreBps ?? 0L) != (userRec.AgenticDiagnostics?.HumanPreferredPillarScoreBps ?? 0L)
            || (repoRec.AgenticDiagnostics?.HybridPillarScoreBps ?? 0L) != (userRec.AgenticDiagnostics?.HybridPillarScoreBps ?? 0L)
            || (repoRec.AgenticDiagnostics?.ManualReviewedCount ?? 0) != (userRec.AgenticDiagnostics?.ManualReviewedCount ?? 0)
            || !ManualReviewsEqual(repoRec.AgenticDiagnostics?.ManualReviews, userRec.AgenticDiagnostics?.ManualReviews))
        {
            return true;
        }

        return false;
    }

    private static bool ManualReviewsEqual(
        IReadOnlyDictionary<string, OneShotManualReview>? left,
        IReadOnlyDictionary<string, OneShotManualReview>? right)
    {
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        if (leftCount == 0)
        {
            return true;
        }

        foreach (var (key, leftVal) in left!)
        {
            if (!right!.TryGetValue(key, out var rightVal)
                || leftVal.OverallScoreBps != rightVal.OverallScoreBps
                || leftVal.VisualDesignScore10 != rightVal.VisualDesignScore10
                || leftVal.FunctionalityScore10 != rightVal.FunctionalityScore10
                || leftVal.CreativityScore10 != rightVal.CreativityScore10
                || leftVal.PromptFidelityScore10 != rightVal.PromptFidelityScore10
                || !string.Equals(leftVal.Notes ?? string.Empty, rightVal.Notes ?? string.Empty, StringComparison.Ordinal)
                || leftVal.ReviewedAt != rightVal.ReviewedAt)
            {
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyList<ArchivedRunRecord> LoadFromDirectory(string archiveRoot, List<string>? warnings = null)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot) || !Directory.Exists(archiveRoot))
        {
            return Array.Empty<ArchivedRunRecord>();
        }

        var fullRoot = Path.GetFullPath(archiveRoot);

        var byId = new Dictionary<string, ArchivedRunRecord>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(fullRoot, "*.json", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings?.Add($"Could not enumerate archive '{fullRoot}': {ex.Message}");
            return Array.Empty<ArchivedRunRecord>();
        }

        foreach (var file in files)
        {
            var fullFile = Path.GetFullPath(file);
            if (IsIgnoredArchiveEntry(fullRoot, fullFile))
            {
                continue;
            }

            try
            {
                var json = File.ReadAllText(fullFile, Encoding.UTF8);
                var record = JsonSerializer.Deserialize<ArchivedRunRecord>(json, JsonOptions);
                if (record is null
                    || string.IsNullOrWhiteSpace(record.RecordId)
                    || record.SchemaVersion <= 0
                    || record.SchemaVersion > BenchmarkDefaults.SchemaVersion)
                {
                    warnings?.Add($"Skipped invalid archive entry '{fullFile}'.");
                    continue;
                }

                if (!byId.TryGetValue(record.RecordId, out var existing) || record.CompletedAt > existing.CompletedAt)
                {
                    byId[record.RecordId] = record;
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                warnings?.Add($"Skipped corrupt archive JSON '{fullFile}': {ex.Message}");
            }
        }

        return byId.Values
            .OrderByDescending(r => r.CompletedAt)
            .ThenBy(r => r.RecordId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsIgnoredArchiveEntry(string fullRoot, string fullFile)
    {
        if (Path.GetFileName(fullFile).Contains(".tmp-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsIgnoredArchiveSubdirectory(fullRoot, fullFile);
    }

    private static bool IsIgnoredArchiveSubdirectory(string fullRoot, string fullFile)
    {
        var relDir = Path.GetDirectoryName(Path.GetRelativePath(fullRoot, fullFile));
        if (string.IsNullOrWhiteSpace(relDir) || relDir == ".")
        {
            return false;
        }

        var segments = relDir.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var seg in segments)
        {
            if (seg.StartsWith('_')
                || string.Equals(seg, "runs", StringComparison.OrdinalIgnoreCase)
                || seg.Contains("backup", StringComparison.OrdinalIgnoreCase)
                || seg.Contains("legacy", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static void WriteAtomicUtf8(string destinationPath, string content)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = fullDest + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmpPath, content, Utf8NoBom);
            MoveFileWithRetry(tmpPath, fullDest);
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
                // Best-effort cleanup only.
            }
        }
    }

    private static void MoveFileWithRetry(string sourceTempPath, string fullDestPath)
    {
        const int maxAttempts = 12;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                File.Move(sourceTempPath, fullDestPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts
                                       && (ex is IOException or UnauthorizedAccessException)
                                       && File.Exists(sourceTempPath))
            {
                Thread.Sleep(Math.Min(100, 15 * attempt));
            }
        }
    }
}
