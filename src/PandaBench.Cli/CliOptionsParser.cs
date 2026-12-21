using System.Globalization;
using PandaBench.Core;

namespace PandaBench.Cli;

internal sealed class CliUsageException(string message) : Exception(message);

internal sealed class ParsedCliArgs
{
    public string? Command { get; init; }
    public bool ShowHelp { get; init; }
    public bool ShowVersion { get; init; }
    public Dictionary<string, string?> Options { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Positionals { get; } = [];

    public bool HasOption(string name) => Options.ContainsKey(name) || Flags.Contains(name);

    public string? GetString(string name)
        => Options.TryGetValue(name, out var val) ? val : null;

    public string RequireString(string name)
    {
        if (!Options.TryGetValue(name, out var val) || string.IsNullOrWhiteSpace(val))
        {
            throw new CliUsageException($"Missing required option '--{name}'.");
        }

        return val.Trim();
    }

    public int? GetInt(string name)
    {
        if (!Options.TryGetValue(name, out var raw) || raw is null)
        {
            return null;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new CliUsageException($"Invalid integer for '--{name}': '{raw}'.");
        }

        return parsed;
    }

    public int? GetContextTokens(string name)
    {
        if (!Options.TryGetValue(name, out var raw) || raw is null)
        {
            return null;
        }

        return ParseContextTokenCount(raw, name);
    }

    public static int ParseContextTokenCount(string raw, string optionName)
    {
        var text = raw.Trim();
        if (text.Length == 0)
        {
            throw new CliUsageException($"Empty context size for '--{optionName}'.");
        }

        if (text.EndsWith('k') || text.EndsWith('K'))
        {
            var numPart = text[..^1].Trim();
            if (!double.TryParse(numPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var kVal)
                || !double.IsFinite(kVal)
                || kVal <= 0)
            {
                throw new CliUsageException($"Invalid context size for '--{optionName}': '{raw}'.");
            }

            var scaled = Math.Round(kVal * 1024.0, MidpointRounding.ToEven);
            if (scaled > int.MaxValue || scaled < 1)
            {
                throw new CliUsageException($"Context size out of range for '--{optionName}': '{raw}'.");
            }

            return (int)scaled;
        }

        if (text.EndsWith('m') || text.EndsWith('M'))
        {
            var numPart = text[..^1].Trim();
            if (!double.TryParse(numPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var mVal)
                || !double.IsFinite(mVal)
                || mVal <= 0)
            {
                throw new CliUsageException($"Invalid context size for '--{optionName}': '{raw}'.");
            }

            var scaled = Math.Round(mVal * 1024.0 * 1024.0, MidpointRounding.ToEven);
            if (scaled > int.MaxValue || scaled < 1)
            {
                throw new CliUsageException($"Context size out of range for '--{optionName}': '{raw}'.");
            }

            return (int)scaled;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var exact) || exact <= 0)
        {
            throw new CliUsageException($"Invalid positive integer or k/m suffix for '--{optionName}': '{raw}'.");
        }

        return exact;
    }

    public static IReadOnlyList<int> ParseRulerTiersCsv(string csv)
    {
        var tokens = csv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            throw new CliUsageException("Option '--ruler-tiers' requires at least one tier (e.g. 32k,64k,128k).");
        }

        var list = new List<int>(tokens.Length);
        var seen = new HashSet<int>();
        foreach (var tok in tokens)
        {
            var val = ParseContextTokenCount(tok, "ruler-tiers");
            if (seen.Add(val))
            {
                list.Add(val);
            }
        }

