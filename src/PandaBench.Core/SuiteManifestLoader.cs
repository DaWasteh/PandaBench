using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

public sealed class SuiteManifest
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("version")] public string Version { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("scoringWeights")] public Dictionary<string, double> ScoringWeights { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("weightRatio")] public string WeightRatio { get; init; } = string.Empty;
    [JsonPropertyName("counts")] public SuiteCountsSpec Counts { get; init; } = new();
    [JsonPropertyName("pillars")] public List<SuitePillarManifestEntry> Pillars { get; init; } = [];
}

public sealed class SuiteCountsSpec
{
    [JsonPropertyName("fullTasks")] public int FullTasks { get; init; }
    [JsonPropertyName("quickTasks")] public int QuickTasks { get; init; }
    [JsonPropertyName("byPillar")] public Dictionary<string, SuitePillarCountSpec> ByPillar { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SuitePillarCountSpec
{
    [JsonPropertyName("full")] public int Full { get; init; }
    [JsonPropertyName("quick")] public int Quick { get; init; }
    [JsonPropertyName("optionalAnchorTasks")] public int? OptionalAnchorTasks { get; init; }
}

public sealed class SuitePillarManifestEntry
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("weight")] public double Weight { get; init; }
    [JsonPropertyName("specPath")] public string SpecPath { get; init; } = string.Empty;
    [JsonPropertyName("sha256")] public string Sha256 { get; init; } = string.Empty;
    [JsonPropertyName("fullCount")] public int FullCount { get; init; }
    [JsonPropertyName("quickCount")] public int QuickCount { get; init; }
    [JsonPropertyName("optionalAnchorCount")] public int? OptionalAnchorCount { get; init; }
}

public sealed class CodeHybridSpec
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("suite")] public string Suite { get; init; } = string.Empty;
    [JsonPropertyName("pillar")] public string Pillar { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("executionConventions")] public Dictionary<string, CodeExecutionConvention> ExecutionConventions { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("tasks")] public List<CodeHybridTaskSpec> Tasks { get; init; } = [];
}

public sealed class CodeExecutionConvention
{
    [JsonPropertyName("candidateFile")] public string CandidateFile { get; init; } = string.Empty;
    [JsonPropertyName("testRunnerFile")] public string TestRunnerFile { get; init; } = string.Empty;
    [JsonPropertyName("projectFile")] public string? ProjectFile { get; init; }
    [JsonPropertyName("targetFramework")] public string? TargetFramework { get; init; }
    [JsonPropertyName("compileCommand")] public List<string>? CompileCommand { get; init; }
    [JsonPropertyName("fallbackCompileCommand")] public List<string>? FallbackCompileCommand { get; init; }
    [JsonPropertyName("runCommand")] public List<string> RunCommand { get; init; } = [];
}

public sealed class CodeHybridTaskSpec
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("mode")] public string Mode { get; init; } = string.Empty;
    [JsonPropertyName("language")] public string Language { get; init; } = string.Empty;
    [JsonPropertyName("tier")] public string Tier { get; init; } = "T1";
    [JsonPropertyName("quickSubset")] public bool QuickSubset { get; init; }
    [JsonPropertyName("timeoutMs")] public int TimeoutMs { get; init; }
    [JsonPropertyName("maxAttempts")] public int MaxAttempts { get; init; }
    [JsonPropertyName("candidateFileName")] public string CandidateFileName { get; init; } = string.Empty;
    [JsonPropertyName("testRunnerFileName")] public string TestRunnerFileName { get; init; } = string.Empty;
    [JsonPropertyName("specification")] public string Specification { get; init; } = string.Empty;
    [JsonPropertyName("starterCode")] public string StarterCode { get; init; } = string.Empty;
    [JsonPropertyName("publicTests")] public string PublicTests { get; init; } = string.Empty;
    [JsonPropertyName("hiddenTests")] public string HiddenTests { get; init; } = string.Empty;
    [JsonPropertyName("referenceSolution")] public string ReferenceSolution { get; init; } = string.Empty;
}

public sealed class RulerSpec
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("suite")] public string Suite { get; init; } = string.Empty;
    [JsonPropertyName("pillar")] public string Pillar { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("tiers")] public RulerTiersSpec Tiers { get; init; } = new();
    [JsonPropertyName("deterministicSeeding")] public RulerSeedingSpec DeterministicSeeding { get; init; } = new();
    [JsonPropertyName("families")] public List<RulerFamilySpec> Families { get; init; } = [];
    [JsonPropertyName("corpusDomains")] public Dictionary<string, List<string>> CorpusDomains { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("taskMatrix")] public List<RulerTaskEntry> TaskMatrix { get; init; } = [];
}

