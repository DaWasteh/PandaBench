using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public sealed record FencedBlockCandidate(string Language, string Content, int Start, int End);

/// <summary>
/// Context-aware JSON repair and reasoning/fenced-block extraction utilities for local LLM
/// outputs across RULER, BFCL, and CodeHybrid evaluators.
/// </summary>
public static partial class LenientJsonRepair
{
    private static readonly JsonDocumentOptions LenientDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public sealed record RepairResult(string Json, IReadOnlyList<string> Repairs)
    {
        public bool Changed => Repairs.Count > 0;
    }

    /// <summary>
    /// Combines server-reported <c>reasoning_content</c> with inline extracted reasoning while
    /// deduplicating identical or overlapping spans when <c>reasoning_preserve</c> echoes both.
    /// </summary>
    public static string CombineThinking(string? serverReasoning, string? inlineReasoning)
    {
        var serverThinking = serverReasoning?.Trim() ?? string.Empty;
        var strippedThinking = inlineReasoning?.Trim() ?? string.Empty;

        if (serverThinking.Length == 0)
        {
            return strippedThinking;
        }

        if (strippedThinking.Length == 0)
        {
            return serverThinking;
        }

        if (string.Equals(serverThinking, strippedThinking, StringComparison.Ordinal) ||
            serverThinking.Contains(strippedThinking, StringComparison.Ordinal))
        {
            return serverThinking;
        }

        if (strippedThinking.Contains(serverThinking, StringComparison.Ordinal))
        {
            return strippedThinking;
        }

        return $"{serverThinking}\n\n{strippedThinking}";
    }

    private static readonly (string OpenPrefix, string ExactCloseTag, bool RequiresBracketEnd)[] ThinkTagSpecs =
    [
        ("<thinking", "</thinking>", true),
        ("<think", "</think>", true),
        ("<thought", "</thought>", true),
        ("<|thought|>", "<|/thought|>", false),
        ("<|channel>thought", "<channel|>", false),
        ("[THINK]", "[/THINK]", false)
    ];

