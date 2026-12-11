using System;
using System.Threading;
using SsmsHelper.Core.Parsing;

namespace SsmsHelper.Core.Completion;

/// <summary>Finds a bounded region around a table pick without tokenizing unrelated statements.</summary>
internal sealed class AliasStatement
{
    private const int ChunkSize = 4096;
    internal const int MaxStatementLength = 64 * 1024;
    private readonly int _length;
    private readonly Func<int, int, string> _read;
    private readonly CancellationToken _cancellationToken;
    private string _chunk = string.Empty;
    private int _chunkStart;
    private SqlLexicalContext.Scanner _lexical;
    private int _depth;

    private AliasStatement(int length, Func<int, int, string> read, CancellationToken cancellationToken)
    {
        _length = length;
        _read = read;
        _cancellationToken = cancellationToken;
    }

    public static (string Text, int Offset, bool HasUse, bool Complete, bool CheckHints)? Read(
        int length, Func<int, int, string> read, int start, int end, bool checkHints, CancellationToken cancellationToken) =>
        new AliasStatement(length, read, cancellationToken).Find(start, end, checkHints);

    private (string Text, int Offset, bool HasUse, bool Complete, bool CheckHints)? Find(int start, int end, bool checkHints)
    {
        var statementStart = 0;
        var previousWord = -1;
        var previousWordEnd = -1;
        var hasUse = false;
        var inMerge = false;
        var atStatementStart = true;
        var cteStart = -1;
        var sawSelect = false;
        var mayAddHints = false;
        var moduleDefinition = false;
        var i = 0;
        while (i < start)
        {
            var c = At(i);
            if (_lexical.State == SqlLexicalState.Code)
            {
                if (TryBatchEnd(i, start, out var batchEnd))
                {
                    i = statementStart = batchEnd;
                    previousWord = previousWordEnd = -1;
                    _depth = 0;
                    inMerge = false;
                    atStatementStart = true;
                    cteStart = -1;
                    sawSelect = mayAddHints = moduleDefinition = false;
                    continue;
                }

                if (_depth == 0 && c == ';')
                {
                    statementStart = i + 1;
                    previousWord = previousWordEnd = -1;
                    inMerge = false;
                    atStatementStart = true;
                    cteStart = -1;
                    sawSelect = mayAddHints = false;
                }
                else if (IsWord(c))
                {
                    var wordEnd = WordEnd(i, start);
                    if (_depth == 0)
                    {
                        hasUse |= IsKeyword(i, wordEnd, "USE");
                        var merge = IsKeyword(i, wordEnd, "MERGE") && !IsJoinHint(wordEnd, start);
                        var select = IsKeyword(i, wordEnd, "SELECT");
                        if (checkHints)
                        {
                            if (atStatementStart)
                            {
                                atStatementStart = false;
                                cteStart = IsKeyword(i, wordEnd, "WITH") ? i : -1;
                                mayAddHints = select || cteStart >= 0;
                            }

                            // Definitions can contain semicolons in their bodies. GO ends the definition.
                            if (!moduleDefinition &&
                                (IsKeyword(previousWord, previousWordEnd, "CREATE") || IsKeyword(previousWord, previousWordEnd, "ALTER")) &&
                                (IsKeyword(i, wordEnd, "VIEW") || IsKeyword(i, wordEnd, "PROC") ||
                                 IsKeyword(i, wordEnd, "PROCEDURE") || IsKeyword(i, wordEnd, "FUNCTION") ||
                                 IsKeyword(i, wordEnd, "TRIGGER")))
                            {
                                moduleDefinition = true;
                            }

                            if (mayAddHints && (merge || IsKeyword(i, wordEnd, "INSERT") || IsKeyword(i, wordEnd, "UPDATE") ||
                                IsKeyword(i, wordEnd, "DELETE") || IsKeyword(i, wordEnd, "INTO") || IsKeyword(i, wordEnd, "SET") ||
                                IsKeyword(i, wordEnd, "CREATE") || IsKeyword(i, wordEnd, "ALTER") ||
                                IsKeyword(i, wordEnd, "DROP") || IsKeyword(i, wordEnd, "TRUNCATE")))
                            {
                                mayAddHints = false;
                            }

                            sawSelect |= select;
                        }

                        if (merge)
                        {
                            inMerge = true;
                        }
                        else if (!inMerge && select)
                        {
                            // Keep permission syntax that the planner needs to distinguish from a query.
                            statementStart = previousWord >= statementStart &&
                                             (At(previousWord) == ',' || IsKeyword(previousWord, previousWordEnd, "FOR") ||
                                              IsKeyword(previousWord, previousWordEnd, "REVOKE"))
                                ? previousWord
                                : i;
                        }

                        previousWord = i;
                        previousWordEnd = wordEnd;
                    }

                    i = wordEnd;
                    continue;
                }
                else if (_depth == 0 && !char.IsWhiteSpace(c) && !(c == '/' && At(i + 1) == '*') &&
                         !(c == '-' && At(i + 1) == '-'))
                {
                    previousWord = i;
                    previousWordEnd = i + 1;
                }
            }

            i = Advance(i, c);
        }

        mayAddHints &= !moduleDefinition;
        if (mayAddHints && cteStart >= 0)
        {
            // Keep the CTE declarations when there is room to examine their names and outer statement.
            mayAddHints = end - cteStart <= MaxStatementLength;
            if (mayAddHints)
            {
                statementStart = cteStart;
            }
        }

        if (_lexical.State != SqlLexicalState.Code || inMerge || end - statementStart > MaxStatementLength)
        {
            return null;
        }

        // The replacement is a single identifier span. Scan past it as if the selected name were in place.
        var limit = statementStart + Math.Min(MaxStatementLength, _length - statementStart);
        i = end;
        while (i < limit)
        {
            var c = At(i);
            if (_lexical.State == SqlLexicalState.Code)
            {
                if (TryBatchEnd(i, limit, out _) || (_depth == 0 && c == ';'))
                {
                    return (_read(statementStart, i - statementStart), statementStart, hasUse, true, mayAddHints);
                }

                if (IsWord(c))
                {
                    var wordEnd = WordEnd(i, limit);
                    if (_depth == 0 && IsKeyword(i, wordEnd, "SELECT"))
                    {
                        if (!mayAddHints || cteStart < 0 || sawSelect)
                        {
                            return (_read(statementStart, i - statementStart), statementStart, hasUse, true, mayAddHints);
                        }

                        sawSelect = true;
                    }

                    i = wordEnd;
                    continue;
                }
            }

            i = Advance(i, c);
        }

        return (_read(statementStart, limit - statementStart), statementStart, hasUse, limit == _length, mayAddHints);
    }

