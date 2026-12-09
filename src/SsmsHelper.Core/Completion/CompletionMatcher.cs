using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using SsmsHelper.Core.Parsing;

namespace SsmsHelper.Core.Completion;

/// <summary>One list entry for matching.</summary>
/// <param name="Text">Text shown and matched, e.g. "dbo.Orders", "o.OrderId", "FROM".</param>
/// <param name="Group">Order between kinds when matches are equally good: tables 0, views 1, functions 2, ...</param>
/// <param name="Tier">Sorted before the match quality: join conditions (0) stay above columns (1) whatever matches better.</param>
public readonly record struct CompletionCandidate(string Text, int Group, int Tier = 0);

/// <summary>A candidate that matches the typed text.</summary>
/// <param name="Index">Index into the candidate list.</param>
/// <param name="MatchStart">Start of the matched text in the candidate, for bold highlighting.</param>
/// <param name="MatchLength">Length of the matched text (0 when nothing is typed).</param>
public readonly record struct CompletionMatch(int Index, int MatchStart, int MatchLength);

/// <summary>
/// Filters and ranks list entries for the typed text ("contains", case-insensitive, best match first). Unqualified
/// text prefers the last name part ("gam" finds dbo.Games by "Games"). Qualified text ("dbo.Ga") matches the whole
/// name, ignoring optional brackets and keeping dots inside brackets in their identifier part.
/// </summary>
public static class CompletionMatcher
{
    // Completion items retain their display strings across updates. Cache projections for quoted names only.
    private static readonly ConditionalWeakTable<string, DisplayName> DisplayNames = new();

    // Ranks, best first.
    private const int Exact = 0;
    private const int NameStartsWith = 1;
    private const int NameContains = 2;
    private const int FullContains = 3;

    /// <returns>The matching candidates, best first: by tier, then exact name, name starts with the text (shorter
    /// names first), name contains it, whole text contains it; then by group, then by the original order.</returns>
    public static List<CompletionMatch> Filter(IReadOnlyList<CompletionCandidate> candidates, string typed)
    {
        var typedName = BracketedName.Parse(typed);
        var ranked = new List<(int Tier, int Rank, int Group, int Length, CompletionMatch Match)>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (Rank(candidate, typed, typedName, out var start, out var length, out var tieLength) is { } rank)
            {
                ranked.Add((candidate.Tier, rank, candidate.Group, tieLength, new CompletionMatch(i, start, length)));
            }
        }

        ranked.Sort((a, b) =>
        {
            var c = a.Tier.CompareTo(b.Tier);
            if (c == 0)
            {
                c = a.Rank.CompareTo(b.Rank);
            }

            if (c == 0)
            {
                c = a.Group.CompareTo(b.Group);
            }

            if (c == 0)
            {
                c = a.Length.CompareTo(b.Length);
            }

            return c != 0 ? c : a.Match.Index.CompareTo(b.Match.Index);
        });

        var result = new List<CompletionMatch>(ranked.Count);
        foreach (var r in ranked)
        {
            result.Add(r.Match);
        }