public sealed class RulerTiersSpec
{
    [JsonPropertyName("allTiers")] public List<int> AllTiers { get; init; } = [];
    [JsonPropertyName("optionalAnchorTiers")] public List<int> OptionalAnchorTiers { get; init; } = [];
    [JsonPropertyName("defaultActiveTiers")] public List<int> DefaultActiveTiers { get; init; } = [];
    [JsonPropertyName("quickTiers")] public List<int> QuickTiers { get; init; } = [];
    [JsonPropertyName("headroomTokens")] public int HeadroomTokens { get; init; } = BenchmarkDefaults.DefaultRulerHeadroomTokens;
    [JsonPropertyName("tokenEstimation")] public RulerTokenEstimationSpec TokenEstimation { get; init; } = new();
}

public sealed class RulerTokenEstimationSpec
{
    [JsonPropertyName("charsPerTokenApprox")] public double CharsPerTokenApprox { get; init; } = 3.8;
    [JsonPropertyName("safetyMarginTokens")] public int SafetyMarginTokens { get; init; } = 256;
    [JsonPropertyName("note")] public string Note { get; init; } = string.Empty;
}

public sealed class RulerSeedingSpec
{
    [JsonPropertyName("prng")] public string Prng { get; init; } = string.Empty;
    [JsonPropertyName("seedFormula")] public string SeedFormula { get; init; } = string.Empty;
    [JsonPropertyName("baseSeed")] public long BaseSeed { get; init; }
}

public sealed class RulerFamilySpec
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("params")] public RulerFamilyParamsSpec Params { get; init; } = new();
    [JsonPropertyName("promptTemplate")] public string PromptTemplate { get; init; } = string.Empty;
    [JsonPropertyName("scoring")] public RulerScoringSpec Scoring { get; init; } = new();
}

public sealed class RulerFamilyParamsSpec
{
    // MK-NIAH
    [JsonPropertyName("targetKeyCount")] public int? TargetKeyCount { get; init; }
    [JsonPropertyName("targetDepths")] public List<double>? TargetDepths { get; init; }
    [JsonPropertyName("decoyCount")] public int? DecoyCount { get; init; }
    [JsonPropertyName("decoyCountByTier")] public Dictionary<string, int>? DecoyCountByTier { get; init; }
    [JsonPropertyName("decoyEditDistance")] public int? DecoyEditDistance { get; init; }
    [JsonPropertyName("needleTemplate")] public string? NeedleTemplate { get; init; }
    [JsonPropertyName("decoyTemplate")] public string? DecoyTemplate { get; init; }
    [JsonPropertyName("keyAlphabet")] public string? KeyAlphabet { get; init; }
    [JsonPropertyName("keyPattern")] public string? KeyPattern { get; init; }
    [JsonPropertyName("valuePattern")] public string? ValuePattern { get; init; }

    // MV-HOP
    [JsonPropertyName("hops")] public int? Hops { get; init; }
    [JsonPropertyName("targetChainDepthOrder")] public List<double>? TargetChainDepthOrder { get; init; }
    [JsonPropertyName("decoyChainCount")] public int? DecoyChainCount { get; init; }
    [JsonPropertyName("decoyChainCountByTier")] public Dictionary<string, int>? DecoyChainCountByTier { get; init; }
    [JsonPropertyName("decoyHops")] public int? DecoyHops { get; init; }
    [JsonPropertyName("assignmentTemplates")] public List<string>? AssignmentTemplates { get; init; }
    [JsonPropertyName("variablePrefix")] public string? VariablePrefix { get; init; }
    [JsonPropertyName("terminalPrefix")] public string? TerminalPrefix { get; init; }

    // FREQ-AGG
    [JsonPropertyName("targetCodeCount")] public int? TargetCodeCount { get; init; }
    [JsonPropertyName("zipfExponent")] public double? ZipfExponent { get; init; }
    [JsonPropertyName("totalTargetMentionsByTier")] public Dictionary<string, int>? TotalTargetMentionsByTier { get; init; }
    [JsonPropertyName("topK")] public int? TopK { get; init; }
    [JsonPropertyName("telemetryCodes")] public List<string>? TelemetryCodes { get; init; }
    [JsonPropertyName("mentionTemplates")] public List<string>? MentionTemplates { get; init; }

