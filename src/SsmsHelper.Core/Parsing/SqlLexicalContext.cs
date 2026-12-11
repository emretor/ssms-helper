namespace SsmsHelper.Core.Parsing;

/// <summary>Where a position falls lexically in T-SQL text.</summary>
public enum SqlLexicalState
{
    Code,
    LineComment,
    BlockComment,
    StringLiteral,
    BracketIdentifier,
    QuotedIdentifier,
}

/// <summary>
/// Minimal T-SQL scanner that answers "is this position inside code, or inside a comment,
/// string or delimited identifier?". Handles nested block comments, doubled-quote escapes
/// ('it''s', [a]]b], "a""b") and N'...' literals.
/// </summary>
public static class SqlLexicalContext
{
    public static SqlLexicalState GetState(string text, int position)
    {
        if (position > text.Length)
        {
            position = text.Length;
        }

        var scanner = new Scanner();
        var i = 0;
        while (i < position)
        {
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            i += scanner.Advance(text[i], next, i + 1 < position);
        }

        return scanner.State;
    }

    public static bool IsCode(string text, int position) => GetState(text, position) == SqlLexicalState.Code;

    /// <summary>Lexical state for a forward scan that doesn't need to allocate tokens.</summary>
    internal struct Scanner
    {
        private int _commentDepth;

        public SqlLexicalState State { get; private set; }

        public int Advance(char c, char next, bool includeNext = true)
        {
            switch (State)
            {
                case SqlLexicalState.Code:
                    if (c == '-' && next == '-')
                    {
                        State = SqlLexicalState.LineComment;
                        return 2;
                    }

                    if (c == '/' && next == '*')
                    {
                        State = SqlLexicalState.BlockComment;
                        _commentDepth = 1;
                        return 2;
                    }

                    State = c switch
                    {
                        '\'' => SqlLexicalState.StringLiteral,
                        '[' => SqlLexicalState.BracketIdentifier,
                        '"' => SqlLexicalState.QuotedIdentifier,
                        _ => SqlLexicalState.Code,
                    };
                    break;

                case SqlLexicalState.LineComment:
                    if (c == '\n')
                    {
                        State = SqlLexicalState.Code;
                    }

                    break;

                case SqlLexicalState.BlockComment:
                    if (c == '/' && next == '*')
                    {
                        _commentDepth++;
                        return 2;
                    }

                    if (c == '*' && next == '/')
                    {
                        if (--_commentDepth == 0)
                        {
                            State = SqlLexicalState.Code;
                        }

                        return 2;
                    }

                    break;

                case SqlLexicalState.StringLiteral:
                    return CloseDelimited(c, next, '\'', includeNext);

                case SqlLexicalState.BracketIdentifier:
                    return CloseDelimited(c, next, ']', includeNext);

                case SqlLexicalState.QuotedIdentifier:
                    return CloseDelimited(c, next, '"', includeNext);
            }

            return 1;
        }

        private int CloseDelimited(char c, char next, char close, bool includeNext)
        {
            if (c != close)
            {
                return 1;
            }

            // Both characters must lie in the scanned range.
            if (includeNext && next == close)
            {
                return 2;
            }

            State = SqlLexicalState.Code;
            return 1;
        }
    }
}