        return result;
    }

    /// <summary>Rank of one candidate, or null when it does not match.</summary>
    public static int? Rank(string text, string typed, out int matchStart) =>
        Rank(new CompletionCandidate(text, 0), typed, BracketedName.Parse(typed), out matchStart, out _, out _);

    private static int? Rank(CompletionCandidate candidate, string typed, BracketedName? typedName, out int matchStart,
        out int matchLength, out int tieLength)
    {
        var display = candidate.Text;
        var hasBrackets = display.IndexOf('[') >= 0;
        var displayName = hasBrackets
            ? DisplayNames.GetValue(display, static displayText => new DisplayName(BracketedName.Parse(displayText))).Name
            : null;
        if (typedName is not null && displayName is null && !IsPlainName(display))
        {
            // JOIN predicates and clause keywords are filtered as text.
            typedName = null;
        }

        var text = displayName?.Value ?? display;
        var pattern = typedName?.Value ?? typed;
        matchStart = 0;
        matchLength = pattern.Length;
        tieLength = 0;
        if (pattern.Length == 0)
        {
            return NameStartsWith;
        }

        var qualified = typedName is null ? pattern.IndexOf('.') >= 0 : typedName.NameStart > 0;
        int rank;
        if (qualified)
        {
            matchStart = IndexOf(text, displayName, pattern, typedName, 0);
            rank = matchStart == 0 ? NameStartsWith : FullContains;
        }
        else
        {
            var nameStart = displayName?.NameStart ?? (hasBrackets ? NameStart(text) : text.LastIndexOf('.') + 1);
            matchStart = IndexOf(text, displayName, pattern, typedName, nameStart);
            if (matchStart == nameStart)
            {
                var nameLength = text.Length - nameStart;
                rank = nameLength == pattern.Length ? Exact : NameStartsWith;
                // Shorter names first among prefix matches for the last part only.
                tieLength = rank == NameStartsWith ? nameLength : 0;
            }
            else if (displayName is null && matchStart == nameStart + 1 && text[nameStart] == '[')
            {
                var nameLength = text.Length - nameStart;
                rank = nameLength == pattern.Length + 2 ? Exact : NameStartsWith;
                tieLength = rank == NameStartsWith ? nameLength : 0;
            }
            else if (matchStart >= 0)
            {
                rank = NameContains;
            }
            else
            {
                matchStart = IndexOf(text, displayName, pattern, typedName, 0);
                rank = FullContains;
            }
        }

        if (matchStart < 0)
        {
            return null;
        }

        if (displayName is not null)
        {
            // Keep the offsets in the displayed spelling. An escaped closing bracket occupies two characters.
            var last = displayName.SourceOffsets[matchStart + matchLength - 1];
            var escaped = display[last] is ']' or '"' && last + 1 < display.Length && display[last + 1] == display[last];
            matchStart = displayName.SourceOffsets[matchStart];
            matchLength = last - matchStart + (escaped ? 2 : 1);
        }

        return rank;
    }

    private static int IndexOf(string text, BracketedName? display, string pattern, BracketedName? typed, int from)
    {
        var start = text.IndexOf(pattern, from, StringComparison.OrdinalIgnoreCase);
        if (display?.LiteralDots is null && typed?.LiteralDots is null)
        {
            return start;
        }

        // A dot inside [Sales.Orders] is part of the name and cannot satisfy a separator in dbo.Sales.Orders.
        while (start >= 0)
        {
            var dot = pattern.IndexOf('.');
            while (dot >= 0 && IsLiteralDot(typed, dot) == IsLiteralDot(display, start + dot))
            {
                dot = pattern.IndexOf('.', dot + 1);
            }

            if (dot < 0)
            {
                return start;
            }

            start = text.IndexOf(pattern, start + 1, StringComparison.OrdinalIgnoreCase);
        }

        return -1;

        static bool IsLiteralDot(BracketedName? name, int index) =>
            name?.LiteralDots is { } dots && Array.IndexOf(dots, index) >= 0;
    }

    private static bool IsPlainName(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsLetterOrDigit(c) && c is not ('.' or '_' or '@' or '#' or '$'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Index after the last dot that is not inside [brackets].</summary>
    private static int NameStart(string text)
    {
        var inBrackets = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '[')
            {
                inBrackets = true;
            }
            else if (c == ']')
            {
                inBrackets = false;
            }
            else if (c == '.' && !inBrackets)
            {
                start = i + 1;
            }
        }

        return start;
    }

    private sealed record DisplayName(BracketedName? Name);

    private sealed record BracketedName(string Value, int NameStart, int[] SourceOffsets, int[]? LiteralDots)
    {
        public static BracketedName? Parse(string text)
        {
            if (text.IndexOf('[') < 0)
            {
                return null;
            }

            var value = new StringBuilder(text.Length);
            var offsets = new int[text.Length];
            List<int>? literalDots = null;
            var nameStart = 0;
            var tokenEnd = 0;
            var expectsPart = true;
            foreach (var token in SqlTokenizer.Tokenize(text))
            {
                if (token.Start != tokenEnd)
                {
                    return null;
                }

                tokenEnd = token.End;
                if (token.IsPunctuation('.'))
                {
                    offsets[value.Length] = token.Start;
                    value.Append('.');
                    nameStart = value.Length;
                    expectsPart = true;
                    continue;
                }

                if (!expectsPart || !token.IsIdentifier)
                {
                    return null;
                }

                var quoted = token.Kind == SqlTokenKind.QuotedIdentifier;
                var source = token.Start + (quoted ? 1 : 0);
                var escape = token.Text[0] == '[' ? ']' : '"';
                foreach (var c in token.Value)
                {
                    if (c == '.')
                    {
                        (literalDots ??= new List<int>()).Add(value.Length);
                    }

                    offsets[value.Length] = source;
                    value.Append(c);
                    source += quoted && c == escape ? 2 : 1;
                }

                expectsPart = false;
            }

            return tokenEnd == text.Length ? new BracketedName(value.ToString(), nameStart, offsets, literalDots?.ToArray()) : null;
        }
    }
}