    // QA-SYNTH
    [JsonPropertyName("documentDepths")] public List<double>? DocumentDepths { get; init; }
    [JsonPropertyName("scenarios")] public List<RulerQaScenario>? Scenarios { get; init; }
}

public sealed class RulerQaScenario
{
    [JsonPropertyName("scenarioId")] public string ScenarioId { get; init; } = string.Empty;
    [JsonPropertyName("tiers")] public List<int> Tiers { get; init; } = [];
    [JsonPropertyName("documents")] public List<RulerQaDocument> Documents { get; init; } = [];
    [JsonPropertyName("decoyNotes")] public List<string> DecoyNotes { get; init; } = [];
    [JsonPropertyName("question")] public string Question { get; init; } = string.Empty;
    [JsonPropertyName("expectedAnswer")] public long ExpectedAnswer { get; init; }
    [JsonPropertyName("derivation")] public string Derivation { get; init; } = string.Empty;
}

public sealed class RulerQaDocument
{
    [JsonPropertyName("depth")] public double Depth { get; init; }
    [JsonPropertyName("docId")] public string DocId { get; init; } = string.Empty;
    [JsonPropertyName("text")] public string Text { get; init; } = string.Empty;
}

public sealed class RulerScoringSpec
{
    [JsonPropertyName("metric")] public string Metric { get; init; } = string.Empty;
    [JsonPropertyName("strictJsonOutput")] public bool? StrictJsonOutput { get; init; }
    [JsonPropertyName("partialDiagnostic")] public string? PartialDiagnostic { get; init; }
    [JsonPropertyName("partialMetric")] public string? PartialMetric { get; init; }
}

public sealed class RulerTaskEntry
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("family")] public string Family { get; init; } = string.Empty;
    [JsonPropertyName("tierTokens")] public int TierTokens { get; init; }
    [JsonPropertyName("headroomTokens")] public int HeadroomTokens { get; init; }
    [JsonPropertyName("optionalAnchor")] public bool OptionalAnchor { get; init; }
    [JsonPropertyName("quickSubset")] public bool QuickSubset { get; init; }
    [JsonPropertyName("seed")] public long Seed { get; init; }
}

public sealed class BfclScenariosSpec
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("suite")] public string Suite { get; init; } = string.Empty;
    [JsonPropertyName("pillar")] public string Pillar { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("domains")] public List<string> Domains { get; init; } = [];
    [JsonPropertyName("categories")] public List<BfclCategorySpec> Categories { get; init; } = [];
    [JsonPropertyName("scenarios")] public List<BfclScenarioSpec> Scenarios { get; init; } = [];
}

public sealed class BfclCategorySpec
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("count")] public int Count { get; init; }
}

public sealed class BfclScenarioSpec
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("category")] public string Category { get; init; } = string.Empty;
    [JsonPropertyName("categoryName")] public string CategoryName { get; init; } = string.Empty;
    [JsonPropertyName("domain")] public string Domain { get; init; } = string.Empty;
    [JsonPropertyName("quickSubset")] public bool QuickSubset { get; init; }
    [JsonPropertyName("prompt")] public string Prompt { get; init; } = string.Empty;
    [JsonPropertyName("tools")] public List<BfclToolSpec> Tools { get; init; } = [];
    [JsonPropertyName("expectedCalls")] public List<BfclExpectedCall>? ExpectedCalls { get; init; }
    [JsonPropertyName("mustAbstain")] public bool MustAbstain { get; init; }
    [JsonPropertyName("abstentionReason")] public string? AbstentionReason { get; init; }
    [JsonPropertyName("missingRequiredFields")] public List<string>? MissingRequiredFields { get; init; }
    [JsonPropertyName("maxTurns")] public int? MaxTurns { get; init; }
    [JsonPropertyName("expectedOptimalCalls")] public int? ExpectedOptimalCalls { get; init; }
    [JsonPropertyName("injectedErrorCode")] public string? InjectedErrorCode { get; init; }
    [JsonPropertyName("initialSandboxState")] public JsonElement? InitialSandboxState { get; init; }
    [JsonPropertyName("expectedTurns")] public List<string>? ExpectedTurns { get; init; }
    [JsonPropertyName("expectedRecoverySequence")] public List<string>? ExpectedRecoverySequence { get; init; }
    [JsonPropertyName("expectedFinalStateAssertions")] public List<BfclStateAssertion>? ExpectedFinalStateAssertions { get; init; }
}