    private int Advance(int index, char c)
    {
        if (_lexical.State == SqlLexicalState.Code)
        {
            if (c == '(')
            {
                _depth++;
            }
            else if (c == ')' && _depth > 0)
            {
                _depth--;
            }
        }

        return index + _lexical.Advance(c, At(index + 1));
    }

    private bool TryBatchEnd(int start, int limit, out int end)
    {
        end = start;
        if (At(start) is not ('g' or 'G') || start + 2 > limit || !IsKeyword(start, start + 2, "GO") || IsWord(At(start + 2)))
        {
            return false;
        }

        for (var i = start - 1; i >= 0 && At(i) != '\n'; i--)
        {
            if (!char.IsWhiteSpace(At(i)))
            {
                return false;
            }
        }

        var tail = SkipLineSpace(start + 2, limit);
        while (tail < limit && char.IsDigit(At(tail)))
        {
            tail++;
        }

        tail = SkipLineSpace(tail, limit);
        if (tail < limit && At(tail) == '-' && At(tail + 1) == '-')
        {
            while (tail < limit && At(tail) != '\n')
            {
                tail++;
            }
        }

        if (tail < limit && At(tail) != '\n')
        {
            return false;
        }

        end = tail < limit ? tail + 1 : tail;
        return true;
    }

    private bool IsJoinHint(int start, int limit)
    {
        while (start < limit)
        {
            var c = At(start);
            if (char.IsWhiteSpace(c))
            {
                start++;
            }
            else if ((c == '/' && At(start + 1) == '*') || (c == '-' && At(start + 1) == '-'))
            {
                var comment = new SqlLexicalContext.Scanner();
                do
                {
                    start += comment.Advance(At(start), At(start + 1));
                }
                while (start < limit && comment.State != SqlLexicalState.Code);
            }
            else
            {
                return IsKeyword(start, WordEnd(start, limit), "JOIN");
            }
        }

        return false;
    }

    private int SkipLineSpace(int index, int limit)
    {
        while (index < limit && At(index) is ' ' or '\t' or '\r')
        {
            index++;
        }

        return index;
    }

    private int WordEnd(int start, int limit)
    {
        while (start < limit && IsWord(At(start)))
        {
            start++;
        }

        return start;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

    private bool IsKeyword(int start, int end, string keyword)
    {
        if (end - start != keyword.Length)
        {
            return false;
        }

        for (var i = 0; i < keyword.Length; i++)
        {
            if (char.ToUpperInvariant(At(start + i)) != keyword[i])
            {
                return false;
            }
        }

        return true;
    }

    private char At(int index)
    {
        if (index >= _length)
        {
            return '\0';
        }

        if ((uint)(index - _chunkStart) >= (uint)_chunk.Length)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _chunkStart = index / ChunkSize * ChunkSize;
            _chunk = _read(_chunkStart, Math.Min(ChunkSize, _length - _chunkStart));
        }

        return _chunk[index - _chunkStart];
    }
}
