using System.Collections.Generic;
using System.Linq;
using SsmsHelper.Core.Parsing;

namespace SsmsHelper.Core.Joins;

/// <summary>
/// Finds the JOIN being written at the caret and the tables already in scope. Works on incomplete
/// statements, which a full parser such as ScriptDom rejects, by scanning tokens of the current
/// statement and query level only.
/// </summary>
public static class JoinContextAnalyzer
{
    public static JoinContext? Analyze(string text, int caret)
    {
        if (caret < 0 || caret > text.Length || !SqlLexicalContext.IsCode(text, caret))
        {
            return null;
        }

        var tokens = SqlTokenizer.Tokenize(text, caret);
        var scope = CurrentQueryScope(text, tokens, tokens.Count);
        var references = TableSources.Collect(tokens, scope, tokens.Count);
        if (references.Count == 0)
        {
            return null;
        }

        var source = references[references.Count - 1];
        var target = source.Reference;
        if (!target.IsJoined || target.IsDerived || TableSources.IsCrossJoin(tokens, source.Start) || tokens[source.End].IsWord("AS"))
        {
            return null;
        }

        var previous = new List<TableReference>();
        foreach (var operand in TableSources.PreviousJoinOperands(references, references.Count - 1))
        {
            // A completed joined table exposes its names to the next JOIN. A subquery keeps its own scope.
            if (operand.Reference is { IsDerived: true, Name.Length: 0, AliasText: null } &&
                operand.Start + 1 < operand.End && !tokens[operand.Start + 1].IsWord("SELECT"))
            {
                var group = TableSources.Collect(tokens, operand.Start + 1, operand.End);
                previous.AddRange(group.Select(s => s.Reference));
            }
            else
            {
                previous.Add(operand.Reference);
            }
        }

        var after = source.End + 1;

        // "JOIN dbo.Orders o|": nothing typed after the table source yet.
        if (after == tokens.Count)
        {
            if (HasFollowingJoinSyntax(text, caret))
            {
                return null;
            }

            var needsSpace = caret > 0 && !char.IsWhiteSpace(text[caret - 1]);
            return new JoinContext(JoinContextKind.AfterJoinTarget, target, previous, caret, string.Empty, needsSpace ? " ON " : "ON ")
            {
                HasTableHints = source.HasHints,
            };
        }

        if (!tokens[after].IsWord("ON"))
        {
            return null;
        }

        var on = tokens[after];
        var rest = tokens.Skip(after + 1).ToList();

        // "ON|" or "ON |".
        if (rest.Count == 0)
        {
            return new JoinContext(JoinContextKind.AfterOn, target, previous, caret, string.Empty, on.End == caret ? " " : string.Empty);
        }

        // "ON o.Cus|": a partly typed qualified name directly before the caret filters the suggestions.
        if (IsPartialName(rest, caret))
        {
            var start = rest[0].Start;
            return new JoinContext(JoinContextKind.AfterOn, target, previous, start, text.Substring(start, caret - start), string.Empty);
        }

        return null;
    }

    private static bool HasFollowingJoinSyntax(string text, int caret)
    {
        const int lookAhead = 2000;
        var end = caret + System.Math.Min(lookAhead, text.Length - caret);
        var next = SqlTokenizer.NextToken(text, caret, end);
        if (next is null)
        {
            return false;
        }

        // Never insert ON before a table's hints, function arguments or temporal clause.
        if (next.IsPunctuation('(') || (next.IsWord("FOR") && SqlTokenizer.NextToken(text, next.End, end)?.IsWord("SYSTEM_TIME") == true))
        {
            return true;
        }

        if (!TableSources.StartsJoinContinuation(next))
        {
            return false;
        }

        if (next.IsWord("WITH") || next.IsWord("ON"))
        {
            return next.End == text.Length || !SqlTokenizer.IsWordPart(text[next.End]);
        }

        // Only tokenize the rest of the window for a possible nested join.
        var tokens = SqlTokenizer.Tokenize(text, next.Start, end);
        return TableSources.HasFollowingOn(text, tokens, 0, tokens.Count);
    }

    /// <summary>Index of the first token of the query level the caret is in.</summary>
    internal static int CurrentQueryScope(string text, IReadOnlyList<SqlToken> tokens, int end)
    {
        // Statement start: after the last ';' or GO batch separator.
        var statementStart = 0;
        for (var i = end - 1; i >= 0; i--)
        {
            if (tokens[i].IsPunctuation(';') || TableSources.IsBatchSeparator(text, tokens[i]))
            {
                statementStart = i + 1;
                break;
            }
        }

        // Innermost unclosed '(' before the caret: the caret is inside a subquery or CTE body.
        var opening = FindOpenGroup(tokens, end, statementStart);
        var groupStart = opening < 0 ? statementStart : opening + 1;

        // Last SELECT/UPDATE/DELETE at this level, so UNION branches and CTE bodies are kept apart.
        var scopeStart = groupStart;
        var depth = 0;
        for (var i = groupStart; i < end; i++)
        {
            var token = tokens[i];
            if (token.IsPunctuation('('))
            {
                depth++;
            }
            else if (token.IsPunctuation(')'))
            {
                depth--;
            }
            else if (depth == 0 && (token.IsWord("SELECT") || token.IsWord("UPDATE") || token.IsWord("DELETE")))
            {
                scopeStart = i;
            }
        }

        return scopeStart;
    }

    internal static int FindOpenGroup(IReadOnlyList<SqlToken> tokens, int end, int start = 0)
    {
        var depth = 0;
        for (var i = end - 1; i >= start; i--)
        {
            if (tokens[i].IsPunctuation(')'))
            {
                depth++;
            }
            else if (tokens[i].IsPunctuation('('))
            {
                if (depth == 0)
                {
                    return i;
                }

                depth--;
            }
            else if (depth == 0 && tokens[i].IsPunctuation(';'))
            {
                break;
            }
        }

        return -1;
    }

    /// <summary>True for "o", "o.", "o.Cust" written without spaces and ending at the caret.</summary>
    internal static bool IsPartialName(IReadOnlyList<SqlToken> rest, int caret)
    {
        if (rest[rest.Count - 1].End != caret)
        {
            return false;
        }

        for (var i = 0; i < rest.Count; i++)
        {
            var token = rest[i];
            if (!(token.IsIdentifier || token.IsPunctuation('.')))
            {
                return false;
            }

            if (i > 0 && rest[i - 1].End != token.Start)
            {
                return false;
            }
        }

        return true;
    }
}
