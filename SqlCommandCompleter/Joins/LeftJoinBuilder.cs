using Common;
using Common.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlCommandCompleter.Joins
{
    /// <summary>
    /// A table that can be joined to a table already in the query, through one foreign key.
    /// </summary>
    public sealed class JoinCandidate
    {
        /// <summary>The table in the query that the new table is related to.</summary>
        public TableReference ExistingTable { get; set; }

        /// <summary>The table to join.</summary>
        public string TableName { get; set; }

        public string ConstraintName { get; set; }

        /// <summary>True when the existing table has the foreign key (it references the new table).</summary>
        public bool ExistingTableReferencesNew { get; set; }

        /// <summary>Column pairs of the ON condition, in key order.</summary>
        public List<(string NewTableColumn, string ExistingTableColumn)> Columns { get; } = new List<(string, string)>();

        /// <summary>Alias the new table will get.</summary>
        public string Alias { get; set; }

        /// <summary>Name the existing table is referred to by after the join is added (its alias, or the alias it will get).</summary>
        public string ExistingReference { get; set; }

        /// <summary>The ON condition, e.g. "o.CustomerId = c.Id".</summary>
        public string OnCondition { get; set; }

        public override string ToString() => $"{TableName} {Alias} ON {OnCondition}";
    }

    /// <summary>
    /// A text change: replace Length characters at Start with Text.
    /// </summary>
    public sealed class TextEdit
    {
        public int Start { get; set; }
        public int Length { get; set; }
        public string Text { get; set; }

        /// <summary>Order of edits at the same offset: lower first.</summary>
        public int Order { get; set; }
    }

    public sealed class JoinEdit
    {
        public List<TextEdit> Edits { get; } = new List<TextEdit>();

        /// <summary>Where the caret goes after the edits are applied (offset in the new text).</summary>
        public int CaretOffset { get; set; }

        /// <summary>Applies the edits to the text the analysis was made from.</summary>
        public string Apply(string text)
        {
            var sb = new StringBuilder(text);
            foreach (var edit in OrderForApplying())
            {
                sb.Remove(edit.Start, edit.Length);
                sb.Insert(edit.Start, edit.Text);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Edits from the end of the text to the start, so earlier offsets stay valid while applying.
        /// Edits at the same offset are applied last-first, so they end up in <see cref="TextEdit.Order"/>.
        /// </summary>
        public IEnumerable<TextEdit> OrderForApplying() =>
            Edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.Order);
    }

    /// <summary>
    /// Finds tables related (by foreign key) to the tables of the SELECT at the caret, and builds
    /// the edits that add a LEFT JOIN to one of them.
    /// </summary>
    public sealed class LeftJoinBuilder
    {
        private static readonly HashSet<string> ReservedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AS", "AT", "BY", "DO", "IF", "IN", "IS", "OF", "ON", "OR", "TO", "GO", "ALL", "AND", "ANY", "ASC", "DESC",
            "END", "FOR", "KEY", "NOT", "SET", "TOP", "USE", "ADD", "GET", "NEW", "OLD", "ROW", "SQL", "BIT", "INT"
        };

        private readonly IDatabaseKeywordEscape _escape;

        public LeftJoinBuilder(IDatabaseKeywordEscape escape)
        {
            _escape = escape;
        }

        /// <summary>
        /// All joins possible from the tables in the query through the foreign keys, in both directions.
        /// </summary>
        public List<JoinCandidate> GetCandidates(SqlStatementAnalysis analysis, IEnumerable<ForeignKeyInfo> foreignKeys)
        {
            var result = new List<JoinCandidate>();
            var query = analysis?.Query;
            if (query == null || foreignKeys == null)
                return result;

            var constraints = foreignKeys
                .Where(f => f.TableName != null && f.ForeignTableName != null)
                .GroupBy(f => (Table: f.TableName.ToLowerInvariant(), Name: f.ConstraintName ?? f.ColumnName))
                .Select(g => g.ToList())
                .ToList();

            var usedNames = GetUsedNames(analysis);
            var existingAliases = new Dictionary<TableReference, string>();

            foreach (var table in query.Tables.Where(t => t.TableName != null))
            {
                foreach (var constraint in constraints)
                {
                    var fk = constraint[0];

                    // Outgoing: the existing table has the foreign key, join the referenced table.
                    if (SameName(fk.TableName, table.TableName))
                    {
                        var candidate = new JoinCandidate
                        {
                            ExistingTable = table,
                            TableName = fk.ForeignTableName,
                            ConstraintName = fk.ConstraintName,
                            ExistingTableReferencesNew = true
                        };
                        foreach (var column in constraint)
                            candidate.Columns.Add((column.ForeignColumnName, column.ColumnName));
                        result.Add(candidate);
                    }

                    // Incoming: the new table has a foreign key to the existing table.
                    if (SameName(fk.ForeignTableName, table.TableName))
                    {
                        var candidate = new JoinCandidate
                        {
                            ExistingTable = table,
                            TableName = fk.TableName,
                            ConstraintName = fk.ConstraintName,
                            ExistingTableReferencesNew = false
                        };
                        foreach (var column in constraint)
                            candidate.Columns.Add((column.ColumnName, column.ForeignColumnName));
                        result.Add(candidate);
                    }
                }
            }

            foreach (var candidate in result)
            {
                var existing = candidate.ExistingTable;
                if (!existingAliases.TryGetValue(existing, out var existingReference))
                {
                    existingReference = existing.AliasText ?? MakeAlias(existing.TableName, usedNames, reserve: false);
                    existingAliases[existing] = existingReference;
                }

                // The new table's alias must not clash with the alias the existing table may get.
                var taken = new HashSet<string>(usedNames, StringComparer.OrdinalIgnoreCase);
                if (existing.Alias == null)
                    taken.Add(existingReference);

                candidate.ExistingReference = existingReference;
                candidate.Alias = MakeAlias(candidate.TableName, taken, reserve: false);
                candidate.OnCondition = string.Join(" AND ", candidate.Columns.Select(c =>
                    $"{candidate.Alias}.{_escape.EscapeObject(c.NewTableColumn)} = {existingReference}.{_escape.EscapeObject(c.ExistingTableColumn)}"));
            }

            return result
                .OrderBy(c => c.TableName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.OnCondition, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Builds the edits that add "LEFT JOIN table alias ON ..." to the query, give the existing table an
        /// alias if it has none, and append the selected columns to the SELECT list.
        /// </summary>
        /// <param name="tables">Schema tables, used to detect column name clashes. May be null.</param>
        public JoinEdit BuildEdit(SqlStatementAnalysis analysis, JoinCandidate candidate, IEnumerable<string> selectedColumns, IList<TableInfo> tables)
        {
            var query = analysis.Query;
            var text = analysis.Text;
            var edit = new JoinEdit();
            int order = 0;

            // 1. Alias for the existing table, and table qualified references rewritten to use it.
            var existing = candidate.ExistingTable;
            if (existing.Alias == null)
            {
                edit.Edits.Add(new TextEdit { Start = existing.NameEnd, Length = 0, Text = " " + candidate.ExistingReference, Order = order++ });
                foreach (var reference in FindQualifiedReferences(analysis, query, existing))
                    edit.Edits.Add(new TextEdit { Start = reference.Start, Length = reference.Length, Text = candidate.ExistingReference, Order = order++ });
            }

            // 2. Selected columns appended to the SELECT list.
            var columns = (selectedColumns ?? Enumerable.Empty<string>()).ToList();
            if (columns.Count > 0)
            {
                var otherColumns = GetOtherColumnNames(query, candidate, tables);
                var sb = new StringBuilder();
                foreach (var column in columns)
                {
                    sb.Append(", ").Append(candidate.Alias).Append('.').Append(_escape.EscapeObject(column));
                    if (otherColumns.Contains(column))
                        sb.Append(" AS ").Append(_escape.EscapeObject(MakeColumnAlias(candidate.TableName, column)));
                }
                edit.Edits.Add(new TextEdit { Start = query.SelectListEnd, Length = 0, Text = sb.ToString(), Order = order++ });
            }

            // 3. The join itself.
            var join = $"LEFT JOIN {_escape.EscapeObject(candidate.TableName)} {candidate.Alias} ON {candidate.OnCondition}";
            var joinEdit = BuildJoinInsert(analysis, query, join);
            joinEdit.Order = order++;
            edit.Edits.Add(joinEdit);

            // Caret at the end of the inserted join line.
            int shift = edit.Edits.Where(e => e != joinEdit && (e.Start < joinEdit.Start || (e.Start == joinEdit.Start && e.Order < joinEdit.Order)))
                .Sum(e => e.Text.Length - e.Length);
            edit.CaretOffset = joinEdit.Start + shift + joinEdit.Text.IndexOf(join, StringComparison.Ordinal) + join.Length;
            return edit;
        }

        private TextEdit BuildJoinInsert(SqlStatementAnalysis analysis, SelectQuery query, string join)
        {
            var text = analysis.Text;
            int anchor = query.FromClauseEnd;
            bool multiLine = ContainsLineBreak(text, query.SelectStart, query.QueryEnd);

            if (!multiLine)
                return new TextEdit { Start = anchor, Length = 0, Text = " " + join };

            var lastTable = query.Tables.LastOrDefault();
            var indent = GetIndentation(text, lastTable?.UnitStart ?? query.FromStart);

            // Look at what follows the FROM clause on the same line.
            int lineEnd = text.IndexOf('\n', anchor);
            if (lineEnd < 0 || lineEnd > analysis.StatementEnd)
                lineEnd = analysis.StatementEnd;
            int contentEnd = lineEnd > 0 && lineEnd <= text.Length && lineEnd > anchor && text[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;

            var restOfLine = analysis.Tokens.Where(t => t.Start >= anchor && t.Start < contentEnd).ToList();
            var nextOnLine = restOfLine.FirstOrDefault(t => !t.IsTrivia);
            bool onlyLineComments = restOfLine.All(t => t.Kind == SqlTokenKind.Whitespace ||
                                                         (t.Kind == SqlTokenKind.Comment && t.Text.StartsWith("--", StringComparison.Ordinal)));

            if (nextOnLine == null && onlyLineComments)
            {
                // Nothing else on the line (maybe a comment): add the join as a new line below it.
                return new TextEdit { Start = contentEnd, Length = 0, Text = NewLine(text) + indent + join };
            }

            if (nextOnLine != null && nextOnLine.Kind == SqlTokenKind.Word && restOfLine.TakeWhile(t => t != nextOnLine).All(t => t.Kind == SqlTokenKind.Whitespace))
            {
                // "FROM a WHERE ..." on one line in a multi line query: put the join and the next clause on lines of their own.
                return new TextEdit
                {
                    Start = anchor,
                    Length = nextOnLine.Start - anchor,
                    Text = NewLine(text) + indent + join + NewLine(text) + indent
                };
            }

            return new TextEdit { Start = anchor, Length = 0, Text = NewLine(text) + indent + join };
        }

        /// <summary>
        /// Table qualified references to the table (Customer.Name, [Customer].Name, dbo.Customer.Name) in the query,
        /// as the span to replace with the alias. Subqueries that have their own table with the same name are skipped.
        /// </summary>
        private List<(int Start, int Length)> FindQualifiedReferences(SqlStatementAnalysis analysis, SelectQuery query, TableReference table)
        {
            var result = new List<(int, int)>();
            var tokens = analysis.Tokens;

            // Subqueries that shadow the table name.
            var shadowing = analysis.AllQueries
                .Where(q => q != query && q.FirstTokenIndex >= query.FirstTokenIndex && q.LastTokenIndex <= query.LastTokenIndex &&
                            q.Tables.Any(t => t.Alias == null && SameName(t.TableName, table.TableName)))
                .ToList();

            for (int i = query.FirstTokenIndex; i <= query.LastTokenIndex; i++)
            {
                if (!tokens[i].IsIdentifier)
                    continue;
                if (tokens[i].Start >= table.NameStart && tokens[i].Start < table.NameEnd)
                    continue;
                if (i > 0 && tokens[i - 1].IsSymbol('.'))
                    continue; // Not the start of a name chain.

                // Collect the chain a.b.c
                var parts = new List<int> { i };
                int j = i;
                while (j + 2 < tokens.Count && tokens[j + 1].IsSymbol('.') && tokens[j + 2].IsIdentifier)
                {
                    j += 2;
                    parts.Add(j);
                }

                if (parts.Count >= 2)
                {
                    // The table is the part before the column.
                    var tablePart = tokens[parts[parts.Count - 2]];
                    bool isFunctionCall = j + 1 < tokens.Count && tokens[j + 1].IsSymbol('(');
                    if (!isFunctionCall && SameName(tablePart.IdentifierValue, table.TableName) &&
                        !shadowing.Any(q => i >= q.FirstTokenIndex && i <= q.LastTokenIndex))
                    {
                        result.Add((tokens[i].Start, tablePart.End - tokens[i].Start));
                    }
                }

                i = j;
            }

            return result;
        }

        private static HashSet<string> GetOtherColumnNames(SelectQuery query, JoinCandidate candidate, IList<TableInfo> tables)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (tables == null)
                return names;

            foreach (var table in query.Tables.Where(t => t.TableName != null))
            {
                var info = tables.FirstOrDefault(t => SameName(t.TableName, table.TableName));
                if (info == null)
                    continue;
                foreach (var column in info.Columns)
                    names.Add(column.ColumnName);
            }
            return names;
        }

        private static string MakeColumnAlias(string tableName, string column)
        {
            var sb = new StringBuilder();
            foreach (var c in tableName + column)
            {
                if (char.IsLetterOrDigit(c) || c == '_')
                    sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// All aliases and unaliased table names used anywhere in the statement.
        /// </summary>
        private static HashSet<string> GetUsedNames(SqlStatementAnalysis analysis)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in analysis.AllQueries.SelectMany(q => q.Tables))
            {
                if (table.ReferenceName != null)
                    names.Add(table.ReferenceName);
            }
            return names;
        }

        /// <summary>
        /// Alias from the initials of the table name: OrderLine -> ol, order_line -> ol, Customer -> c.
        /// Adds 2, 3, ... when the alias is taken or a keyword.
        /// </summary>
        public static string MakeAlias(string tableName, ISet<string> taken, bool reserve)
        {
            var initials = new StringBuilder();
            foreach (var word in SplitWords(tableName ?? ""))
                initials.Append(char.ToLowerInvariant(word[0]));

            var alias = initials.Length > 0 ? initials.ToString() : "t";
            if (!char.IsLetter(alias[0]))
                alias = "t" + alias;

            var result = alias;
            int n = 2;
            while (taken.Contains(result) || ReservedAliases.Contains(result))
                result = alias + n++;

            if (reserve)
                taken.Add(result);
            return result;
        }

        private static IEnumerable<string> SplitWords(string name)
        {
            var word = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (!char.IsLetterOrDigit(c))
                {
                    if (word.Length > 0) { yield return word.ToString(); word.Clear(); }
                    continue;
                }

                bool boundary = word.Length > 0 && char.IsUpper(c) &&
                                (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])));
                if (boundary)
                {
                    yield return word.ToString();
                    word.Clear();
                }
                if (char.IsDigit(c) && word.Length > 0 && !char.IsDigit(name[i - 1]))
                {
                    // Digits are not part of the initials: Table2 -> t.
                    continue;
                }
                word.Append(c);
            }
            if (word.Length > 0)
                yield return word.ToString();
        }

        private static string GetIndentation(string text, int offset)
        {
            int lineStart = offset;
            while (lineStart > 0 && text[lineStart - 1] != '\n')
                lineStart--;
            int i = lineStart;
            while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
                i++;
            return text.Substring(lineStart, i - lineStart);
        }

        private static string NewLine(string text) => text.Contains("\r\n") ? "\r\n" : "\n";

        private static bool ContainsLineBreak(string text, int start, int end)
        {
            for (int i = Math.Max(0, start); i < end && i < text.Length; i++)
            {
                if (text[i] == '\n')
                    return true;
            }
            return false;
        }

        private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