public sealed class BfclToolSpec
{
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("parameters")] public JsonElement Parameters { get; init; }

    public JsonElement ToOpenAiToolDefinition()
    {
        var payload = new
        {
            type = "function",
            function = new
            {
                name = Name,
                description = Description,
                parameters = Parameters
            }
        };
        return JsonSerializer.SerializeToElement(payload);
    }
}

public sealed class BfclExpectedCall
{
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("arguments")] public JsonElement Arguments { get; init; }
}

public sealed class BfclStateAssertion
{
    [JsonPropertyName("path")] public string Path { get; init; } = string.Empty;
    [JsonPropertyName("op")] public string Op { get; init; } = "eq";
    [JsonPropertyName("value")] public JsonElement Value { get; init; }
}

public sealed class OneShotManifest
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("suite")] public string Suite { get; init; } = string.Empty;
    [JsonPropertyName("pillar")] public string Pillar { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("tasks")] public List<OneShotTaskSpec> Tasks { get; init; } = [];
}

public sealed class OneShotTaskSpec
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("slug")] public string Slug { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("promptPath")] public string PromptPath { get; init; } = string.Empty;
    [JsonPropertyName("promptSha256")] public string PromptSha256 { get; init; } = string.Empty;
    [JsonPropertyName("artifactType")] public string ArtifactType { get; init; } = string.Empty;
    [JsonPropertyName("quickSubset")] public bool QuickSubset { get; init; }
    [JsonPropertyName("negativeConstraints")] public List<string> NegativeConstraints { get; init; } = [];
    [JsonPropertyName("rubricChecks")] public List<OneShotRubricCheck> RubricChecks { get; init; } = [];

    [JsonIgnore] public string PromptText { get; init; } = string.Empty;
}

public sealed class OneShotRubricCheck
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("weight")] public int Weight { get; init; }
    [JsonPropertyName("verificationMode")] public string VerificationMode { get; init; } = string.Empty;
    [JsonPropertyName("criteria")] public string Criteria { get; init; } = string.Empty;
}

public sealed class BidiPerturbSpec
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("suite")] public string Suite { get; init; } = string.Empty;
    [JsonPropertyName("pillar")] public string Pillar { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("domains")] public List<string> Domains { get; init; } = [];
    [JsonPropertyName("quartets")] public List<BidiQuartetSpec> Quartets { get; init; } = [];
}

public sealed class BidiQuartetSpec
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("domain")] public string Domain { get; init; } = string.Empty;
    [JsonPropertyName("tier")] public string Tier { get; init; } = "T1";
    [JsonPropertyName("quickSubset")] public bool QuickSubset { get; init; }
    [JsonPropertyName("answerType")] public string AnswerType { get; init; } = "int";
    [JsonPropertyName("fwdPrompt")] public string FwdPrompt { get; init; } = string.Empty;
    [JsonPropertyName("invPrompt")] public string InvPrompt { get; init; } = string.Empty;
    [JsonPropertyName("cfPrompt")] public string CfPrompt { get; init; } = string.Empty;
    [JsonPropertyName("isoPrompt")] public string IsoPrompt { get; init; } = string.Empty;
    [JsonPropertyName("expectedFwd")] public string ExpectedFwd { get; init; } = string.Empty;
    [JsonPropertyName("expectedInv")] public string ExpectedInv { get; init; } = string.Empty;
    [JsonPropertyName("expectedCf")] public string ExpectedCf { get; init; } = string.Empty;
    [JsonPropertyName("expectedIso")] public string ExpectedIso { get; init; } = string.Empty;
}

public sealed class AgenticManifest
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("suite")] public string Suite { get; init; } = string.Empty;
    [JsonPropertyName("pillar")] public string Pillar { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("tasks")] public List<AgenticTaskSpec> Tasks { get; init; } = [];
}

