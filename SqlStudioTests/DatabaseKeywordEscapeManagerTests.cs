using Microsoft.VisualStudio.TestTools.UnitTesting;
using SqlExecute;
using SqlStudio;

namespace SqlStudioTests
{
    [TestClass]
    public class DatabaseKeywordEscapeManagerTests
    {
        private static string Escape(SqlExecuter.DatabaseProvider provider, string value)
        {
            var manager = new DatabaseKeywordEscapeManager { ProviderSource = () => provider };
            return manager.EscapeObject(value);
        }

        [TestMethod]
        public void TestReservedWordQuotedPerProvider()
        {
            Assert.AreEqual("[user]", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "user"));
            Assert.AreEqual("[user]", Escape(SqlExecuter.DatabaseProvider.SQLSERVERCE, "user"));
            Assert.AreEqual("[user]", Escape(SqlExecuter.DatabaseProvider.SQLITE, "user"));
            Assert.AreEqual("[user]", Escape(SqlExecuter.DatabaseProvider.ODBC, "user"));
            Assert.AreEqual("\"user\"", Escape(SqlExecuter.DatabaseProvider.POSTGRESQL, "user"));
            Assert.AreEqual("\"USER\"", Escape(SqlExecuter.DatabaseProvider.ORACLE, "USER"));
            Assert.AreEqual("`user`", Escape(SqlExecuter.DatabaseProvider.MySql, "user"));
        }

        [TestMethod]
        public void TestReservedWordIsCaseInsensitive()
        {
            Assert.AreEqual("[Order]", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "Order"));
        }

        [TestMethod]
        public void TestNonReservedWordNotQuoted()
        {
            Assert.AreEqual("customer", Escape(SqlExecuter.DatabaseProvider.POSTGRESQL, "customer"));
            Assert.AreEqual("name", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "name"));
        }

        [TestMethod]
        public void TestNamesThatAreNotPlainIdentifiersAreQuoted()
        {
            Assert.AreEqual("[Order Line]", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "Order Line"));
            Assert.AreEqual("[1stTable]", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "1stTable"));
            Assert.AreEqual("[a]]b]", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "a]b"));
            Assert.AreEqual("`my-table`", Escape(SqlExecuter.DatabaseProvider.MySql, "my-table"));
            Assert.AreEqual("Kunde_Ordre", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "Kunde_Ordre"));
            Assert.AreEqual("Bestilling_Ø", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "Bestilling_Ø"));
            Assert.AreEqual("[Order]", Escape(SqlExecuter.DatabaseProvider.SQLSERVER, "[Order]"));
        }

        [TestMethod]
        public void TestPostgreSqlAndOracleQuoteNamesInTheOtherCase()
        {
            // Unquoted names are folded to lower case (PostgreSQL) / upper case (Oracle).
            Assert.AreEqual("\"OrderLine\"", Escape(SqlExecuter.DatabaseProvider.POSTGRESQL, "OrderLine"));
            Assert.AreEqual("order_line", Escape(SqlExecuter.DatabaseProvider.POSTGRESQL, "order_line"));
            Assert.AreEqual("\"OrderLine\"", Escape(SqlExecuter.DatabaseProvider.ORACLE, "OrderLine"));
            Assert.AreEqual("ORDER_LINE", Escape(SqlExecuter.DatabaseProvider.ORACLE, "ORDER_LINE"));
        }

        [TestMethod]
        public void TestNullValueAndNoProvider()
        {
            var manager = new DatabaseKeywordEscapeManager();
            Assert.IsNull(manager.EscapeObject(null));
            Assert.AreEqual("[key]", manager.EscapeObject("key"));
        }
    }
}
