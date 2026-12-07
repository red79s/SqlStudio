using Common;
using Common.Model;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SqlCommandCompleter.Joins;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlCommandCompleterTests
{
    [TestClass]
    public class LeftJoinBuilderTests
    {
        private static readonly List<ForeignKeyInfo> ForeignKeys = new List<ForeignKeyInfo>
        {
            Fk("FK_Order_Customer", "Order", "CustomerId", "Customer", "Id"),
            Fk("FK_OrderLine_Order", "OrderLine", "OrderId", "Order", "Id"),
            Fk("FK_OrderLine_Product", "OrderLine", "ProductCode", "Product", "Code"),
            Fk("FK_OrderLine_Product", "OrderLine", "ProductVariant", "Product", "Variant"),
            Fk("FK_Employee_Manager", "Employee", "ManagerId", "Employee", "Id"),
            Fk("FK_OrderNote_Order", "OrderNote", "OrderId", "Order", "Id"),
        };

        private static readonly List<TableInfo> Tables = new List<TableInfo>
        {
            Table("Customer", "Id", "Name", "Active"),
            Table("Order", "Id", "CustomerId", "OrderDate", "Name"),
            Table("OrderLine", "Id", "OrderId", "ProductCode", "ProductVariant"),
        };

        private static ForeignKeyInfo Fk(string name, string table, string column, string refTable, string refColumn) =>
            new ForeignKeyInfo { ConstraintName = name, TableName = table, ColumnName = column, ForeignTableName = refTable, ForeignColumnName = refColumn };

        private static TableInfo Table(string name, params string[] columns) =>
            new TableInfo { TableName = name, Columns = columns.Select(c => new ColumnInfo { ColumnName = c }).ToList() };

        private static LeftJoinBuilder CreateBuilder()
        {
            var escape = new Mock<IDatabaseKeywordEscape>();
            escape.Setup(x => x.EscapeObject(It.IsAny<string>()))
                .Returns((string s) => string.Equals(s, "Order", StringComparison.OrdinalIgnoreCase) ? $"[{s}]" : s);
            return new LeftJoinBuilder(escape.Object);
        }

        /// <summary>The caret is where '|' is in the SQL.</summary>
        private static (SqlStatementAnalysis Analysis, List<JoinCandidate> Candidates) Analyze(string sqlWithCaret)
        {
            int caret = sqlWithCaret.IndexOf('|');
            var sql = sqlWithCaret.Remove(caret, 1);
            var analysis = SqlQueryAnalyzer.Analyze(sql, caret);
            return (analysis, CreateBuilder().GetCandidates(analysis, ForeignKeys));
        }

        private static string AddJoin(string sqlWithCaret, string candidate, IEnumerable<string> columns = null)
        {
            var (analysis, candidates) = Analyze(sqlWithCaret);
            Assert.IsNotNull(analysis.Query, "No SELECT found at the caret");
            var chosen = candidates.FirstOrDefault(c => c.ToString() == candidate);
            Assert.IsNotNull(chosen, "Candidate not found. Candidates:\n" + string.Join("\n", candidates));

            var edit = CreateBuilder().BuildEdit(analysis, chosen, columns, Tables);
            var result = edit.Apply(analysis.Text);

            // The caret ends up right after the inserted ON condition.
            StringAssert.EndsWith(result.Substring(0, edit.CaretOffset), chosen.OnCondition);
            return result;
        }

        [TestMethod]
        public void SingleLineQuery_JoinAddedOnSameLine()
        {
            var result = AddJoin("SELECT * FROM Customer c|", "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT * FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id", result);
        }

        [TestMethod]
        public void SingleLineQueryWithWhere_JoinAddedBeforeWhere()
        {
            var result = AddJoin("SELECT * FROM| Customer c WHERE c.Active = 1 ORDER BY c.Name", "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT * FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id WHERE c.Active = 1 ORDER BY c.Name", result);
        }

        [TestMethod]
        public void MultiLineQuery_JoinOnOwnLineBeforeWhere()
        {
            var result = AddJoin("SELECT *\nFROM Customer c\nWHERE c.Active = 1|", "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT *\nFROM Customer c\nLEFT JOIN [Order] o ON o.CustomerId = c.Id\nWHERE c.Active = 1", result);
        }

        [TestMethod]
        public void MultiLineQuery_IndentationOfLastJoinIsKept()
        {
            var sql = "SELECT *\n  FROM Customer c\n    LEFT JOIN [Order] o ON o.CustomerId = c.Id\n  WHERE c.Active = 1|";
            var result = AddJoin(sql, "OrderLine ol ON ol.OrderId = o.Id");
            Assert.AreEqual("SELECT *\n  FROM Customer c\n    LEFT JOIN [Order] o ON o.CustomerId = c.Id\n    LEFT JOIN OrderLine ol ON ol.OrderId = o.Id\n  WHERE c.Active = 1", result);
        }

        [TestMethod]
        public void MultiLineQuery_ClauseOnSameLineAsFrom_GetsOwnLine()
        {
            var result = AddJoin("SELECT *\nFROM Customer c WHERE c.Active = 1|", "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT *\nFROM Customer c\nLEFT JOIN [Order] o ON o.CustomerId = c.Id\nWHERE c.Active = 1", result);
        }

        [TestMethod]
        public void MultiLineQuery_CommentAfterTableStaysOnItsLine()
        {
            var result = AddJoin("SELECT *\nFROM Customer c -- customers\nWHERE c.Active = 1|", "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT *\nFROM Customer c -- customers\nLEFT JOIN [Order] o ON o.CustomerId = c.Id\nWHERE c.Active = 1", result);
        }

        [TestMethod]
        public void WindowsLineEndingsAreKept()
        {
            var result = AddJoin("SELECT *\r\nFROM Customer c\r\nWHERE c.Active = 1|", "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT *\r\nFROM Customer c\r\nLEFT JOIN [Order] o ON o.CustomerId = c.Id\r\nWHERE c.Active = 1", result);
        }

        [TestMethod]
        public void TableWithoutAlias_GetsAliasAndQualifiedReferencesAreRewritten()
        {
            var sql = "SELECT Customer.Name, [Customer].Active\nFROM dbo.Customer\nWHERE dbo.Customer.Id > 0 AND Name <> 'Customer.Name'|";
            var result = AddJoin(sql, "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT c.Name, c.Active\nFROM dbo.Customer c\nLEFT JOIN [Order] o ON o.CustomerId = c.Id\nWHERE c.Id > 0 AND Name <> 'Customer.Name'", result);
        }

        [TestMethod]
        public void TableWithoutAlias_SubqueryWithSameTableIsNotRewritten()
        {
            var sql = "SELECT * FROM Customer WHERE Customer.Id IN (SELECT Customer.Id FROM Customer WHERE Customer.Active = 1)|";
            var result = AddJoin(sql, "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT * FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id WHERE c.Id IN (SELECT Customer.Id FROM Customer WHERE Customer.Active = 1)", result);
        }

        [TestMethod]
        public void ReferencedTable_JoinUsesItsKey()
        {
            var result = AddJoin("SELECT * FROM [Order] o|", "Customer c ON c.Id = o.CustomerId");
            Assert.AreEqual("SELECT * FROM [Order] o LEFT JOIN Customer c ON c.Id = o.CustomerId", result);
        }

        [TestMethod]
        public void CompositeForeignKey_AllColumnsInOnCondition()
        {
            var result = AddJoin("SELECT * FROM OrderLine ol|", "Product p ON p.Code = ol.ProductCode AND p.Variant = ol.ProductVariant");
            Assert.AreEqual("SELECT * FROM OrderLine ol LEFT JOIN Product p ON p.Code = ol.ProductCode AND p.Variant = ol.ProductVariant", result);
        }

        [TestMethod]
        public void SelfReference_BothDirectionsAndUniqueAlias()
        {
            var (_, candidates) = Analyze("SELECT * FROM Employee e|");
            var names = candidates.Select(c => c.ToString()).ToList();
            CollectionAssert.Contains(names, "Employee e2 ON e2.Id = e.ManagerId");
            CollectionAssert.Contains(names, "Employee e2 ON e2.ManagerId = e.Id");
        }

        [TestMethod]
        public void CandidatesForAllTablesInQuery()
        {
            var (_, candidates) = Analyze("SELECT * FROM Customer c JOIN [Order] o ON o.CustomerId = c.Id|");
            var names = candidates.Select(c => c.ToString()).ToList();
            CollectionAssert.Contains(names, "Order o2 ON o2.CustomerId = c.Id");
            CollectionAssert.Contains(names, "Customer c2 ON c2.Id = o.CustomerId");
            CollectionAssert.Contains(names, "OrderLine ol ON ol.OrderId = o.Id");
            CollectionAssert.Contains(names, "OrderNote on2 ON on2.OrderId = o.Id", "'on' is a keyword, so the alias gets a number");
        }

        [TestMethod]
        public void SelectedColumns_AppendedAndClashingNamesGetAlias()
        {
            var result = AddJoin("SELECT * FROM Customer c|", "Order o ON o.CustomerId = c.Id", new[] { "OrderDate", "Name" });
            Assert.AreEqual("SELECT *, o.OrderDate, o.Name AS OrderName FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id", result);
        }

        [TestMethod]
        public void SelectedColumns_AppendedToExplicitList()
        {
            var result = AddJoin("SELECT TOP 10 c.Name\nFROM Customer c|", "Order o ON o.CustomerId = c.Id", new[] { "OrderDate" });
            Assert.AreEqual("SELECT TOP 10 c.Name, o.OrderDate\nFROM Customer c\nLEFT JOIN [Order] o ON o.CustomerId = c.Id", result);
        }

        [TestMethod]
        public void CaretInSubquery_JoinAddedToSubquery()
        {
            var sql = "SELECT * FROM Customer c WHERE EXISTS (SELECT 1 FROM [Order] o| WHERE o.CustomerId = c.Id)";
            var result = AddJoin(sql, "OrderLine ol ON ol.OrderId = o.Id");
            Assert.AreEqual("SELECT * FROM Customer c WHERE EXISTS (SELECT 1 FROM [Order] o LEFT JOIN OrderLine ol ON ol.OrderId = o.Id WHERE o.CustomerId = c.Id)", result);
        }

        [TestMethod]
        public void CaretInFunctionCall_UsesEnclosingQuery()
        {
            var result = AddJoin("SELECT COUNT(|*) FROM Customer c", "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT COUNT(*) FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id", result);
        }

        [TestMethod]
        public void CaretInCte_JoinAddedToCte()
        {
            var sql = "WITH x AS (SELECT * FROM [Order] o|) SELECT * FROM x JOIN Customer c ON c.Id = x.CustomerId";
            var result = AddJoin(sql, "Customer c2 ON c2.Id = o.CustomerId");
            Assert.AreEqual("WITH x AS (SELECT * FROM [Order] o LEFT JOIN Customer c2 ON c2.Id = o.CustomerId) SELECT * FROM x JOIN Customer c ON c.Id = x.CustomerId", result);
        }

        [TestMethod]
        public void Union_JoinAddedToSelectAtCaret()
        {
            var sql = "SELECT Id FROM Customer c UNION ALL SELECT Id FROM [Order] o| ORDER BY Id";
            var result = AddJoin(sql, "Customer c2 ON c2.Id = o.CustomerId");
            Assert.AreEqual("SELECT Id FROM Customer c UNION ALL SELECT Id FROM [Order] o LEFT JOIN Customer c2 ON c2.Id = o.CustomerId ORDER BY Id", result);
        }

        [TestMethod]
        public void SeveralStatements_OnlyStatementAtCaretChanged()
        {
            var sql = "SELECT * FROM Product p;\nSELECT * FROM Customer c|;\nGO\nSELECT * FROM Customer x";
            var result = AddJoin(sql, "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT * FROM Product p;\nSELECT * FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id;\nGO\nSELECT * FROM Customer x", result);
        }

        [TestMethod]
        public void StatementAfterGo()
        {
            var sql = "SELECT * FROM Product p\nGO\nSELECT * FROM Customer c|";
            var result = AddJoin(sql, "Order o ON o.CustomerId = c.Id");
            Assert.AreEqual("SELECT * FROM Product p\nGO\nSELECT * FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id", result);
        }

        [TestMethod]
        public void CaretRightAfterSemicolon_UsesStatementBefore()
        {
            var (analysis, _) = Analyze("SELECT * FROM Customer c;|\n\nUPDATE x SET a = 1");
            Assert.IsNotNull(analysis.Query);
            Assert.AreEqual("Customer", analysis.Query.Tables[0].TableName);
        }

        [TestMethod]
        public void KeywordsInStringsAndCommentsAreIgnored()
        {
            var sql = "SELECT 'FROM x WHERE' AS a /* FROM y */ FROM Customer c -- WHERE\n WHERE c.Name = ';'|";
            var result = AddJoin(sql, "Order o ON o.CustomerId = c.Id");
            // The FROM line has no indentation, so neither has the join.
            Assert.AreEqual("SELECT 'FROM x WHERE' AS a /* FROM y */ FROM Customer c -- WHERE\nLEFT JOIN [Order] o ON o.CustomerId = c.Id\n WHERE c.Name = ';'", result);
        }

        [TestMethod]
        public void NotASelect_NoQuery()
        {
            Assert.IsNull(Analyze("UPDATE Customer SET Name = 'x'|").Analysis.Query);
            Assert.IsNull(Analyze("|").Analysis.Query);
            Assert.IsNull(Analyze("SELECT 1 + 1|").Analysis.Query);
        }

        [TestMethod]
        public void FromClauseTables_AliasesAndSchemas()
        {
            var (analysis, _) = Analyze("SELECT * FROM dbo.[Order] AS o, Customer, (SELECT 1 AS a) d CROSS APPLY fn(o.Id) f LEFT OUTER JOIN \"Product\" p ON p.Code = o.Code WITH (NOLOCK)|");
            var tables = analysis.Query.Tables;
            Assert.AreEqual(5, tables.Count);
            Assert.AreEqual("Order", tables[0].TableName); Assert.AreEqual("o", tables[0].Alias);
            Assert.AreEqual("Customer", tables[1].TableName); Assert.IsNull(tables[1].Alias);
            Assert.IsNull(tables[2].TableName); Assert.AreEqual("d", tables[2].Alias);
            Assert.IsNull(tables[3].TableName); Assert.AreEqual("f", tables[3].Alias);
            Assert.AreEqual("Product", tables[4].TableName); Assert.AreEqual("p", tables[4].Alias);
        }

        [TestMethod]
        public void LeftFunctionInOnConditionIsNotAJoin()
        {
            var (analysis, _) = Analyze("SELECT * FROM Customer c JOIN [Order] o ON LEFT(o.Code, 2) = c.Code|");
            Assert.AreEqual(2, analysis.Query.Tables.Count);
        }

        [TestMethod]
        public void AliasFromInitials()
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "c" };
            Assert.AreEqual("ol", LeftJoinBuilder.MakeAlias("OrderLine", taken, false));
            Assert.AreEqual("ol", LeftJoinBuilder.MakeAlias("ORDER_LINE", taken, false));
            Assert.AreEqual("ol", LeftJoinBuilder.MakeAlias("order_line", taken, false));
            Assert.AreEqual("st", LeftJoinBuilder.MakeAlias("SQLTable", taken, false));
            Assert.AreEqual("t", LeftJoinBuilder.MakeAlias("Table2", taken, false));
            Assert.AreEqual("c2", LeftJoinBuilder.MakeAlias("Customer", taken, false));
            Assert.AreEqual("on2", LeftJoinBuilder.MakeAlias("OrderNote", taken, false));
        }
    }
}
