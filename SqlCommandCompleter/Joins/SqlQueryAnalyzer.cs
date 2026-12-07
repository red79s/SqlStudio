using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlCommandCompleter.Joins
{
    /// <summary>
    /// The statement under the caret, split into tokens, and the SELECT queries found in it.
    /// </summary>
    public sealed class SqlStatementAnalysis
    {
        public string Text { get; set; }
        public int StatementStart { get; set; }
        public int StatementEnd { get; set; }
        public List<SqlToken> Tokens { get; set; }

        /// <summary>Index of the matching ')' for each '(' token index (and the reverse).</summary>
        public Dictionary<int, int> MatchingParenthesis { get; set; }

        /// <summary>The SELECT that the caret is in, or null when the caret is not in a SELECT ... FROM.</summary>
        public SelectQuery Query { get; set; }

        /// <summary>Every SELECT ... FROM in the statement, including subqueries and CTEs.</summary>
        public List<SelectQuery> AllQueries { get; set; } = new List<SelectQuery>();
    }

    /// <summary>
    /// Finds the SELECT at the caret, its FROM tables and where a join can be added,
    /// without depending on a specific SQL dialect.
    /// </summary>
    public static class SqlQueryAnalyzer
    {
        private static readonly HashSet<string> SetOperators = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "UNION", "EXCEPT", "INTERSECT", "MINUS"
        };

        private static readonly HashSet<string> FromClauseTerminators = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WHERE", "GROUP", "HAVING", "ORDER", "LIMIT", "OFFSET", "FETCH", "FOR", "OPTION", "WINDOW", "QUALIFY",
            "RETURNING", "CONNECT", "START", "UNION", "EXCEPT", "INTERSECT", "MINUS", "INTO"
        };

        private static readonly HashSet<string> JoinModifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "NATURAL"
        };

        /// <summary>Words that cannot be a table alias.</summary>
        private static readonly HashSet<string> NotAnAlias = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ON", "USING", "WHERE", "GROUP", "ORDER", "HAVING", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS",
            "NATURAL", "WITH", "LIMIT", "OFFSET", "FETCH", "FOR", "OPTION", "UNION", "EXCEPT", "INTERSECT", "MINUS", "WINDOW",
            "TABLESAMPLE", "PIVOT", "UNPIVOT", "APPLY", "AS", "SELECT", "FROM", "INTO", "RETURNING", "CONNECT", "START",
            "QUALIFY", "SET", "VALUES", "LATERAL"
        };

        /// <summary>
        /// Returns the start and end offset of the statement at the caret. Statements are separated by ';'
        /// and by lines that only contain GO.
        /// </summary>
        public static (int Start, int End) GetStatementRange(string text, int caret)
        {
            text = text ?? "";
            caret = Math.Max(0, Math.Min(caret, text.Length));

            var tokens = SqlLexer.Tokenize(text);
            var separators = new List<(int Start, int End)>();
            foreach (var token in tokens)
            {
                if (token.IsSymbol(';') || (token.IsWord("GO") && IsAloneOnLine(text, token)))
                    separators.Add((token.Start, token.End));
            }

            var statements = new List<(int Start, int End)>();
            int start = 0;
            foreach (var separator in separators)
            {
                statements.Add((start, separator.Start));
                start = separator.End;
            }
            statements.Add((start, text.Length));

            int index = statements.FindIndex(s => s.Start <= caret && caret <= s.End);
            if (index < 0)
                index = statements.Count - 1;

            // Caret right after "...;" with the next statement further down: use the statement before.
            if (index > 0)
            {
                var current = statements[index];
                var firstSignificant = tokens.FirstOrDefault(t => t.Start >= current.Start && t.End <= current.End && !t.IsTrivia);
                bool nothingBeforeCaret = firstSignificant == null || firstSignificant.Start >= caret;
                if (nothingBeforeCaret && (firstSignificant == null || ContainsLineBreak(text, caret, firstSignificant.Start)))
                    index--;
            }

            return statements[index];
        }

        public static SqlStatementAnalysis Analyze(string text, int caret)
        {
            text = text ?? "";
            caret = Math.Max(0, Math.Min(caret, text.Length));
            var (start, end) = GetStatementRange(text, caret);

            var analysis = new SqlStatementAnalysis
            {
                Text = text,
                StatementStart = start,
                StatementEnd = end,
                Tokens = SqlLexer.Tokenize(text, start, end)
            };
            analysis.MatchingParenthesis = MatchParentheses(analysis.Tokens);

            // Scopes: the statement itself and the inside of every pair of parentheses.
            var scopes = new List<(int First, int Last, int Depth)> { (0, analysis.Tokens.Count - 1, 0) };
            foreach (var pair in analysis.MatchingParenthesis.Where(p => p.Key < p.Value))
                scopes.Add((pair.Key + 1, pair.Value - 1, analysis.Tokens[pair.Key].Depth + 1));

            foreach (var scope in scopes)
            {
                foreach (var segment in GetSegments(analysis.Tokens, scope.First, scope.Last, scope.Depth))
                {
                    var query = AnalyzeSegment(analysis, segment.First, segment.Last, scope.Depth);
                    if (query != null)
                        analysis.AllQueries.Add(query);
                }
            }

            // A caret in leading/trailing whitespace (e.g. after the ';') belongs to the nearest token of the statement.
            var significant = analysis.Tokens.Where(t => !t.IsTrivia).ToList();
            if (significant.Count > 0)
                caret = Math.Max(significant[0].Start, Math.Min(caret, significant[significant.Count - 1].End));

            analysis.Query = FindQueryAtCaret(analysis, caret);
            return analysis;
        }

        private static SelectQuery FindQueryAtCaret(SqlStatementAnalysis analysis, int caret)
        {
            var tokens = analysis.Tokens;

            // Innermost parentheses around the caret first, then outwards, then the statement itself.
            var enclosing = analysis.MatchingParenthesis
                .Where(p => p.Key < p.Value && tokens[p.Key].End <= caret && caret <= tokens[p.Value].Start)
                .OrderByDescending(p => tokens[p.Key].Depth)
                .Select(p => (First: p.Key + 1, Last: p.Value - 1, Depth: tokens[p.Key].Depth + 1))
                .ToList();
            enclosing.Add((0, tokens.Count - 1, 0));

            foreach (var scope in enclosing)
            {
                var segments = GetSegments(tokens, scope.First, scope.Last, scope.Depth);
                foreach (var segment in segments)
                {
                    int segmentStart = segment.First <= segment.Last ? tokens[segment.First].Start : caret;
                    int segmentEnd = segment.First <= segment.Last ? tokens[segment.Last].End : caret;
                    if (caret < segmentStart || caret > segmentEnd)
                        continue;

                    var query = analysis.AllQueries.FirstOrDefault(q => q.FirstTokenIndex >= segment.First && q.LastTokenIndex <= segment.Last && q.Depth == scope.Depth);
                    if (query != null)
                        return query;
                }
            }

            return null;
        }

        /// <summary>
        /// Splits a scope into the parts between UNION / EXCEPT / INTERSECT.
        /// </summary>
        private static List<(int First, int Last)> GetSegments(List<SqlToken> tokens, int first, int last, int depth)
        {
            var segments = new List<(int, int)>();
            int start = first;
            for (int i = first; i <= last; i++)
            {
                var token = tokens[i];
                if (token.Depth == depth && token.Kind == SqlTokenKind.Word && SetOperators.Contains(token.Text))
                {
                    segments.Add((start, i - 1));
                    start = i + 1;
                }
            }
            segments.Add((start, last));
            return segments;
        }

        private static SelectQuery AnalyzeSegment(SqlStatementAnalysis analysis, int first, int last, int depth)
        {
            var tokens = analysis.Tokens;

            int selectIndex = FindWord(tokens, first, last, depth, "SELECT");
            if (selectIndex < 0)
                return null;

            int fromIndex = FindWord(tokens, selectIndex + 1, last, depth, "FROM");
            if (fromIndex < 0)
                return null;

            // SELECT ... INTO table FROM (SQL Server): the SELECT list ends at INTO.
            int intoIndex = FindWord(tokens, selectIndex + 1, fromIndex - 1, depth, "INTO");
            int selectListLast = LastSignificant(tokens, selectIndex + 1, (intoIndex >= 0 ? intoIndex : fromIndex) - 1);
            if (selectListLast < 0)
                return null;

            // The FROM clause ends at the first clause keyword at this depth.
            int terminatorIndex = -1;
            for (int i = fromIndex + 1; i <= last; i++)
            {
                var token = tokens[i];
                if (token.Depth == depth && token.Kind == SqlTokenKind.Word && FromClauseTerminators.Contains(token.Text))
                {
                    terminatorIndex = i;
                    break;
                }
            }

            int fromLast = LastSignificant(tokens, fromIndex + 1, (terminatorIndex >= 0 ? terminatorIndex : last + 1) - 1);
            if (fromLast < 0)
                return null;

            int queryLast = LastSignificant(tokens, selectIndex, last);
            var query = new SelectQuery
            {
                SelectStart = tokens[selectIndex].Start,
                FromStart = tokens[fromIndex].Start,
                SelectListEnd = tokens[selectListLast].End,
                IsSelectStar = IsSelectStar(tokens, selectIndex + 1, selectListLast, depth),
                FromClauseEnd = tokens[fromLast].End,
                FromClauseTerminator = terminatorIndex >= 0 ? tokens[terminatorIndex] : NextSignificant(tokens, last + 1),
                QueryEnd = tokens[queryLast].End,
                FirstTokenIndex = first,
                LastTokenIndex = last,
                Depth = depth
            };

            ParseFromClause(analysis, query, fromIndex, fromLast, depth);
            return query;
        }

        private static bool IsSelectStar(List<SqlToken> tokens, int first, int last, int depth)
        {
            var items = new List<SqlToken>();
            for (int i = first; i <= last; i++)
            {
                if (!tokens[i].IsTrivia && tokens[i].Depth == depth)
                    items.Add(tokens[i]);
            }

            int k = 0;
            while (k < items.Count && (items[k].IsWord("DISTINCT") || items[k].IsWord("ALL") || items[k].IsWord("UNIQUE")))
                k++;
            if (k < items.Count && items[k].IsWord("TOP"))
            {
                k++;
                if (k < items.Count && items[k].IsSymbol('('))
                {
                    while (k < items.Count && !items[k].IsSymbol(')')) k++;
                }
                k++;
                if (k < items.Count && items[k].IsWord("PERCENT")) k++;
                if (k + 1 < items.Count && items[k].IsWord("WITH") && items[k + 1].IsWord("TIES")) k += 2;
            }

            return k == items.Count - 1 && items[k].IsSymbol('*');
        }

        /// <summary>An item of the FROM clause: a token at the clause depth, or a whole parenthesized group.</summary>
        private sealed class Item
        {
            public SqlToken First;
            public SqlToken Last;
            public bool IsGroup;
            public int Start => First.Start;
            public int End => Last.End;
        }

        private static void ParseFromClause(SqlStatementAnalysis analysis, SelectQuery query, int fromIndex, int fromLast, int depth)
        {
            var tokens = analysis.Tokens;
            var items = new List<Item>();
            for (int i = fromIndex + 1; i <= fromLast; i++)
            {
                var token = tokens[i];
                if (token.IsTrivia)
                    continue;

                if (token.IsSymbol('(') && analysis.MatchingParenthesis.TryGetValue(i, out var close) && close > i)
                {
                    items.Add(new Item { First = token, Last = tokens[close], IsGroup = true });
                    i = close;
                }
                else
                {
                    items.Add(new Item { First = token, Last = token });
                }
            }

            // Split into one unit per table: at commas and at join keyword sequences.
            var units = new List<(int UnitStart, List<Item> Items)>();
            var current = new List<Item>();
            int unitStart = tokens[fromIndex].Start;
            for (int k = 0; k < items.Count; k++)
            {
                var item = items[k];
                if (!item.IsGroup && item.First.IsSymbol(','))
                {
                    units.Add((unitStart, current));
                    current = new List<Item>();
                    unitStart = k + 1 < items.Count ? items[k + 1].Start : item.End;
                    continue;
                }

                int joinEnd = JoinKeywordsEnd(items, k);
                if (joinEnd >= 0)
                {
                    units.Add((unitStart, current));
                    current = new List<Item>();
                    unitStart = item.Start;
                    k = joinEnd;
                    continue;
                }

                current.Add(item);
            }
            units.Add((unitStart, current));

            foreach (var unit in units)
            {
                var table = ParseTableReference(unit.Items);
                if (table != null)
                {
                    table.UnitStart = unit.UnitStart;
                    query.Tables.Add(table);
                }
            }
        }

        /// <summary>
        /// If a join keyword sequence (JOIN, LEFT OUTER JOIN, CROSS APPLY, ...) starts at items[k],
        /// returns the index of its last item, otherwise -1.
        /// </summary>
        private static int JoinKeywordsEnd(List<Item> items, int k)
        {
            for (int i = k; i < items.Count && i < k + 4; i++)
            {
                var item = items[i];
                if (item.IsGroup || item.First.Kind != SqlTokenKind.Word)
                    return -1;
                if (item.First.IsWord("JOIN") || (i > k && item.First.IsWord("APPLY")))
                    return i;
                if (!JoinModifiers.Contains(item.First.Text))
                    return -1;
            }
            return -1;
        }

        private static TableReference ParseTableReference(List<Item> items)
        {
            // The table part ends at ON / USING.
            int end = items.FindIndex(i => !i.IsGroup && (i.First.IsWord("ON") || i.First.IsWord("USING")));
            if (end < 0)
                end = items.Count;
            if (end == 0)
                return null;

            var table = new TableReference();
            int k = 0;
            if (items[0].IsGroup)
            {
                // Derived table: (SELECT ...) alias
                table.NameStart = items[0].Start;
                table.NameEnd = items[0].End;
                k = 1;
            }
            else
            {
                if (items[0].First.Kind == SqlTokenKind.Word && items[0].First.IsWord("LATERAL"))
                    return null;
                if (!items[0].First.IsIdentifier)
                    return null;

                // schema.table, db..table, "schema"."table"
                table.NameStart = items[0].Start;
                var last = items[0].First;
                k = 1;
                while (k + 1 < end && !items[k].IsGroup && items[k].First.IsSymbol('.'))
                {
                    int next = k + 1;
                    while (next < end && !items[next].IsGroup && items[next].First.IsSymbol('.'))
                        next++;
                    if (next >= end || items[next].IsGroup || !items[next].First.IsIdentifier)
                        break;
                    last = items[next].First;
                    k = next + 1;
                }
                table.NameEnd = last.End;
                table.TableName = last.IdentifierValue;

                // Table valued function: name(...)
                if (k < end && items[k].IsGroup)
                {
                    table.TableName = null;
                    table.NameEnd = items[k].End;
                    k++;
                }
            }

            if (k < end && !items[k].IsGroup && items[k].First.IsWord("AS"))
                k++;
            if (k < end && !items[k].IsGroup && items[k].First.IsIdentifier &&
                !(items[k].First.Kind == SqlTokenKind.Word && NotAnAlias.Contains(items[k].First.Text)))
            {
                table.AliasText = items[k].First.Text;
                table.Alias = items[k].First.IdentifierValue;
            }

            return table;
        }

        private static Dictionary<int, int> MatchParentheses(List<SqlToken> tokens)
        {
            var result = new Dictionary<int, int>();
            var open = new Stack<int>();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].IsSymbol('('))
                {
                    open.Push(i);
                }
                else if (tokens[i].IsSymbol(')') && open.Count > 0)
                {
                    int o = open.Pop();
                    result[o] = i;
                    result[i] = o;
                }
            }
            return result;
        }

        private static int FindWord(List<SqlToken> tokens, int first, int last, int depth, string word)
        {
            for (int i = first; i <= last && i < tokens.Count; i++)
            {
                if (tokens[i].Depth == depth && tokens[i].IsWord(word))
                    return i;
            }
            return -1;
        }

        private static int LastSignificant(List<SqlToken> tokens, int first, int last)
        {
            for (int i = Math.Min(last, tokens.Count - 1); i >= first; i--)
            {
                if (!tokens[i].IsTrivia)
                    return i;
            }
            return -1;
        }

        private static SqlToken NextSignificant(List<SqlToken> tokens, int from)
        {
            for (int i = from; i < tokens.Count; i++)
            {
                if (!tokens[i].IsTrivia)
                    return tokens[i];
            }
            return null;
        }

        private static bool IsAloneOnLine(string text, SqlToken token)
        {
            for (int i = token.Start - 1; i >= 0 && text[i] != '\n'; i--)
            {
                if (!char.IsWhiteSpace(text[i]))
                    return false;
            }

            // GO may be followed by a repeat count and a comment.
            int j = token.End;
            while (j < text.Length && text[j] != '\n' && (char.IsWhiteSpace(text[j]) || char.IsDigit(text[j])))
                j++;
            return j >= text.Length || text[j] == '\n' || (text[j] == '-' && j + 1 < text.Length && text[j + 1] == '-');
        }

        private static bool ContainsLineBreak(string text, int start, int end)
        {
            for (int i = Math.Max(0, start); i < end && i < text.Length; i++)
            {
                if (text[i] == '\n')
                    return true;
            }
            return false;
        }
    }
}