        list.Sort();
        return list;
    }

    public static IReadOnlyList<string> ParseReasoningSweepCsv(string csv)
    {
        var rawTokens = csv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (rawTokens.Length == 0)
        {
            throw new CliUsageException("Option '--reasoning-sweep' requires one or more levels (e.g. off,low,medium,high,xhigh).");
        }

        foreach (var tok in rawTokens)
        {
            var norm = ReasoningLevel.Normalize(tok);
            if (norm is not ("default" or "off" or "minimal" or "low" or "medium" or "high" or "xhigh"))
            {
                throw new CliUsageException($"Unknown reasoning level '{tok}' in '--reasoning-sweep'. Expected: default, off, minimal, low, medium, high, xhigh.");
            }
        }

        return ReasoningLevel.ParseSweepCsv(csv);
    }

    public static string ParseSingleReasoningEffort(string raw)
    {
        var norm = ReasoningLevel.Normalize(raw);
        if (norm is not ("default" or "off" or "minimal" or "low" or "medium" or "high" or "xhigh"))
        {
            throw new CliUsageException($"Invalid '--reasoning-effort' value '{raw}'. Expected: default|off|minimal|low|medium|high|xhigh.");
        }

        return norm;
    }

    public static SuiteProfileKind ParseProfile(string raw, bool allowPillarOnly = true)
    {
        var norm = raw.Trim().ToLowerInvariant();
        return norm switch
        {
            "full" or "official" or "officialfull" => SuiteProfileKind.OfficialFull,
            "quick" or "quickscreening" => SuiteProfileKind.QuickScreening,
            "code" or "codeonly" or "code_hybrid" when allowPillarOnly => SuiteProfileKind.CodeOnly,
            "ruler" or "ruleronly" or "ruler_ctx" when allowPillarOnly => SuiteProfileKind.RulerOnly,
            "bfcl" or "bfclonly" or "bfcl_tools" when allowPillarOnly => SuiteProfileKind.BfclOnly,
            "oneshot" or "oneshotonly" or "oneshot_repo" when allowPillarOnly => SuiteProfileKind.OneShotOnly,
            "bidi" or "bidionly" or "bidi_perturb" or "bidiperturb" or "perturb" when allowPillarOnly => SuiteProfileKind.BidiPerturbOnly,
            "agentic" or "agenticonly" or "agentic_harness" or "agenticharness" or "harness" when allowPillarOnly => SuiteProfileKind.AgenticHarnessOnly,
            _ => throw new CliUsageException($"Invalid '--profile' value '{raw}'. Expected: {(allowPillarOnly ? "full|quick|code|ruler|bfcl|oneshot|bidi|agentic" : "full|quick")}.")
        };
    }

    public static IReadOnlyList<string> ParsePillarsCsv(string csv)
    {
        var tokens = csv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            throw new CliUsageException("Option '--pillars' requires one or more pillars (e.g. code_hybrid,ruler_ctx,bfcl_tools,oneshot_repo,bidi_perturb,agentic_harness).");
        }

        var list = new List<string>(tokens.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in tokens)
        {
            try
            {
                var canonical = BenchmarkRunner.NormalizePillarIdOrThrow(tok);
                if (seen.Add(canonical))
                {
                    list.Add(canonical);
                }
            }
            catch (NotSupportedException ex)
            {
                throw new CliUsageException(ex.Message);
            }
        }

        return list;
    }

    public static ComparisonGroupBy ParseGroupBy(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "auto" => ComparisonGroupBy.Auto,
        "model" or "modelquant" => ComparisonGroupBy.ModelQuant,
        "reasoning" or "modelquantreasoning" => ComparisonGroupBy.ModelQuantReasoning,
        "kv" or "kvcache" or "modelquantkvcache" => ComparisonGroupBy.ModelQuantKvCache,
        "backend" or "modelquantbackend" => ComparisonGroupBy.ModelQuantBackend,
        "full" or "fullconfiguration" => ComparisonGroupBy.FullConfiguration,
        _ => throw new CliUsageException($"Invalid '--group-by' value '{raw}'. Expected: auto|model|reasoning|kv|backend|full.")
    };

    public static ComparisonScope ParseScope(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "official" or "officialcomparableonly" => ComparisonScope.OfficialComparableOnly,
        "complete" or "completeruns" => ComparisonScope.CompleteRuns,
        "all" or "allruns" => ComparisonScope.AllRuns,
        _ => throw new CliUsageException($"Invalid '--scope' value '{raw}'. Expected: official|complete|all.")
    };

    public static ComparisonAggregateMode ParseAggregate(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "mean" => ComparisonAggregateMode.Mean,
        "median" => ComparisonAggregateMode.Median,
        "best" or "bestrun" => ComparisonAggregateMode.BestRun,
        "latest" or "latestrun" => ComparisonAggregateMode.LatestRun,
        _ => throw new CliUsageException($"Invalid '--aggregate' value '{raw}'. Expected: mean|median|best|latest.")
    };
}

