using System.Globalization;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public sealed record RepetitionCandidate(string Kind, string Snippet, int Occurrences);

public sealed record OutputLoopDiagnostics(
    bool HasSuspectedLoop,
    string Summary,
    IReadOnlyList<RepetitionCandidate> Repetitions);

/// <summary>
/// Detects degenerate token/line/paragraph repetition loops in streaming or completed LLM
/// outputs, with an ultra-conservative profile dedicated to <c>reasoning_content</c>.
/// </summary>
public static partial class OutputLoopDetector
{
    private const int MaxSnippetLength = 260;
    private const int MinimumRepeatedLineLength = 120;
    private const int MinimumRepeatedParagraphLength = 100;
    private const int ShingleSize = 24;
    private const int ShingleStride = 8;
    private const int MinimumRunawayListItems = 36;
    private const int MinimumRunawayListNumber = 30;
    private const int MinimumRepeatedTopicOccurrences = 3;
    private const int MinimumRepeatedTopicHeadings = 10;
    public const int DefaultStreamingWindowChars = 32_768;
    private const int MaxSuffixCyclePeriod = 4_000;
    private const int MinShortLineLength = 3;
    private const int MinDriftingNumericLineLength = 18;
    private const int ContentDriftingNumericConsecutive = 18;
    private const int ContentDriftingNumericDominantCount = 35;
    private const int ReasoningDriftingNumericConsecutive = 30;
    private const int ReasoningDriftingNumericDominantCount = 60;
    private const int ContentShortLineSpamCount = 40;
    private const int ExtremeReasoningLineMinLength = 80;
    private const int ExtremeReasoningLineOccurrences = 16;
    private const int ExtremeReasoningShortLineSpamCount = 80;

    private static readonly HashSet<string> TopicStopWords = new(StringComparer.Ordinal)
    {
        "about", "across", "again", "against", "also", "because", "before", "being", "between", "could", "from", "have", "into", "more", "over", "same", "should", "than", "then", "their", "there", "these", "this", "through", "under", "were", "when", "where", "which", "while", "with", "without", "would",
        "analysis", "approach", "check", "checks", "constraint", "current", "example", "function", "implementation", "input", "method", "output", "result", "return", "should", "solution", "state", "string", "system", "testing", "value", "verify"
    };

    private static readonly HashSet<string> MetadataHeadings = new(StringComparer.Ordinal)
    {
        "arguments", "checklist", "constraint checklist", "description", "double check", "example", "file", "function", "input", "json structure", "key areas to check", "line", "lines", "mental checklist", "mental sandbox", "name", "output", "parameters", "result", "schema", "summary", "test", "tests", "title", "type"
    };

    private sealed record ListHeading(int? Number, string Title);

