using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using SsmsHelper.Core.Joins;
using SsmsHelper.Core.Metadata;
using SsmsHelper.Core.Parsing;

namespace SsmsHelper.Core.Completion;

public sealed record TableAliasCommit(string Alias, JoinContext? Join = null, string? JoinCondition = null,
    IReadOnlyList<JoinCommaEdit>? CommaEdits = null)
{
    public string Replacement(string tableName) =>
        tableName + " " + Alias + (JoinCondition is null ? string.Empty : " ON " + JoinCondition);
}

/// <summary>Plans an alias for a table or view accepted from the completion list.</summary>
public static class TableAliasCompletion
{
    private static readonly HashSet<string> ComplexSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "PIVOT", "UNPIVOT", "OPENDATASOURCE", "OPENQUERY", "OPENROWSET", "OPENXML", "OPENJSON",
        "CONTAINSTABLE", "FREETEXTTABLE", "SEMANTICKEYPHRASETABLE", "SEMANTICSIMILARITYDETAILSTABLE", "SEMANTICSIMILARITYTABLE",
    };

    /// <param name="schemaForAutoJoin">Cached schema when automatic JOIN insertion is enabled.</param>
    public static TableAliasCommit? Plan(string text, int start, int end, string tableName, bool enabled,
        DatabaseSchema? schemaForAutoJoin = null) =>
        Plan(text.Length, text.Substring, start, end, tableName, enabled, schemaForAutoJoin);

    /// <summary>Reads snapshot ranges on demand so completion does not copy the whole editor buffer.</summary>
    public static TableAliasCommit? Plan(int length, Func<int, int, string> read, int start, int end, string tableName,
        bool enabled, DatabaseSchema? schemaForAutoJoin = null)
    {
        if (!enabled || start <= 0 || end < start || end > length || end - start > AliasStatement.MaxStatementLength)
        {
            return null;
        }

        var prefixStart = Math.Max(0, start - CompletionContextAnalyzer.Window);
        var prefix = read(prefixStart, start - prefixStart);
        if (!IsTableIntroducer(SqlTokenizer.Tokenize(prefix).LastOrDefault()))
        {
            return null;
        }

        var replaced = read(start, end - start);
        var replacedTokens = SqlTokenizer.Tokenize(replaced);
        var coversNameEnd = SqlLexicalContext.GetState(replaced, replaced.Length) switch
        {
            SqlLexicalState.Code => end == length || !replaced.EndsWith("]", StringComparison.Ordinal) || read(end, 1)[0] != ']',
            SqlLexicalState.BracketIdentifier => EndsUnfinishedBracket(length, read, end),
            _ => false,
        };
        if (!coversNameEnd || !IsNameSpan(replacedTokens, replaced.Length) ||
            AliasStatement.Read(length, read, start, end) is not { } statement)
        {
            return null;
        }

        return PlanInStatement(statement.Text, statement.Offset, start - statement.Offset, end - statement.Offset, tableName,
            replacedTokens, statement.HasUse, statement.Complete, schemaForAutoJoin);
    }

    private static bool EndsUnfinishedBracket(int length, Func<int, int, string> read, int end)
    {
        if (end == length)
        {
            return true;
        }

        // A bracketed name can span lines. Only accept trailing line breaks/whitespace at the end of the buffer.
        return length - end <= CompletionContextAnalyzer.Window && read(end, 1)[0] is '\r' or '\n' &&
               read(end, length - end).All(char.IsWhiteSpace);
    }

    private static TableAliasCommit? PlanInStatement(string text, int offset, int start, int end, string tableName,
        IReadOnlyList<SqlToken> replacedTokens, bool hasUse, bool complete, DatabaseSchema? schemaForAutoJoin)
    {
        // Analyze the accepted name in place, including the sources and any explicit alias to its right.
        var completed = text.Remove(start, end - start).Insert(start, tableName);
        var tokens = SqlTokenizer.Tokenize(completed);
        var nameStart = 0;
        while (nameStart < tokens.Count && tokens[nameStart].Start < start)
        {
            nameStart++;
        }

        var introducer = nameStart - 1;
        if (introducer < 0 || nameStart == tokens.Count || tokens[nameStart].Start != start ||
            !IsTableIntroducer(tokens[introducer]))
        {
            return null;
        }

        var nameEnd = nameStart;
        var insertedEnd = start + tableName.Length;
        while (nameEnd < tokens.Count && tokens[nameEnd].End < insertedEnd)
        {
            nameEnd++;
        }

        if (nameEnd == tokens.Count || tokens[nameEnd].End != insertedEnd)
        {
            return null;
        }

        var scope = JoinContextAnalyzer.CurrentQueryScope(completed, tokens, nameStart);
        var statementEnd = CompletionContextAnalyzer.StatementEnd(completed, tokens, scope + 1);
        if (scope >= introducer || nameEnd >= statementEnd || (!complete && statementEnd == tokens.Count))
        {
            return null;
        }

        // MERGE can expose both target and source aliases to subqueries, including inside a DML table source.
        for (var i = 0; i < nameStart; i++)
        {
            if (tokens[i].IsWord("MERGE") && !tokens[i + 1].IsWord("JOIN"))
            {
                return null;
            }
        }

        var select = IsSelectQuery(tokens, scope, introducer);
        var writeTarget = select ? null : WriteTarget(tokens, scope, introducer);
        if (!select && (writeTarget is null ||
            string.Equals(writeTarget, tokens[nameEnd].Value, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(writeTarget, replacedTokens.LastOrDefault()?.Value, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var sources = TableSources.Collect(tokens, scope, statementEnd);
        var sourceIndex = sources.FindIndex(source => source.Start == nameStart);
        if (sourceIndex < 0)
        {
            return null;
        }

        var source = sources[sourceIndex];
        var next = nameEnd + 1 < statementEnd ? tokens[nameEnd + 1] : null;
        if (source.Reference.IsDerived || source.Reference.AliasText is not null ||
            (source.Reference.IsJoined && sourceIndex == 0) ||
            (source.End != nameEnd && next?.IsWord("WITH") != true) ||
            next?.IsPunctuation('.') == true || next?.IsWord("TABLESAMPLE") == true)
        {
            return null;
        }

        if (!CanTrackQualifiers(tokens, scope, statementEnd, sources))
        {
            return null;
        }

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (writeTarget is not null)
        {
            taken.Add(writeTarget);
        }

        for (var i = 0; i < sources.Count; i++)
        {
            if (i == sourceIndex)
            {
                continue;
            }

            taken.Add(sources[i].Reference.ExposedName);
        }

        var objectName = tokens[nameEnd].Value;
        if (UsesQualifier(tokens, scope, nameStart, objectName) ||
            UsesQualifier(tokens, nameEnd + 1, statementEnd, objectName))
        {
            return null;
        }

        if (!TryReserveEnclosingQualifiers(completed, tokens, scope, taken, complete))
        {
            return null;
        }

        var initials = Initials(objectName);
        var candidate = initials;
        for (var suffix = 2; !TableSources.IsRegularAlias(candidate) || taken.Contains(candidate); suffix++)
        {
            candidate = initials + suffix.ToString(CultureInfo.InvariantCulture);
        }

        // A later operand in this group can belong to a right-nested JOIN, with its ON clauses farther right.
        var continuesJoin = sourceIndex + 1 < sources.Count && sources[sourceIndex + 1].Group == source.Group;
        var suggestJoin = source.Reference.IsJoined && !TableSources.IsCrossJoin(tokens, nameStart) &&
                          !continuesJoin && !TableSources.StartsJoinContinuation(next);
        if (!suggestJoin || !IsCatalogSource(source) || hasUse)
        {
            return new TableAliasCommit(candidate);
        }

        var joinOperands = TableSources.PreviousJoinOperands(sources, sourceIndex).ToList();
        var operands = joinOperands;
        CommaJoinOperands? commaOperands = null;
        if (select && operands.Count == 1)
        {
            var first = sourceIndex - 1;
            commaOperands = CollectCommaOperands(completed, tokens, sources, offset, ref first);
            if (commaOperands is not null)
            {
                operands = sources.GetRange(first, sourceIndex - first);
            }
        }

        var catalogOperands = new HashSet<TableReference>(operands.Where(IsCatalogSource).Select(s => s.Reference));
        if (catalogOperands.Count == 0)
        {
            return new TableAliasCommit(candidate);
        }

        var target = source.Reference with { AliasText = candidate };
        if (JoinSuggester.HasConflictingExposedNames(sources.Select((s, i) => i == sourceIndex ? target : s.Reference)))
        {
            return new TableAliasCommit(candidate);
        }

        var join = new JoinContext(JoinContextKind.AfterJoinTarget, target,
            operands.Select(s => s.Reference).ToList(), offset + insertedEnd + 1 + candidate.Length, string.Empty, " ON ")
        {
            CatalogOperands = catalogOperands,
            CommaOperands = commaOperands,
        };
        if (schemaForAutoJoin is null ||
            JoinSuggester.Resolve(join.Target, schemaForAutoJoin, "dbo") is null ||
            joinOperands.Any(operand => !IsCatalogSource(operand) ||
                                        JoinSuggester.Resolve(operand.Reference, schemaForAutoJoin, "dbo") is null))
        {
            return new TableAliasCommit(candidate, join);
        }

        var foreignKey = JoinSuggester.FindOnlyForeignKey(join, schemaForAutoJoin);
        return foreignKey is null
            ? new TableAliasCommit(candidate, join)
            : new TableAliasCommit(candidate, JoinCondition: foreignKey.Condition, CommaEdits: foreignKey.CommaEdits);
    }

    private static bool IsTableIntroducer(SqlToken? token) =>
        token is not null && (token.IsWord("FROM") || token.IsWord("JOIN") || token.IsPunctuation(','));

    private static CommaJoinOperands? CollectCommaOperands(string text, IReadOnlyList<SqlToken> tokens, List<TableSource> sources,
        int offset, ref int first)
    {
        var edits = new List<JoinCommaEdit>();
        var editCounts = new Dictionary<TableReference, int>();
        while (first > 0)
        {
            var separator = tokens[sources[first].Start - 1];
            if (!separator.IsPunctuation(','))
            {
                break;
            }

            var position = separator.Start;
            var before = char.IsWhiteSpace(text[position - 1]) ? string.Empty : " ";
            var after = char.IsWhiteSpace(text[position + 1]) ? string.Empty : " ";
            edits.Add(new JoinCommaEdit(offset + position, before + "CROSS JOIN" + after));

            var right = first;
            var group = sources[first - 1].Group;
            do
            {
                first--;
                editCounts[sources[first].Reference] = edits.Count;
            }
            while (first > 0 && sources[first - 1].Group == group);

            // An existing joined tree can stay intact as the left operand. Crossing another comma would put
            // it on the right of a CROSS JOIN and could change how its own joins associate.
            if (right - first > 1)
            {
                break;
            }
        }

        return edits.Count == 0 ? null : new CommaJoinOperands(edits, editCounts);
    }

    private static bool IsCatalogSource(TableSource source) =>
        !source.Reference.IsDerived && source.NamePartCount == 2 && source.Reference.Schema is not null;

    private static bool UsesQualifier(IReadOnlyList<SqlToken> tokens, int start, int end, string name)
    {
        for (var i = start; i + 1 < end; i++)
        {
            if (tokens[i].IsIdentifier && tokens[i + 1].IsPunctuation('.') &&
                string.Equals(tokens[i].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReserveEnclosingQualifiers(string text, IReadOnlyList<SqlToken> tokens, int scope, HashSet<string> taken,
        bool complete)
    {
        for (var opening = JoinContextAnalyzer.FindOpenGroup(tokens, scope); opening >= 0;
             opening = JoinContextAnalyzer.FindOpenGroup(tokens, opening))
        {
            var parent = JoinContextAnalyzer.CurrentQueryScope(text, tokens, opening);
            if (parent >= opening ||
                !(tokens[parent].IsWord("SELECT") || tokens[parent].IsWord("UPDATE") || tokens[parent].IsWord("DELETE")))
            {
                continue;
            }

            var end = CompletionContextAnalyzer.StatementEnd(text, tokens, parent + 1);
            if (!complete && end == tokens.Count)
            {
                return false;
            }

            var sources = TableSources.Collect(tokens, parent, end);
            // The source containing the subquery is still being written. Its own alias is outside the subquery.
            sources.RemoveAll(source => source.Start <= opening && opening <= source.End);
            if (!CanTrackQualifiers(tokens, parent, end, sources))
            {
                return false;
            }

            if (!tokens[parent].IsWord("SELECT"))
            {
                var target = WriteTarget(tokens, parent, end);
                if (target is null)
                {
                    return false;
                }

                taken.Add(target);
            }

            foreach (var source in sources)
            {
                taken.Add(source.Reference.ExposedName);
            }
        }

        return true;
    }

    // Grouped joins and special rowsets can expose aliases the source reader cannot account for.
    private static bool CanTrackQualifiers(IReadOnlyList<SqlToken> tokens, int start, int end, List<TableSource> sources) =>
        !sources.Any(s => s.Reference.IsDerived && s.Reference.Name.Length == 0 && s.Reference.AliasText is null) &&
        !HasComplexTableSource(tokens, start, end);

    private static bool IsSelectQuery(IReadOnlyList<SqlToken> tokens, int scope, int introducer)
    {
        if (!tokens[scope].IsWord("SELECT") || scope + 1 == introducer)
        {
            return false;
        }

        // REVOKE [GRANT OPTION FOR] UPDATE, SELECT ON ... FROM principal.
        var previous = scope > 0 ? tokens[scope - 1] : null;
        return previous is null || !(previous.IsPunctuation(',') || previous.IsWord("REVOKE") || previous.IsWord("FOR"));
    }

    // A completion span can include the rest of a partially typed multipart name, but never trivia or another token.
    private static bool IsNameSpan(IReadOnlyList<SqlToken> tokens, int length)
    {
        var end = 0;
        foreach (var token in tokens)
        {
            if (token.Start != end || !(token.IsIdentifier || token.IsPunctuation('.')))
            {
                return false;
            }

            end = token.End;
        }

        return end == length;
    }

    private static string? WriteTarget(IReadOnlyList<SqlToken> tokens, int scope, int end)
    {
        var delete = tokens[scope].IsWord("DELETE");
        if (!delete && !tokens[scope].IsWord("UPDATE"))
        {
            return null;
        }

        var target = scope + 1;
        if (target + 1 < end && tokens[target].IsWord("TOP") && tokens[target + 1].IsPunctuation('('))
        {
            target = TableSources.SkipGroup(tokens, target + 1, end);
            if (target < end && tokens[target].IsWord("PERCENT"))
            {
                target++;
            }
        }

        if (delete && target < end && tokens[target].IsWord("FROM"))
        {
            target++;
        }

        if (target >= end)
        {
            return null;
        }

        // A FROM/JOIN source can identify the UPDATE or DELETE target by name. Keep that binding intact.
        while (target + 2 < end && tokens[target + 1].IsPunctuation('.'))
        {
            target += tokens[target + 2].IsPunctuation('.') ? 1 : 2;
        }

        return TableSources.IsNamePart(tokens[target]) || tokens[target].Kind == SqlTokenKind.Variable ? tokens[target].Value : null;
    }

    private static bool HasComplexTableSource(IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (tokens[i].IsPunctuation('('))
            {
                i = TableSources.SkipGroup(tokens, i, end) - 1;
            }
            else if ((tokens[i].Kind == SqlTokenKind.Word && ComplexSources.Contains(tokens[i].Text)) ||
                     (tokens[i].IsWord("FOR") && i + 1 < end && tokens[i + 1].IsWord("SYSTEM_TIME")))
            {
                return true;
            }
        }

        return false;
    }

    private static string Initials(string name)
    {
        var initials = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsLetter(c) &&
                (i == 0 || !char.IsLetter(name[i - 1]) ||
                 (char.IsUpper(c) && (char.IsLower(name[i - 1]) ||
                                      (i + 1 < name.Length && char.IsLower(name[i + 1]))))))
            {
                initials.Append(char.ToLowerInvariant(c));
            }
        }

        return initials.Length == 0 ? "t" : initials.ToString();
    }
}
