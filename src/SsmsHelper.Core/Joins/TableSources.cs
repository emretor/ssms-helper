using System;
using System.Collections.Generic;
using System.Linq;
using SsmsHelper.Core.Parsing;
using SsmsHelper.Core.Settings;

namespace SsmsHelper.Core.Joins;

internal readonly record struct TableSource(TableReference Reference, int Start, int End, int Group, int NamePartCount,
    bool HasPendingJoin, bool HasHints);

/// <summary>
/// Reads the table sources of a FROM clause ("FROM a x JOIN b y ON ..., c") from tokens. Shared by the JOIN helper
/// and SELECT * expansion so both see the same tables, aliases and scopes.
/// </summary>
internal static class TableSources
{
    // Words that end a table source or cannot be an alias, in addition to reserved words.
    private static readonly ISet<string> NonAliasWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "APPLY", "GO", "OUTPUT", "WINDOW", "LOOP", "HASH", "REMOTE",
    };

    private static readonly ISet<string> ClauseEndWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "GROUP", "ORDER", "HAVING", "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "WINDOW", "SET", "OUTPUT",
    };

    private static readonly ISet<string> JoinContinuationWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ON", "WITH", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER", "LOOP", "HASH", "MERGE", "REMOTE",
    };

    public static bool StartsJoinContinuation(SqlToken? token) =>
        token is { Kind: SqlTokenKind.Word } && JoinContinuationWords.Contains(token.Text);

    // In "A JOIN B | JOIN C ON ... ON ..." the first ON belongs to C. Only the second closes B.
    public static bool HasFollowingOn(string text, IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        if (start >= end || !StartsJoinContinuation(tokens[start]))
        {
            return false;
        }

        var pendingJoins = 0;
        for (var i = start; i < end; i++)
        {
            var token = tokens[i];
            if (token.IsPunctuation('('))
            {
                i = SkipGroup(tokens, i, end) - 1;
            }
            else if (token.IsWord("JOIN") && !IsCrossJoin(tokens, i + 1))
            {
                pendingJoins++;
            }
            else if (token.IsWord("ON"))
            {
                if (pendingJoins == 0)
                {
                    // The look-ahead may have cut a longer word just after "ON".
                    return token.End == text.Length || !SqlTokenizer.IsWordPart(text[token.End]);
                }

                pendingJoins--;
            }
            else if (token.IsWord("FOR") && i + 1 < end && tokens[i + 1].IsWord("SYSTEM_TIME"))
            {
                var after = AfterSystemTime(tokens, i, end);
                if (after == i)
                {
                    break;
                }

                i = after - 1;
            }
            else if (token.IsPunctuation(')') || token.IsPunctuation(',') || token.IsPunctuation(';') ||
                     IsBatchSeparator(text, token) || EndsJoinTree(tokens, i, end))
            {
                break;
            }
        }

        return false;
    }

    // OUTPUT and WINDOW can be column names in a predicate. MERGE JOIN is a hint, not a new statement.
    private static bool EndsJoinTree(IReadOnlyList<SqlToken> tokens, int i, int end)
    {
        var token = tokens[i];
        return token.Kind == SqlTokenKind.Word &&
               ((ClauseEndWords.Contains(token.Text) && SqlIdentifier.ReservedWords.Contains(token.Text)) ||
                token.IsWord("SELECT") || token.IsWord("INSERT") || token.IsWord("UPDATE") || token.IsWord("DELETE") ||
                token.IsWord("CREATE") || token.IsWord("ALTER") || token.IsWord("DROP") ||
                (token.IsWord("MERGE") && (i + 1 == end || !tokens[i + 1].IsWord("JOIN"))));
    }

    public static bool CanFollowTableSource(SqlToken? token) =>
        token is null || token.IsPunctuation(',') || token is { Kind: SqlTokenKind.Word } &&
        (ClauseEndWords.Contains(token.Text) || JoinContinuationWords.Contains(token.Text) || token.IsWord("APPLY")) &&
        !(token.IsWord("WITH") || token.IsWord("SET") || token.IsWord("OUTPUT"));

    /// <summary>Table sources at the top level of tokens[start..end), with their first and last token indices.</summary>
    public static List<TableSource> Collect(IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        var result = new List<TableSource>();
        var inFrom = false;
        var group = 0;
        var pendingJoins = 0;
        // The completion list reads only a window around the caret. In a long query the window starts after FROM, so a
        // range that does not begin a query and shows no FROM yet may already be in the FROM clause: its JOINs count.
        var mayStartInFrom = start < end && !StartsQuery(tokens[start]);
        var i = start;
        // Inside "JOIN (b JOIN c ...)" the scope starts at b. Its left operand is local to this group.
        if (start < end && StartsJoinedGroup(tokens, start))
        {
            inFrom = true;
            i = ParseTableSource(tokens, start, end, joined: false, ++group, hasPendingJoin: false, result);
        }

        while (i < end)
        {
            var token = tokens[i];
            if (token.IsPunctuation('('))
            {
                i = SkipGroup(tokens, i, end);
                continue;
            }

            if (token.IsPunctuation(')'))
            {
                // The range starts inside a derived table that ends here: its tables are not visible after it.
                result.Clear();
                inFrom = false;
                mayStartInFrom = true;
                pendingJoins = 0;
                i++;
                continue;
            }

            if (StartsFromClause(tokens, i, start))
            {
                inFrom = true;
                mayStartInFrom = false;
                pendingJoins = 0;
                i = ParseTableSource(tokens, i + 1, end, joined: false, ++group, hasPendingJoin: false, result);
                continue;
            }

            if ((inFrom || mayStartInFrom) && token.IsWord("JOIN"))
            {
                inFrom = true;
                mayStartInFrom = false;
                var crossJoin = IsCrossJoin(tokens, i + 1);
                i = ParseTableSource(tokens, i + 1, end, joined: true, group, pendingJoins > 0, result);
                if (!crossJoin)
                {
                    pendingJoins++;
                }

                continue;
            }

            if (inFrom && (token.IsPunctuation(',') || (token.IsWord("APPLY") &&
                (tokens[i - 1].IsWord("CROSS") || tokens[i - 1].IsWord("OUTER")))))
            {
                if (token.IsPunctuation(','))
                {
                    group++;
                    pendingJoins = 0;
                }

                i = ParseTableSource(tokens, i + 1, end, joined: false, group, pendingJoins > 0, result);
                continue;
            }

            if (inFrom && pendingJoins > 0 && token.IsWord("ON"))
            {
                pendingJoins--;
            }

            if (token.Kind == SqlTokenKind.Word && ClauseEndWords.Contains(token.Text) &&
                (i == start || !tokens[i - 1].IsPunctuation('.')))
            {
                inFrom = false;
            }

            i++;
        }

        return result;
    }

    /// <summary>Whether a comma at this query level separates FROM sources.</summary>
    public static bool IsFromListSeparator(string text, IReadOnlyList<SqlToken> tokens, int start, int comma)
    {
        var depth = 0;
        for (var i = comma - 1; i >= start; i--)
        {
            var token = tokens[i];
            if (token.IsPunctuation(')'))
            {
                depth++;
            }
            else if (token.IsPunctuation('('))
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }
            else if (depth == 0)
            {
                if (StartsFromClause(tokens, i, start))
                {
                    return true;
                }

                if (token.IsPunctuation(';') || IsBatchSeparator(text, token) ||
                    (token.Kind == SqlTokenKind.Word && ClauseEndWords.Contains(token.Text)))
                {
                    break;
                }
            }
        }

        return false;
    }

    private static bool StartsQuery(SqlToken token) => token.IsWord("SELECT") || token.IsWord("UPDATE") || token.IsWord("DELETE");

    private static bool StartsFromClause(IReadOnlyList<SqlToken> tokens, int i, int start) =>
        tokens[i].IsWord("FROM") && (i == start || !tokens[i - 1].IsWord("DISTINCT"));

    public static bool StartsJoinedGroup(IReadOnlyList<SqlToken> tokens, int start)
    {
        if (start < 2 || !tokens[start - 1].IsPunctuation('(') || tokens[start].IsWord("SELECT"))
        {
            return false;
        }

        var i = start - 2;
        while (i >= 0 && tokens[i].IsPunctuation('('))
        {
            i--;
        }

        return i >= 0 && (tokens[i].IsWord("FROM") || tokens[i].IsWord("JOIN") || tokens[i].IsPunctuation(','));
    }

    // A comma starts a new table source in FROM. The ON clause can only use its own joined table tree.
    public static IEnumerable<TableSource> PreviousJoinOperands(List<TableSource> sources, int targetIndex)
    {
        // A JOIN before an earlier JOIN's ON can be nested on its right side. The flat source list cannot prove its scope.
        if (sources[targetIndex].HasPendingJoin)
        {
            yield break;
        }

        var start = targetIndex;
        while (start > 0 && sources[start - 1].Group == sources[targetIndex].Group)
        {
            start--;
        }

        for (var i = start; i < targetIndex; i++)
        {
            yield return sources[i];
        }
    }

    public static bool IsCrossJoin(IReadOnlyList<SqlToken> tokens, int sourceStart) =>
        sourceStart >= 2 && tokens[sourceStart - 1].IsWord("JOIN") && tokens[sourceStart - 2].IsWord("CROSS");

    /// <summary>True for a GO batch separator: the word GO with only whitespace before it on its line.</summary>
    public static bool IsBatchSeparator(string text, SqlToken token)
    {
        if (!token.IsWord("GO"))
        {
            return false;
        }

        for (var i = token.Start - 1; i >= 0 && text[i] != '\n'; i--)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Index after the ')' matching the '(' at <paramref name="i"/>, or <paramref name="end"/>.</summary>
    public static int SkipGroup(IReadOnlyList<SqlToken> tokens, int i, int end)
    {
        var depth = 0;
        for (; i < end; i++)
        {
            if (tokens[i].IsPunctuation('('))
            {
                depth++;
            }
            else if (tokens[i].IsPunctuation(')'))
            {
                depth--;
                if (depth == 0)
                {
                    return i + 1;
                }
            }
        }

        return end;
    }

    public static bool IsNamePart(SqlToken token) =>
        token.Kind == SqlTokenKind.QuotedIdentifier ||
        (token.Kind == SqlTokenKind.Word && !SqlIdentifier.ReservedWords.Contains(token.Text) && !NonAliasWords.Contains(token.Text));

    public static bool IsRegularAlias(string name) => SqlIdentifier.IsRegular(name) && !NonAliasWords.Contains(name);

    /// <summary>Parses a named source or rowset, including its alias and any following table hints.</summary>
    private static int ParseTableSource(IReadOnlyList<SqlToken> tokens, int i, int end, bool joined, int group, bool hasPendingJoin,
        List<TableSource> result)
    {
        if (i >= end)
        {
            return i;
        }

        var start = i;
        var parts = new List<SqlToken?>();
        var derived = false;

        if (tokens[i].IsPunctuation('('))
        {
            derived = true;
            i = SkipGroup(tokens, i, end);
        }
        else if (tokens[i].Kind == SqlTokenKind.Variable)
        {
            parts.Add(tokens[i++]);
            derived = true;
        }
        else
        {
            while (i < end)
            {
                if (tokens[i].IsPunctuation('.'))
                {
                    parts.Add(null); // empty part, as in db..table
                    i++;
                    continue;
                }

                if (!IsNamePart(tokens[i]))
                {
                    break;
                }

                parts.Add(tokens[i]);
                i++;
                if (i < end && tokens[i].IsPunctuation('.'))
                {
                    i++;
                    if (i >= end || !(IsNamePart(tokens[i]) || tokens[i].IsPunctuation('.')))
                    {
                        // "JOIN dbo.|": still typing the name.
                        return end;
                    }

                    continue;
                }

                break;
            }

            if (parts.Count == 0 || parts[parts.Count - 1] is null)
            {
                return i;
            }

            // Table-valued function call.
            if (i < end && tokens[i].IsPunctuation('('))
            {
                derived = true;
                i = SkipGroup(tokens, i, end);
            }
            else if (i + 1 < end && tokens[i].IsWord("FOR") && tokens[i + 1].IsWord("SYSTEM_TIME"))
            {
                i = AfterSystemTime(tokens, i, end);
            }
        }

        var last = i - 1;
        string? alias = null;
        if (i < end && tokens[i].IsWord("AS"))
        {
            last = i;
            i++;
        }

        if (i < end && IsNamePart(tokens[i]))
        {
            alias = tokens[i].Text;
            last = i;
            i++;
        }

        var hasHints = i < end && tokens[i].IsWord("WITH");
        var open = hasHints ? i + 1 : i;
        if (open < end && tokens[open].IsPunctuation('(') &&
            (hasHints || (alias is not null && open + 1 < end && tokens[open + 1].Kind == SqlTokenKind.Word &&
                          TableHints.IsLegacyHint(tokens[open + 1].Value))))
        {
            hasHints = true;
            i = SkipGroup(tokens, open, end);
            // Preserve incomplete hints on a table pick, but don't treat them as a completed JOIN target.
            if (i > open + 2 && tokens[i - 1].IsPunctuation(')') && !tokens[i - 2].IsPunctuation(','))
            {
                last = i - 1;
            }
        }

        var nameToken = parts.Count > 0 ? parts[parts.Count - 1] : null;
        var schemaToken = parts.Count > 1 ? parts[parts.Count - 2] : null;
        var fullText = derived && parts.Count == 0
            ? string.Empty
            : string.Join(".", parts.Select(p => p?.Text ?? string.Empty));

        result.Add(new TableSource(new TableReference(
            schemaToken?.Value,
            nameToken?.Value ?? string.Empty,
            nameToken?.Text ?? string.Empty,
            fullText,
            alias,
            joined,
            derived), start, last, group, parts.Count, hasPendingJoin, hasHints));

        return i;
    }

    // FOR SYSTEM_TIME belongs to the table name, before its optional AS alias. Other FOR clauses end FROM.
    private static int AfterSystemTime(IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        var i = start + 2;
        if (i < end && tokens[i].IsWord("ALL"))
        {
            return i + 1;
        }

        if (i + 2 < end && tokens[i].IsWord("AS") && tokens[i + 1].IsWord("OF") && IsTime(tokens[i + 2]))
        {
            return i + 3;
        }

        if (i + 3 < end && IsTime(tokens[i + 1]) && IsTime(tokens[i + 3]) &&
            ((tokens[i].IsWord("FROM") && tokens[i + 2].IsWord("TO")) ||
             (tokens[i].IsWord("BETWEEN") && tokens[i + 2].IsWord("AND"))))
        {
            return i + 4;
        }

        if (i + 2 < end && tokens[i].IsWord("CONTAINED") && tokens[i + 1].IsWord("IN") && tokens[i + 2].IsPunctuation('('))
        {
            return SkipGroup(tokens, i + 2, end);
        }

        return start;

        static bool IsTime(SqlToken token) => token.Kind is SqlTokenKind.Variable or SqlTokenKind.String;
    }
}
