using Microsoft.VisualStudio.TestTools.UnitTesting;
using SqlStudio.EnumImporter;
using System.ComponentModel.DataAnnotations.Schema;
using System.IO;
using System.Linq;

namespace SqlStudioTests
{
    public enum ImporterTestBigEnum : long
    {
        Small = 1,
        Big = 5_000_000_000
    }

    [Table("ImporterTestTable")]
    public class ImporterTestEntity
    {
        [Column("big_value")]
        public ImporterTestBigEnum BigValue { get; set; }
    }

    [TestClass]
    public class EfEnumImporterTests
    {
        [TestMethod]
        public void Import_ReadsColumnAttributeAndLongValues_AndDoesNotLockFile()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "EfEnumImporterTests_" + Path.GetRandomFileName());
            Directory.CreateDirectory(tempDir);
            var dllCopy = Path.Combine(tempDir, Path.GetFileName(typeof(EfEnumImporterTests).Assembly.Location));
            File.Copy(typeof(EfEnumImporterTests).Assembly.Location, dllCopy);

            try
            {
                var res = new EfEnumImporter().Import(dllCopy);

                var col = res.FirstOrDefault(x => x.TableName == "ImporterTestTable");
                Assert.IsNotNull(col);
                Assert.AreEqual("big_value", col.ColumnName);
                Assert.AreEqual(5_000_000_000L, col.EnumValues.Single(v => v.Name == "Big").Value);

                // Would throw IOException if the importer still held the file open.
                File.Delete(dllCopy);
                Assert.IsFalse(File.Exists(dllCopy));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        [Ignore]
        [TestMethod]
        public void TestLoad_sD2Data()
        {
            var importer = new EfEnumImporter();
            var res = importer.Import("C:\\src\\APX\\Avatar\\ApxSystems.AvatarServerGUI\\bin\\Debug\\sD2.Data.dll");

            var articleType = res.FirstOrDefault(x => x.TableName == "Article" && x.ColumnName == "ExpirationType");
            Assert.IsNotNull(articleType);
            Assert.AreEqual("BestBeforeDays", articleType.EnumValues[1].Name);
        }
    }
}
