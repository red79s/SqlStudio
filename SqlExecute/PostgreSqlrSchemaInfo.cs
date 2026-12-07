using System;
using System.Collections.Generic;
using System.Text;
using System.Data;
using System.Data.Common;
using Common.Model;

namespace SqlExecute
{
    class PostgreSqlSchemaInfo : DBSchemaInfoBase
    {
        public PostgreSqlSchemaInfo(DbConnection connection, DbProviderFactory factory)
            : base(connection, factory)
        {
        }

        public override DataTable GetTableInfo(string tableSearch)
        {
            DataTable dtTables = GetTablesTemplate();

            string query = "SELECT table_name FROM INFORMATION_SCHEMA.TABLES WHERE table_type = 'BASE TABLE'";
            if (tableSearch != null && tableSearch != "")
                query += string.Format(" AND table_name LIKE '{0}'", tableSearch);

            DbCommand command = ProviderFactory.CreateCommand();
            command.Connection = Connection;
            command.CommandText = query;
            DbDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                DataRow dr = dtTables.NewRow();
                dr["table_name"] = reader["table_name"];
                dtTables.Rows.Add(dr);
            }
            reader.Close();

            return dtTables;
        }

        public override DataTable GetColumnsInfo(string tableSearch, string columnSearch)
        {
            DataTable dtColumns = GetColumnsTemplate();
            
            string query = "SELECT c.table_name, c.column_name, c.ordinal_position, c.data_type, c.character_maximum_length, c.numeric_precision, c.is_nullable," + Environment.NewLine +
                           "       CASE WHEN pk.column_name IS NULL THEN 0 ELSE 1 END AS is_primary_key" + Environment.NewLine +
                           "FROM INFORMATION_SCHEMA.COLUMNS c" + Environment.NewLine +
                           "LEFT JOIN (" + Environment.NewLine +
                           "    SELECT ku.table_schema, ku.table_name, ku.column_name" + Environment.NewLine +
                           "    FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS tc" + Environment.NewLine +
                           "    JOIN INFORMATION_SCHEMA.KEY_COLUMN_USAGE ku" + Environment.NewLine +
                           "      ON ku.constraint_schema = tc.constraint_schema AND ku.constraint_name = tc.constraint_name" + Environment.NewLine +
                           "    WHERE tc.constraint_type = 'PRIMARY KEY'" + Environment.NewLine +
                           ") pk ON pk.table_schema = c.table_schema AND pk.table_name = c.table_name AND pk.column_name = c.column_name" + Environment.NewLine +
                           "WHERE (0 = 0)";
            if (tableSearch != null && tableSearch != "")
                query += string.Format(" AND c.table_name LIKE '{0}'", tableSearch);
            if (columnSearch != null && columnSearch != "")
                query += string.Format(" AND c.column_name LIKE '{0}'", columnSearch);

            DbCommand command = ProviderFactory.CreateCommand();
            command.Connection = Connection;
            command.CommandText = query;
            DbDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                DataRow dr = dtColumns.NewRow();
                dr["table_name"] = reader["table_name"];
                dr["column_name"] = reader["column_name"];
                dr["ordinal_position"] = reader["ordinal_position"];
                dr["data_type"] = reader["data_type"];
                dr["column_length"] = reader["character_maximum_length"];
                dr["column_precision"] = reader["numeric_precision"];
                dr["is_nullable"] = "NO" != (string)reader["is_nullable"];
                dr["primary_key"] = Convert.ToInt32(reader["is_primary_key"]) == 1;
                dtColumns.Rows.Add(dr);
            }
            reader.Close();

            return dtColumns;
        }

        public override List<ForeignKeyInfo> GetForeignKeyInfo()
        {
            // unnest WITH ORDINALITY keeps the column pairs of multi-column keys together and in order.
            return ReadForeignKeys(
                "SELECT con.conname AS constraint_name, cl.relname AS table_name, att.attname AS column_name," + Environment.NewLine +
                "       fcl.relname AS referenced_table, fatt.attname AS referenced_column," + Environment.NewLine +
                "       CASE con.confdeltype WHEN 'c' THEN 'CASCADE' ELSE '' END AS delete_rule" + Environment.NewLine +
                "FROM pg_constraint con" + Environment.NewLine +
                "JOIN pg_class cl ON cl.oid = con.conrelid" + Environment.NewLine +
                "JOIN pg_namespace ns ON ns.oid = cl.relnamespace" + Environment.NewLine +
                "JOIN pg_class fcl ON fcl.oid = con.confrelid" + Environment.NewLine +
                "CROSS JOIN LATERAL unnest(con.conkey, con.confkey) WITH ORDINALITY AS k(attnum, fattnum, ord)" + Environment.NewLine +
                "JOIN pg_attribute att ON att.attrelid = con.conrelid AND att.attnum = k.attnum" + Environment.NewLine +
                "JOIN pg_attribute fatt ON fatt.attrelid = con.confrelid AND fatt.attnum = k.fattnum" + Environment.NewLine +
                "WHERE con.contype = 'f' AND ns.nspname NOT IN ('pg_catalog', 'information_schema')" + Environment.NewLine +
                "ORDER BY cl.relname, con.conname, k.ord");
        }
    }
}
