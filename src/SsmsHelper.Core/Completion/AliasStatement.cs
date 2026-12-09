using System;
using SsmsHelper.Core.Parsing;

namespace SsmsHelper.Core.Completion;

/// <summary>Finds a complete region around an alias pick without tokenizing unrelated statements.</summary>
internal sealed class AliasStatement
{
    private const int ChunkSize = 4096;
    internal const int MaxStatementLength = 64 * 1024;
    private readonly int _length;
    private readonly Func<int, int, string> _read;
    private string _chunk = string.Empty;
    private int _chunkStart;
    private SqlLexicalContext.Scanner _lexical;
    private int _depth;

    private AliasStatement(int length, Func<int, int, string> read)
    {
        _length = length;
        _read = read;
    }

    public static (string Text, int Offset, bool HasUse, bool Complete)? Read(int length, Func<int, int, string> read, int start, int end) =>
        new AliasStatement(length, read).Find(start, end);

    private (string Text, int Offset, bool HasUse, bool Complete)? Find(int start, int end)
    {
        var statementStart = 0;
        var previousWord = -1;
        var previousWordEnd = -1;
        var hasUse = false;
        var inMerge = false;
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
                    continue;
                }

                if (_depth == 0 && c == ';')
                {
                    statementStart = i + 1;
                    previousWord = previousWordEnd = -1;
                    inMerge = false;
                }
                else if (IsWord(c))
                {
                    var wordEnd = WordEnd(i, start);
                    if (_depth == 0)
                    {
                        hasUse |= IsKeyword(i, wordEnd, "USE");
                        if (IsKeyword(i, wordEnd, "MERGE") && !IsJoinHint(wordEnd, start))
                        {
                            inMerge = true;
                        }
                        else if (!inMerge && IsKeyword(i, wordEnd, "SELECT"))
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
                if (TryBatchEnd(i, limit, out _) ||
                    (_depth == 0 && (c == ';' || ((c is 's' or 'S') && IsKeyword(i, WordEnd(i, limit), "SELECT")))))
                {
                    return (_read(statementStart, i - statementStart), statementStart, hasUse, true);
                }

                if (IsWord(c))
                {
                    i = WordEnd(i, limit);
                    continue;
                }
            }

            i = Advance(i, c);
        }

        return (_read(statementStart, limit - statementStart), statementStart, hasUse, limit == _length);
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
            _chunkStart = index / ChunkSize * ChunkSize;
            _chunk = _read(_chunkStart, Math.Min(ChunkSize, _length - _chunkStart));
        }

        return _chunk[index - _chunkStart];
    }
}
