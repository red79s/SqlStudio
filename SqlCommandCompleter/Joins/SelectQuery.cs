using System.Collections.Generic;

namespace SqlCommandCompleter.Joins
{
    /// <summary>
    /// A table (or derived table) in a FROM clause.
    /// </summary>
    public sealed class TableReference
    {
        /// <summary>Table name without schema and quotes; null for derived tables and functions.</summary>
        public string TableName { get; set; }

        /// <summary>Start/end offset of the (possibly schema qualified) name as written.</summary>
        public int NameStart { get; set; }
        public int NameEnd { get; set; }

        /// <summary>Alias without quotes, or null.</summary>
        public string Alias { get; set; }

        /// <summary>Alias as written (may be quoted), or null.</summary>
        public string AliasText { get; set; }

        /// <summary>First token of the reference: the JOIN keyword sequence or, for the first table, the FROM keyword.</summary>
        public int UnitStart { get; set; }

        /// <summary>The name used to refer to this table in the query.</summary>
        public string ReferenceName => Alias ?? TableName;
    }

    /// <summary>
    /// The parts of one SELECT that are needed to add a join.
    /// </summary>
    public sealed class SelectQuery
    {
        /// <summary>Offset of the SELECT keyword.</summary>
        public int SelectStart { get; set; }

        /// <summary>End of the query (start of the terminator after the FROM clause excluded; end of the SELECT).</summary>
        public int QueryEnd { get; set; }

        /// <summary>Offset of the FROM keyword.</summary>
        public int FromStart { get; set; }

        /// <summary>End of the last token of the SELECT list (where extra columns are appended).</summary>
        public int SelectListEnd { get; set; }

        /// <summary>True when the SELECT list is just *.</summary>
        public bool IsSelectStar { get; set; }

        /// <summary>End of the last token of the FROM clause (where a join is appended).</summary>
        public int FromClauseEnd { get; set; }

        /// <summary>The first significant token after the FROM clause (WHERE, GROUP BY, ')' ...), or null.</summary>
        public SqlToken FromClauseTerminator { get; set; }

        /// <summary>Token index range of the SELECT in the statement token list, and its parenthesis depth.</summary>
        public int FirstTokenIndex { get; set; }
        public int LastTokenIndex { get; set; }
        public int Depth { get; set; }

        public List<TableReference> Tables { get; } = new List<TableReference>();
    }
}