internal static class CliArgsParser
{
    private static readonly Dictionary<string, HashSet<string>> AllowedBoolFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["validate"] = ["self-test-tasks"],
        ["models"] = [],
        ["run"] = [],
        ["autotuner"] = [],
        ["campaign"] = ["force-restart", "no-reset", "stop-when-done", "force-stop", "resume"],
        ["archive-list"] = [],
        ["archive-sync"] = [],
        ["stats-compare"] = [],
        ["compare"] = ["no-materialize"],
        ["augment-pillar"] = ["all-missing", "skipped-only", "stop-when-done", "force-stop", "overwrite", "rescore-saved"],
        ["export-verification-suite"] = [],
        ["seed-demo-archive"] = []
    };

    private static readonly Dictionary<string, HashSet<string>> AllowedValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["validate"] = ["asset-root", "data-root"],
        ["models"] = ["server", "api-key"],
        ["run"] = [
            "server", "model", "profile", "pillars", "reasoning-effort", "reasoning-sweep", "reasoning-budget",
            "ruler-tiers", "repeats", "seed", "max-tokens", "timeout", "api-key", "quant", "data-root", "asset-root"
        ],
        ["autotuner"] = ["url", "token"],
        ["campaign"] = [
            "autotuner-url", "token", "models", "runtimes", "kv-sweep", "reasoning-sweep",
            "reasoning-budget", "max-ctx-cap", "max-tokens", "timeout", "profile", "pillars", "repeats", "data-root", "asset-root"
        ],
        ["archive-list"] = ["group-by", "scope", "aggregate", "reasoning", "data-root"],
        ["archive-sync"] = ["asset-root", "data-root"],
        ["stats-compare"] = ["a", "b", "data-root"],
        ["compare"] = ["group-by", "data-root", "archive", "out"],
        ["augment-pillar"] = [
            "pillar", "tasks", "record", "server", "api-key", "autotuner-url", "token", "runtime",
            "max-tokens", "timeout", "data-root", "asset-root"
        ],
        ["export-verification-suite"] = ["out"],
        ["seed-demo-archive"] = ["data-root", "asset-root"]
    };

    public static ParsedCliArgs Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return new ParsedCliArgs();
        }

        var first = args[0].Trim();
        if (first is "-h" or "--help" or "help")
        {
            return new ParsedCliArgs
            {
                ShowHelp = true,
                Command = args.Length > 1 ? args[1].Trim() : null
            };
        }

        if (first is "-v" or "--version" or "version")
        {
            return new ParsedCliArgs { ShowVersion = true };
        }

        if (first.StartsWith('-'))
        {
            throw new CliUsageException($"Unknown global option '{first}'. Expected a subcommand first (try '--help').");
        }

        var command = first.ToLowerInvariant();
        if (!AllowedValueOptions.TryGetValue(command, out var validValueOpts)
            || !AllowedBoolFlags.TryGetValue(command, out var validBoolFlags))
        {
            throw new CliUsageException($"Unknown subcommand '{args[0]}'. Run with '--help' for supported commands.");
        }

        var result = new ParsedCliArgs { Command = command };
        for (var i = 1; i < args.Length; i++)
        {
            var token = args[i];
            if (token is "-h" or "--help")
            {
                return new ParsedCliArgs { Command = command, ShowHelp = true };
            }

            if (token is "-v" or "--version")
            {
                return new ParsedCliArgs { ShowVersion = true };
            }

            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                if (token.StartsWith('-'))
                {
                    throw new CliUsageException($"Unknown option '{token}' for '{command}'.");
                }

                result.Positionals.Add(token);
                continue;
            }

            var eqIdx = token.IndexOf('=');
            var key = eqIdx > 2 ? token[2..eqIdx] : token[2..];
            var inlineVal = eqIdx > 2 ? token[(eqIdx + 1)..] : null;

            if (validBoolFlags.Contains(key))
            {
                if (inlineVal is not null)
                {
                    if (inlineVal.Equals("true", StringComparison.OrdinalIgnoreCase) || inlineVal == "1")
                    {
                        result.Flags.Add(key);
                    }
                    else if (!inlineVal.Equals("false", StringComparison.OrdinalIgnoreCase) && inlineVal != "0")
                    {
                        throw new CliUsageException($"Invalid boolean value '{inlineVal}' for flag '--{key}'.");
                    }
                }
                else
                {
                    result.Flags.Add(key);
                }

                continue;
            }

            if (!validValueOpts.Contains(key))
            {
                throw new CliUsageException($"Unknown option '--{key}' for subcommand '{command}'.");
            }

            if (inlineVal is not null)
            {
                result.Options[key] = inlineVal;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                throw new CliUsageException($"Option '--{key}' requires a value.");
            }

            var next = args[i + 1];
            if (next.StartsWith("--", StringComparison.Ordinal))
            {
                throw new CliUsageException($"Option '--{key}' requires a value (got '{next}').");
            }

            result.Options[key] = next;
            i++;
        }

        if (result.Positionals.Count > 0)
        {
            throw new CliUsageException($"Unexpected positional argument '{result.Positionals[0]}' for '{command}'.");
        }

        return result;
    }
}
