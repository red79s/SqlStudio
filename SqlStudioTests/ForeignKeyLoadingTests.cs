using Common;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SqlExecute;
using System.Data.SQLite;
using System.IO;
using System.Linq;

namespace SqlStudioTests
{
    [TestClass]
    public class ForeignKeyLoadingTests
    {
        [TestMethod]
        public void Sqlite_LoadsForeignKeys_IncludingCompositeAndImplicitPrimaryKey()
        {
            var dbFile = Path.Combine(Path.GetTempPath(), "fk_test_" + Path.GetRandomFileName() + ".db");
            try
            {
                using (var con = new SQLiteConnection($"Data Source={dbFile}"))
                {
                    con.Open();
                    using var cmd = con.CreateCommand();
                    cmd.CommandText = @"
CREATE TABLE Customer (Id INTEGER PRIMARY KEY, Name TEXT);
CREATE TABLE Product (Code TEXT, Variant INTEGER, PRIMARY KEY (Code, Variant));
CREATE TABLE OrderHead (Id INTEGER PRIMARY KEY, CustomerId INTEGER REFERENCES Customer ON DELETE CASCADE);
CREATE TABLE OrderLine (Id INTEGER PRIMARY KEY, OrderId INTEGER REFERENCES OrderHead(Id),
    ProductCode TEXT, ProductVariant INTEGER,
    FOREIGN KEY (ProductCode, ProductVariant) REFERENCES Product(Code, Variant));";
                    cmd.ExecuteNonQuery();
                }

                var executer = new SqlExecuter(Mock.Of<ILogger>(), Mock.Of<IDatabaseKeywordEscape>());
                executer.Connect(null, dbFile, null, null, SqlExecuter.DatabaseProvider.SQLITE);
                Assert.IsTrue(executer.IsConnected);

                var fks = executer.ForeignKeys;
                executer.Disconnect();

                var orderHead = fks.Single(f => f.TableName == "OrderHead");
                Assert.AreEqual("CustomerId", orderHead.ColumnName);
                Assert.AreEqual("Customer", orderHead.ForeignTableName);
                Assert.AreEqual("Id", orderHead.ForeignColumnName, "Implicit reference to the primary key should be resolved");
                Assert.IsTrue(orderHead.IsCascadeDelete);

                var product = fks.Where(f => f.TableName == "OrderLine" && f.ForeignTableName == "Product").ToList();
                Assert.AreEqual(2, product.Count);
                Assert.AreEqual(1, product.Select(f => f.ConstraintName).Distinct().Count(), "Composite key columns share one constraint");
                CollectionAssert.AreEqual(new[] { "ProductCode", "ProductVariant" }, product.Select(f => f.ColumnName).ToArray());
                CollectionAssert.AreEqual(new[] { "Code", "Variant" }, product.Select(f => f.ForeignColumnName).ToArray());

                Assert.IsTrue(fks.Any(f => f.TableName == "OrderLine" && f.ColumnName == "OrderId" && f.ForeignTableName == "OrderHead"));
            }
            finally
            {
                SQLiteConnection.ClearAllPools();
                System.GC.Collect();
                System.GC.WaitForPendingFinalizers();
                try { File.Delete(dbFile); } catch (IOException) { }
            }
        }

        [TestMethod]
        [TestCategory("Integration")]
        public void SqlServer_LoadsCompositeForeignKeysInColumnOrder()
        {
            var executer = new SqlExecuter(Mock.Of<ILogger>(), Mock.Of<IDatabaseKeywordEscape>());
            executer.Connect(@"(localdb)\MSSQLLocalDB", "tempdb", null, null, SqlExecuter.DatabaseProvider.SQLSERVER);
            if (!executer.IsConnected)
                Assert.Inconclusive("SQL Server LocalDB is not available.");

            var suffix = Path.GetRandomFileName().Replace(".", "");
            var parent = "FkParent_" + suffix;
            var child = "FkChild_" + suffix;
            try
            {
                using (var cmd = executer.Connection.CreateCommand())
                {
                    cmd.CommandText = $@"
CREATE TABLE {parent} (A int NOT NULL, B int NOT NULL, PRIMARY KEY (A, B));
CREATE TABLE {child} (Id int PRIMARY KEY, PB int, PA int,
    CONSTRAINT FK_{child} FOREIGN KEY (PA, PB) REFERENCES {parent}(A, B) ON DELETE CASCADE);";
                    cmd.ExecuteNonQuery();
                }

                // A new connection loads the foreign keys after the tables exist.
                var reader = new SqlExecuter(Mock.Of<ILogger>(), Mock.Of<IDatabaseKeywordEscape>());
                reader.Connect(@"(localdb)\MSSQLLocalDB", "tempdb", null, null, SqlExecuter.DatabaseProvider.SQLSERVER);
                var fk = reader.ForeignKeys.Where(f => f.TableName == child).ToList();
                reader.Disconnect();

                CollectionAssert.AreEqual(new[] { "PA", "PB" }, fk.Select(f => f.ColumnName).ToArray());
                CollectionAssert.AreEqual(new[] { "A", "B" }, fk.Select(f => f.ForeignColumnName).ToArray());
                Assert.IsTrue(fk.All(f => f.IsCascadeDelete && f.ForeignTableName == parent));
            }
            finally
            {
                using (var cmd = executer.Connection.CreateCommand())
                {
                    cmd.CommandText = $"DROP TABLE IF EXISTS {child}; DROP TABLE IF EXISTS {parent};";
                    cmd.ExecuteNonQuery();
                }
                executer.Disconnect();
            }
        }
    }
}
