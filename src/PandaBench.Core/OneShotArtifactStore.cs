using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

/// <summary>
/// Manages persistent playable One-Shot artifacts (<c>&lt;RunDirectory&gt;/oneshot/&lt;TaskId&gt;_&lt;Slug&gt;/</c>),
/// headless <c>preview.png</c> screenshots, retroactive materialization from <c>run_result.json</c>,
/// and human manual ratings (<c>manual_reviews.json</c>).
/// </summary>
public static class OneShotArtifactStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string GetOneShotRootPath(string runDirectory)
        => Path.Combine(Path.GetFullPath(runDirectory), "oneshot");

    public static string GetTaskFolderName(string taskId, string slug)
        => $"{TextUtil.SafeFileNamePart(taskId)}_{TextUtil.SafeFileNamePart(slug)}";

    public static string GetTaskFolderPath(string runDirectory, string taskId, string slug)
        => Path.Combine(GetOneShotRootPath(runDirectory), GetTaskFolderName(taskId, slug));

    public static string GetManualReviewsPath(string runDirectory)
        => Path.Combine(GetOneShotRootPath(runDirectory), "manual_reviews.json");

    public static string GetAgenticRootPath(string runDirectory)
        => Path.Combine(Path.GetFullPath(runDirectory), "agentic");

    public static string GetAgenticTaskFolderPath(string runDirectory, string taskId, string slug)
        => Path.Combine(GetAgenticRootPath(runDirectory), GetTaskFolderName(taskId, slug));

    public static string GetAgenticManualReviewsPath(string runDirectory)
        => Path.Combine(GetAgenticRootPath(runDirectory), "manual_reviews.json");

    public static bool IsAgenticTaskId(string? taskId)
        => !string.IsNullOrWhiteSpace(taskId)
           && taskId.Trim().StartsWith("AG-", StringComparison.OrdinalIgnoreCase);

    public static Dictionary<string, OneShotManualReview> LoadAgenticManualReviews(string? runDirectory)
        => LoadManualReviewsFromPath(string.IsNullOrWhiteSpace(runDirectory) ? null : GetAgenticManualReviewsPath(runDirectory));

    public static void SaveAgenticManualReviews(string runDirectory, IReadOnlyDictionary<string, OneShotManualReview> reviews)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirectory);
        ArgumentNullException.ThrowIfNull(reviews);

        var path = GetAgenticManualReviewsPath(runDirectory);
        var ordered = reviews
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        ArchiveStore.WriteAtomicUtf8(path, JsonSerializer.Serialize(ordered, JsonOptions));
    }

    public static async Task<(bool Compiled, string CompileLog, ArchivedRunRecord UpdatedRecord)> TryCompileAgenticCppArtifactAsync(
        ArchivedRunRecord record,
        string taskId,
        LoadedSuite suite,
        ToolchainInventory toolchain,
        BenchmarkPathSet paths,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(suite);
        ArgumentNullException.ThrowIfNull(toolchain);
        ArgumentNullException.ThrowIfNull(paths);

        var runDir = ResolveRunDirectory(record, paths);
        if (string.IsNullOrWhiteSpace(runDir) || !Directory.Exists(runDir))
        {
            return (false, "Run directory not found on disk.", record);
        }

        var task = suite.AgenticHarness.Tasks.FirstOrDefault(t => string.Equals(t.Id, taskId, StringComparison.OrdinalIgnoreCase));
        if (task is null)
        {
            return (false, $"Agentic task '{taskId}' not found.", record);
        }

        var taskFolder = GetAgenticTaskFolderPath(runDir, task.Id, task.Slug);
        var rootCpp = Path.Combine(taskFolder, "skategame.cpp");
        var wsCpp = Path.Combine(taskFolder, "workspace", "skategame.cpp");
        if (!File.Exists(rootCpp) && File.Exists(wsCpp))
        {
            File.Copy(wsCpp, rootCpp, overwrite: true);
        }

        var (compiled, log) = await SkateGameCppVerifier.CompileDirectoryAsync(taskFolder, toolchain, ct).ConfigureAwait(false);
        var artifact = AgenticHarnessEvaluator.BuildArtifactRecord(task, runDir, taskFolder);

        var baseDiag = EnsureAgenticDiagnosticsBaseline(record, null);
        var updatedArtifacts = new Dictionary<string, AgenticArtifactRecord>(baseDiag.Artifacts, StringComparer.OrdinalIgnoreCase)
        {
            [task.Id] = artifact
        };
        var updatedDiag = (baseDiag with { Artifacts = updatedArtifacts }).WithRecalculatedScores();
        var updatedRec = record with { AgenticDiagnostics = updatedDiag };

        var runJsonPath = Path.Combine(runDir, "run_result.json");
        if (File.Exists(runJsonPath))
        {
            var fullRun = await TryLoadFullRunAsync(runJsonPath, ct).ConfigureAwait(false);
            if (fullRun is not null)
            {
                fullRun.AgenticDiagnostics = updatedDiag;
                ReportWriter.WriteRunArtifacts(fullRun, runDir);
            }
        }

        ArchiveStore.SaveOrReplace(updatedRec, paths.ArchiveRoot);
        var allRecords = ArchiveStore.LoadAll(paths);
        ComparisonHtmlWriter.WriteReports(allRecords, paths.ArchiveRoot);
        return (compiled, log, updatedRec);
    }

    public static OneShotArtifactRecord BuildArtifactRecord(
        OneShotTaskSpec task,
        string runDirectory,
        string taskFolder,
        IReadOnlyList<OneShotCheckResult>? rubricChecks = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        var fullRunDir = Path.GetFullPath(runDirectory);
        var fullTaskDir = Path.GetFullPath(taskFolder);

        var fileCount = 0;
        var totalBytes = 0L;
        if (Directory.Exists(fullTaskDir))
        {
            foreach (var file in Directory.EnumerateFiles(fullTaskDir, "*", SearchOption.AllDirectories))
            {
                fileCount++;
                try
                {
                    totalBytes += new FileInfo(file).Length;
                }
                catch
                {
                    // Best effort file sizing only.
                }
            }
        }

        string ToRel(string path) => Path.GetRelativePath(fullRunDir, path).Replace('\\', '/');

        var indexPath = Path.Combine(fullTaskDir, "index.html");
        var cppPath = Path.Combine(fullTaskDir, "skategame.cpp");
        var exePath = Path.Combine(fullTaskDir, "skategame.exe");
        var previewPath = Path.Combine(fullTaskDir, "preview.png");
        var rubricPath = Path.Combine(fullTaskDir, "rubric_breakdown.json");

        var isCpp = string.Equals(task.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase);
        var relEntry = string.Empty;
        var relSource = string.Empty;
        var playable = false;

        if (isCpp)
        {
            if (File.Exists(cppPath))
            {
                relSource = ToRel(cppPath);
            }

            if (File.Exists(exePath))
            {
                relEntry = ToRel(exePath);
                playable = true;
            }
        }
        else
        {
            if (File.Exists(indexPath))
            {
                relEntry = ToRel(indexPath);
                relSource = relEntry;
                playable = true;
            }
        }

        var relPreview = File.Exists(previewPath) ? ToRel(previewPath) : string.Empty;

        var checks = rubricChecks;
        if ((checks is null || checks.Count == 0) && File.Exists(rubricPath))
        {
            try
            {
                var rawChecks = File.ReadAllText(rubricPath, Encoding.UTF8);
                checks = JsonSerializer.Deserialize<List<OneShotCheckResult>>(rawChecks, JsonOptions);
            }
            catch
            {
                checks = null;
            }
        }

        return new OneShotArtifactRecord
        {
            TaskId = task.Id,
            Slug = task.Slug,
            Title = task.Title,
            ArtifactType = task.ArtifactType,
            RelativeFolderPath = ToRel(fullTaskDir),
            RelativeEntryPath = relEntry,
            RelativeSourcePath = relSource,
            RelativePreviewImagePath = relPreview,
            IsPlayable = playable,
            FileCount = fileCount,
            TotalBytes = totalBytes,
            RubricBreakdown = checks ?? Array.Empty<OneShotCheckResult>()
        };
    }

    public static Dictionary<string, OneShotManualReview> LoadManualReviews(string? runDirectory)
        => LoadManualReviewsFromPath(string.IsNullOrWhiteSpace(runDirectory) ? null : GetManualReviewsPath(runDirectory));

    private static Dictionary<string, OneShotManualReview> LoadManualReviewsFromPath(string? path)
    {
        var map = new Dictionary<string, OneShotManualReview>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return map;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, OneShotManualReview>>(json, JsonOptions);
            if (loaded is not null)
            {
                foreach (var (k, v) in loaded)
                {
                    if (!string.IsNullOrWhiteSpace(k) && v is not null)
                    {
                        var taskId = string.IsNullOrWhiteSpace(v.TaskId) ? k : v.TaskId;
                        map[taskId] = v with { TaskId = taskId };
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed manual review JSON safely.
        }

        return map;
    }

    public static void SaveManualReviews(string runDirectory, IReadOnlyDictionary<string, OneShotManualReview> reviews)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirectory);
        ArgumentNullException.ThrowIfNull(reviews);

        var path = GetManualReviewsPath(runDirectory);
        var ordered = reviews
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        ArchiveStore.WriteAtomicUtf8(path, JsonSerializer.Serialize(ordered, JsonOptions));
    }

    public static async Task<ArchivedRunRecord> SaveManualReviewAsync(
        ArchivedRunRecord record,
        OneShotManualReview review,
        BenchmarkPathSet paths,
        bool regenerateHtml = true)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(review.TaskId);

        var normalized = review with
        {
            TaskId = review.TaskId.Trim().ToUpperInvariant(),
            OverallScoreBps = FixedPointStats.Clamp01Bps(review.OverallScoreBps),
            VisualDesignScore10 = Math.Clamp(review.VisualDesignScore10, 0, 10),
            FunctionalityScore10 = Math.Clamp(review.FunctionalityScore10, 0, 10),
            CreativityScore10 = Math.Clamp(review.CreativityScore10, 0, 10),
            PromptFidelityScore10 = Math.Clamp(review.PromptFidelityScore10, 0, 10),
            Notes = (review.Notes ?? string.Empty).Trim(),
            ReviewedAt = review.ReviewedAt == default ? DateTimeOffset.UtcNow : review.ReviewedAt
        };

        return await UpdateManualReviewInternalAsync(record, normalized.TaskId, normalized, paths, regenerateHtml).ConfigureAwait(false);
    }

    public static async Task<ArchivedRunRecord> RemoveManualReviewAsync(
        ArchivedRunRecord record,
        string taskId,
        BenchmarkPathSet paths,
        bool regenerateHtml = true)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        return await UpdateManualReviewInternalAsync(record, taskId.Trim().ToUpperInvariant(), null, paths, regenerateHtml).ConfigureAwait(false);
    }

    public static async Task<(bool Compiled, string CompileLog, ArchivedRunRecord UpdatedRecord)> TryCompileCppArtifactAsync(
        ArchivedRunRecord record,
        string taskId,
        LoadedSuite suite,
        ToolchainInventory toolchain,
        BenchmarkPathSet paths,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(suite);
        ArgumentNullException.ThrowIfNull(toolchain);
        ArgumentNullException.ThrowIfNull(paths);

        var runDir = ResolveRunDirectory(record, paths);
        if (string.IsNullOrWhiteSpace(runDir) || !Directory.Exists(runDir))
        {
            return (false, "Run directory not found on disk.", record);
        }

        var task = suite.OneShotRepo.Tasks.FirstOrDefault(t => string.Equals(t.Id, taskId, StringComparison.OrdinalIgnoreCase));
        if (task is null)
        {
            return (false, $"One-Shot task '{taskId}' not found.", record);
        }

        var taskFolder = GetTaskFolderPath(runDir, task.Id, task.Slug);
        var (compiled, log) = await OneShotEvaluator.CompileCppDirectoryAsync(taskFolder, toolchain, ct).ConfigureAwait(false);
        var artifact = BuildArtifactRecord(task, runDir, taskFolder);

        var baseDiag = EnsureDiagnosticsBaseline(record, null);
        var updatedArtifacts = new Dictionary<string, OneShotArtifactRecord>(baseDiag.Artifacts, StringComparer.OrdinalIgnoreCase)
        {
            [task.Id] = artifact
        };
        var updatedDiag = (baseDiag with { Artifacts = updatedArtifacts }).WithRecalculatedScores();
        var updatedRec = record with { OneShotDiagnostics = updatedDiag };

        var runJsonPath = Path.Combine(runDir, "run_result.json");
        if (File.Exists(runJsonPath))
        {
            var fullRun = await TryLoadFullRunAsync(runJsonPath, ct).ConfigureAwait(false);
            if (fullRun is not null)
            {
                fullRun.OneShotDiagnostics = updatedDiag;
                ReportWriter.WriteRunArtifacts(fullRun, runDir);
            }
        }

        ArchiveStore.SaveOrReplace(updatedRec, paths.ArchiveRoot);
        var allRecords = ArchiveStore.LoadAll(paths);
        ComparisonHtmlWriter.WriteReports(allRecords, paths.ArchiveRoot);
        return (compiled, log, updatedRec);
    }

    public static async Task<(IReadOnlyList<ArchivedRunRecord> Records, bool AnyChanged)> MaterializeMissingArtifactsForArchiveAsync(
        IReadOnlyList<ArchivedRunRecord> records,
        LoadedSuite suite,
        BenchmarkPathSet paths,
        ToolchainInventory? toolchain = null,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(suite);
        ArgumentNullException.ThrowIfNull(paths);

        var resolvedToolchain = toolchain
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: ct).ConfigureAwait(false);

        var taskById = suite.OneShotRepo.Tasks.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<ArchivedRunRecord>(records.Count);
        var anyChanged = false;

        foreach (var rec in records)
        {
            ct.ThrowIfCancellationRequested();
            var runDir = ResolveRunDirectory(rec, paths);
            if (string.IsNullOrWhiteSpace(runDir) || !Directory.Exists(runDir))
            {
                result.Add(rec);
                continue;
            }

            var runJsonPath = Path.Combine(runDir, "run_result.json");
            BenchmarkRunResult? fullRun = null;
            if (File.Exists(runJsonPath))
            {
                fullRun = await TryLoadFullRunAsync(runJsonPath, ct).ConfigureAwait(false);
            }

            var oneshotItems = fullRun?.AllItemsSorted
                .Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
                .ToList() ?? [];
            var archivedOneshotItems = rec.Items
                .Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var itemIds = oneshotItems.Count > 0
                ? oneshotItems.Select(i => i.ItemId).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : archivedOneshotItems.Select(i => i.ItemId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (itemIds.Count == 0 && rec.OneShotDiagnostics is null)
            {
                result.Add(rec);
                continue;
            }

            var baseDiag = EnsureDiagnosticsBaseline(rec, fullRun);
            var existingArtifacts = new Dictionary<string, OneShotArtifactRecord>(baseDiag.Artifacts, StringComparer.OrdinalIgnoreCase);
            var diskReviews = LoadManualReviews(runDir);
            var mergedReviews = new Dictionary<string, OneShotManualReview>(baseDiag.ManualReviews, StringComparer.OrdinalIgnoreCase);
            var reviewsChanged = false;
            foreach (var (k, v) in diskReviews)
            {
                if (!mergedReviews.TryGetValue(k, out var existingRev) || existingRev != v)
                {
                    mergedReviews[k] = v;
                    reviewsChanged = true;
                }
            }

            var artifactsChanged = false;
            foreach (var itemId in itemIds)
            {
                if (!taskById.TryGetValue(itemId, out var task))
                {
                    continue;
                }

                var taskFolder = GetTaskFolderPath(runDir, task.Id, task.Slug);
                var fullItem = oneshotItems.FirstOrDefault(i => string.Equals(i.ItemId, task.Id, StringComparison.OrdinalIgnoreCase));
                var slugMatches = fullItem is null
                    || string.IsNullOrWhiteSpace(fullItem.SubCategory)
                    || string.Equals(fullItem.SubCategory, task.Slug, StringComparison.OrdinalIgnoreCase);

                if (slugMatches
                    && NeedsMaterialization(task, taskFolder, fullItem, existingArtifacts.GetValueOrDefault(task.Id), resolvedToolchain)
                    && fullItem is not null
                    && !string.IsNullOrWhiteSpace(fullItem.RawAssistantOutput))
                {
                    progress?.Invoke($"Materialisiere One-Shot {task.Id} für {rec.ModelFamily} ({rec.Quant}) [{rec.EffectiveReasoningLevel}]...");
                    Directory.CreateDirectory(taskFolder);

                    var (cleanOutput, _) = LenientJsonRepair.ExtractInlineThinkBlocks(fullItem.RawAssistantOutput);
                    if (string.Equals(task.ArtifactType, "multifile_html", StringComparison.OrdinalIgnoreCase))
                    {
                        var extracted = OneShotEvaluator.ExtractMultiFileBundle(cleanOutput, taskFolder);
                        if (extracted > 0)
                        {
                            var eval = await OneShotEvaluator.EvaluateExtractedArtifactAsync(task, taskFolder, resolvedToolchain, taskFolder, ct).ConfigureAwait(false);
                            existingArtifacts[task.Id] = BuildArtifactRecord(task, runDir, taskFolder, eval.CheckBreakdown);
                            artifactsChanged = true;
                        }
                    }
                    else
                    {
                        var extracted = string.Equals(task.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase)
                            ? OneShotEvaluator.ExtractSingleCpp(cleanOutput)
                            : OneShotEvaluator.ExtractSingleHtml(cleanOutput);
                        var eval = await OneShotEvaluator.EvaluateExtractedArtifactAsync(task, extracted, resolvedToolchain, taskFolder, ct).ConfigureAwait(false);
                        existingArtifacts[task.Id] = BuildArtifactRecord(task, runDir, taskFolder, eval.CheckBreakdown);
                        artifactsChanged = true;
                    }
                }
                else if (Directory.Exists(taskFolder))
                {
                    var diskArtifact = BuildArtifactRecord(task, runDir, taskFolder);
                    if (!existingArtifacts.TryGetValue(task.Id, out var prevArt) || prevArt != diskArtifact)
                    {
                        existingArtifacts[task.Id] = diskArtifact;
                        artifactsChanged = true;
                    }
                }
            }

            var updatedDiag = (baseDiag with
            {
                Artifacts = existingArtifacts,
                ManualReviews = mergedReviews
            }).WithRecalculatedScores();

            var needsRecalcSync = rec.OneShotDiagnostics is null
                || rec.OneShotDiagnostics.HumanPreferredPillarScoreBps != updatedDiag.HumanPreferredPillarScoreBps
                || rec.OneShotDiagnostics.HybridPillarScoreBps != updatedDiag.HybridPillarScoreBps
                || rec.OneShotDiagnostics.ManualReviewedCount != updatedDiag.ManualReviewedCount;

            // Also materialize missing Agentic workbenches & sync agentic/manual_reviews.json
            var agUpdatedDiag = rec.AgenticDiagnostics;
            var agChanged = false;
            var hasAgentic = rec.AgenticDiagnostics is not null
                             || rec.Items.Any(i => string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase))
                             || Directory.Exists(GetAgenticRootPath(runDir));
            if (hasAgentic)
            {
                var baseAg = EnsureAgenticDiagnosticsBaseline(rec, fullRun);
                var agArtifacts = new Dictionary<string, AgenticArtifactRecord>(baseAg.Artifacts, StringComparer.OrdinalIgnoreCase);
                var agDiskReviews = LoadAgenticManualReviews(runDir);
                var agMergedReviews = new Dictionary<string, OneShotManualReview>(baseAg.ManualReviews, StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in agDiskReviews)
                {
                    if (!agMergedReviews.TryGetValue(k, out var exRev) || exRev != v)
                    {
                        agMergedReviews[k] = v;
                        agChanged = true;
                    }
                }

                foreach (var agTask in suite.AgenticHarness.Tasks)
                {
                    var agFolder = GetAgenticTaskFolderPath(runDir, agTask.Id, agTask.Slug);
                    if (!Directory.Exists(agFolder)) continue;

                    var detail = baseAg.Tasks.FirstOrDefault(t => string.Equals(t.TaskId, agTask.Id, StringComparison.OrdinalIgnoreCase));
                    var agScore = baseAg.TaskScoresBps.GetValueOrDefault(agTask.Id, detail?.ScoreBps ?? 0L);
                    await AgenticWorkbenchBuilder.TryMaterializeMissingWorkbenchAsync(
                        agTask, agFolder, resolvedToolchain, agScore, detail, ct).ConfigureAwait(false);

                    var diskAgArt = AgenticHarnessEvaluator.BuildArtifactRecord(agTask, runDir, agFolder);
                    if (!agArtifacts.TryGetValue(agTask.Id, out var prevAgArt) || prevAgArt != diskAgArt)
                    {
                        agArtifacts[agTask.Id] = diskAgArt;
                        agChanged = true;
                    }
                }

                agUpdatedDiag = (baseAg with
                {
                    Artifacts = agArtifacts,
                    ManualReviews = agMergedReviews
                }).WithRecalculatedScores();

                if (rec.AgenticDiagnostics is null
                    || rec.AgenticDiagnostics.HumanPreferredPillarScoreBps != agUpdatedDiag.HumanPreferredPillarScoreBps
                    || rec.AgenticDiagnostics.HybridPillarScoreBps != agUpdatedDiag.HybridPillarScoreBps
                    || rec.AgenticDiagnostics.ManualReviewedCount != agUpdatedDiag.ManualReviewedCount)
                {
                    agChanged = true;
                }
            }

            if (artifactsChanged || reviewsChanged || needsRecalcSync || agChanged)
            {
                anyChanged = true;
                var updatedRec = rec with
                {
                    RunDirectory = runDir,
                    OneShotDiagnostics = updatedDiag,
                    AgenticDiagnostics = agUpdatedDiag ?? rec.AgenticDiagnostics
                };

                if (fullRun is not null)
                {
                    fullRun.OneShotDiagnostics = updatedDiag;
                    if (agUpdatedDiag is not null)
                    {
                        fullRun.AgenticDiagnostics = agUpdatedDiag;
                    }
                    ReportWriter.WriteRunArtifacts(fullRun, runDir);
                }

                ArchiveStore.SaveOrReplace(updatedRec, paths.ArchiveRoot);
                result.Add(updatedRec);
            }
            else
            {
                result.Add(rec);
            }
        }

        if (anyChanged)
        {
            ComparisonHtmlWriter.WriteReports(result, paths.ArchiveRoot);
        }

        return (result, anyChanged);
    }

    private static async Task<ArchivedRunRecord> UpdateManualReviewInternalAsync(
        ArchivedRunRecord record,
        string taskId,
        OneShotManualReview? reviewOrNullToRemove,
        BenchmarkPathSet paths,
        bool regenerateHtml)
    {
        if (IsAgenticTaskId(taskId))
        {
            return await UpdateAgenticManualReviewInternalAsync(record, taskId, reviewOrNullToRemove, paths, regenerateHtml).ConfigureAwait(false);
        }

        var runDir = ResolveRunDirectory(record, paths);
        var reviews = !string.IsNullOrWhiteSpace(runDir)
            ? LoadManualReviews(runDir)
            : new Dictionary<string, OneShotManualReview>(StringComparer.OrdinalIgnoreCase);

        if (record.OneShotDiagnostics?.ManualReviews is { Count: > 0 } existingMap)
        {
            foreach (var (k, v) in existingMap)
            {
                reviews.TryAdd(k, v);
            }
        }

        if (reviewOrNullToRemove is not null)
        {
            reviews[taskId] = reviewOrNullToRemove;
        }
        else
        {
            reviews.Remove(taskId);
        }

        BenchmarkRunResult? fullRun = null;
        if (!string.IsNullOrWhiteSpace(runDir))
        {
            SaveManualReviews(runDir, reviews);
            var runJsonPath = Path.Combine(runDir, "run_result.json");
            if (File.Exists(runJsonPath))
            {
                fullRun = await TryLoadFullRunAsync(runJsonPath, CancellationToken.None).ConfigureAwait(false);
            }
        }

        var baseDiag = EnsureDiagnosticsBaseline(record, fullRun);
        var updatedDiag = (baseDiag with { ManualReviews = reviews }).WithRecalculatedScores();
        var updatedRec = record with
        {
            RunDirectory = !string.IsNullOrWhiteSpace(runDir) ? runDir : record.RunDirectory,
            OneShotDiagnostics = updatedDiag
        };

        if (fullRun is not null && !string.IsNullOrWhiteSpace(runDir))
        {
            fullRun.OneShotDiagnostics = updatedDiag;
            ReportWriter.WriteRunArtifacts(fullRun, runDir);
        }

        ArchiveStore.SaveOrReplace(updatedRec, paths.ArchiveRoot);
        ArchiveStore.MirrorRecordToRepositoryArchive(updatedRec, paths, runDir);
        if (regenerateHtml)
        {
            var allRecords = ArchiveStore.LoadAll(paths);
            ComparisonHtmlWriter.WriteReports(allRecords, paths.ArchiveRoot);
        }

        return updatedRec;
    }

    private static async Task<ArchivedRunRecord> UpdateAgenticManualReviewInternalAsync(
        ArchivedRunRecord record,
        string taskId,
        OneShotManualReview? reviewOrNullToRemove,
        BenchmarkPathSet paths,
        bool regenerateHtml)
    {
        var runDir = ResolveRunDirectory(record, paths);
        var reviews = !string.IsNullOrWhiteSpace(runDir)
            ? LoadAgenticManualReviews(runDir)
            : new Dictionary<string, OneShotManualReview>(StringComparer.OrdinalIgnoreCase);

        if (record.AgenticDiagnostics?.ManualReviews is { Count: > 0 } existingMap)
        {
            foreach (var (k, v) in existingMap)
            {
                reviews.TryAdd(k, v);
            }
        }

        if (reviewOrNullToRemove is not null)
        {
            reviews[taskId] = reviewOrNullToRemove;
        }
        else
        {
            reviews.Remove(taskId);
        }

        BenchmarkRunResult? fullRun = null;
        if (!string.IsNullOrWhiteSpace(runDir))
        {
            SaveAgenticManualReviews(runDir, reviews);
            var runJsonPath = Path.Combine(runDir, "run_result.json");
            if (File.Exists(runJsonPath))
            {
                fullRun = await TryLoadFullRunAsync(runJsonPath, CancellationToken.None).ConfigureAwait(false);
            }
        }

        var baseDiag = EnsureAgenticDiagnosticsBaseline(record, fullRun);
        var updatedDiag = (baseDiag with { ManualReviews = reviews }).WithRecalculatedScores();
        var updatedRec = record with
        {
            RunDirectory = !string.IsNullOrWhiteSpace(runDir) ? runDir : record.RunDirectory,
            AgenticDiagnostics = updatedDiag
        };

        if (fullRun is not null && !string.IsNullOrWhiteSpace(runDir))
        {
            fullRun.AgenticDiagnostics = updatedDiag;
            ReportWriter.WriteRunArtifacts(fullRun, runDir);
        }

        ArchiveStore.SaveOrReplace(updatedRec, paths.ArchiveRoot);
        ArchiveStore.MirrorRecordToRepositoryArchive(updatedRec, paths, runDir);
        if (regenerateHtml)
        {
            var allRecords = ArchiveStore.LoadAll(paths);
            ComparisonHtmlWriter.WriteReports(allRecords, paths.ArchiveRoot);
        }

        return updatedRec;
    }

    private static AgenticDiagnosticsSummary EnsureAgenticDiagnosticsBaseline(ArchivedRunRecord rec, BenchmarkRunResult? fullRun)
    {
        var baseDiag = rec.AgenticDiagnostics ?? fullRun?.AgenticDiagnostics;
        if (baseDiag is not null && baseDiag.TaskScoresBps.Count > 0)
        {
            return baseDiag;
        }

        var taskScores = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var items = fullRun?.AllItemsSorted.Where(i => string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase)).ToList();
        if (items is { Count: > 0 })
        {
            foreach (var it in items) taskScores[it.ItemId] = it.ScoreBps;
        }
        else
        {
            foreach (var it in rec.Items.Where(i => string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase)))
            {
                taskScores[it.ItemId] = it.ScoreBps;
            }
        }

        var pillarScore = baseDiag?.PillarScoreBps
            ?? (rec.PillarScores.TryGetValue(PillarId.AgenticHarness, out var pSnap) ? pSnap.ScoreBps : 0L);
        return (baseDiag ?? new AgenticDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            TotalTasks = taskScores.Count
        }) with
        {
            TaskScoresBps = taskScores
        };
    }

    private static bool NeedsMaterialization(
        OneShotTaskSpec task,
        string taskFolder,
        PillarItemResult? fullItem,
        OneShotArtifactRecord? indexed,
        ToolchainInventory toolchain)
    {
        if (!Directory.Exists(taskFolder))
        {
            return true;
        }

        var rubricExists = File.Exists(Path.Combine(taskFolder, "rubric_breakdown.json"));
        if (!rubricExists)
        {
            return true;
        }

        var isCpp = string.Equals(task.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase);
        if (isCpp)
        {
            var cppExists = File.Exists(Path.Combine(taskFolder, "skategame.cpp"));
            var exeExists = File.Exists(Path.Combine(taskFolder, "skategame.exe"));
            var shouldHaveExe = (fullItem?.Compiled ?? false)
                                && (!string.IsNullOrWhiteSpace(toolchain.MsvcVcvarsPath) || !string.IsNullOrWhiteSpace(toolchain.ClExePath));
            return !cppExists || (shouldHaveExe && !exeExists) || indexed is null;
        }

        var indexExists = File.Exists(Path.Combine(taskFolder, "index.html"));
        var previewExists = File.Exists(Path.Combine(taskFolder, "preview.png"));
        var hasBrowser = !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath);
        var shouldHavePreview = (fullItem?.Compiled ?? false) && hasBrowser;
        return !indexExists || (shouldHavePreview && !previewExists) || indexed is null;
    }

    private static OneShotDiagnosticsSummary EnsureDiagnosticsBaseline(ArchivedRunRecord rec, BenchmarkRunResult? fullRun)
    {
        var baseDiag = rec.OneShotDiagnostics ?? fullRun?.OneShotDiagnostics;
        if (baseDiag is not null)
        {
            if (baseDiag.TaskScoresBps.Count > 0)
            {
                return baseDiag;
            }
        }

        var taskScores = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var items = fullRun?.AllItemsSorted.Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)).ToList();
        if (items is { Count: > 0 })
        {
            foreach (var it in items) taskScores[it.ItemId] = it.ScoreBps;
        }
        else
        {
            foreach (var it in rec.Items.Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)))
            {
                taskScores[it.ItemId] = it.ScoreBps;
            }
        }

        var pillarScore = baseDiag?.PillarScoreBps
            ?? (rec.PillarScores.TryGetValue(PillarId.OneShotRepo, out var pSnap) ? pSnap.ScoreBps : 0L);
        return (baseDiag ?? new OneShotDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            TotalItems = taskScores.Count
        }) with
        {
            TaskScoresBps = taskScores
        };
    }

    public static string? ResolveRunDirectory(ArchivedRunRecord record, BenchmarkPathSet paths)
    {
        if (!string.IsNullOrWhiteSpace(record.RunId))
        {
            var candidate = Path.Combine(paths.RunsRoot, record.RunId);
            if (Directory.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        if (!string.IsNullOrWhiteSpace(record.RunDirectory) && Directory.Exists(record.RunDirectory))
        {
            return Path.GetFullPath(record.RunDirectory);
        }

        if (!string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot) && !string.IsNullOrWhiteSpace(record.RunId))
        {
            var repoLower = Path.Combine(paths.RepositoryArchiveRoot, "runs", record.RunId);
            if (Directory.Exists(repoLower))
            {
                return Path.GetFullPath(repoLower);
            }

            var repoUpper = Path.Combine(paths.RepositoryArchiveRoot, "Runs", record.RunId);
            if (Directory.Exists(repoUpper))
            {
                return Path.GetFullPath(repoUpper);
            }
        }

        return null;
    }

    private static async Task<BenchmarkRunResult?> TryLoadFullRunAsync(string jsonPath, CancellationToken ct)
    {
        try
        {
            var raw = await File.ReadAllTextAsync(jsonPath, Encoding.UTF8, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<BenchmarkRunResult>(raw, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
