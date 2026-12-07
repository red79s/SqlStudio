using System.Collections.Generic;

namespace SqlCommandCompleter.Joins
{
    public enum SqlTokenKind
    {
        Word,
        QuotedIdentifier,
        String,
        Number,
        Symbol,
        Comment,
        Whitespace
    }

    public sealed class SqlToken
    {
        public SqlTokenKind Kind { get; set; }
        public int Start { get; set; }
        public int Length { get; set; }
        public int End => Start + Length;
        public string Text { get; set; }

        /// <summary>
        /// Parenthesis depth. A '(' and its matching ')' have the depth outside the parentheses,
        /// the tokens between them one more.
        /// </summary>
        public int Depth { get; set; }

        public bool IsTrivia => Kind == SqlTokenKind.Whitespace || Kind == SqlTokenKind.Comment;
        public bool IsIdentifier => Kind == SqlTokenKind.Word || Kind == SqlTokenKind.QuotedIdentifier;

        public bool IsWord(string word) =>
            Kind == SqlTokenKind.Word && string.Equals(Text, word, System.StringComparison.OrdinalIgnoreCase);

        public bool IsSymbol(char c) => Kind == SqlTokenKind.Symbol && Text.Length == 1 && Text[0] == c;

        /// <summary>
        /// Identifier without quotes: [Order] / "Order" / `Order` -> Order.
        /// </summary>
        public string IdentifierValue
        {
            get
            {
                if (Kind != SqlTokenKind.QuotedIdentifier || Text.Length < 2)
                    return Text;

                var open = Text[0];
                var close = open == '[' ? ']' : open;
                var inner = Text.Substring(1, Text[Text.Length - 1] == close ? Text.Length - 2 : Text.Length - 1);
                return inner.Replace(new string(close, 2), close.ToString());
            }
        }

        public override string ToString() => $"{Kind} '{Text}' @{Start} d{Depth}";
    }

    /// <summary>
    /// Dialect neutral SQL tokenizer. Understands strings, quoted identifiers ([x], "x", `x`),
    /// line and (nested) block comments, and tracks parenthesis depth.
    /// </summary>
    public static class SqlLexer
    {
        public static List<SqlToken> Tokenize(string text) => Tokenize(text, 0, text?.Length ?? 0);

        public static List<SqlToken> Tokenize(string text, int start, int end)
        {
            var tokens = new List<SqlToken>();
            if (string.IsNullOrEmpty(text))
                return tokens;

            int depth = 0;
            int i = start;
            while (i < end)
            {
                char c = text[i];
                int tokenStart = i;
                SqlTokenKind kind;

                if (char.IsWhiteSpace(c))
                {
                    while (i < end && char.IsWhiteSpace(text[i])) i++;
                    kind = SqlTokenKind.Whitespace;
                }
                else if (c == '-' && Peek(text, i + 1, end) == '-')
                {
                    while (i < end && text[i] != '\n' && text[i] != '\r') i++;
                    kind = SqlTokenKind.Comment;
                }
                else if (c == '/' && Peek(text, i + 1, end) == '*')
                {
                    int nesting = 0;
                    while (i < end)
                    {
                        if (text[i] == '/' && Peek(text, i + 1, end) == '*') { nesting++; i += 2; }
                        else if (text[i] == '*' && Peek(text, i + 1, end) == '/') { nesting--; i += 2; if (nesting == 0) break; }
                        else i++;
                    }
                    kind = SqlTokenKind.Comment;
                }
                else if (c == '\'' || (IsStringPrefix(c) && Peek(text, i + 1, end) == '\''))
                {
                    if (c != '\'') i++;
                    i = SkipQuoted(text, i, end, '\'');
                    kind = SqlTokenKind.String;
                }
                else if (c == '"' || c == '`')
                {
                    i = SkipQuoted(text, i, end, c);
                    kind = SqlTokenKind.QuotedIdentifier;
                }
                else if (c == '[')
                {
                    i = SkipQuoted(text, i, end, ']');
                    kind = SqlTokenKind.QuotedIdentifier;
                }
                else if (char.IsDigit(c))
                {
                    while (i < end && (char.IsLetterOrDigit(text[i]) || text[i] == '.' || text[i] == '_')) i++;
                    kind = SqlTokenKind.Number;
                }
                else if (IsWordStart(c))
                {
                    while (i < end && IsWordPart(text[i])) i++;
                    kind = SqlTokenKind.Word;
                }
                else
                {
                    i++;
                    kind = SqlTokenKind.Symbol;
                }

                var token = new SqlToken
                {
                    Kind = kind,
                    Start = tokenStart,
                    Length = i - tokenStart,
                    Text = text.Substring(tokenStart, i - tokenStart)
                };

                if (token.IsSymbol(')') && depth > 0)
                    depth--;
                token.Depth = depth;
                if (token.IsSymbol('('))
                    depth++;

                tokens.Add(token);
            }

            return tokens;
        }

        private static char Peek(string text, int index, int end) => index < end ? text[index] : '\0';

        private static bool IsStringPrefix(char c) =>
            c == 'N' || c == 'n' || c == 'E' || c == 'e' || c == 'X' || c == 'x' || c == 'B' || c == 'b';

        private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_' || c == '@' || c == '#' || c == '$';

        private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';

        /// <summary>
        /// Skips a quoted section starting at text[start] (the opening quote), where a doubled
        /// closing quote is an escaped quote. Returns the index after the closing quote.
        /// </summary>
        private static int SkipQuoted(string text, int start, int end, char close)
        {
            int i = start + 1;
            while (i < end)
            {
                if (text[i] == close)
                {
                    if (Peek(text, i + 1, end) == close)
                    {
                        i += 2;
                        continue;
                    }
                    return i + 1;
                }
                i++;
            }
            return end;
        }
    }
}