public sealed class AgenticTaskSpec
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("slug")] public string Slug { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("tier")] public string Tier { get; init; } = "T3";
    [JsonPropertyName("language")] public string Language { get; init; } = string.Empty;
    [JsonPropertyName("mode")] public string Mode { get; init; } = "single_agent";
    [JsonPropertyName("quickSubset")] public bool QuickSubset { get; init; } = true;
    [JsonPropertyName("maxTurns")] public int MaxTurns { get; init; } = 16;
    [JsonPropertyName("maxParallelWorkers")] public int MaxParallelWorkers { get; init; } = 1;
    [JsonPropertyName("commandTimeoutMs")] public int CommandTimeoutMs { get; init; } = 30_000;
    [JsonPropertyName("promptPath")] public string PromptPath { get; init; } = string.Empty;
    [JsonPropertyName("promptSha256")] public string PromptSha256 { get; init; } = string.Empty;
    [JsonPropertyName("starterFiles")] public Dictionary<string, string> StarterFiles { get; init; } = new(StringComparer.Ordinal);
    [JsonPropertyName("hiddenFiles")] public Dictionary<string, string> HiddenFiles { get; init; } = new(StringComparer.Ordinal);
    [JsonPropertyName("referenceFiles")] public Dictionary<string, string> ReferenceFiles { get; init; } = new(StringComparer.Ordinal);
    [JsonPropertyName("negativeConstraints")] public List<string> NegativeConstraints { get; init; } = [];
    [JsonPropertyName("rubricChecks")] public List<OneShotRubricCheck> RubricChecks { get; init; } = [];

    [JsonIgnore] public string PromptText { get; init; } = string.Empty;
}

public sealed class LoadedSuite
{
    public required string AssetRoot { get; init; }
    public required string ManifestSha256 { get; init; }
    public required SuiteManifest Manifest { get; init; }
    public required CodeHybridSpec CodeHybrid { get; init; }
    public required RulerSpec RulerCtx { get; init; }
    public required BfclScenariosSpec BfclTools { get; init; }
    public required OneShotManifest OneShotRepo { get; init; }
    public required BidiPerturbSpec BidiPerturb { get; init; }
    public required AgenticManifest AgenticHarness { get; init; }
    public IReadOnlyDictionary<string, string> OneShotPromptTexts { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> AgenticPromptTexts { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public int TotalFullTasks =>
        CodeHybrid.Tasks.Count
        + RulerCtx.TaskMatrix.Count
        + BfclTools.Scenarios.Count
        + OneShotRepo.Tasks.Count
        + BidiPerturb.Quartets.Count
        + AgenticHarness.Tasks.Count;

    public int TotalQuickTasks =>
        CodeHybrid.Tasks.Count(t => t.QuickSubset)
        + RulerCtx.TaskMatrix.Count(t => t.QuickSubset)
        + BfclTools.Scenarios.Count(s => s.QuickSubset)
        + OneShotRepo.Tasks.Count(t => t.QuickSubset)
        + BidiPerturb.Quartets.Count(q => q.QuickSubset)
        + AgenticHarness.Tasks.Count(t => t.QuickSubset);
}

public sealed class SuiteValidationResult
{
    public bool IsValid => Errors.Count == 0 && LoadedSuite is not null;
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
    public string ManifestSha256 { get; init; } = string.Empty;
    public LoadedSuite? LoadedSuite { get; init; }
}

/// <summary>
/// Loads and integrity-verifies the entire <c>pandabench-v1</c> benchmark suite manifest,
/// all 4 pillar spec files, and all OneShot prompt files against their SHA-256 digests.
/// </summary>
public static class SuiteManifestLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static SuiteValidationResult LoadAndValidate(string assetRoot)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(assetRoot))
        {
            return new SuiteValidationResult
            {
                Errors = ["Asset root path is empty."]
            };
        }

