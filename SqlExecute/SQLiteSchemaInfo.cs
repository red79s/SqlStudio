using System;
using System.Collections.Generic;
using System.Text;
using System.Data.Common;
using System.Data;
using System.Linq;
using Common.Model;

namespace SqlExecute
{
    class SQLiteSchemaInfo : DBSchemaInfoBase
    {
        public SQLiteSchemaInfo(DbConnection connection, DbProviderFactory factory)
            : base(connection, factory)
        {
        }

        public override System.Data.DataTable GetTableInfo(string tableSearch)
        {
            DataTable dtTables = GetTablesTemplate();

            string query = "SELECT tbl_name FROM sqlite_master WHERE type = 'table'";
            if (tableSearch != null && tableSearch != "")
                query += string.Format(" AND tbl_name LIKE '{0}'", tableSearch);

            DbCommand command = ProviderFactory.CreateCommand();
            command.Connection = Connection;
            command.CommandText = query;
            DbDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                DataRow dr = dtTables.NewRow();
                dr["table_name"] = reader["tbl_name"];
                dtTables.Rows.Add(dr);
            }
            reader.Close();

            return dtTables;
        }

        public override DataTable GetColumnsInfo(string tableSearch, string columnSearch)
        {
            string columnRestriction = columnSearch.Replace("%", "");
            DataTable dtColumns = GetColumnsTemplate();

            DataTable dtTables = GetTableInfo(tableSearch);

            foreach (DataRow drTable in dtTables.Rows)
            {
                string query = "SELECT * FROM " + drTable["table_name"];

                DbCommand command = ProviderFactory.CreateCommand();
                command.Connection = Connection;
                command.CommandText = query;
                DbDataReader reader = command.ExecuteReader(CommandBehavior.SchemaOnly);
                DataTable schema = reader.GetSchemaTable();
                foreach (DataRow drSchema in schema.Rows)
                {
                    
                    string columnName = (string)drSchema[SchemaTableColumn.ColumnName];
                    if (columnRestriction == null || columnRestriction == "" || columnName.IndexOf(columnRestriction) >= 0)
                    {
                        DataRow dr = dtColumns.NewRow();
                        dr["table_name"] = drTable["table_name"];
                        dr["column_name"] = columnName;
                        dr["ordinal_position"] = drSchema[SchemaTableColumn.ColumnOrdinal];
                        dr["data_type"] = drSchema[24];
                        dr["column_length"] = drSchema[SchemaTableColumn.ColumnSize];
                        dr["column_precision"] = drSchema[SchemaTableColumn.NumericPrecision];
                        dr["is_nullable"] = drSchema[SchemaTableColumn.AllowDBNull];
                        dr["primary_key"] = drSchema[SchemaTableColumn.IsKey];
                        dtColumns.Rows.Add(dr);
                    }
                }
                reader.Close();
            }

            return dtColumns;
        }

        public override List<ForeignKeyInfo> GetForeignKeyInfo()
        {
            var foreignKeys = new List<ForeignKeyInfo>();

            foreach (DataRow drTable in GetTableInfo("").Rows)
            {
                var tableName = (string)drTable["table_name"];
                var rows = new List<(long Id, long Seq, string RefTable, string From, string To, string OnDelete)>();

                using (DbCommand command = ProviderFactory.CreateCommand())
                {
                    command.Connection = Connection;
                    command.CommandText = "SELECT id, seq, \"table\", \"from\", \"to\", on_delete FROM pragma_foreign_key_list(@table) ORDER BY id, seq";
                    AddParameter(command, "@table", tableName);
                    using (DbDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            rows.Add((Convert.ToInt64(reader["id"]), Convert.ToInt64(reader["seq"]), GetString(reader, "table"),
                                GetString(reader, "from"), GetString(reader, "to"), GetString(reader, "on_delete")));
                        }
                    }
                }

                foreach (var fk in rows.GroupBy(r => r.Id))
                {
                    var columns = fk.OrderBy(r => r.Seq).ToList();
                    var refTable = columns[0].RefTable;

                    // "to" is empty when the foreign key references the primary key implicitly.
                    List<string> refPrimaryKey = null;
                    if (columns.Any(c => string.IsNullOrEmpty(c.To)))
                        refPrimaryKey = GetPrimaryKeyColumns(refTable);

                    for (int i = 0; i < columns.Count; i++)
                    {
                        var to = columns[i].To;
                        if (string.IsNullOrEmpty(to) && refPrimaryKey != null && i < refPrimaryKey.Count)
                            to = refPrimaryKey[i];

                        foreignKeys.Add(new ForeignKeyInfo
                        {
                            // SQLite foreign keys are unnamed; build a name that is unique per table.
                            ConstraintName = $"FK_{tableName}_{fk.Key}",
                            TableName = tableName,
                            ColumnName = columns[i].From,
                            ForeignTableName = refTable,
                            ForeignColumnName = to,
                            IsCascadeDelete = string.Equals(columns[i].OnDelete, "CASCADE", StringComparison.OrdinalIgnoreCase)
                        });
                    }
                }
            }

            return foreignKeys;
        }

        private List<string> GetPrimaryKeyColumns(string tableName)
        {
            var columns = new List<(long Pk, string Name)>();
            using (DbCommand command = ProviderFactory.CreateCommand())
            {
                command.Connection = Connection;
                command.CommandText = "SELECT name, pk FROM pragma_table_info(@table) WHERE pk > 0";
                AddParameter(command, "@table", tableName);
                using (DbDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        columns.Add((Convert.ToInt64(reader["pk"]), GetString(reader, "name")));
                }
            }
            return columns.OrderBy(c => c.Pk).Select(c => c.Name).ToList();
        }

        private static void AddParameter(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }
}