    /// <summary>
    /// Separates inline reasoning tags (<c>&lt;think&gt;</c>, <c>&lt;thinking&gt;</c>,
    /// <c>&lt;thought&gt;</c>, <c>&lt;|thought|&gt;</c>, Gemma-4 <c>&lt;|channel&gt;thought</c>,
    /// Ministral <c>[THINK]</c>, unclosed blocks, stray closing prefixes, and OpenAI Harmony
    /// <c>&lt;|channel|&gt;analysis</c> spans) from the final assistant answer.
    /// </summary>
    public static (string OutputContent, string InlineReasoning) ExtractInlineThinkBlocks(string? assistantContent)
    {
        assistantContent ??= string.Empty;
        if (assistantContent.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        var reasoning = new StringBuilder();
        var extractedAnyBlock = false;
        var working = assistantContent;

        if (working.Contains("<|channel|>", StringComparison.Ordinal))
        {
            (working, var harmonyReasoning, var extractedHarmony) = ExtractHarmonyChannels(working);
            if (extractedHarmony)
            {
                extractedAnyBlock = true;
                AppendReasoningChunk(reasoning, harmonyReasoning);
            }
        }

        var output = new StringBuilder();
        var cursor = 0;

        // Some chat templates place `<think>` / `<thought>` inside the prompt so the model only emits the closing tag.
        var (firstClose, firstCloseLength) = FindEarliestCloseTag(working, 0);
        var (firstOpen, _, _) = FindEarliestOpenTag(working, 0);
        if (firstClose >= 0 && (firstOpen < 0 || firstOpen > firstClose))
        {
            var strayBlock = working[..firstClose];
            var suffix = working[(firstClose + firstCloseLength)..];
            var prefixLooksLikeAnswer = LooksLikeStructuredPayload(strayBlock);
            var suffixLooksLikeAnswer = LooksLikeStructuredPayload(suffix);
            if (!prefixLooksLikeAnswer || suffixLooksLikeAnswer)
            {
                AppendReasoningChunk(reasoning, strayBlock);
                extractedAnyBlock = true;
                cursor = firstClose + firstCloseLength;
            }
        }

        while (cursor < working.Length)
        {
            var (start, tagEnd, closeTag) = FindEarliestOpenTag(working, cursor);
            if (start < 0 || closeTag is null)
            {
                output.Append(working, cursor, working.Length - cursor);
                break;
            }

            var end = working.IndexOf(closeTag, tagEnd + 1, StringComparison.OrdinalIgnoreCase);
            if (end < 0)
            {
                if (string.IsNullOrWhiteSpace(working[cursor..start]) && output.Length == 0)
                {
                    extractedAnyBlock = true;
                    AppendReasoningChunk(reasoning, working[(tagEnd + 1)..]);
                    break;
                }

                output.Append(working, cursor, working.Length - cursor);
                break;
            }

            extractedAnyBlock = true;
            output.Append(working, cursor, start - cursor);
            AppendReasoningChunk(reasoning, working[(tagEnd + 1)..end]);
            cursor = end + closeTag.Length;
        }

        return extractedAnyBlock
            ? (output.ToString().Trim(), reasoning.ToString().Trim())
            : (assistantContent, string.Empty);
    }

    private static void AppendReasoningChunk(StringBuilder reasoning, string chunk)
    {
        var trimmed = chunk.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        if (reasoning.Length > 0)
        {
            reasoning.AppendLine().AppendLine();
        }

        reasoning.Append(trimmed);
    }

    private static (int Start, int TagEnd, string? CloseTag) FindEarliestOpenTag(string text, int startIndex)
    {
        var bestStart = int.MaxValue;
        var bestTagEnd = -1;
        string? bestCloseTag = null;

        foreach (var (openPrefix, closeTag, requiresBracketEnd) in ThinkTagSpecs)
        {
            var searchFrom = startIndex;
            while (searchFrom < text.Length)
            {
                var idx = text.IndexOf(openPrefix, searchFrom, StringComparison.OrdinalIgnoreCase);
                if (idx < 0 || idx >= bestStart)
                {
                    break;
                }

                if (!requiresBracketEnd)
                {
                    bestStart = idx;
                    bestTagEnd = idx + openPrefix.Length - 1;
                    bestCloseTag = closeTag;
                    break;
                }

                var afterPrefix = idx + openPrefix.Length;
                if (afterPrefix < text.Length && (text[afterPrefix] == '>' || char.IsWhiteSpace(text[afterPrefix])))
                {
                    var bracketEnd = text.IndexOf('>', afterPrefix);
                    if (bracketEnd >= 0)
                    {
                        bestStart = idx;
                        bestTagEnd = bracketEnd;
                        bestCloseTag = closeTag;
                    }

                    break;
                }

                searchFrom = idx + openPrefix.Length;
            }
        }

        return bestStart == int.MaxValue ? (-1, -1, null) : (bestStart, bestTagEnd, bestCloseTag);
    }

    private static (int Index, int Length) FindEarliestCloseTag(string text, int startIndex)
    {
        var bestIndex = int.MaxValue;
        var bestLength = 0;

        foreach (var (_, closeTag, _) in ThinkTagSpecs)
        {
            var idx = text.IndexOf(closeTag, startIndex, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && idx < bestIndex)
            {
                bestIndex = idx;
                bestLength = closeTag.Length;
            }
        }

        return bestIndex == int.MaxValue ? (-1, 0) : (bestIndex, bestLength);
    }

    private static (string OutputContent, string Reasoning, bool ExtractedAny) ExtractHarmonyChannels(string text)
    {
        const string ChannelPrefix = "<|channel|>";
        const string MessageSep = "<|message|>";

        var output = new StringBuilder();
        var reasoning = new StringBuilder();
        var cursor = 0;
        var extracted = false;

        while (cursor < text.Length)
        {
            var chStart = text.IndexOf(ChannelPrefix, cursor, StringComparison.Ordinal);
            if (chStart < 0)
            {
                var tail = text[cursor..]
                    .Replace("<|start|>assistant", string.Empty, StringComparison.Ordinal)
                    .Replace("<|return|>", string.Empty, StringComparison.Ordinal)
                    .Replace("<|end|>", string.Empty, StringComparison.Ordinal);
                output.Append(tail);
                break;
            }

            if (chStart > cursor)
            {
                var prefix = text[cursor..chStart]
                    .Replace("<|start|>assistant", string.Empty, StringComparison.Ordinal)
                    .Replace("<|end|>", string.Empty, StringComparison.Ordinal);
                output.Append(prefix);
            }

            var msgSep = text.IndexOf(MessageSep, chStart + ChannelPrefix.Length, StringComparison.Ordinal);
            if (msgSep < 0)
            {
                output.Append(text, chStart, text.Length - chStart);
                break;
            }

            var channelName = text[(chStart + ChannelPrefix.Length)..msgSep].Trim();
            var bodyStart = msgSep + MessageSep.Length;
            var nextEnd = text.IndexOf("<|end|>", bodyStart, StringComparison.Ordinal);
            var nextReturn = text.IndexOf("<|return|>", bodyStart, StringComparison.Ordinal);
            var nextCall = text.IndexOf("<|call|>", bodyStart, StringComparison.Ordinal);
            var nextStart = text.IndexOf("<|start|>", bodyStart, StringComparison.Ordinal);
            var bodyEnd = text.Length;
            var advanceTo = text.Length;

            if (nextEnd >= 0 && nextEnd < bodyEnd)
            {
                bodyEnd = nextEnd;
                advanceTo = nextEnd + "<|end|>".Length;
            }

            if (nextReturn >= 0 && nextReturn < bodyEnd)
            {
                bodyEnd = nextReturn;
                advanceTo = nextReturn + "<|return|>".Length;
            }

            if (nextCall >= 0 && nextCall < bodyEnd)
            {
                bodyEnd = nextCall;
                advanceTo = nextCall + "<|call|>".Length;
            }

            if (nextStart >= 0 && nextStart < bodyEnd)
            {
                bodyEnd = nextStart;
                advanceTo = nextStart;
            }

            var body = text[bodyStart..bodyEnd];
            extracted = true;

            if (channelName.Equals("analysis", StringComparison.OrdinalIgnoreCase))
            {
                AppendReasoningChunk(reasoning, body);
            }
            else
            {
                output.Append(body);
            }

            cursor = advanceTo;
        }

        return extracted
            ? (output.ToString().Trim(), reasoning.ToString().Trim(), true)
            : (text, string.Empty, false);
    }

    public static IReadOnlyList<FencedBlockCandidate> ExtractFencedBlocks(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<FencedBlockCandidate>();
        }

        return AnyFenceRegex().Matches(text)
            .Select(m => new FencedBlockCandidate(
                m.Groups["lang"].Value.Trim(),
                m.Groups["body"].Value,
                m.Index,
                m.Index + m.Length))
            .ToList();
    }

