using System.Text.RegularExpressions;

namespace PandaBench.Core;

/// <summary>
/// Splits a raw llama.cpp model id plus optional GGUF path and <c>meta.ftype</c> into a stable
/// model family, explicit pure quantization label, and optional quantization methodology.
/// </summary>
public static partial class ModelIdentity
{
    public const string UnknownQuant = "unknown-quant";

    public static ModelIdentityInfo Parse(
        string? rawModelId,
        string? quantOverride = null,
        string? serverFtype = null,
        string? modelPath = null)
    {
        var raw = (rawModelId ?? string.Empty).Trim();
        var stem = StripPathAndExtension(raw);
        var pathStem = StripPathAndExtension((modelPath ?? string.Empty).Trim());

        var rawQuant = DetectQuant(stem);
        var pathQuant = string.IsNullOrWhiteSpace(pathStem) ? null : DetectQuant(pathStem);
        var nameDetectedQuant = ChooseMoreSpecificNameQuant(rawQuant, pathQuant);

        var quantMethod = DetectQuantMethod(stem) ?? DetectQuantMethod(pathStem);

        var normalizedServer = NormalizeServerFtype(serverFtype);
        var serverQuant = normalizedServer is not null && normalizedServer.StartsWith("MXFP4", StringComparison.OrdinalIgnoreCase)
            ? "MXFP4"
            : normalizedServer;

        var nameRefinesServer = serverQuant is not null
                                && nameDetectedQuant is not null
                                && !string.Equals(serverQuant, nameDetectedQuant, StringComparison.OrdinalIgnoreCase)
                                && IsRefinement(nameDetectedQuant, serverQuant, quantMethod);

        var authoritativeQuant = nameRefinesServer ? nameDetectedQuant : serverQuant ?? nameDetectedQuant;
        var quant = !string.IsNullOrWhiteSpace(quantOverride)
            ? quantOverride.Trim()
            : authoritativeQuant ?? UnknownQuant;

        var familySource = !string.IsNullOrWhiteSpace(stem) ? stem : pathStem;
        var family = DeriveFamily(familySource, authoritativeQuant);

        return new ModelIdentityInfo
        {
            RawModelId = raw,
            Family = family,
            Quant = quant,
            QuantMethod = quantMethod,
            QuantWasDetected = authoritativeQuant is not null,
            QuantSource = string.IsNullOrWhiteSpace(quantOverride)
                ? (serverQuant is not null && !nameRefinesServer
                    ? QuantSource.Server
                    : (nameDetectedQuant is not null ? QuantSource.Name : QuantSource.None))
                : QuantSource.Manual
        };
    }

    private static string? ChooseMoreSpecificNameQuant(string? rawQuant, string? pathQuant)
    {
        if (string.IsNullOrWhiteSpace(rawQuant))
        {
            return pathQuant;
        }

        if (string.IsNullOrWhiteSpace(pathQuant))
        {
            return rawQuant;
        }

        if (string.Equals(rawQuant, pathQuant, StringComparison.OrdinalIgnoreCase))
        {
            return pathQuant;
        }

        return pathQuant.Length > rawQuant.Length && QuantBase(pathQuant) == QuantBase(rawQuant)
            ? pathQuant
            : rawQuant;
    }

