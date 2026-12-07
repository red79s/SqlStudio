using System;
using System.Collections.Generic;
using System.Text;
using System.Data;
using System.Data.Common;
using Common.Model;

namespace SqlExecute
{
    //look in dictionary and dict_columns for future expansions
    class OracleSchemaInfo : DBSchemaInfoBase
    {
        public OracleSchemaInfo(DbConnection connection, DbProviderFactory factory)
            : base(connection, factory)
        {
        }

        public override DataTable GetTableInfo(string tableSearch)
        {
            DataTable dtTables = GetTablesTemplate();

            string query = "SELECT table_name FROM user_tables";
            if (tableSearch != null && tableSearch != "")
                query += string.Format(" WHERE table_name LIKE '{0}'", tableSearch.ToUpper());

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

            string query = "SELECT t.table_name, t.column_name, t.data_type, t.nullable, t.column_id," + Environment.NewLine +
                           "       CASE WHEN pk.column_name IS NULL THEN 0 ELSE 1 END AS is_primary_key" + Environment.NewLine +
                           "FROM user_tab_cols t" + Environment.NewLine +
                           "LEFT JOIN (" + Environment.NewLine +
                           "    SELECT cc.table_name, cc.column_name" + Environment.NewLine +
                           "    FROM user_constraints c" + Environment.NewLine +
                           "    JOIN user_cons_columns cc ON cc.constraint_name = c.constraint_name" + Environment.NewLine +
                           "    WHERE c.constraint_type = 'P'" + Environment.NewLine +
                           ") pk ON pk.table_name = t.table_name AND pk.column_name = t.column_name" + Environment.NewLine +
                           "WHERE (0 = 0)";
            if (tableSearch != null && tableSearch != "")
                query += string.Format(" AND t.table_name LIKE '{0}'", tableSearch.ToUpper());
            if (columnSearch != null && columnSearch != "")
                query += string.Format(" AND t.column_name LIKE '{0}'", columnSearch.ToUpper());

            DbCommand command = ProviderFactory.CreateCommand();
            command.Connection = Connection;
            command.CommandText = query;
            DbDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                DataRow dr = dtColumns.NewRow();
                dr["table_name"] = reader["table_name"];
                dr["column_name"] = reader["column_name"];
                dr["ordinal_position"] = reader["column_id"];
                dr["data_type"] = reader["data_type"];
                dr["is_nullable"] = "N" != (string)reader["nullable"];
                dr["primary_key"] = Convert.ToInt32(reader["is_primary_key"]) == 1;
                dtColumns.Rows.Add(dr);
            }
            reader.Close();

            return dtColumns;
        }

        public override List<ForeignKeyInfo> GetForeignKeyInfo()
        {
            return ReadForeignKeys(
                "SELECT c.constraint_name AS constraint_name, c.table_name AS table_name, cc.column_name AS column_name," + Environment.NewLine +
                "       rc.table_name AS referenced_table, rcc.column_name AS referenced_column, c.delete_rule AS delete_rule" + Environment.NewLine +
                "FROM user_constraints c" + Environment.NewLine +
                "JOIN user_cons_columns cc ON cc.constraint_name = c.constraint_name" + Environment.NewLine +
                "JOIN all_constraints rc ON rc.owner = c.r_owner AND rc.constraint_name = c.r_constraint_name" + Environment.NewLine +
                "JOIN all_cons_columns rcc ON rcc.owner = rc.owner AND rcc.constraint_name = rc.constraint_name AND rcc.position = cc.position" + Environment.NewLine +
                "WHERE c.constraint_type = 'R'" + Environment.NewLine +
                "ORDER BY c.table_name, c.constraint_name, cc.position");
        }
    }
}
