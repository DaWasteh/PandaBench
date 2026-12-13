using System.Globalization;
using System.Text;

namespace PandaBench.Core;

public sealed record RulerTokenCalibration(
    double TokensPerChar,
    double AvgCorpusLineChars,
    double AvgCorpusLineTokens,
    string Mode);

public sealed record RulerGeneratedTask(
    RulerTaskEntry Task,
    string SystemPrompt,
    string UserPrompt,
    int EstimatedPromptTokens,
    int? MeasuredTokenCount,
    int SafeTierBudgetTokens,
    string TokenCalibrationMode,
    IReadOnlyList<string>? MkNiahOrderedKeys = null,
    IReadOnlyDictionary<string, string>? MkNiahExpectedMap = null,
    string? MvHopRootVar = null,
    IReadOnlyList<string>? MvHopExpectedChain = null,
    string? MvHopExpectedTerminal = null,
    IReadOnlyList<string>? FreqAggExpectedTop3 = null,
    IReadOnlyDictionary<string, int>? FreqAggExpectedCounts = null,
    RulerQaScenario? QaScenario = null);

/// <summary>
/// Deterministic RULER long-context generator (32K to 512K tokens) using SplitMix64 + FNV-1a,
/// single-call O(1) per-model token calibration, and strict prompt-budget enforcement.
/// </summary>
public static class RulerGenerator
{
    private const string DefaultKeyAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static ulong Fnv1a64(string value)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        var hash = offsetBasis;
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= prime;
        }

        return hash;
    }

    public static ulong ComputeSeed(RulerSpec spec, string familyId, int tierTokens, int? runSeed = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var baseSeed = unchecked((ulong)spec.DeterministicSeeding.BaseSeed);
        var derived = baseSeed ^ Fnv1a64($"{familyId}:{tierTokens}");
        if (runSeed is int rs && rs != BenchmarkDefaults.DefaultSeed)
        {
            derived ^= unchecked((ulong)rs) * 0x9E3779B97F4A7C15UL;
        }

        return derived;
    }

    public static async Task<RulerTokenCalibration> CalibrateTokensAsync(
        RulerSpec spec,
        LlamaCppClient? client = null,
        string? serverUrl = null,
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var corpusLines = BuildFormattedCorpusPool(spec);
        var sampleBuilder = new StringBuilder(4_500);
        for (var i = 0; i < Math.Min(16, corpusLines.Count); i++)
        {
            sampleBuilder.Append("[DOC-").Append((i + 1).ToString("D5", CultureInfo.InvariantCulture)).Append("] ");
            sampleBuilder.AppendLine(corpusLines[i]);
        }

        sampleBuilder.AppendLine("[AUDIT-RECORD 0001] Key identifier `OMNI-AB12-CD34` resolves strictly to verification token `VAL-EF56-GH78`.");
        sampleBuilder.AppendLine("[BINDING-LOG] Rebind `REG_NODE_A1B2C3` <- `REG_NODE_D4E5F6` under epoch checkpoint.");
        sampleBuilder.AppendLine("[TELEMETRY-FRAME] Emitted status code `TLM-SIGMA-01` during sliding window flush.");

        var sample = sampleBuilder.ToString();
        var avgCorpusLineChars = corpusLines.Count > 0
            ? corpusLines.Average(s => s.Length + 13) // "[DOC-00001] " + "\n"
            : 240.0;

        if (client is not null && !string.IsNullOrWhiteSpace(serverUrl) && !string.IsNullOrWhiteSpace(model))
        {
            try
            {
                using var shortCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                shortCts.CancelAfter(TimeSpan.FromSeconds(10));
                var measured = await client.CountTokensAsync(serverUrl, model, sample, shortCts.Token).ConfigureAwait(false);
                if (measured is > 0)
                {
                    var tpc = (double)measured.Value / sample.Length;
                    return new RulerTokenCalibration(
                        TokensPerChar: tpc,
                        AvgCorpusLineChars: avgCorpusLineChars,
                        AvgCorpusLineTokens: tpc * avgCorpusLineChars,
                        Mode: "exact_tokenize");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Graceful fallback to charsPerTokenApprox when /tokenize is unavailable.
            }
        }

        var charsPerToken = spec.Tiers.TokenEstimation.CharsPerTokenApprox > 0
            ? spec.Tiers.TokenEstimation.CharsPerTokenApprox
            : 3.8;
        var estTpc = 1.0 / charsPerToken;
        return new RulerTokenCalibration(
            TokensPerChar: estTpc,
            AvgCorpusLineChars: avgCorpusLineChars,
            AvgCorpusLineTokens: estTpc * avgCorpusLineChars,
            Mode: "estimated");
    }

    public static async Task<RulerGeneratedTask> GenerateTaskAsync(
        RulerSpec spec,
        RulerTaskEntry task,
        RulerTokenCalibration calibration,
        int? effectiveMaxContextSize = null,
        int? headroomTokensOverride = null,
        int? runSeed = null,
        LlamaCppClient? client = null,
        string? serverUrl = null,
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(calibration);

        var family = spec.Families.FirstOrDefault(f => string.Equals(f.Id, task.Family, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"Unknown RULER family '{task.Family}'.");

        var headroom = headroomTokensOverride is > 0
            ? headroomTokensOverride.Value
            : (task.HeadroomTokens > 0 ? task.HeadroomTokens : spec.Tiers.HeadroomTokens);
        var safetyMargin = Math.Max(0, spec.Tiers.TokenEstimation.SafetyMarginTokens);
        var ceiling = effectiveMaxContextSize is > 0
            ? Math.Min(task.TierTokens, effectiveMaxContextSize.Value)
            : task.TierTokens;
        var safeTierBudget = Math.Max(1_024, ceiling - headroom - safetyMargin);

        var seed = ComputeSeed(spec, task.Family, task.TierTokens, runSeed);
        var rng = new SplitMix64(seed);
        var corpusPool = BuildFormattedCorpusPool(spec);

        var systemPrompt = "You are a precise long-context information retrieval and synthesis engine. "
                           + "Read the entire document archive carefully and reply with ONLY valid JSON matching the exact requested schema.";

        var planted = new List<PlantedLine>();
        string instructionHeader;
        List<string>? mkOrderedKeys = null;
        Dictionary<string, string>? mkExpected = null;
        string? mvRoot = null;
        List<string>? mvChain = null;
        string? mvTerminal = null;
        List<string>? fqTop3 = null;
        Dictionary<string, int>? fqCounts = null;
        RulerQaScenario? qaScenario = null;

        switch (family.Id.ToUpperInvariant())
        {
            case "MK-NIAH":
                (instructionHeader, mkOrderedKeys, mkExpected) = BuildMkNiahItems(family, task.TierTokens, ref rng, planted);
                break;

            case "MV-HOP":
                (instructionHeader, mvRoot, mvChain, mvTerminal) = BuildMvHopItems(family, task.TierTokens, ref rng, planted);
                break;

            case "FREQ-AGG":
                (instructionHeader, fqTop3, fqCounts) = BuildFreqAggItems(family, task.TierTokens, ref rng, planted);
                break;

            case "QA-SYNTH":
                (instructionHeader, qaScenario) = BuildQaSynthItems(family, task.TierTokens, ref rng, planted);
                break;

            default:
                throw new InvalidDataException($"Unsupported RULER family '{family.Id}'.");
        }

        const string archiveBegin = "\n\n--- BEGIN TECHNICAL ARCHIVE ---\n";
        const string archiveEnd = "\n--- END TECHNICAL ARCHIVE ---\n\nReturn ONLY the valid JSON object now.";

        var prompt = AssembleWithinBudget(
            instructionHeader,
            archiveBegin,
            archiveEnd,
            planted,
            corpusPool,
            calibration,
            systemPrompt.Length,
            safeTierBudget,
            ref rng,
            out var estimatedTokens);

        int? measuredTokens = null;
        if (task.TierTokens <= 65_536
            && string.Equals(calibration.Mode, "exact_tokenize", StringComparison.Ordinal)
            && client is not null
            && !string.IsNullOrWhiteSpace(serverUrl)
            && !string.IsNullOrWhiteSpace(model))
        {
            try
            {
                using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                checkCts.CancelAfter(TimeSpan.FromSeconds(10));
                measuredTokens = await client.CountTokensAsync(serverUrl, model, systemPrompt + "\n" + prompt, checkCts.Token).ConfigureAwait(false);
                if (measuredTokens is int exactCount && exactCount > safeTierBudget)
                {
                    var ratio = (double)safeTierBudget / exactCount;
                    var tighterBudget = Math.Max(1_024, (int)Math.Floor(safeTierBudget * ratio * 0.96));
                    prompt = AssembleWithinBudget(
                        instructionHeader,
                        archiveBegin,
                        archiveEnd,
                        planted,
                        corpusPool,
                        calibration,
                        systemPrompt.Length,
                        tighterBudget,
                        ref rng,
                        out estimatedTokens);
                    measuredTokens = await client.CountTokensAsync(serverUrl, model, systemPrompt + "\n" + prompt, checkCts.Token).ConfigureAwait(false)
                        ?? measuredTokens;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Best-effort single /tokenize check only.
            }
        }

        return new RulerGeneratedTask(
            Task: task,
            SystemPrompt: systemPrompt,
            UserPrompt: prompt,
            EstimatedPromptTokens: estimatedTokens,
            MeasuredTokenCount: measuredTokens,
            SafeTierBudgetTokens: safeTierBudget,
            TokenCalibrationMode: calibration.Mode,
            MkNiahOrderedKeys: mkOrderedKeys,
            MkNiahExpectedMap: mkExpected,
            MvHopRootVar: mvRoot,
            MvHopExpectedChain: mvChain,
            MvHopExpectedTerminal: mvTerminal,
            FreqAggExpectedTop3: fqTop3,
            FreqAggExpectedCounts: fqCounts,
            QaScenario: qaScenario);
    }

    public static RulerGeneratedTask GenerateTask(
        RulerSpec spec,
        RulerTaskEntry task,
        RulerTokenCalibration? calibration = null,
        int? effectiveMaxContextSize = null,
        int? headroomTokensOverride = null,
        int? runSeed = null)
    {
        calibration ??= CreateEstimatedCalibration(spec);
        return GenerateTaskAsync(
            spec,
            task,
            calibration,
            effectiveMaxContextSize,
            headroomTokensOverride,
            runSeed).GetAwaiter().GetResult();
    }

    public static RulerTokenCalibration CreateEstimatedCalibration(RulerSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var corpusLines = BuildFormattedCorpusPool(spec);
        var avgCorpusLineChars = corpusLines.Count > 0 ? corpusLines.Average(s => s.Length + 13) : 240.0;
        var charsPerToken = spec.Tiers.TokenEstimation.CharsPerTokenApprox > 0
            ? spec.Tiers.TokenEstimation.CharsPerTokenApprox
            : 3.8;
        var tpc = 1.0 / charsPerToken;
        return new RulerTokenCalibration(tpc, avgCorpusLineChars, tpc * avgCorpusLineChars, "estimated");
    }

    private readonly record struct PlantedLine(double Depth, string Text);

    private static (string Header, List<string> OrderedKeys, Dictionary<string, string> Expected) BuildMkNiahItems(
        RulerFamilySpec family,
        int tierTokens,
        ref SplitMix64 rng,
        List<PlantedLine> planted)
    {
        var alphabet = string.IsNullOrEmpty(family.Params.KeyAlphabet) ? DefaultKeyAlphabet : family.Params.KeyAlphabet;
        var depths = family.Params.TargetDepths is { Count: > 0 } d ? d : [0.12, 0.37, 0.63, 0.88];
        var targetCount = family.Params.TargetKeyCount ?? depths.Count;
        var decoyCount = LookupTierInt(family.Params.DecoyCountByTier, tierTokens, family.Params.DecoyCount ?? 120);

        var needleTemplate = string.IsNullOrEmpty(family.Params.NeedleTemplate)
            ? "[AUDIT-RECORD {index}] Key identifier `{key}` resolves strictly to verification token `{value}`."
            : family.Params.NeedleTemplate;
        var decoyTemplate = string.IsNullOrEmpty(family.Params.DecoyTemplate)
            ? "[AUDIT-RECORD {index}] Key identifier `{decoyKey}` resolves strictly to verification token `{decoyValue}`."
            : family.Params.DecoyTemplate;

        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        var targetKeys = new List<string>(targetCount);
        var targetValues = new List<string>(targetCount);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < targetCount; i++)
        {
            string key;
            do
            {
                key = $"OMNI-{rng.NextToken(alphabet, 4)}-{rng.NextToken(alphabet, 4)}";
            } while (!usedKeys.Add(key));

            var val = $"VAL-{rng.NextToken(alphabet, 4)}-{rng.NextToken(alphabet, 4)}";
            targetKeys.Add(key);
            targetValues.Add(val);
            expected[key] = val;
        }

        var rawRecords = new List<(double Depth, bool IsTarget, string Key, string Value)>(targetCount + decoyCount);
        for (var i = 0; i < targetCount; i++)
        {
            rawRecords.Add((depths[i % depths.Count], true, targetKeys[i], targetValues[i]));
        }

        for (var dIdx = 0; dIdx < decoyCount; dIdx++)
        {
            var baseTarget = targetKeys[dIdx % targetCount];
            var decoyKey = MutateOneChar(baseTarget, alphabet, usedKeys, ref rng);
            var decoyValue = $"VAL-{rng.NextToken(alphabet, 4)}-{rng.NextToken(alphabet, 4)}";
            while (string.Equals(decoyValue, targetValues[dIdx % targetCount], StringComparison.Ordinal))
            {
                decoyValue = $"VAL-{rng.NextToken(alphabet, 4)}-{rng.NextToken(alphabet, 4)}";
            }

            rawRecords.Add((rng.NextUnitDouble(0.01, 0.99), false, decoyKey, decoyValue));
        }

        rawRecords.Sort(static (a, b) => a.Depth.CompareTo(b.Depth));
        for (var idx = 0; idx < rawRecords.Count; idx++)
        {
            var rec = rawRecords[idx];
            var recordNumber = (idx + 1).ToString("D4", CultureInfo.InvariantCulture);
            var line = rec.IsTarget
                ? needleTemplate
                    .Replace("{index}", recordNumber, StringComparison.Ordinal)
                    .Replace("{key}", rec.Key, StringComparison.Ordinal)
                    .Replace("{value}", rec.Value, StringComparison.Ordinal)
                : decoyTemplate
                    .Replace("{index}", recordNumber, StringComparison.Ordinal)
                    .Replace("{decoyKey}", rec.Key, StringComparison.Ordinal)
                    .Replace("{decoyValue}", rec.Value, StringComparison.Ordinal);

            planted.Add(new PlantedLine(rec.Depth, line));
        }

        var header = family.PromptTemplate.Replace("{targetKeysCsv}", string.Join(", ", targetKeys), StringComparison.Ordinal);
        return (header, targetKeys, expected);
    }

    private static string MutateOneChar(string key, string alphabet, HashSet<string> usedKeys, ref SplitMix64 rng)
    {
        // Format: OMNI-XXXX-YYYY (mutable positions 5..8 and 10..13).
        Span<int> positions = stackalloc int[8] { 5, 6, 7, 8, 10, 11, 12, 13 };
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var chars = key.ToCharArray();
            var pos = positions[rng.NextInt(positions.Length)];
            var oldChar = chars[pos];
            var newChar = alphabet[rng.NextInt(alphabet.Length)];
            if (newChar == oldChar)
            {
                newChar = alphabet[(alphabet.IndexOf(oldChar) + 1) % alphabet.Length];
            }

            chars[pos] = newChar;
            var candidate = new string(chars);
            if (usedKeys.Add(candidate))
            {
                return candidate;
            }
        }

        // Deterministic exhaustive fallback if random probes collide.
        foreach (var pos in positions)
        {
            var chars = key.ToCharArray();
            foreach (var ch in alphabet)
            {
                if (ch == key[pos]) continue;
                chars[pos] = ch;
                var candidate = new string(chars);
                if (usedKeys.Add(candidate))
                {
                    return candidate;
                }
            }
        }

        return key;
    }

    private static (string Header, string RootVar, List<string> ExpectedChain, string ExpectedTerminal) BuildMvHopItems(
        RulerFamilySpec family,
        int tierTokens,
        ref SplitMix64 rng,
        List<PlantedLine> planted)
    {
        const string varAlphabet = DefaultKeyAlphabet;
        var varPrefix = string.IsNullOrEmpty(family.Params.VariablePrefix) ? "REG_NODE_" : family.Params.VariablePrefix;
        var termPrefix = string.IsNullOrEmpty(family.Params.TerminalPrefix) ? "QUORUM_SIG_" : family.Params.TerminalPrefix;
        var hops = family.Params.Hops ?? 4;
        var depthOrder = family.Params.TargetChainDepthOrder is { Count: >= 4 } ord
            ? ord
            : [0.58, 0.31, 0.78, 0.15];
        var decoyChains = LookupTierInt(family.Params.DecoyChainCountByTier, tierTokens, family.Params.DecoyChainCount ?? 15);
        var decoyHops = family.Params.DecoyHops ?? hops;

        var templates = family.Params.AssignmentTemplates is { Count: >= 3 } tmpl
            ? tmpl
            : [
                "[BINDING-LOG] Register `{lhs}` is initialized to literal constant `{rhs}`.",
                "[BINDING-LOG] Register `{lhs}` aliases and mirrors the current value of `{rhs}`.",
                "[BINDING-LOG] Rebind `{lhs}` <- `{rhs}` under epoch checkpoint."
            ];

        var usedSymbols = new HashSet<string>(StringComparer.Ordinal);
        static string NextSymbol(ref SplitMix64 r, HashSet<string> used, string prefix, string alphabet, int len)
        {
            string sym;
            do
            {
                sym = $"{prefix}{r.NextToken(alphabet, len)}";
            } while (!used.Add(sym));
            return sym;
        }

        var chainVars = new List<string>(hops);
        for (var i = 0; i < hops; i++)
        {
            chainVars.Add(NextSymbol(ref rng, usedSymbols, varPrefix, varAlphabet, 6));
        }

        var terminal = NextSymbol(ref rng, usedSymbols, termPrefix, varAlphabet, 8);
        var rootVar = chainVars[0];
        var expectedChain = new List<string>(hops);

        // Hop 0..hops-2: var[i] <- var[i+1]; Hop hops-1: var[hops-1] = terminal.
        for (var i = 0; i < hops; i++)
        {
            var lhs = chainVars[i];
            var isTerminalHop = i == hops - 1;
            var rhs = isTerminalHop ? terminal : chainVars[i + 1];
            expectedChain.Add(rhs);

            var tpl = isTerminalHop
                ? templates[0]
                : templates[1 + (i % (templates.Count - 1))];
            var line = tpl
                .Replace("{lhs}", lhs, StringComparison.Ordinal)
                .Replace("{rhs}", rhs, StringComparison.Ordinal);
            planted.Add(new PlantedLine(depthOrder[i % depthOrder.Count], line));
        }

        for (var dc = 0; dc < decoyChains; dc++)
        {
            var decoyVars = new List<string>(decoyHops);
            for (var i = 0; i < decoyHops; i++)
            {
                decoyVars.Add(NextSymbol(ref rng, usedSymbols, varPrefix, varAlphabet, 6));
            }

            var decoyTerm = NextSymbol(ref rng, usedSymbols, termPrefix, varAlphabet, 8);
            for (var i = 0; i < decoyHops; i++)
            {
                var lhs = decoyVars[i];
                var isTerm = i == decoyHops - 1;
                var rhs = isTerm ? decoyTerm : decoyVars[i + 1];
                var tpl = isTerm
                    ? templates[0]
                    : templates[1 + ((dc + i) % (templates.Count - 1))];
                var line = tpl
                    .Replace("{lhs}", lhs, StringComparison.Ordinal)
                    .Replace("{rhs}", rhs, StringComparison.Ordinal);
                planted.Add(new PlantedLine(rng.NextUnitDouble(0.01, 0.99), line));
            }
        }

        var header = family.PromptTemplate.Replace("{rootVar}", rootVar, StringComparison.Ordinal);
        return (header, rootVar, expectedChain, terminal);
    }

    private static (string Header, List<string> ExpectedTop3, Dictionary<string, int> ExpectedCounts) BuildFreqAggItems(
        RulerFamilySpec family,
        int tierTokens,
        ref SplitMix64 rng,
        List<PlantedLine> planted)
    {
        var codes = (family.Params.TelemetryCodes is { Count: > 0 } tc
            ? tc
            : Enumerable.Range(1, 12).Select(i => $"TLM-SIGMA-{i:D2}").ToList()).ToList();
        rng.Shuffle(codes);

        var zipfExp = family.Params.ZipfExponent ?? 1.15;
        var totalMentions = LookupTierInt(family.Params.TotalTargetMentionsByTier, tierTokens, 240);
        var topK = family.Params.TopK ?? 3;
        var templates = family.Params.MentionTemplates is { Count: > 0 } mt
            ? mt
            : [
                "[TELEMETRY-FRAME] Emitted status code `{code}` during sliding window flush.",
                "[TELEMETRY-FRAME] Aggregator observed `{code}` with zero packet drop.",
                "[TELEMETRY-FRAME] Alert heartbeat recorded diagnostic tag `{code}`."
            ];

        var counts = ComputeStrictTopZipfCounts(codes.Count, totalMentions, zipfExp);
        var expectedCounts = new Dictionary<string, int>(codes.Count, StringComparer.OrdinalIgnoreCase);
        var mentions = new List<string>(totalMentions);

        for (var rank = 0; rank < codes.Count; rank++)
        {
            var code = codes[rank];
            var cnt = counts[rank];
            expectedCounts[code] = cnt;
            for (var k = 0; k < cnt; k++)
            {
                var tpl = templates[rng.NextInt(templates.Count)];
                mentions.Add(tpl.Replace("{code}", code, StringComparison.Ordinal));
            }
        }

        rng.Shuffle(mentions);
        for (var i = 0; i < mentions.Count; i++)
        {
            // Spread uniformly across [0.02, 0.98] with slight jitter so mentions cover the full document.
            var depth = Math.Clamp((i + 0.5) / mentions.Count + (rng.NextUnitDouble(-0.004, 0.004)), 0.005, 0.995);
            planted.Add(new PlantedLine(depth, mentions[i]));
        }

        var expectedTop3 = codes.Take(topK).ToList();
        return (family.PromptTemplate, expectedTop3, expectedCounts);
    }

    private static int[] ComputeStrictTopZipfCounts(int nCodes, int totalMentions, double zipfExponent)
    {
        var weights = new double[nCodes];
        var sumW = 0.0;
        for (var i = 0; i < nCodes; i++)
        {
            weights[i] = 1.0 / Math.Pow(i + 1, zipfExponent);
            sumW += weights[i];
        }

        var counts = new int[nCodes];
        var remainders = new (int Index, double Rem)[nCodes];
        var assigned = 0;

        for (var i = 0; i < nCodes; i++)
        {
            var exact = totalMentions * (weights[i] / sumW);
            var floor = Math.Max(1, (int)Math.Floor(exact));
            counts[i] = floor;
            remainders[i] = (i, exact - floor);
            assigned += floor;
        }

        if (assigned < totalMentions)
        {
            Array.Sort(remainders, static (a, b) => b.Rem.CompareTo(a.Rem));
            var remIdx = 0;
            while (assigned < totalMentions)
            {
                counts[remainders[remIdx % nCodes].Index]++;
                assigned++;
                remIdx++;
            }
        }
        else if (assigned > totalMentions)
        {
            while (assigned > totalMentions)
            {
                for (var i = nCodes - 1; i >= 0 && assigned > totalMentions; i--)
                {
                    if (counts[i] > 1)
                    {
                        counts[i]--;
                        assigned--;
                    }
                }
            }
        }

        // Enforce strict descending separation among ranks 0..3 so top-3 order is never ambiguous.
        for (var r = Math.Min(3, nCodes - 2); r >= 0; r--)
        {
            var minRequired = counts[r + 1] + 2;
            while (counts[r] < minRequired)
            {
                var donor = -1;
                for (var d = nCodes - 1; d > r + 1; d--)
                {
                    if (counts[d] > 1 && (d == nCodes - 1 || counts[d] > counts[d + 1]))
                    {
                        donor = d;
                        break;
                    }
                }

                if (donor < 0)
                {
                    for (var d = nCodes - 1; d > r; d--)
                    {
                        if (counts[d] > 1)
                        {
                            donor = d;
                            break;
                        }
                    }
                }

                if (donor < 0)
                {
                    break;
                }

                counts[donor]--;
                counts[r]++;
            }
        }

        return counts;
    }

    private static (string Header, RulerQaScenario Scenario) BuildQaSynthItems(
        RulerFamilySpec family,
        int tierTokens,
        ref SplitMix64 rng,
        List<PlantedLine> planted)
    {
        var scenarios = family.Params.Scenarios;
        if (scenarios is null || scenarios.Count == 0)
        {
            throw new InvalidDataException("QA-SYNTH has no configured scenarios in ruler_spec.json.");
        }

        var scenario = scenarios.FirstOrDefault(s => s.Tiers.Contains(tierTokens))
            ?? scenarios.OrderBy(s => s.Tiers.Count > 0 ? s.Tiers.Min(t => Math.Abs(t - tierTokens)) : int.MaxValue).First();

        foreach (var doc in scenario.Documents)
        {
            planted.Add(new PlantedLine(Math.Clamp(doc.Depth, 0.01, 0.99), doc.Text));
        }

        for (var i = 0; i < scenario.DecoyNotes.Count; i++)
        {
            var depth = Math.Clamp(0.20 + i * 0.27 + rng.NextUnitDouble(-0.02, 0.02), 0.03, 0.96);
            planted.Add(new PlantedLine(depth, scenario.DecoyNotes[i]));
        }

        var header = family.PromptTemplate.Replace("{question}", scenario.Question, StringComparison.Ordinal);
        return (header, scenario);
    }

    private static string AssembleWithinBudget(
        string instructionHeader,
        string archiveBegin,
        string archiveEnd,
        List<PlantedLine> planted,
        List<string> corpusPool,
        RulerTokenCalibration calibration,
        int systemPromptChars,
        int safeTierBudgetTokens,
        ref SplitMix64 rng,
        out int estimatedTokens)
    {
        var sortedPlanted = planted.OrderBy(p => p.Depth).ToList();
        var fixedChars = systemPromptChars
            + instructionHeader.Length
            + archiveBegin.Length
            + archiveEnd.Length
            + sortedPlanted.Sum(p => p.Text.Length + 1);

        var maxTotalChars = (int)Math.Floor(safeTierBudgetTokens / calibration.TokensPerChar);
        var targetFillerChars = Math.Max(0, maxTotalChars - fixedChars - 64);
        var avgFillerLineChars = Math.Max(64.0, calibration.AvgCorpusLineChars);
        var fillerCount = (int)Math.Floor(targetFillerChars / avgFillerLineChars);

        // Pre-pick filler sequence indices deterministically so trimming never alters planted lines.
        var fillerIndices = new int[fillerCount];
        for (var i = 0; i < fillerCount; i++)
        {
            fillerIndices[i] = rng.NextInt(corpusPool.Count);
        }

        while (true)
        {
            var estimatedTotalChars = fixedChars + (int)(fillerCount * avgFillerLineChars) + 256;
            var sb = new StringBuilder(Math.Max(1024, estimatedTotalChars));
            sb.Append(instructionHeader);
            sb.Append(archiveBegin);

            var pIdx = 0;
            for (var f = 0; f < fillerCount; f++)
            {
                var currentDepth = fillerCount > 0 ? (double)f / fillerCount : 0.0;
                while (pIdx < sortedPlanted.Count && sortedPlanted[pIdx].Depth <= currentDepth)
                {
                    sb.Append(sortedPlanted[pIdx].Text).Append('\n');
                    pIdx++;
                }

                sb.Append("[DOC-").Append((f + 1).ToString("D5", CultureInfo.InvariantCulture)).Append("] ");
                sb.Append(corpusPool[fillerIndices[f]]).Append('\n');
            }

            while (pIdx < sortedPlanted.Count)
            {
                sb.Append(sortedPlanted[pIdx].Text).Append('\n');
                pIdx++;
            }

            sb.Append(archiveEnd);
            var prompt = sb.ToString();
            estimatedTokens = (int)Math.Ceiling((systemPromptChars + 1 + prompt.Length) * calibration.TokensPerChar);

            if (estimatedTokens <= safeTierBudgetTokens || fillerCount <= 0)
            {
                return prompt;
            }

            var excessTokens = estimatedTokens - safeTierBudgetTokens;
            var trimLines = Math.Max(1, (int)Math.Ceiling(excessTokens / Math.Max(1.0, calibration.AvgCorpusLineTokens)) + 2);
            fillerCount = Math.Max(0, fillerCount - trimLines);
        }
    }

    private static List<string> BuildFormattedCorpusPool(RulerSpec spec)
    {
        var lines = new List<string>();
        foreach (var (_, sentences) in spec.CorpusDomains.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (sentences is null) continue;
            foreach (var s in sentences)
            {
                if (!string.IsNullOrWhiteSpace(s))
                {
                    lines.Add(s.Trim());
                }
            }
        }

        if (lines.Count == 0)
        {
            lines.Add("Telemetry baseline checkpoint verified nominal ring-buffer operation with zero frame loss.");
        }

        return lines;
    }

    private static int LookupTierInt(Dictionary<string, int>? map, int tierTokens, int fallback)
    {
        if (map is not null && map.TryGetValue(tierTokens.ToString(CultureInfo.InvariantCulture), out var exact))
        {
            return exact;
        }

        return fallback;
    }

    private struct SplitMix64(ulong seed)
    {
        private ulong _state = seed;

        public ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public int NextInt(int maxExclusive)
        {
            if (maxExclusive <= 1) return 0;
            var z = NextUInt64();
            return (int)(((z >> 32) * (ulong)maxExclusive) >> 32);
        }

        public double NextUnitDouble(double min, double max)
        {
            var u = (NextUInt64() >> 11) * (1.0 / (1UL << 53));
            return min + u * (max - min);
        }

        public string NextToken(string alphabet, int length)
        {
            Span<char> buf = stackalloc char[length];
            for (var i = 0; i < length; i++)
            {
                buf[i] = alphabet[NextInt(alphabet.Length)];
            }

            return new string(buf);
        }

        public void Shuffle<T>(IList<T> list)
        {
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = NextInt(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
    }
}