        string root;
        try
        {
            root = Path.GetFullPath(assetRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return new SuiteValidationResult
            {
                Errors = [$"Invalid asset root '{assetRoot}': {ex.Message}"]
            };
        }

        var manifestPath = Path.Combine(root, "benchmarks", BenchmarkDefaults.SuiteId, "suite_manifest.json");
        if (!File.Exists(manifestPath))
        {
            return new SuiteValidationResult
            {
                Errors = [$"Missing suite manifest at '{manifestPath}'."]
            };
        }

        var manifestBytes = File.ReadAllBytes(manifestPath);
        var manifestSha = ComputeSha256Hex(manifestBytes);
        SuiteManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<SuiteManifest>(manifestBytes, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new SuiteValidationResult
            {
                ManifestSha256 = manifestSha,
                Errors = [$"Failed to parse suite_manifest.json: {ex.Message}"]
            };
        }

        if (manifest is null)
        {
            return new SuiteValidationResult
            {
                ManifestSha256 = manifestSha,
                Errors = ["suite_manifest.json deserialized to null."]
            };
        }

        CodeHybridSpec? codeHybrid = null;
        RulerSpec? rulerCtx = null;
        BfclScenariosSpec? bfclTools = null;
        OneShotManifest? oneShotRepo = null;
        BidiPerturbSpec? bidiPerturb = null;
        AgenticManifest? agenticHarness = null;
        var promptTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var agenticPromptTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in manifest.Pillars)
        {
            var specFullPath = ResolveRelativeAssetPath(root, entry.SpecPath);
            if (specFullPath is null || !File.Exists(specFullPath))
            {
                errors.Add($"Missing spec file for pillar '{entry.Id}': '{entry.SpecPath}'.");
                continue;
            }

            var specBytes = File.ReadAllBytes(specFullPath);
            var actualSha = ComputeSha256Hex(specBytes);
            if (!string.Equals(actualSha, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"SHA-256 mismatch for '{entry.SpecPath}': expected {entry.Sha256}, actual {actualSha}.");
            }

            try
            {
                switch (entry.Id)
                {
                    case PillarId.CodeHybrid:
                        codeHybrid = JsonSerializer.Deserialize<CodeHybridSpec>(specBytes, JsonOptions);
                        if (codeHybrid is null)
                        {
                            errors.Add($"Deserialized null for '{entry.SpecPath}'.");
                        }
                        else
                        {
                            VerifyCounts(entry, codeHybrid.Tasks.Count, codeHybrid.Tasks.Count(t => t.QuickSubset), errors);
                        }
                        break;

                    case PillarId.RulerCtx:
                        rulerCtx = JsonSerializer.Deserialize<RulerSpec>(specBytes, JsonOptions);
                        if (rulerCtx is null)
                        {
                            errors.Add($"Deserialized null for '{entry.SpecPath}'.");
                        }
                        else
                        {
                            VerifyCounts(entry, rulerCtx.TaskMatrix.Count, rulerCtx.TaskMatrix.Count(t => t.QuickSubset), errors);
                        }
                        break;

                    case PillarId.BfclTools:
                        bfclTools = JsonSerializer.Deserialize<BfclScenariosSpec>(specBytes, JsonOptions);
                        if (bfclTools is null)
                        {
                            errors.Add($"Deserialized null for '{entry.SpecPath}'.");
                        }
                        else
                        {
                            VerifyCounts(entry, bfclTools.Scenarios.Count, bfclTools.Scenarios.Count(s => s.QuickSubset), errors);
                        }
                        break;

                    case PillarId.OneShotRepo:
                        oneShotRepo = JsonSerializer.Deserialize<OneShotManifest>(specBytes, JsonOptions);
                        if (oneShotRepo is null)
                        {
                            errors.Add($"Deserialized null for '{entry.SpecPath}'.");
                        }
                        else
                        {
                            VerifyCounts(entry, oneShotRepo.Tasks.Count, oneShotRepo.Tasks.Count(t => t.QuickSubset), errors);
                            var enrichedTasks = new List<OneShotTaskSpec>(oneShotRepo.Tasks.Count);
                            foreach (var task in oneShotRepo.Tasks)
                            {
                                var promptPath = ResolveRelativeAssetPath(root, task.PromptPath);
                                if (promptPath is null || !File.Exists(promptPath))
                                {
                                    errors.Add($"Missing OneShot prompt file for '{task.Id}': '{task.PromptPath}'.");
                                    enrichedTasks.Add(task);
                                    continue;
                                }

                                var promptBytes = File.ReadAllBytes(promptPath);
                                var promptSha = ComputeSha256Hex(promptBytes);
                                if (!string.Equals(promptSha, task.PromptSha256, StringComparison.OrdinalIgnoreCase))
                                {
                                    errors.Add($"SHA-256 mismatch for prompt '{task.PromptPath}': expected {task.PromptSha256}, actual {promptSha}.");
                                }

                                var promptText = Encoding.UTF8.GetString(promptBytes);
                                promptTexts[task.Id] = promptText;
                                enrichedTasks.Add(new OneShotTaskSpec
                                {
                                    Id = task.Id,
                                    Slug = task.Slug,
                                    Title = task.Title,
                                    PromptPath = task.PromptPath,
                                    PromptSha256 = task.PromptSha256,
                                    ArtifactType = task.ArtifactType,
                                    QuickSubset = task.QuickSubset,
                                    NegativeConstraints = task.NegativeConstraints,
                                    RubricChecks = task.RubricChecks,
                                    PromptText = promptText
                                });
                            }

                            oneShotRepo = new OneShotManifest
                            {
                                SchemaVersion = oneShotRepo.SchemaVersion,
                                Suite = oneShotRepo.Suite,
                                Pillar = oneShotRepo.Pillar,
                                Description = oneShotRepo.Description,
                                Tasks = enrichedTasks
                            };
                        }
                        break;

                    case PillarId.BidiPerturb:
                        bidiPerturb = JsonSerializer.Deserialize<BidiPerturbSpec>(specBytes, JsonOptions);
                        if (bidiPerturb is null)
                        {
                            errors.Add($"Deserialized null for '{entry.SpecPath}'.");
                        }
                        else
                        {
                            VerifyCounts(entry, bidiPerturb.Quartets.Count, bidiPerturb.Quartets.Count(q => q.QuickSubset), errors);
                            var promptSet = new HashSet<string>(StringComparer.Ordinal);
                            foreach (var q in bidiPerturb.Quartets)
                            {
                                if (string.IsNullOrWhiteSpace(q.Id) || string.IsNullOrWhiteSpace(q.Domain) || string.IsNullOrWhiteSpace(q.Tier))
                                {
                                    errors.Add($"BidiPerturb quartet has empty id/domain/tier in '{entry.SpecPath}'.");
                                    continue;
                                }

                                if (string.IsNullOrWhiteSpace(q.FwdPrompt)
                                    || string.IsNullOrWhiteSpace(q.InvPrompt)
                                    || string.IsNullOrWhiteSpace(q.CfPrompt)
                                    || string.IsNullOrWhiteSpace(q.IsoPrompt))
                                {
                                    errors.Add($"BidiPerturb quartet '{q.Id}' is missing one or more leg prompts.");
                                }

                                foreach (var p in new[] { q.FwdPrompt, q.InvPrompt, q.CfPrompt, q.IsoPrompt })
                                {
                                    if (!string.IsNullOrWhiteSpace(p) && !promptSet.Add(p))
                                    {
                                        errors.Add($"BidiPerturb quartet '{q.Id}' contains a duplicate prompt string across legs.");
                                    }
                                }

                                if (string.IsNullOrWhiteSpace(q.ExpectedFwd)
                                    || string.IsNullOrWhiteSpace(q.ExpectedInv)
                                    || string.IsNullOrWhiteSpace(q.ExpectedCf)
                                    || string.IsNullOrWhiteSpace(q.ExpectedIso))
                                {
                                    errors.Add($"BidiPerturb quartet '{q.Id}' is missing expected answer(s).");
                                }
                                else if (string.Equals(q.ExpectedCf.Trim(), q.ExpectedFwd.Trim(), StringComparison.OrdinalIgnoreCase))
                                {
                                    errors.Add($"BidiPerturb quartet '{q.Id}' counterfactual expected answer equals canonical expectedFwd ('{q.ExpectedFwd}').");
                                }
                            }
                        }
                        break;

                    case PillarId.AgenticHarness:
                        agenticHarness = JsonSerializer.Deserialize<AgenticManifest>(specBytes, JsonOptions);
                        if (agenticHarness is null)
                        {
                            errors.Add($"Deserialized null for '{entry.SpecPath}'.");
                        }
                        else
                        {
                            VerifyCounts(entry, agenticHarness.Tasks.Count, agenticHarness.Tasks.Count(t => t.QuickSubset), errors);
                            var enrichedAgenticTasks = new List<AgenticTaskSpec>(agenticHarness.Tasks.Count);
                            foreach (var task in agenticHarness.Tasks)
                            {
                                var promptPath = ResolveRelativeAssetPath(root, task.PromptPath);
                                if (promptPath is null || !File.Exists(promptPath))
                                {
                                    errors.Add($"Missing AgenticHarness prompt file for '{task.Id}': '{task.PromptPath}'.");
                                    enrichedAgenticTasks.Add(task);
                                    continue;
                                }

                                var promptBytes = File.ReadAllBytes(promptPath);
                                var promptSha = ComputeSha256Hex(promptBytes);
                                if (!string.Equals(promptSha, task.PromptSha256, StringComparison.OrdinalIgnoreCase))
                                {
                                    errors.Add($"SHA-256 mismatch for prompt '{task.PromptPath}': expected {task.PromptSha256}, actual {promptSha}.");
                                }

                                var promptText = Encoding.UTF8.GetString(promptBytes);
                                agenticPromptTexts[task.Id] = promptText;
                                enrichedAgenticTasks.Add(new AgenticTaskSpec
                                {
                                    Id = task.Id,
                                    Slug = task.Slug,
                                    Title = task.Title,
                                    Tier = task.Tier,
                                    Language = task.Language,
                                    Mode = task.Mode,
                                    QuickSubset = task.QuickSubset,
                                    MaxTurns = task.MaxTurns,
                                    MaxParallelWorkers = task.MaxParallelWorkers,
                                    CommandTimeoutMs = task.CommandTimeoutMs,
                                    PromptPath = task.PromptPath,
                                    PromptSha256 = task.PromptSha256,
                                    StarterFiles = task.StarterFiles,
                                    HiddenFiles = task.HiddenFiles,
                                    ReferenceFiles = task.ReferenceFiles,
                                    NegativeConstraints = task.NegativeConstraints,
                                    RubricChecks = task.RubricChecks,
                                    PromptText = promptText
                                });
                            }

                            agenticHarness = new AgenticManifest
                            {
                                SchemaVersion = agenticHarness.SchemaVersion,
                                Suite = agenticHarness.Suite,
                                Pillar = agenticHarness.Pillar,
                                Description = agenticHarness.Description,
                                Tasks = enrichedAgenticTasks
                            };
                        }
                        break;

                    default:
                        errors.Add($"Unknown pillar id '{entry.Id}' in suite_manifest.json.");
                        break;
                }
            }
            catch (JsonException ex)
            {
                errors.Add($"JSON parse error in '{entry.SpecPath}': {ex.Message}");
            }
        }