    private static bool IsRefinement(string nameQuant, string serverQuant, string? quantMethod)
    {
        var serverBase = QuantBase(serverQuant);
        var nameBase = QuantBase(nameQuant);
        if (serverBase is not null && string.Equals(serverBase, nameBase, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(quantMethod, "UD", StringComparison.OrdinalIgnoreCase)
            && IsMixedRecipeSuffix(nameQuant)
            && serverBase is "BF16" or "F16" or "Q8" or "Q6" or "Q5" or "Q4")
        {
            return true;
        }

        if (nameQuant.Contains("ROCMFP4", StringComparison.OrdinalIgnoreCase)
            && serverBase is "Q4" or "MXFP4" or "NVFP4" or "ROCMFP4")
        {
            return true;
        }

        if (nameQuant.StartsWith("NVFP4-", StringComparison.OrdinalIgnoreCase)
            && (serverBase is "NVFP4" || (nameBase is not null && string.Equals(serverBase, nameBase, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        return false;
    }

    private static bool IsMixedRecipeSuffix(string quant)
        => quant.EndsWith("_XL", StringComparison.OrdinalIgnoreCase)
           || quant.EndsWith("_XXL", StringComparison.OrdinalIgnoreCase)
           || quant.EndsWith("_L", StringComparison.OrdinalIgnoreCase)
           || quant.EndsWith("_P", StringComparison.OrdinalIgnoreCase);

    public static (string Quant, string? Method) SplitMethodologyFromQuant(string? quant)
    {
        var trimmed = (quant ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return (UnknownQuant, null);
        }

        if (trimmed.StartsWith("UD_", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("UD-", StringComparison.OrdinalIgnoreCase))
        {
            return (trimmed[3..].Trim(), "UD");
        }

        if (trimmed.StartsWith("GSQ_RCO_", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("GSQ-RCO-", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("GSQ-RCO_", StringComparison.OrdinalIgnoreCase))
        {
            return (trimmed[8..].Trim(), "GSQ-RCO");
        }

        if (trimmed.StartsWith("i1_", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("i1-", StringComparison.OrdinalIgnoreCase))
        {
            return (trimmed[3..].Trim(), "i1");
        }

        return (trimmed, null);
    }

    public static string? NormalizeServerFtype(string? serverFtype)
    {
        if (string.IsNullOrWhiteSpace(serverFtype))
        {
            return null;
        }

        var value = serverFtype.Trim();

        const string GuessedPrefix = "(guessed) ";
        if (value.StartsWith(GuessedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[GuessedPrefix.Length..].Trim();
        }

        if (ServerFtypeMap.TryGetValue(value, out var canonical))
        {
            return canonical;
        }

        var dash = value.IndexOf(" - ", StringComparison.Ordinal);
        var head = (dash > 0 ? value[..dash] : value).Trim();
        if (ServerFtypeMap.TryGetValue(head, out canonical))
        {
            return canonical;
        }

        if (head.Length <= 32
            && !head.Contains("unknown", StringComparison.OrdinalIgnoreCase)
            && !head.Contains(' ', StringComparison.Ordinal))
        {
            var matched = QuantRegex().Match(head);
            if (matched.Success && matched.Length == head.Length)
            {
                return NormalizeQuantToken(matched.Value);
            }
        }

        return null;
    }

    private static readonly Dictionary<string, string> ServerFtypeMap = new(StringComparer.Ordinal)
    {
        ["all F32"] = "F32",
        ["F16"] = "F16",
        ["BF16"] = "BF16",
        ["Q1_0"] = "Q1_0",
        ["Q1_0_G128"] = "Q1_0_G128",
        ["Q2_0"] = "Q2_0",
        ["Q3_0"] = "Q3_0",
        ["Q4_0"] = "Q4_0",
        ["Q4_1"] = "Q4_1",
        ["Q5_0"] = "Q5_0",
        ["Q5_1"] = "Q5_1",
        ["Q8_0"] = "Q8_0",
        ["MXFP4 MoE"] = "MXFP4_MoE",
        ["NVFP4"] = "NVFP4",
        ["PQ1_0"] = "PQ1_0",
        ["PQ2_0"] = "PQ2_0",
        ["PTQ1_0"] = "PTQ1_0",
        ["PTQ2_0"] = "PTQ2_0",
        ["ROCmFP4"] = "ROCmFP4",
        ["Q2_K - Medium"] = "Q2_K",
        ["Q2_K - Small"] = "Q2_K_S",
        ["Q3_K - Small"] = "Q3_K_S",
        ["Q3_K - Medium"] = "Q3_K_M",
        ["Q3_K - Large"] = "Q3_K_L",
        ["Q4_K - Small"] = "Q4_K_S",
        ["Q4_K - Medium"] = "Q4_K_M",
        ["Q5_K - Small"] = "Q5_K_S",
        ["Q5_K - Medium"] = "Q5_K_M",
        ["Q6_K"] = "Q6_K",
        ["TQ1_0 - 1.69 bpw ternary"] = "TQ1_0",
        ["TQ2_0 - 2.06 bpw ternary"] = "TQ2_0",
        ["IQ2_XXS - 2.0625 bpw"] = "IQ2_XXS",
        ["IQ2_XS - 2.3125 bpw"] = "IQ2_XS",
        ["IQ2_S - 2.5 bpw"] = "IQ2_S",
        ["IQ2_M - 2.7 bpw"] = "IQ2_M",
        ["IQ3_XS - 3.3 bpw"] = "IQ3_XS",
        ["IQ3_XXS - 3.0625 bpw"] = "IQ3_XXS",
        ["IQ1_S - 1.5625 bpw"] = "IQ1_S",
        ["IQ1_M - 1.75 bpw"] = "IQ1_M",
        ["IQ4_NL - 4.5 bpw"] = "IQ4_NL",
        ["IQ4_XS - 4.25 bpw"] = "IQ4_XS",
        ["IQ3_S - 3.4375 bpw"] = "IQ3_S",
        ["IQ3_S mix - 3.66 bpw"] = "IQ3_M"
    };

    public static double? EstimateQuantBits(string? quant)
    {
        if (string.IsNullOrWhiteSpace(quant))
        {
            return null;
        }

        var upper = quant.ToUpperInvariant();
        if (upper.Contains("PTQ1", StringComparison.Ordinal) || upper.Contains("PQ1", StringComparison.Ordinal) || upper.Contains("TQ1", StringComparison.Ordinal) || upper.Contains("IQ1", StringComparison.Ordinal) || upper.Contains("Q1_", StringComparison.Ordinal) || upper == "Q1") return 1;
        if (upper.Contains("PTQ2", StringComparison.Ordinal) || upper.Contains("PQ2", StringComparison.Ordinal) || upper.Contains("TQ2", StringComparison.Ordinal) || upper.Contains("IQ2", StringComparison.Ordinal) || upper.Contains("Q2_", StringComparison.Ordinal) || upper == "Q2") return 2;
        if (upper.Contains("IQ3", StringComparison.Ordinal) || upper.Contains("Q3_", StringComparison.Ordinal) || upper == "Q3") return 3;
        if (upper.Contains("ROCMFP4", StringComparison.Ordinal) || upper.Contains("MXFP4", StringComparison.Ordinal) || upper.Contains("NVFP4", StringComparison.Ordinal) || upper.Contains("IQ4", StringComparison.Ordinal) || upper.Contains("Q4_", StringComparison.Ordinal) || upper == "Q4") return 4;
        if (upper.Contains("IQ5", StringComparison.Ordinal) || upper.Contains("Q5_", StringComparison.Ordinal) || upper == "Q5") return 5;
        if (upper.Contains("IQ6", StringComparison.Ordinal) || upper.Contains("Q6_", StringComparison.Ordinal) || upper == "Q6") return 6;
        if (upper.Contains("Q8", StringComparison.Ordinal) || upper.Contains("FP8", StringComparison.Ordinal)) return 8;
        if (upper.Contains("BF16", StringComparison.Ordinal) || upper.Contains("F16", StringComparison.Ordinal) || upper.Contains("FP16", StringComparison.Ordinal)) return 16;
        if (upper.Contains("F32", StringComparison.Ordinal) || upper.Contains("FP32", StringComparison.Ordinal)) return 32;
        return null;
    }

    public static string GroupKey(string family, string quant)
    {
        var familyPart = TextUtil.SafeFileNamePart(family);
        var quantPart = TextUtil.SafeFileNamePart(quant);
        return $"{familyPart}__{quantPart}";
    }

    private static string StripPathAndExtension(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var leaf = raw.Replace('\\', '/');
        var slash = leaf.LastIndexOf('/');
        if (slash >= 0 && slash < leaf.Length - 1)
        {
            leaf = leaf[(slash + 1)..];
        }

        if (leaf.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            leaf = leaf[..^5];
        }

        leaf = AutoTunerHashSuffixRegex().Replace(leaf, string.Empty);
        leaf = ShardSuffixRegex().Replace(leaf, string.Empty);
        return leaf.Trim();
    }

    private static string? QuantBase(string quant)
    {
        var match = QuantBaseRegex().Match(quant);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    public static string? DetectQuantMethod(string? stemOrName)
    {
        if (string.IsNullOrWhiteSpace(stemOrName))
        {
            return null;
        }

        var stem = StripPathAndExtension(stemOrName);
        if (GsqRcoMethodRegex().IsMatch(stem))
        {
            return "GSQ-RCO";
        }

        if (UdMethodRegex().IsMatch(stem))
        {
            return "UD";
        }

        if (I1MethodRegex().IsMatch(stem))
        {
            return "i1";
        }

        if (ImatrixMethodRegex().IsMatch(stem))
        {
            return "imatrix";
        }

        return null;
    }

    private static string? DetectQuant(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return null;
        }

        var match = QuantRegex().Match(stem);
        return match.Success ? NormalizeQuantToken(match.Value) : null;
    }

    private static string NormalizeQuantToken(string rawMatch)
    {
        var value = rawMatch.Trim();
        var upper = value.ToUpperInvariant();
        if (upper.Contains("MXFP4", StringComparison.Ordinal))
        {
            return "MXFP4";
        }

        if (upper.StartsWith("UD-", StringComparison.Ordinal) || upper.StartsWith("UD_", StringComparison.Ordinal))
        {
            value = value[3..];
            upper = value.ToUpperInvariant();
        }
        else if (upper.StartsWith("GSQ-RCO-", StringComparison.Ordinal) || upper.StartsWith("GSQ_RCO_", StringComparison.Ordinal))
        {
            value = value[8..];
            upper = value.ToUpperInvariant();
        }
        else if (upper.StartsWith("I1-", StringComparison.Ordinal) || upper.StartsWith("I1_", StringComparison.Ordinal))
        {
            value = value[3..];
            upper = value.ToUpperInvariant();
        }

        if (upper.Contains("ROCMFP4", StringComparison.Ordinal))
        {
            return Regex.Replace(upper, "ROCMFP4", "ROCmFP4", RegexOptions.CultureInvariant);
        }

        if (upper.Contains("-HEAD-", StringComparison.Ordinal) || upper.Contains("_HEAD_", StringComparison.Ordinal))
        {
            return Regex.Replace(upper, "[-_]HEAD[-_]", "-head-", RegexOptions.CultureInvariant);
        }

        return upper switch
        {
            "FP16" => "F16",
            "FP32" => "F32",
            _ => upper
        };
    }

    private static string DeriveFamily(string stem, string? detectedQuant)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return "unknown-model";
        }

        var family = stem;
        if (!string.IsNullOrWhiteSpace(detectedQuant))
        {
            family = QuantStripRegex().Replace(family, string.Empty);
        }

        family = NoiseRegex().Replace(family, string.Empty);
        family = SeparatorRegex().Replace(family, "-").Trim('-', '.', '_', ' ');
        return string.IsNullOrWhiteSpace(family) ? "unknown-model" : family.ToLowerInvariant();
    }

    private const string SingleQuantAtom =
        @"PTQ[12]_0|PQ[12]_0|TQ[12]_0|IQ[1-4]_(?:XXS|XS|S|M|NL)|Q[1-8]_K(?:_(?:XXL|XL|L|M|S|P))?|Q1_0_G\d+|Q[1-8]_[01](?:_[48]_[48])?";

    private const string QuantPattern =
        @"Q[1-8]_[01][-_]ROCmFP4(?:[-_](?:COHERENT|STRIX[-_]LEAN|[A-Z][A-Z0-9_]{1,18}))?"
        + @"|ROCmFP4(?:[-_](?:COHERENT|STRIX[-_]LEAN|[A-Z][A-Z0-9_]{1,18}))?"
        + @"|NVFP4[-_]Q[1-8]_K(?:_(?:XXL|XL|L|M|S|P))?"
        + @"|(?:TQ[12]_0|PQ[12]_0|PTQ[12]_0)[-_]head[-_](?:" + SingleQuantAtom + @")"
        + @"|(?:(?:UD|GSQ[-_]RCO|i1)[-_])?(?:" + SingleQuantAtom + @")"
        + @"|(?:MOE[-_])?MXFP4(?:[-_]MOE)?"
        + @"|NVFP4|BF16|FP16|FP32|F16|F32";

    [GeneratedRegex(@"(?<![A-Za-z0-9])(" + QuantPattern + @")(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex QuantRegex();

    [GeneratedRegex(@"[-_.]?(" + QuantPattern + @")(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex QuantStripRegex();

    [GeneratedRegex(@"(?:UD[-_]|GSQ[-_]RCO[-_]|i1[-_]|NVFP4[-_])?(PTQ\d|PQ\d|TQ\d|I?Q\d|BF16|F16|F32|MXFP4|NVFP4|ROCMFP4)", RegexOptions.IgnoreCase)]
    private static partial Regex QuantBaseRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])gsq[-_]rco(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex GsqRcoMethodRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])ud(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex UdMethodRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])i1(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex I1MethodRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:imatrix|imat)(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex ImatrixMethodRegex();

    [GeneratedRegex(@"--\d*[0-9a-f]{8,16}$", RegexOptions.IgnoreCase)]
    private static partial Regex AutoTunerHashSuffixRegex();

    [GeneratedRegex(@"-\d{5}-of-\d{5}$", RegexOptions.IgnoreCase)]
    private static partial Regex ShardSuffixRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9])[-_.]?(gguf|ggml|imatrix|imat|gsq[-_]rco|ud|i1|gptq|awq|exl2|safetensors)(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase)]
    private static partial Regex NoiseRegex();

    [GeneratedRegex(@"[-_.\s]+")]
    private static partial Regex SeparatorRegex();
}

public enum QuantSource
{
    None,
    Name,
    Server,
    Manual
}

public sealed class ModelIdentityInfo
{
    public string RawModelId { get; init; } = string.Empty;
    public string Family { get; init; } = "unknown-model";
    public string Quant { get; init; } = ModelIdentity.UnknownQuant;
    public string? QuantMethod { get; init; }
    public bool QuantWasDetected { get; init; }
    public QuantSource QuantSource { get; init; } = QuantSource.None;

    public string GroupKey => ModelIdentity.GroupKey(Family, Quant);
    public string DisplayLabel => $"{Family} ({Quant})";
}