    public static OutputLoopDiagnostics Analyze(string? text, int maxCandidates = 5)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new OutputLoopDiagnostics(false, "empty output", Array.Empty<RepetitionCandidate>());
        }

        var candidates = new List<RepetitionCandidate>();
        AddRepeatedLines(text, candidates);
        AddRepeatedParagraphs(text, candidates);
        AddRepeatedWordShingles(text, candidates);
        AddRepeatedEnumeratedTopics(text, candidates);
        AddConsecutiveSuffixCycle(text, minRepeats: 8, minTotalChars: 480, minShortTokenRepeats: 80, candidates);
        AddRepeatedShortLines(text, minimumOccurrences: ContentShortLineSpamCount, minimumDominanceRatio: 0.60, candidates);
        AddNumberNormalizedLoop(
            SliceTail(text, 16_384),
            minConsecutive: ContentDriftingNumericConsecutive,
            minDominantOccurrences: ContentDriftingNumericDominantCount,
            minDominanceRatio: 0.55,
            kind: "drifting numeric line loop",
            candidates);

        var ordered = candidates
            .GroupBy(candidate => $"{candidate.Kind}\n{candidate.Snippet}", StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(candidate => candidate.Occurrences).First())
            .OrderByDescending(CandidateWeight)
            .ThenBy(candidate => candidate.Kind, StringComparer.Ordinal)
            .Take(Math.Max(1, maxCandidates))
            .ToList();

        var suspected = ordered.Any(IsStrongCandidate)
            || (text.Length >= 20_000 && ordered.Any(candidate => candidate.Occurrences >= 3 && candidate.Snippet.Length >= 100));

        var summary = BuildSummary(text, ordered, suspected);
        return new OutputLoopDiagnostics(suspected, summary, ordered);
    }

    public static OutputLoopDiagnostics AnalyzeStreamingWindow(string? text, int maxWindowChars = DefaultStreamingWindowChars, int maxCandidates = 5)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new OutputLoopDiagnostics(false, "empty output", Array.Empty<RepetitionCandidate>());
        }

        var window = SliceTail(text, maxWindowChars);
        return Analyze(window, maxCandidates);
    }

    /// <summary>
    /// Ultra-conservative loop detector dedicated to live <c>reasoning_content</c>.
    /// </summary>
    public static OutputLoopDiagnostics AnalyzeExtremeReasoningLoop(string? text, int maxWindowChars = DefaultStreamingWindowChars, int maxCandidates = 3)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new OutputLoopDiagnostics(false, "empty output", Array.Empty<RepetitionCandidate>());
        }

        var window = SliceTail(text, maxWindowChars);
        var candidates = new List<RepetitionCandidate>();

        AddConsecutiveSuffixCycle(window, minRepeats: 16, minTotalChars: 2_400, minShortTokenRepeats: 200, candidates);
        AddConsecutiveRepeatedLines(SliceTail(window, 16_384), minConsecutive: 10, minLineLength: 24, candidates);

        var longLines = window.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(NormalizeWhitespace)
            .Where(line => line.Length >= ExtremeReasoningLineMinLength);
        AddDominantGroupedCandidates(longLines, "extreme repeated thinking line", ExtremeReasoningLineOccurrences, window.Length, minCoverageRatio: 0.35, candidates);

        var paragraphs = ParagraphSplitter().Split(window)
            .Select(NormalizeWhitespace)
            .Where(paragraph => paragraph.Length >= MinimumRepeatedParagraphLength);
        AddDominantGroupedCandidates(paragraphs, "extreme repeated thinking paragraph", minimumOccurrences: 12, window.Length, minCoverageRatio: 0.35, candidates);

        AddRepeatedShortLines(SliceTail(window, 16_384), ExtremeReasoningShortLineSpamCount, minimumDominanceRatio: 0.60, candidates);
        AddNumberNormalizedLoop(
            SliceTail(window, 16_384),
            minConsecutive: ReasoningDriftingNumericConsecutive,
            minDominantOccurrences: ReasoningDriftingNumericDominantCount,
            minDominanceRatio: 0.60,
            kind: "extreme drifting numeric thinking loop",
            candidates,
            exemptNonMonotonicDataScan: true);

        var ordered = candidates
            .GroupBy(candidate => $"{candidate.Kind}\n{candidate.Snippet}", StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(candidate => candidate.Occurrences).First())
            .OrderByDescending(CandidateWeight)
            .Take(Math.Max(1, maxCandidates))
            .ToList();

        var suspected = ordered.Count > 0;
        var summary = BuildSummary(window, ordered, suspected);
        return new OutputLoopDiagnostics(suspected, summary, ordered);
    }

    public static string SliceTail(string text, int maxWindowChars)
    {
        if (maxWindowChars <= 0 || text.Length <= maxWindowChars)
        {
            return text;
        }

        return text[^maxWindowChars..];
    }

    private static void AddRepeatedLines(string text, List<RepetitionCandidate> candidates)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(NormalizeWhitespace)
            .Where(line => line.Length >= MinimumRepeatedLineLength);

        AddGroupedCandidates(lines, "repeated line", minimumOccurrences: 4, candidates);
    }

    private static void AddRepeatedParagraphs(string text, List<RepetitionCandidate> candidates)
    {
        var paragraphs = ParagraphSplitter().Split(text)
            .Select(NormalizeWhitespace)
            .Where(paragraph => paragraph.Length >= MinimumRepeatedParagraphLength);

        AddGroupedCandidates(paragraphs, "repeated paragraph", minimumOccurrences: 3, candidates);
    }

    private static void AddRepeatedWordShingles(string text, List<RepetitionCandidate> candidates)
    {
        var tokens = Tokenizer().Matches(text)
            .Select(match => match.Value.ToLowerInvariant())
            .ToList();

        if (tokens.Count < ShingleSize * 2)
        {
            return;
        }

        var shingles = new Dictionary<string, int>(StringComparer.Ordinal);
        var tokenArray = tokens.ToArray();
        for (var index = 0; index <= tokenArray.Length - ShingleSize; index += ShingleStride)
        {
            var shingle = string.Join(' ', tokenArray, index, ShingleSize);
            shingles[shingle] = shingles.TryGetValue(shingle, out var count) ? count + 1 : 1;
        }

        foreach (var group in shingles.Where(pair => pair.Value >= 6))
        {
            candidates.Add(new RepetitionCandidate("repeated 24-token span", Truncate(group.Key), group.Value));
        }
    }

    private static void AddConsecutiveSuffixCycle(
        string text,
        int minRepeats,
        int minTotalChars,
        int minShortTokenRepeats,
        List<RepetitionCandidate> candidates)
    {
        var trimmed = text.TrimEnd();
        if (trimmed.Length < Math.Min(minTotalChars, minShortTokenRepeats))
        {
            return;
        }

        var tail = trimmed.Length > 16_384 ? trimmed.AsSpan(trimmed.Length - 16_384) : trimmed.AsSpan();
        var maxPeriod = Math.Min(MaxSuffixCyclePeriod, tail.Length / 4);
        var bestPeriod = 0;
        var bestRepeats = 0;
        var bestCovered = 0;

        for (var period = 1; period <= maxPeriod; period++)
        {
            var lastIdx = tail.Length - 1;
            if (tail[lastIdx] != tail[lastIdx - period] || tail[lastIdx - period + 1] != tail[lastIdx - (2 * period) + 1])
            {
                continue;
            }

            var unit = tail.Slice(tail.Length - period, period);
            var repeats = 1;
            var cursor = tail.Length - (2 * period);
            while (cursor >= 0 && tail.Slice(cursor, period).SequenceEqual(unit))
            {
                repeats++;
                cursor -= period;
            }

            var requiredRepeats = period < 16 ? Math.Max(minRepeats, minShortTokenRepeats) : minRepeats;
            var covered = repeats * period;
            if (repeats < requiredRepeats)
            {
                continue;
            }

            if (period >= 16 && covered < minTotalChars)
            {
                continue;
            }

            if (period < 16 && covered < Math.Min(minTotalChars, minShortTokenRepeats))
            {
                continue;
            }

            var hasNonWhitespace = false;
            for (var k = 0; k < unit.Length; k++)
            {
                if (!char.IsWhiteSpace(unit[k]))
                {
                    hasNonWhitespace = true;
                    break;
                }
            }

            if (!hasNonWhitespace)
            {
                continue;
            }

            if (covered > bestCovered || (covered == bestCovered && period < bestPeriod))
            {
                bestPeriod = period;
                bestRepeats = repeats;
                bestCovered = covered;
                if (bestCovered >= tail.Length * 3 / 4)
                {
                    break;
                }
            }
        }

        if (bestPeriod > 0)
        {
            var snippet = Truncate(tail.Slice(tail.Length - bestPeriod, bestPeriod).ToString());
            if (snippet.Length > 0)
            {
                candidates.Add(new RepetitionCandidate("consecutive suffix cycle", snippet, bestRepeats));
            }
        }
    }

    private static void AddRepeatedShortLines(
        string text,
        int minimumOccurrences,
        double minimumDominanceRatio,
        List<RepetitionCandidate> candidates)
    {
        var nonEmptyLines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(NormalizeWhitespace)
            .Where(line => line.Length >= MinShortLineLength)
            .ToList();

        if (nonEmptyLines.Count < minimumOccurrences)
        {
            return;
        }

        var top = nonEmptyLines
            .GroupBy(line => line, StringComparer.Ordinal)
            .Select(group => (Line: group.Key, Count: group.Count()))
            .OrderByDescending(entry => entry.Count)
            .FirstOrDefault();

        if (top.Count >= minimumOccurrences
            && (top.Count / (double)nonEmptyLines.Count) >= minimumDominanceRatio
            && !IsBenignStructuralLine(top.Line))
        {
            candidates.Add(new RepetitionCandidate("repeated short line spam", Truncate(top.Line), top.Count));
        }
    }

    private static bool IsBenignStructuralLine(string line)
        => line.All(ch => ch is '-' or '=' or '*' or '#' or '_');

    private static void AddGroupedCandidates(
        IEnumerable<string> snippets,
        string kind,
        int minimumOccurrences,
        List<RepetitionCandidate> candidates)
    {
        foreach (var group in snippets.GroupBy(snippet => snippet, StringComparer.Ordinal).Where(group => group.Count() >= minimumOccurrences))
        {
            candidates.Add(new RepetitionCandidate(kind, Truncate(group.Key), group.Count()));
        }
    }

    private static void AddDominantGroupedCandidates(
        IEnumerable<string> snippets,
        string kind,
        int minimumOccurrences,
        int windowLength,
        double minCoverageRatio,
        List<RepetitionCandidate> candidates)
    {
        var minCoverageChars = Math.Max(1.0, windowLength * minCoverageRatio);
        foreach (var group in snippets.GroupBy(snippet => snippet, StringComparer.Ordinal))
        {
            var count = group.Count();
            if (count >= minimumOccurrences && ((double)count * group.Key.Length) >= minCoverageChars)
            {
                candidates.Add(new RepetitionCandidate(kind, Truncate(group.Key), count));
            }
        }
    }

    private static void AddConsecutiveRepeatedLines(
        string text,
        int minConsecutive,
        int minLineLength,
        List<RepetitionCandidate> candidates)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        string? prev = null;
        var run = 0;
        string? bestLine = null;
        var bestRun = 0;

        foreach (var raw in lines)
        {
            var norm = NormalizeWhitespace(raw);
            if (norm.Length < minLineLength || IsBenignStructuralLine(norm))
            {
                prev = null;
                run = 0;
                continue;
            }

            if (string.Equals(norm, prev, StringComparison.Ordinal))
            {
                run++;
            }
            else
            {
                prev = norm;
                run = 1;
            }

            if (run >= minConsecutive && run > bestRun)
            {
                bestRun = run;
                bestLine = norm;
            }
        }

        if (bestLine is not null)
        {
            candidates.Add(new RepetitionCandidate("consecutive repeated thinking line", Truncate(bestLine), bestRun));
        }
    }

    private static void AddNumberNormalizedLoop(
        string text,
        int minConsecutive,
        int minDominantOccurrences,
        double minDominanceRatio,
        string kind,
        List<RepetitionCandidate> candidates,
        bool exemptNonMonotonicDataScan = false)
    {
        var rawLines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        var maskedLines = new List<string>(rawLines.Length);
        var rawGroupMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var currentRunRaw = new List<string>();
        string? prev = null;
        var run = 0;
        string? bestConsecLine = null;
        var bestConsecRun = 0;

        void FinalizeCurrentRun()
        {
            if (prev is not null
                && run >= minConsecutive
                && run > bestConsecRun
                && (!exemptNonMonotonicDataScan || !HasNonMonotonicNumericEntropy(currentRunRaw)))
            {
                bestConsecRun = run;
                bestConsecLine = prev;
            }
        }

        foreach (var raw in rawLines)
        {
            var norm = NormalizeWhitespace(raw);
            if (norm.Length < MinDriftingNumericLineLength || IsBenignStructuralLine(norm))
            {
                FinalizeCurrentRun();
                prev = null;
                run = 0;
                currentRunRaw.Clear();
                continue;
            }

            var masked = DigitMasker().Replace(norm, "#");
            maskedLines.Add(masked);
            if (!rawGroupMap.TryGetValue(masked, out var grpList))
            {
                grpList = new List<string>();
                rawGroupMap[masked] = grpList;
            }
            grpList.Add(norm);

            if (string.Equals(masked, prev, StringComparison.Ordinal))
            {
                run++;
                currentRunRaw.Add(norm);
            }
            else
            {
                FinalizeCurrentRun();
                prev = masked;
                run = 1;
                currentRunRaw.Clear();
                currentRunRaw.Add(norm);
            }
        }

        FinalizeCurrentRun();

        if (bestConsecLine is not null)
        {
            candidates.Add(new RepetitionCandidate(kind, Truncate(bestConsecLine), bestConsecRun));
            return;
        }

        if (maskedLines.Count < minDominantOccurrences)
        {
            return;
        }

        var top = rawGroupMap
            .Where(kv => kv.Key.Contains('#', StringComparison.Ordinal)
                         && kv.Value.Count >= minDominantOccurrences
                         && (!exemptNonMonotonicDataScan || !HasNonMonotonicNumericEntropy(kv.Value)))
            .OrderByDescending(kv => kv.Value.Count)
            .FirstOrDefault();

        if (top.Key is not null
            && (top.Value.Count / (double)maskedLines.Count) >= minDominanceRatio)
        {
            candidates.Add(new RepetitionCandidate(kind, Truncate(top.Key), top.Value.Count));
        }
    }

    private static bool HasNonMonotonicNumericEntropy(IReadOnlyList<string> rawLines)
    {
        if (rawLines.Count < 8)
        {
            return false;
        }

        var parsedRows = new List<long[]>(rawLines.Count);
        var maxSlots = 0;
        foreach (var line in rawLines)
        {
            var matches = DigitMasker().Matches(line);
            if (matches.Count == 0)
            {
                continue;
            }

            var vals = new List<long>(matches.Count);
            foreach (Match m in matches)
            {
                if (long.TryParse(m.ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
                {
                    vals.Add(num);
                }
            }

            if (vals.Count > 0)
            {
                parsedRows.Add([.. vals]);
                if (vals.Count > maxSlots)
                {
                    maxSlots = vals.Count;
                }
            }
        }

        if (parsedRows.Count < 8 || maxSlots == 0)
        {
            return false;
        }

        for (var slot = 0; slot < maxSlots; slot++)
        {
            var distinct = new HashSet<long>();
            long? prevVal = null;
            var lastSign = 0;
            var signChanges = 0;

            foreach (var row in parsedRows)
            {
                if (slot >= row.Length)
                {
                    continue;
                }

                var val = row[slot];
                distinct.Add(val);
                if (prevVal.HasValue)
                {
                    var delta = val - prevVal.Value;
                    if (delta != 0)
                    {
                        var sign = delta > 0 ? 1 : -1;
                        if (lastSign != 0 && sign != lastSign)
                        {
                            signChanges++;
                        }

                        lastSign = sign;
                    }
                }

                prevVal = val;
            }

            if (distinct.Count >= 4 && signChanges >= 4)
            {
                return true;
            }
        }

        return false;
    }

    private static void AddRepeatedEnumeratedTopics(string text, List<RepetitionCandidate> candidates)
    {
        var headings = ExtractListHeadings(text);
        if (headings.Count == 0)
        {
            return;
        }

        var maxNumber = headings
            .Where(heading => heading.Number.HasValue)
            .Select(heading => heading.Number!.Value)
            .DefaultIfEmpty(0)
            .Max();

        var eligibleHeadings = SelectRunawayEligibleHeadings(headings, maxNumber);
        if (eligibleHeadings.Count == 0)
        {
            return;
        }

        var headingTopics = eligibleHeadings
            .Select(heading => ExtractTopicKeys(heading.Title).ToHashSet(StringComparer.Ordinal))
            .Where(topics => topics.Count > 0)
            .ToList();

        if (headingTopics.Count == 0)
        {
            return;
        }

        var topicCounts = headingTopics
            .SelectMany(topics => topics)
            .GroupBy(topic => topic, StringComparer.Ordinal)
            .Select(group => new { Topic = group.Key, Count = group.Count() })
            .Where(topic => topic.Count >= MinimumRepeatedTopicOccurrences)
            .OrderByDescending(topic => topic.Count)
            .ThenBy(topic => topic.Topic, StringComparer.Ordinal)
            .ToList();

        if (topicCounts.Count == 0)
        {
            return;
        }

        var repeatedTopicSet = topicCounts.Select(topic => topic.Topic).ToHashSet(StringComparer.Ordinal);
        var repeatedTopicHeadingCount = headingTopics.Count(topics => topics.Overlaps(repeatedTopicSet));
        if (repeatedTopicHeadingCount < MinimumRepeatedTopicHeadings)
        {
            return;
        }

        var snippet = string.Join(", ", topicCounts.Take(8).Select(topic => topic.Topic));
        candidates.Add(new RepetitionCandidate("runaway enumerated topic cycle", snippet, repeatedTopicHeadingCount));
    }

    private static IReadOnlyList<ListHeading> SelectRunawayEligibleHeadings(IReadOnlyList<ListHeading> headings, int maxNumber)
    {
        if (maxNumber >= MinimumRunawayListNumber)
        {
            return headings.Where(heading => heading.Number.HasValue).ToList();
        }

        var bulletHeadings = headings.Where(heading => !heading.Number.HasValue).ToList();
        return bulletHeadings.Count >= MinimumRunawayListItems
            ? bulletHeadings
            : [];
    }

    private static List<ListHeading> ExtractListHeadings(string text)
    {
        var headings = new List<ListHeading>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var numberedMatch = NumberedHeading().Match(line);
            int? number = null;
            string rest;
            if (numberedMatch.Success)
            {
                rest = numberedMatch.Groups["rest"].Value;
                if (int.TryParse(numberedMatch.Groups["number"].Value, out var parsedNumber))
                {
                    number = parsedNumber;
                }
            }
            else
            {
                var bulletMatch = BulletHeading().Match(line);
                if (!bulletMatch.Success)
                {
                    continue;
                }

                rest = bulletMatch.Groups["rest"].Value;
            }

            var title = ExtractHeadingTitle(rest);
            if (title.Length >= 3 && !LooksLikeJsonOrSchemaLine(title) && !LooksLikeMetadataHeading(title))
            {
                headings.Add(new ListHeading(number, title));
            }
        }

        return headings;
    }

    private static string ExtractHeadingTitle(string rest)
    {
        var value = rest.Trim();
        var boldMatch = BoldTitle().Match(value);
        if (boldMatch.Success)
        {
            return NormalizeWhitespace(boldMatch.Groups["title"].Value.Trim());
        }

        value = value.Trim('*', '`', '_', ' ', '\t');
        var separator = FindTitleSeparator(value);
        if (separator > 0)
        {
            value = value[..separator];
        }

        value = NormalizeWhitespace(value);
        return value.Length <= MaxSnippetLength ? value : value[..MaxSnippetLength];
    }

    private static int FindTitleSeparator(string value)
    {
        var candidates = new[]
        {
            value.IndexOf(':', StringComparison.Ordinal),
            value.IndexOf(" — ", StringComparison.Ordinal),
            value.IndexOf(" – ", StringComparison.Ordinal),
            value.IndexOf(" - ", StringComparison.Ordinal)
        };

        return candidates
            .Where(index => index > 0 && index <= 160)
            .DefaultIfEmpty(-1)
            .Min();
    }

    private static bool LooksLikeJsonOrSchemaLine(string title)
    {
        var trimmed = title.TrimStart();
        return trimmed.StartsWith('{')
            || trimmed.StartsWith('}')
            || trimmed.StartsWith('[')
            || trimmed.StartsWith(']')
            || trimmed.StartsWith('"')
            || trimmed.Contains("\":", StringComparison.Ordinal);
    }

    private static bool LooksLikeMetadataHeading(string title)
    {
        var normalized = NormalizeWhitespace(title)
            .Trim('`', '*', '_', ' ', '\t')
            .ToLowerInvariant();

        return MetadataHeadings.Contains(normalized)
            || normalized.StartsWith("line ", StringComparison.Ordinal)
            || normalized.StartsWith("lines ", StringComparison.Ordinal);
    }

    private static IEnumerable<string> ExtractTopicKeys(string title)
    {
        foreach (Match match in TopicTokenizer().Matches(title))
        {
            var topic = NormalizeTopicToken(match.Value);
            if (topic.Length >= 5 && !TopicStopWords.Contains(topic))
            {
                yield return topic;
            }
        }
    }

    private static string NormalizeTopicToken(string value)
    {
        var token = value.Trim('_', '-', '.', ':', '/', '\\').ToLowerInvariant();
        if (token.Any(char.IsDigit))
        {
            return string.Empty;
        }

        if (token.EndsWith("ies", StringComparison.Ordinal) && token.Length > 5)
        {
            token = token[..^3] + "y";
        }
        else if (token.EndsWith("sses", StringComparison.Ordinal) && token.Length > 6)
        {
            token = token[..^2];
        }
        else if (token.EndsWith('s') && token.Length > 5)
        {
            token = token[..^1];
        }

        return token;
    }

    private static string BuildSummary(string text, IReadOnlyList<RepetitionCandidate> ordered, bool suspected)
    {
        var textInfo = $"{text.Length:N0} chars";
        if (ordered.Count == 0)
        {
            return $"No repeated loop-sized segments found ({textInfo}).";
        }

        var top = ordered[0];
        var prefix = suspected ? "Suspected loop" : "Repetition observed, below loop threshold";
        return $"{prefix}: {top.Kind} x{top.Occurrences} ({textInfo}).";
    }

    private static bool IsStrongCandidate(RepetitionCandidate candidate)
    {
        return candidate.Kind switch
        {
            "repeated line" => candidate.Occurrences >= 4 && candidate.Snippet.Length >= 120,
            "repeated paragraph" => candidate.Occurrences >= 3 && candidate.Snippet.Length >= 140,
            "repeated 24-token span" => candidate.Occurrences >= 6 && candidate.Snippet.Length >= 140,
            "runaway enumerated topic cycle" => candidate.Occurrences >= MinimumRepeatedTopicHeadings,
            "consecutive suffix cycle" => candidate.Occurrences >= 8,
            "repeated short line spam" => candidate.Occurrences >= ContentShortLineSpamCount,
            "drifting numeric line loop" => candidate.Occurrences >= ContentDriftingNumericConsecutive,
            "extreme drifting numeric thinking loop" => candidate.Occurrences >= ReasoningDriftingNumericConsecutive,
            "extreme repeated thinking line" => candidate.Occurrences >= ExtremeReasoningLineOccurrences,
            "extreme repeated thinking paragraph" => candidate.Occurrences >= 12,
            _ => candidate.Occurrences >= 6 && candidate.Snippet.Length >= 140
        };
    }

    private static int CandidateWeight(RepetitionCandidate candidate)
        => candidate.Occurrences * Math.Min(candidate.Snippet.Length, MaxSnippetLength);

    private static string NormalizeWhitespace(string value)
        => WhitespaceNormalizer().Replace(value.Trim(), " ");

    private static string Truncate(string value)
    {
        var normalized = NormalizeWhitespace(value);
        return normalized.Length <= MaxSnippetLength
            ? normalized
            : normalized[..MaxSnippetLength] + "…";
    }

    [GeneratedRegex(@"(?:\r?\n\s*){2,}", RegexOptions.CultureInvariant)]
    private static partial Regex ParagraphSplitter();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceNormalizer();

    [GeneratedRegex(@"[\p{L}\p{N}_#.:/\\-]+|[{}\[\](),;:=+*<>-]", RegexOptions.CultureInvariant)]
    private static partial Regex Tokenizer();

    [GeneratedRegex(@"^\s*(?<number>\d{1,4})[.)]\s+(?<rest>.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedHeading();

    [GeneratedRegex(@"^\s*[-*+]\s+(?<rest>.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex BulletHeading();

    [GeneratedRegex(@"^\*{1,2}(?<title>[^*]{3,160})\*{1,2}", RegexOptions.CultureInvariant)]
    private static partial Regex BoldTitle();

    [GeneratedRegex(@"\p{L}[\p{L}\p{N}_-]*", RegexOptions.CultureInvariant)]
    private static partial Regex TopicTokenizer();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitMasker();
}