        if (codeHybrid is null) errors.Add("Missing or unloaded 'code_hybrid' pillar spec.");
        if (rulerCtx is null) errors.Add("Missing or unloaded 'ruler_ctx' pillar spec.");
        if (bfclTools is null) errors.Add("Missing or unloaded 'bfcl_tools' pillar spec.");
        if (oneShotRepo is null) errors.Add("Missing or unloaded 'oneshot_repo' pillar spec.");
        if (bidiPerturb is null) errors.Add("Missing or unloaded 'bidi_perturb' pillar spec.");
        if (agenticHarness is null) errors.Add("Missing or unloaded 'agentic_harness' pillar spec.");

        LoadedSuite? loadedSuite = null;
        if (codeHybrid is not null && rulerCtx is not null && bfclTools is not null && oneShotRepo is not null && bidiPerturb is not null && agenticHarness is not null)
        {
            loadedSuite = new LoadedSuite
            {
                AssetRoot = root,
                ManifestSha256 = manifestSha,
                Manifest = manifest,
                CodeHybrid = codeHybrid,
                RulerCtx = rulerCtx,
                BfclTools = bfclTools,
                OneShotRepo = oneShotRepo,
                BidiPerturb = bidiPerturb,
                AgenticHarness = agenticHarness,
                OneShotPromptTexts = promptTexts,
                AgenticPromptTexts = agenticPromptTexts
            };

            if (loadedSuite.TotalFullTasks != manifest.Counts.FullTasks)
            {
                errors.Add($"Total full task count mismatch: manifest={manifest.Counts.FullTasks}, actual={loadedSuite.TotalFullTasks}.");
            }

            if (loadedSuite.TotalQuickTasks != manifest.Counts.QuickTasks)
            {
                errors.Add($"Total quick task count mismatch: manifest={manifest.Counts.QuickTasks}, actual={loadedSuite.TotalQuickTasks}.");
            }
        }

