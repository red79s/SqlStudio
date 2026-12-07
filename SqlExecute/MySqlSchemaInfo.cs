using System;
using System.Collections.Generic;
using System.Data.Common;
using Common.Model;

namespace SqlExecute
{
    /// <summary>
    /// MySQL uses the generic schema reader for tables and columns and adds foreign keys.
    /// </summary>
    class MySqlSchemaInfo : DBSchemaInfoBase
    {
        public MySqlSchemaInfo(DbConnection connection, DbProviderFactory factory)
            : base(connection, factory)
        {
        }

        public override List<ForeignKeyInfo> GetForeignKeyInfo()
        {
            return ReadForeignKeys(
                "SELECT kcu.constraint_name AS constraint_name, kcu.table_name AS table_name, kcu.column_name AS column_name," + Environment.NewLine +
                "       kcu.referenced_table_name AS referenced_table, kcu.referenced_column_name AS referenced_column, rc.delete_rule AS delete_rule" + Environment.NewLine +
                "FROM information_schema.key_column_usage kcu" + Environment.NewLine +
                "JOIN information_schema.referential_constraints rc" + Environment.NewLine +
                "  ON rc.constraint_schema = kcu.constraint_schema AND rc.constraint_name = kcu.constraint_name AND rc.table_name = kcu.table_name" + Environment.NewLine +
                "WHERE kcu.table_schema = DATABASE() AND kcu.referenced_table_name IS NOT NULL" + Environment.NewLine +
                "ORDER BY kcu.table_name, kcu.constraint_name, kcu.ordinal_position");
        }
    }
}