    /// <summary>
    /// Extracts candidate JSON objects or arrays from raw response text: fenced JSON blocks first,
    /// then balanced <c>{...}</c> / <c>[...]</c> segments outside fences, and an outermost slice fallback.
    /// </summary>
    public static IReadOnlyList<string> ExtractBalancedJsonCandidates(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<string>();
        }

        var trimmed = text.Trim().Trim('\uFEFF');
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddCandidate(string? candidate)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                var c = candidate.Trim();
                if (seen.Add(c))
                {
                    results.Add(c);
                }
            }
        }

        var fenced = ExtractFencedBlocks(trimmed);
        foreach (var block in fenced)
        {
            if (string.IsNullOrWhiteSpace(block.Language)
                || block.Language.Equals("json", StringComparison.OrdinalIgnoreCase)
                || block.Language.Equals("jsonc", StringComparison.OrdinalIgnoreCase)
                || block.Content.TrimStart().StartsWith('{')
                || block.Content.TrimStart().StartsWith('['))
            {
                AddCandidate(block.Content);
            }
        }

        var cursor = 0;
        while (cursor < trimmed.Length)
        {
            var objectStart = trimmed.IndexOf('{', cursor);
            var arrayStart = trimmed.IndexOf('[', cursor);
            var start = objectStart < 0
                ? arrayStart
                : arrayStart < 0 ? objectStart : Math.Min(objectStart, arrayStart);
            if (start < 0)
            {
                break;
            }

            if (TryExtractBalancedJsonSpan(trimmed, start, out var end))
            {
                var insideFence = fenced.Any(f => start >= f.Start && start < f.End);
                if (!insideFence)
                {
                    AddCandidate(trimmed[start..end]);
                }

                cursor = end;
            }
            else
            {
                cursor = start + 1;
            }
        }

        if (TrySliceOutermost(trimmed, '{', '}', out var objSlice))
        {
            AddCandidate(objSlice);
        }

        if (TrySliceOutermost(trimmed, '[', ']', out var arrSlice))
        {
            AddCandidate(arrSlice);
        }

        return results;
    }

    /// <summary>
    /// Parses strictly first (allowing trailing commas and comments), and applies
    /// <see cref="Repair"/> only if strict parsing fails.
    /// </summary>
    public static JsonDocument? TryParseDocument(string? json, out IReadOnlyList<string> repairs)
    {
        repairs = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var trimmed = json.Trim().Trim('\uFEFF');
        try
        {
            return JsonDocument.Parse(trimmed, LenientDocumentOptions);
        }
        catch (JsonException)
        {
            // Fall through to lenient repair pass.
        }

        var cleaned = RemoveTrailingCommas(trimmed);
        var repaired = Repair(cleaned);
        if (!repaired.Changed)
        {
            if (string.Equals(cleaned, trimmed, StringComparison.Ordinal))
            {
                return null;
            }

            try
            {
                return JsonDocument.Parse(cleaned, LenientDocumentOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        try
        {
            var document = JsonDocument.Parse(RemoveTrailingCommas(repaired.Json), LenientDocumentOptions);
            repairs = repaired.Repairs;
            return document;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Removes <c>, }</c> / <c>, ]</c> outside JSON strings only.</summary>
    public static string RemoveTrailingCommas(string json)
    {
        var builder = new StringBuilder(json.Length);
        var inString = false;
        var escaped = false;
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inString)
            {
                builder.Append(c);
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (c == '"')
            {
                inString = true;
                builder.Append(c);
                continue;
            }

            if (c == ',')
            {
                var next = i + 1;
                while (next < json.Length && char.IsWhiteSpace(json[next]))
                {
                    next++;
                }

                if (next < json.Length && json[next] is '}' or ']')
                {
                    continue;
                }
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    public static RepairResult Repair(string json)
    {
        json ??= string.Empty;
        var output = new StringBuilder(json.Length + 64);
        var repairs = new List<string>();
        var containers = new List<ContainerFrame>();
        var inString = false;
        var stringRole = StringRole.RootValue;
        var lastSignificant = '\0';

        void Note(string repair)
        {
            if (!repairs.Contains(repair, StringComparer.Ordinal))
            {
                repairs.Add(repair);
            }
        }

        void MarkObjectExpectingKey(bool expectingKey)
        {
            if (containers.Count > 0 && containers[^1].Kind == ContainerKind.Object)
            {
                var top = containers[^1];
                top.ExpectingKey = expectingKey;
                containers[^1] = top;
            }
        }

        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];

            if (inString)
            {
                if (c == '\\')
                {
                    if (i + 1 >= json.Length)
                    {
                        output.Append("\\\\");
                        Note("invalid_escape");
                        continue;
                    }

                    var next = json[i + 1];
                    if (next is '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't')
                    {
                        output.Append(c).Append(next);
                        i++;
                        continue;
                    }

                    if (next == 'u' && i + 5 < json.Length && IsHex4(json, i + 2))
                    {
                        output.Append(json, i, 6);
                        i += 5;
                        continue;
                    }

                    output.Append("\\\\");
                    Note("invalid_escape");
                    continue;
                }

                if (c == '"')
                {
                    var role = ClassifyQuote(json, i + 1, stringRole, containers);
                    if (role == QuoteRole.Closing)
                    {
                        inString = false;
                        lastSignificant = '"';
                        output.Append(c);
                        continue;
                    }

                    if (role == QuoteRole.ClosingBeforeMissingComma)
                    {
                        inString = false;
                        lastSignificant = ',';
                        output.Append(c);
                        output.Append(',');
                        MarkObjectExpectingKey(true);
                        Note("missing_comma");
                        continue;
                    }

                    output.Append("\\\"");
                    Note("unescaped_quote");
                    continue;
                }

                if (c < 0x20)
                {
                    output.Append(c switch
                    {
                        '\n' => "\\n",
                        '\r' => "\\r",
                        '\t' => "\\t",
                        '\b' => "\\b",
                        '\f' => "\\f",
                        _ => "\\u" + ((int)c).ToString("x4")
                    });
                    Note("raw_control_char");
                    continue;
                }

                output.Append(c);
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                output.Append(c);
                continue;
            }

            var startsValue = c is '"' or '{' or '[' or '-' or 't' or 'f' or 'n' || char.IsAsciiDigit(c);
            if (startsValue && NeedsSeparator(lastSignificant))
            {
                output.Append(',');
                MarkObjectExpectingKey(true);
                Note("missing_comma");
            }

            if (c == '"')
            {
                stringRole = containers.Count == 0
                    ? StringRole.RootValue
                    : containers[^1].Kind == ContainerKind.Array
                        ? StringRole.ArrayElement
                        : containers[^1].ExpectingKey
                            ? StringRole.ObjectKey
                            : StringRole.ObjectValue;
                inString = true;
                output.Append(c);
                continue;
            }

            if (c == '-' || char.IsAsciiDigit(c))
            {
                var start = i;
                var cursor = i;
                if (json[cursor] == '-')
                {
                    cursor++;
                }

                var digitsStart = cursor;
                while (cursor < json.Length && char.IsAsciiDigit(json[cursor]))
                {
                    cursor++;
                }

                var integerPart = json[digitsStart..cursor];
                if (integerPart.Length > 1 && integerPart[0] == '0')
                {
                    var trimmed = integerPart.TrimStart('0');
                    output.Append(json, start, digitsStart - start).Append(trimmed.Length == 0 ? "0" : trimmed);
                    Note("leading_zero");
                }
                else
                {
                    output.Append(json, start, cursor - start);
                }

                var tailStart = cursor;
                if (cursor < json.Length && json[cursor] == '.')
                {
                    cursor++;
                    while (cursor < json.Length && char.IsAsciiDigit(json[cursor]))
                    {
                        cursor++;
                    }
                }

                if (cursor < json.Length && (json[cursor] == 'e' || json[cursor] == 'E'))
                {
                    var exponent = cursor + 1;
                    if (exponent < json.Length && (json[exponent] == '+' || json[exponent] == '-'))
                    {
                        exponent++;
                    }

                    if (exponent < json.Length && char.IsAsciiDigit(json[exponent]))
                    {
                        cursor = exponent;
                        while (cursor < json.Length && char.IsAsciiDigit(json[cursor]))
                        {
                            cursor++;
                        }
                    }
                }

                output.Append(json, tailStart, cursor - tailStart);
                lastSignificant = '0';
                i = cursor - 1;
                continue;
            }

            if (char.IsAsciiLetter(c))
            {
                var cursor = i;
                while (cursor < json.Length && char.IsAsciiLetter(json[cursor]))
                {
                    cursor++;
                }

                output.Append(json, i, cursor - i);
                lastSignificant = 'l';
                i = cursor - 1;
                continue;
            }

            if (c == '{')
            {
                containers.Add(new ContainerFrame(ContainerKind.Object, expectingKey: true));
            }
            else if (c == '[')
            {
                containers.Add(new ContainerFrame(ContainerKind.Array, expectingKey: false));
            }
            else if (c == '}')
            {
                if (containers.Count > 0 && containers[^1].Kind == ContainerKind.Object)
                {
                    containers.RemoveAt(containers.Count - 1);
                }
            }
            else if (c == ']')
            {
                if (containers.Count > 0 && containers[^1].Kind == ContainerKind.Array)
                {
                    containers.RemoveAt(containers.Count - 1);
                }
            }
            else if (c == ':')
            {
                MarkObjectExpectingKey(false);
            }
            else if (c == ',')
            {
                MarkObjectExpectingKey(true);
            }

            lastSignificant = c;
            output.Append(c);
        }

        if (inString)
        {
            output.Append('"');
            Note("unterminated_string");
        }

        return new RepairResult(output.ToString(), repairs);
    }

    private static bool LooksLikeStructuredPayload(string text)
    {
        var trimmed = text.TrimStart();
        return text.Contains("```", StringComparison.Ordinal)
               || text.Contains("<tool_call>", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith('{')
               || trimmed.StartsWith('[');
    }

    private static bool TryExtractBalancedJsonSpan(string text, int start, out int end)
    {
        end = start;
        if (start < 0 || start >= text.Length || text[start] is not ('{' or '['))
        {
            return false;
        }

        var expectedClosings = new Stack<char>();
        var inString = false;
        var escaped = false;
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (character == '\\')
                {
                    escaped = true;
                }
                else if (character == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (character == '"')
            {
                inString = true;
                continue;
            }

            if (character is '{' or '[')
            {
                expectedClosings.Push(character == '{' ? '}' : ']');
                continue;
            }

            if (character is not ('}' or ']'))
            {
                continue;
            }

            if (expectedClosings.Count == 0 || expectedClosings.Pop() != character)
            {
                return false;
            }

            if (expectedClosings.Count == 0)
            {
                end = index + 1;
                return true;
            }
        }

        return false;
    }

    private static bool TrySliceOutermost(string text, char open, char close, out string slice)
    {
        slice = string.Empty;
        var first = text.IndexOf(open);
        var last = text.LastIndexOf(close);
        if (first < 0 || last <= first)
        {
            return false;
        }

        slice = text[first..(last + 1)];
        return true;
    }

    private enum ContainerKind
    {
        Object,
        Array
    }

    private struct ContainerFrame(ContainerKind kind, bool expectingKey)
    {
        public ContainerKind Kind = kind;
        public bool ExpectingKey = expectingKey;
    }

    private enum StringRole
    {
        RootValue,
        ObjectKey,
        ObjectValue,
        ArrayElement
    }

    private enum QuoteRole
    {
        Closing,
        ClosingBeforeMissingComma,
        Inner
    }

    private static QuoteRole ClassifyQuote(
        string json,
        int index,
        StringRole stringRole,
        List<ContainerFrame> containers)
    {
        index = SkipWhitespaceAndComments(json, index);
        if (index >= json.Length)
        {
            return QuoteRole.Closing;
        }

        var next = json[index];
        switch (stringRole)
        {
            case StringRole.ObjectKey:
                return next == ':' ? QuoteRole.Closing : QuoteRole.Inner;

            case StringRole.ObjectValue:
                if (next == ',')
                {
                    return IsValidAfterObjectComma(json, index + 1, containers, containers.Count - 1)
                        ? QuoteRole.Closing
                        : QuoteRole.Inner;
                }

                if (next == '}')
                {
                    return IsValidAfterContainerClose(json, index + 1, containers, containers.Count - 2)
                        ? QuoteRole.Closing
                        : QuoteRole.Inner;
                }

                if (next == '"' && LooksLikePropertyKey(json, index))
                {
                    return QuoteRole.ClosingBeforeMissingComma;
                }

                return QuoteRole.Inner;

            case StringRole.ArrayElement:
                if (next == ',')
                {
                    return IsValidAfterArrayComma(json, index + 1, containers, containers.Count - 1)
                        ? QuoteRole.Closing
                        : QuoteRole.Inner;
                }

                if (next == ']')
                {
                    return IsValidAfterContainerClose(json, index + 1, containers, containers.Count - 2)
                        ? QuoteRole.Closing
                        : QuoteRole.Inner;
                }

                if (next == '{' && LooksLikeObjectAfterValue(json, index))
                {
                    return QuoteRole.ClosingBeforeMissingComma;
                }

                return QuoteRole.Inner;

            default:
                return QuoteRole.Inner;
        }
    }

    private static bool IsValidAfterObjectComma(string json, int index, List<ContainerFrame> containers, int objectDepth)
    {
        index = SkipWhitespaceAndComments(json, index);
        if (index >= json.Length)
        {
            return true;
        }

        var next = json[index];
        if (next == '"' && LooksLikePropertyKey(json, index))
        {
            return true;
        }

        if (next == '}')
        {
            return IsValidAfterContainerClose(json, index + 1, containers, objectDepth - 1);
        }

        return false;
    }

    private static bool IsValidAfterArrayComma(string json, int index, List<ContainerFrame> containers, int arrayDepth)
    {
        index = SkipWhitespaceAndComments(json, index);
        if (index >= json.Length)
        {
            return true;
        }

        var next = json[index];
        if (next == ']')
        {
            return IsValidAfterContainerClose(json, index + 1, containers, arrayDepth - 1);
        }

        if (next is '"' or '{' or '[')
        {
            return true;
        }

        if (next == '-' || char.IsAsciiDigit(next))
        {
            var end = ConsumeJsonNumber(json, index);
            if (end <= index)
            {
                return false;
            }

            end = SkipWhitespaceAndComments(json, end);
            return end >= json.Length || json[end] is ',' or ']';
        }

        if (MatchesJsonLiteral(json, index, "true", out var literalEnd)
            || MatchesJsonLiteral(json, index, "false", out literalEnd)
            || MatchesJsonLiteral(json, index, "null", out literalEnd))
        {
            literalEnd = SkipWhitespaceAndComments(json, literalEnd);
            return literalEnd >= json.Length || json[literalEnd] is ',' or ']';
        }

        return false;
    }

    private static bool IsValidAfterContainerClose(string json, int index, List<ContainerFrame> containers, int parentDepth)
    {
        index = SkipWhitespaceAndComments(json, index);
        if (index >= json.Length)
        {
            return true;
        }

        if (parentDepth < 0)
        {
            return false;
        }

        var next = json[index];
        if (containers[parentDepth].Kind == ContainerKind.Object)
        {
            if (next == ',')
            {
                return IsValidAfterObjectComma(json, index + 1, containers, parentDepth);
            }

            if (next == '}')
            {
                return IsValidAfterContainerClose(json, index + 1, containers, parentDepth - 1);
            }

            return next == '"' && LooksLikePropertyKey(json, index);
        }

        if (next == ',')
        {
            return IsValidAfterArrayComma(json, index + 1, containers, parentDepth);
        }

        if (next == ']')
        {
            return IsValidAfterContainerClose(json, index + 1, containers, parentDepth - 1);
        }

        return next == '{' && LooksLikeObjectAfterValue(json, index);
    }

    private static int SkipWhitespaceAndComments(string json, int index)
    {
        while (index < json.Length)
        {
            if (char.IsWhiteSpace(json[index]))
            {
                index++;
                continue;
            }

            if (index + 1 < json.Length && json[index] == '/')
            {
                if (json[index + 1] == '/')
                {
                    index += 2;
                    while (index < json.Length && json[index] != '\n')
                    {
                        index++;
                    }

                    continue;
                }

                if (json[index + 1] == '*')
                {
                    var close = json.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    index = close < 0 ? json.Length : close + 2;
                    continue;
                }
            }

            break;
        }

        return index;
    }

    private static int ConsumeJsonNumber(string json, int index)
    {
        var cursor = index;
        if (cursor < json.Length && json[cursor] == '-')
        {
            cursor++;
        }

        var digitsStart = cursor;
        while (cursor < json.Length && char.IsAsciiDigit(json[cursor]))
        {
            cursor++;
        }

        if (cursor == digitsStart)
        {
            return index;
        }

        if (cursor < json.Length && json[cursor] == '.')
        {
            cursor++;
            while (cursor < json.Length && char.IsAsciiDigit(json[cursor]))
            {
                cursor++;
            }
        }

        if (cursor < json.Length && (json[cursor] == 'e' || json[cursor] == 'E'))
        {
            var exp = cursor + 1;
            if (exp < json.Length && (json[exp] == '+' || json[exp] == '-'))
            {
                exp++;
            }

            if (exp < json.Length && char.IsAsciiDigit(json[exp]))
            {
                cursor = exp;
                while (cursor < json.Length && char.IsAsciiDigit(json[cursor]))
                {
                    cursor++;
                }
            }
        }

        return cursor;
    }

    private static bool MatchesJsonLiteral(string json, int index, string literal, out int end)
    {
        end = index;
        if (index + literal.Length > json.Length
            || !json.AsSpan(index, literal.Length).SequenceEqual(literal.AsSpan()))
        {
            return false;
        }

        var after = index + literal.Length;
        if (after < json.Length && (char.IsAsciiLetterOrDigit(json[after]) || json[after] == '_'))
        {
            return false;
        }

        end = after;
        return true;
    }

    private static bool LooksLikePropertyKey(string json, int quoteIndex)
    {
        var cursor = quoteIndex + 1;
        var length = 0;
        while (cursor < json.Length && json[cursor] != '"' && json[cursor] != '\n' && json[cursor] != '\r' && length < 80)
        {
            cursor++;
            length++;
        }

        if (cursor >= json.Length || json[cursor] != '"' || length == 0)
        {
            return false;
        }

        cursor = SkipWhitespaceAndComments(json, cursor + 1);
        return cursor < json.Length && json[cursor] == ':';
    }

    private static bool LooksLikeObjectAfterValue(string json, int braceIndex)
    {
        var cursor = SkipWhitespaceAndComments(json, braceIndex + 1);
        return cursor < json.Length && json[cursor] == '"' && LooksLikePropertyKey(json, cursor);
    }

    private static bool NeedsSeparator(char lastSignificant)
        => lastSignificant is '"' or '}' or ']' or '0' or 'l';

    private static bool IsHex4(string json, int index)
    {
        for (var offset = 0; offset < 4; offset++)
        {
            if (!char.IsAsciiHexDigit(json[index + offset]))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(@"```(?<lang>[^\r\n`]*)\r?\n?(?<body>.*?)```", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex AnyFenceRegex();
}