        return new SuiteValidationResult
        {
            ManifestSha256 = manifestSha,
            Errors = errors,
            LoadedSuite = errors.Count == 0 ? loadedSuite : null
        };
    }

    public static LoadedSuite LoadOrThrow(string assetRoot)
    {
        var result = LoadAndValidate(assetRoot);
        if (!result.IsValid || result.LoadedSuite is null)
        {
            throw new InvalidDataException($"Suite validation failed for '{assetRoot}': {string.Join(" | ", result.Errors)}");
        }

        return result.LoadedSuite;
    }

    public static string ComputeSha256Hex(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private static void VerifyCounts(SuitePillarManifestEntry entry, int actualFull, int actualQuick, List<string> errors)
    {
        if (actualFull != entry.FullCount)
        {
            errors.Add($"Pillar '{entry.Id}' fullCount mismatch: manifest={entry.FullCount}, actual={actualFull}.");
        }

        if (actualQuick != entry.QuickCount)
        {
            errors.Add($"Pillar '{entry.Id}' quickCount mismatch: manifest={entry.QuickCount}, actual={actualQuick}.");
        }
    }

    private static string? ResolveRelativeAssetPath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            return null;
        }

        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, normalized));
        var rootWithSep = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(rootWithSep, comparison) ? full : null;
    }
}
