using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using SsmsHelper.Core.Joins;
using SsmsHelper.Core.Metadata;
using SsmsHelper.Core.Parsing;
using SsmsHelper.Core.Settings;

namespace SsmsHelper.Core.Completion;

public sealed record TableCompletionCommit(string? Alias = null, JoinContext? Join = null, string? JoinCondition = null,
    IReadOnlyList<JoinCommaEdit>? CommaEdits = null, string? Hints = null, int? ExistingAliasEnd = null)
{
    public string HintClause => Hints is null ? string.Empty : " WITH (" + Hints + ")";

    public string Replacement(string tableName) => tableName +
        (Alias is null ? string.Empty : " " + Alias) +
        (ExistingAliasEnd is null ? HintClause : string.Empty) +
        (JoinCondition is null ? string.Empty : " ON " + JoinCondition);
}

/// <summary>Plans the edits for a table or view accepted from the completion list.</summary>
public static class TableCompletion
{
    private static readonly HashSet<string> ComplexSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "PIVOT", "UNPIVOT", "OPENDATASOURCE", "OPENQUERY", "OPENROWSET", "OPENXML", "OPENJSON",
        "CONTAINSTABLE", "FREETEXTTABLE", "SEMANTICKEYPHRASETABLE", "SEMANTICSIMILARITYDETAILSTABLE", "SEMANTICSIMILARITYTABLE",
    };

    /// <param name="schemaForAutoJoin">Cached schema when automatic JOIN insertion is enabled.</param>
    public static TableCompletionCommit? Plan(string text, int start, int end, string tableName, bool autoAlias,
        DatabaseSchema? schemaForAutoJoin = null, string? defaultHints = null) =>
        Plan(text.Length, text.Substring, start, end, tableName, autoAlias, schemaForAutoJoin, defaultHints);

    /// <summary>Reads snapshot ranges on demand so completion does not copy the whole editor buffer.</summary>
    public static TableCompletionCommit? Plan(int length, Func<int, int, string> read, int start, int end, string tableName,
        bool autoAlias, DatabaseSchema? schemaForAutoJoin = null, string? defaultHints = null,
        CancellationToken cancellationToken = default)
    {
        var checkHints = TableHints.TryNormalize(defaultHints, out var hints) && hints.Length > 0;
        if ((!autoAlias && !checkHints) || cancellationToken.IsCancellationRequested ||
            start <= 0 || end < start || end > length || end - start > AliasStatement.MaxStatementLength)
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
            AliasStatement.Read(length, read, start, end, checkHints, cancellationToken) is not { } statement)
        {
            return null;
        }

        return PlanInStatement(statement.Text, statement.Offset, start - statement.Offset, end - statement.Offset, tableName,
            replacedTokens, statement.HasUse, statement.Complete, autoAlias, schemaForAutoJoin, statement.CheckHints ? hints : null);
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

    private static TableCompletionCommit? PlanInStatement(string text, int offset, int start, int end, string tableName,
        IReadOnlyList<SqlToken> replacedTokens, bool hasUse, bool complete, bool autoAlias, DatabaseSchema? schemaForAutoJoin,
        string? hints)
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

        // A joined group shares its SELECT's qualifiers, but its ON can only reference local operands.
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queryStart = scope;
        var queryEnd = statementEnd;
        if (tokens[introducer].IsWord("JOIN") && TableSources.StartsJoinedGroup(tokens, scope))
        {
            var query = EnclosingSelect(completed, tokens, scope, complete, taken);
            if (query is null)
            {
                return null;
            }

            (queryStart, queryEnd) = query.Value;
        }

        var select = IsSelectQuery(tokens, queryStart, introducer);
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
        if (source.Reference.IsDerived ||
            (sourceIndex == 0 && !tokens[introducer].IsWord("FROM")) ||
            next?.IsPunctuation('.') == true || next?.IsWord("TABLESAMPLE") == true)
        {
            return null;
        }

        var sourceTail = source.End + 1 < statementEnd ? tokens[source.End + 1] : null;
        var hasAlias = source.Reference.AliasText is not null;
        var canGenerateAlias = autoAlias && !hasAlias && (source.End == nameEnd || source.HasHints);
        var canAddHints = hints is not null && complete && select && !source.HasHints &&
            (hasAlias || source.End == nameEnd) && source.NamePartCount <= 4 &&
            TableSources.CanFollowTableSource(sourceTail) &&
            (sourceTail?.IsWord("ON") != true || (source.Reference.IsJoined && !TableSources.IsCrossJoin(tokens, nameStart))) &&
            (!hasAlias || IsReliableAlias(tokens, source.End)) &&
            IsSelectStatement(completed, tokens, source);
        if ((!canGenerateAlias && !canAddHints) || !CanTrackQualifiers(tokens, scope, statementEnd, sources))
        {
            return null;
        }

        var plan = canAddHints
            ? new TableCompletionCommit(Hints: hints,
                ExistingAliasEnd: hasAlias ? offset + tokens[source.End].End - (insertedEnd - end) : null)
            : null;
        if (!canGenerateAlias)
        {
            return plan;
        }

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
        if (UsesQualifier(tokens, queryStart, nameStart, objectName) ||
            UsesQualifier(tokens, nameEnd + 1, queryEnd, objectName))
        {
            return plan;
        }

        if (!TryReserveEnclosingQualifiers(completed, tokens, queryStart, taken, complete))
        {
            return plan;
        }

        var initials = Initials(objectName);
        var candidate = initials;
        for (var suffix = 2; !TableSources.IsRegularAlias(candidate) || taken.Contains(candidate); suffix++)
        {
            candidate = initials + suffix.ToString(CultureInfo.InvariantCulture);
        }

        plan = (plan ?? new TableCompletionCommit()) with { Alias = candidate };

        var suggestJoin = source.Reference.IsJoined && !TableSources.IsCrossJoin(tokens, nameStart) &&
                          !source.HasHints && !TableSources.HasFollowingOn(completed, tokens, nameEnd + 1, statementEnd);
        if (!suggestJoin || !IsCatalogSource(source) || hasUse)
        {
            return plan;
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
            return plan;
        }

        var target = source.Reference with { AliasText = candidate };
        if (JoinSuggester.HasConflictingExposedNames(sources.Select((s, i) => i == sourceIndex ? target : s.Reference)))
        {
            return plan;
        }

        var join = new JoinContext(JoinContextKind.AfterJoinTarget, target,
            operands.Select(s => s.Reference).ToList(), offset + start + plan.Replacement(tableName).Length, string.Empty, " ON ")
        {
            CatalogOperands = catalogOperands,
            CommaOperands = commaOperands,
        };
        if (schemaForAutoJoin is null ||
            JoinSuggester.Resolve(join.Target, schemaForAutoJoin, "dbo") is null ||
            joinOperands.Any(operand => !IsCatalogSource(operand) ||
                                        JoinSuggester.Resolve(operand.Reference, schemaForAutoJoin, "dbo") is null))
        {
            return plan with { Join = join };
        }

        var foreignKey = JoinSuggester.FindOnlyForeignKey(join, schemaForAutoJoin);
        return foreignKey is null
            ? plan with { Join = join }
            : plan with { JoinCondition = foreignKey.Condition, CommaEdits = foreignKey.CommaEdits };
    }

    // The local SELECT scope can be inside an INSERT, a module definition, or a CTE whose main statement writes.
    // The statement reader retains a leading WITH, including CTE names that can shadow unqualified table names.
    private static bool IsSelectStatement(string text, IReadOnlyList<SqlToken> tokens, TableSource source)
    {
        var i = 0;
        if (tokens[i].IsWord("WITH"))
        {
            do
            {
                if (++i >= tokens.Count || !TableSources.IsNamePart(tokens[i]) ||
                    (source.NamePartCount == 1 && string.Equals(tokens[i].Value, source.Reference.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                i++;
                if (i < tokens.Count && tokens[i].IsPunctuation('('))
                {
                    i = TableSources.SkipGroup(tokens, i, tokens.Count);
                }

                if (i + 1 >= tokens.Count || !tokens[i].IsWord("AS") || !tokens[i + 1].IsPunctuation('('))
                {
                    return false;
                }

                i = TableSources.SkipGroup(tokens, i + 1, tokens.Count);
            }
            while (i < tokens.Count && tokens[i].IsPunctuation(','));
        }

        if (i >= tokens.Count || !tokens[i].IsWord("SELECT"))
        {
            return false;
        }

        while (true)
        {
            var end = CompletionContextAnalyzer.StatementEnd(text, tokens, i + 1);
            for (i++; i < end; i++)
            {
                if (tokens[i].IsWord("INTO"))
                {
                    return false;
                }

                if (tokens[i].IsWord("OPTION") && i + 1 < end && tokens[i + 1].IsPunctuation('('))
                {
                    var optionEnd = TableSources.SkipGroup(tokens, i + 1, end);
                    for (i += 2; i + 1 < optionEnd; i++)
                    {
                        if (tokens[i].IsWord("TABLE") && tokens[i + 1].IsWord("HINT"))
                        {
                            return false;
                        }
                    }

                    i = optionEnd - 1;
                }
                else if (tokens[i].IsPunctuation('('))
                {
                    i = TableSources.SkipGroup(tokens, i, end) - 1;
                }
            }

            if (source.Start < end)
            {
                return true;
            }

            // A retained CTE header can precede multiple SELECT branches of the same statement.
            if (end == tokens.Count || !tokens[end].IsWord("SELECT"))
            {
                return false;
            }

            var separator = tokens[end - 1].IsWord("ALL") ? tokens[end - 2] : tokens[end - 1];
            if (!(separator.IsWord("UNION") || separator.IsWord("EXCEPT") || separator.IsWord("INTERSECT")))
            {
                return false;
            }
        }
    }

    private static bool IsReliableAlias(IReadOnlyList<SqlToken> tokens, int alias)
    {
        var token = tokens[alias];
        return SqlLexicalContext.IsCode(token.Text, token.Text.Length) &&
               (token.Kind != SqlTokenKind.Word || tokens[alias - 1].IsWord("AS") || !TableHints.IsLegacyHint(token.Value));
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

    private static (int Start, int End)? EnclosingSelect(string text, IReadOnlyList<SqlToken> tokens, int scope, bool complete,
        HashSet<string> taken)
    {
        do
        {
            var opening = scope - 1;
            while (opening > 0 && tokens[opening - 1].IsPunctuation('('))
            {
                opening--;
            }

            scope = JoinContextAnalyzer.CurrentQueryScope(text, tokens, opening);
            var end = CompletionContextAnalyzer.StatementEnd(text, tokens, scope + 1);
            if (scope >= opening || opening >= end || (!complete && end == tokens.Count))
            {
                return null;
            }

            // Confirm the parentheses are a FROM source, not a comma in a SELECT list or expression.
            var sources = TableSources.Collect(tokens, scope, end);
            if (sources.RemoveAll(s => s.Start == opening && s.Reference.AliasText is null) != 1 ||
                !CanTrackQualifiers(tokens, scope, end, sources))
            {
                return null;
            }

            taken.UnionWith(sources.Select(s => s.Reference.ExposedName));
            if (IsSelectQuery(tokens, scope, opening - 1))
            {
                return (scope, end);
            }
        }
        while (TableSources.StartsJoinedGroup(tokens, scope));

        return null;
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
