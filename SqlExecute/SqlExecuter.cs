
using Common;
using Common.Model;
using Oracle.ManagedDataAccess.Client;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Data.SqlClient;
using System.Data.SQLite;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace SqlExecute
{
    public class SqlExecuter : IDatabaseSchemaInfo, ISqlExecuter
    {
        public string ConnectionString { get; private set; }
        public enum DatabaseProvider
        {
            SQLSERVER,
            SQLITE,
            ORACLE,
            ODBC,
            POSTGRESQL,
            SQLSERVERCE,
            MySql
        };

        public static string GetProviderName(DatabaseProvider provider)
        {
            switch (provider)
            {
                case DatabaseProvider.SQLSERVER: return "Sql Server";
                case DatabaseProvider.SQLITE: return "SQLite";
                case DatabaseProvider.ORACLE: return "Oracle";
                case DatabaseProvider.ODBC: return "ODBC";
                case DatabaseProvider.POSTGRESQL: return "PostgreSql";
                case DatabaseProvider.SQLSERVERCE: return "Sql Server CE";
                case DatabaseProvider.MySql: return "MySql";
                default: return "Sql Server";
            }
        }

        public static DatabaseProvider GetProvider(string providerName)
        {
            switch (providerName)
            {
                case "Sql Server": return DatabaseProvider.SQLSERVER;
                case "SQLite": return DatabaseProvider.SQLITE;
                case "Oracle": return DatabaseProvider.ORACLE;
                case "ODBC": return DatabaseProvider.ODBC;
                case "PostgreSql": return DatabaseProvider.POSTGRESQL;
                case "Sql Server CE": return DatabaseProvider.SQLSERVERCE;
                case "MySql": return DatabaseProvider.MySql;
                default: return DatabaseProvider.SQLSERVER;
            }
        }

        public EventHandler<IList<SqlResult>> Executed;

        public string CurrentScriptPath { get; set; }

        private DbConnection _connection = null;
        private string _connectionString = null;
        private DbProviderFactory _dbFactory = null;
        private DatabaseProvider _provider = DatabaseProvider.SQLITE;

        public DatabaseProvider Provider => _provider;
        private DBSchemaInfoBase _schemaInfo = null;
        private DbSchemaCache.DbSchemaCache _dbCache = null;
        private int _iCommandTimeout = 20;
        private object _cacheLockObj = new object();
        private List<ForeignKeyInfo> _foreignKeyInfos = null;

        public SqlExecuter(ILogger logger, IDatabaseKeywordEscape databaseKeywordEscape)
        {
            _dbCache = new SqlExecute.DbSchemaCache.DbSchemaCache();
            _logger = logger;
            _databaseKeywordEscape = databaseKeywordEscape;
        }

        void _completer_DebugMessage(object sender, string msg)
        {
            //TODO, propegate debug msg.
        }

        public DbConnection Connection
        {
            get { return _connection; }
        }

        public DbSchemaCache.DbSchemaCache SchemaCache
        {
            get { return _dbCache; }
        }

        public string DatabaseName => "";
        public IList<TableInfo> Tables
        {
            get
            {
                if (_dbCache == null)
                {
                    return new List<TableInfo>();
                }

                var ret = new List<TableInfo>();
                foreach (var table in _dbCache.GetTables(""))
                {
                    var ti = new TableInfo { TableName = table };

                    string sWhereClause = $"table_name = '{table}'";
                    _dbCache.ColumnCache.Clear();
                    _dbCache.ColumnCache.FillQuery(sWhereClause);
                    DataRow[] rows = _dbCache.ColumnCache.Select();
                    for (int r = 0; r < rows.Length; r++)
                    {
                        ti.Columns.Add(new ColumnInfo 
                        { 
                            ColumnName = (string)rows[r]["column_name"], 
                            ColumnType = (string)rows[r]["data_type"], 
                            ColumnLength = (int)rows[r]["column_length"],
                            //ColumnPrecision = (int)rows[r]["column_precision"],
                            IsNullable = (bool)rows[r]["is_nullable"], 
                            IsPrimaryKey = (bool)rows[r]["primary_key"],
                        });
                    }
                    ret.Add(ti);
                }
                return ret;
            }
        }

        public IList<ForeignKeyInfo> ForeignKeys
        {
            get
            {
                if (_foreignKeyInfos == null)
                {
                    if (_schemaInfo == null)
                        return new List<ForeignKeyInfo>();

                    try
                    {
                        _foreignKeyInfos = _schemaInfo.GetForeignKeyInfo();
                    }
                    catch (Exception)
                    {
                        // Foreign keys are optional metadata (not every provider/version supports the query).
                        _foreignKeyInfos = new List<ForeignKeyInfo>();
                    }
                }
                return _foreignKeyInfos;
            }
        }

        public void SetTimeout(int iTimeout) //in seconds
        {
            SqlResult result = new SqlResult(SqlResult.ResultType.INFO);
            result.StartExectionTimer();

            if (iTimeout >= 0)
            {
                _iCommandTimeout = iTimeout;
                result.Message = string.Format("Command timeout set to: {0}sec", iTimeout);
            }
            else
            {
                result.Success = false;
                result.Message = "Invalid command timeout";
            }

            result.StopExectionTimer();

            if (Executed != null)
            {
                List<SqlResult> retList = new List<SqlResult>();
                retList.Add(result);
                Executed(this, retList);
            }
        }

        public void Disconnect()
        {
            SqlResult result = new SqlResult(SqlResult.ResultType.DISCONNECT);
            result.StartExectionTimer();

            try
            {
                if (_schemaInfo != null)
                {
                    _schemaInfo = null;
                }

                if (_connection != null)
                {
                    _connection.Close();
                    _connection.Dispose();
                    _connection = null;
                    _connectionString = null;
                    result.Message = "Disconnected OK";
                }
                result.Message = "No connection exists";
                result.Success = true;
            }
            catch (Exception ex)
            {
                if (_connection != null)
                    _connection = null;
                _connectionString = null;
                result.Success = false;
                result.Message = ex.Message;
            }

            result.StopExectionTimer();

            _dbCache.Clear();
            _foreignKeyInfos = null;

            if (Executed != null)
            {
                List<SqlResult> retList = new List<SqlResult>();
                retList.Add(result);
                Executed(this, retList);
            }
        }

        public void Connect(string server, string database, string user, string password, DatabaseProvider provider)
        {
            _foreignKeyInfos = null;

            if (_connection != null)
            {
                _connection.Close();
                _connection.Dispose();
                _connection = null;
            }

            SqlResult result = new SqlResult(SqlResult.ResultType.CONNECT);
            if (server != null)
                result.ServerName = server;
            if (database != null)
                result.DataBaseName = database;
            result.StartExectionTimer();

            try
            {
                switch (provider)
                {
                    case DatabaseProvider.SQLSERVER: CreateSqlServerConnection(server, database, user, password); break;
                    case DatabaseProvider.SQLITE: CreateSqliteConnection(server, database, user, password); break;
                    case DatabaseProvider.ORACLE: CreateOracleConnection(server, database, user, password); break;
                    case DatabaseProvider.ODBC: CreateODBCConnection(server); break;
                    case DatabaseProvider.POSTGRESQL: CreatePostgreSqlConnection(server, database, user, password); break;
                    case DatabaseProvider.SQLSERVERCE: CreateSqlServerCEConnection(server, database, user, password); break;
                    case DatabaseProvider.MySql: CreateMySqlConnection(server, database, user, password); break;
                    default:
                        throw new Exception("Invalid database provider, not able to create connection");
                }

                //Connect to db
                result.Message = "Connected OK";
                result.Success = true;

                _connection.Open();
                _schemaInfo = DBSchemaInfoBase.GetSchemaClass(provider, _connection, _dbFactory);
                GetMetaBackgroundThread();
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
                if (_connection != null)
                    result.Message += Environment.NewLine + "ConnectionString:" + _connection.ConnectionString;
            }
            result.StopExectionTimer();

            if (Executed != null)
            {
                List<SqlResult> retList = new List<SqlResult>();
                retList.Add(result);
                Executed(this, retList);
            }
        }

        private void GetMetaBackgroundThread()
        {
            GetSchemaInfoThread gsiThread = new GetSchemaInfoThread(_provider, _dbFactory, _connectionString);
            gsiThread.DataReady += new GetSchemaInfoThread.DataReadyDelegate(gsiThread_DataReady);

            Thread t = new Thread(gsiThread.Run);
            t.Start();
        }

        void gsiThread_DataReady(object sender, DataTable dt, List<ForeignKeyInfo> foreignKeyInfos, long executionTimeMS)
        {
            FillCache(dt);
            _foreignKeyInfos = foreignKeyInfos;

            SqlResult result = new SqlResult(SqlResult.ResultType.BACKGROUND_INFO);
            result.ExecutionTimeMS = executionTimeMS;
            result.Message = "Fetched Metadata OK (Background thread)";
            result.Success = true;

            if (Executed != null)
            {
                List<SqlResult> retList = new List<SqlResult>();
                retList.Add(result);
                Executed(this, retList);
            }
        }

        public void GetMetaData()
        {
            SqlResult result = new SqlResult(SqlResult.ResultType.INFO);
            result.StartExectionTimer();

            try
            {
                result.Message = "Fetched MetaData OK";
                result.Success = true;

                _schemaInfo = DBSchemaInfoBase.GetSchemaClass(_provider, _connection, _dbFactory);

                FillCache(null);
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
            }
            result.StopExectionTimer();

            if (Executed != null)
            {
                List<SqlResult> retList = new List<SqlResult>();
                retList.Add(result);
                Executed(this, retList);
            }
        }

        private void FillCache(DataTable dtColumns)
        {
            lock (_cacheLockObj)
            {
                if (dtColumns == null)
                    dtColumns = GetColumnsInternal("", "");

                _dbCache.ColumnCache.TruncateTable();
                _dbCache.ColumnCache.FillQuery("");
                foreach (DataRow dr in dtColumns.Rows)
                {
                    DbSchemaCache.ColumnCacheDataRow drCol = _dbCache.ColumnCache.NewDBRow();
                    drCol.table_name = (string)dr["table_name"];
                    drCol.column_name = (string)dr["column_name"];
                    if (dr["data_type"] != DBNull.Value)
                        drCol.data_type = (string)dr["data_type"];
                    if (dr["column_length"] != DBNull.Value)
                        drCol.column_length = (int)dr["column_length"];
                    else
                        drCol.column_length = 0;
                    if (dr["ordinal_position"] != DBNull.Value)
                        drCol.ordinal_position = (int)dr["ordinal_position"];
                    else
                        drCol.ordinal_position = 0;

                    drCol.is_nullable = GetDBBool(dr, "is_nullable", true);
                    drCol.primary_key = GetDBBool(dr, "primary_key", false);
                    _dbCache.ColumnCache.Rows.Add(drCol);
                }
                _dbCache.ColumnCache.Save();
            }

        }

        private bool GetDBBool(DataRow dr, string column, bool defValue)
        {
            if (dr[column] == DBNull.Value)
                return defValue;
            return (bool)dr[column];
        }

        #region Provider specific connection string settings
        private void CreateSqliteConnection(string server, string database, string user, string password)
        {
            if (database == null || database.Length < 1)
                throw new Exception("No database file supplied to sqlite open()");

            _dbFactory = SQLiteFactory.Instance;
            _connection = _dbFactory.CreateConnection();
            _connection.ConnectionString = string.Format("Data Source = {0}", database);
            _connectionString = string.Format("Data Source = {0}", database);
            _provider = DatabaseProvider.SQLITE;
        }

        private void CreateSqlServerCEConnection(string server, string database, string user, string password)
        {
            if (string.IsNullOrEmpty(database))
                throw new Exception("No database file supplied to sql server CE open()");

            //_dbFactory = new SqlCeProviderFactory();
            //_connection = _dbFactory.CreateConnection();
            //SqlCeConnectionStringBuilder builder = new SqlCeConnectionStringBuilder() {DataSource = database};
            //_connectionString = builder.ConnectionString;
            //_connection.ConnectionString = builder.ConnectionString;
            //_provider = DatabaseProvider.SQLSERVERCE;
        }

        private void CreateMySqlConnection(string server, string database, string user, string password)
        {
            MySql.Data.MySqlClient.MySqlConnectionStringBuilder mySqlCSB = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder();

            if (server != null && server.Length > 0)
            {
                mySqlCSB.Server = server;
            }
            if (database != null && database.Length > 0)
            {
                mySqlCSB.Database = database;
            }
            if (user != null && user.Length > 0)
            {
                mySqlCSB.UserID = user;
            }
            if (password != null && password.Length > 0)
            {
                mySqlCSB.Password = password;
            }
            else
            {
                mySqlCSB.IntegratedSecurity = true;
            }

            _dbFactory = MySql.Data.MySqlClient.MySqlClientFactory.Instance;
            _connection = _dbFactory.CreateConnection();
            _connection.ConnectionString = mySqlCSB.ConnectionString;
            _connectionString = mySqlCSB.ConnectionString;
            _provider = DatabaseProvider.MySql;
        }

        private void CreateSqlServerConnection(string server, string database, string user, string password)
        {
            SqlConnectionStringBuilder sqlCSB = new SqlConnectionStringBuilder();
            if (server != null && server.Length > 0)
            {
                sqlCSB.DataSource = server;
            }
            if (database != null && database.Length > 0)
            {
                sqlCSB.InitialCatalog = database;
            }
            if (user != null && user.Length > 0)
            {
                sqlCSB.UserID = user;
            }
            if (password != null && password.Length > 0)
            {
                sqlCSB.Password = password;
            }
            else
            {
                sqlCSB.IntegratedSecurity = true;
            }

            ConnectionString = sqlCSB.ConnectionString;
            _dbFactory = SqlClientFactory.Instance;
            _connection = _dbFactory.CreateConnection();
            _connection.ConnectionString = sqlCSB.ConnectionString;
            _connectionString = sqlCSB.ConnectionString;
            _provider = DatabaseProvider.SQLSERVER;
        }

        private void CreatePostgreSqlConnection(string server, string database, string user, string password)
        {
            //"Server=127.0.0.1;Port=5432;User Id=joe;Password=secret;Database=joedata;"
            string connectionString = "";
            if (server != null && server.Length > 0)
            {
                connectionString += string.Format("Server = {0};", server);
            }
            if (database != null && database.Length > 0)
            {
                connectionString += string.Format("Database = {0};", database);
            }
            if (user != null && user.Length > 0)
            {
                connectionString += string.Format("User ID = {0};", user);
            }
            if (password != null && password.Length > 0)
            {
                connectionString += string.Format("Password = {0};", password);
            }
            else
            {
                connectionString += "Integrated Security;";
            }

            ConnectionString = connectionString;
            _dbFactory = Npgsql.NpgsqlFactory.Instance;
            _connection = _dbFactory.CreateConnection();
            _connection.ConnectionString = connectionString;
            _connectionString = connectionString;
            _provider = DatabaseProvider.POSTGRESQL;
        }

        private void CreateProgressConnection(string server, string database, string user, string password)
        {
            string connectionString = "DRIVER=Progress OpenEdge 10.1C driver;";
            if (server != null && server.Length > 0)
            {
                connectionString += string.Format("HOST = {0};", server);
            }
            if (database != null && database.Length > 0)
            {
                connectionString += string.Format("DSN = {0};", database);
            }
            if (user != null && user.Length > 0)
            {
                connectionString += string.Format("UID = {0};", user);
            }
            if (password != null && password.Length > 0)
            {
                connectionString += string.Format("PWD = {0};", password);
            }
            else
            {
                connectionString += "Integrated Security;";
            }

            ConnectionString = connectionString;
            _dbFactory = System.Data.Odbc.OdbcFactory.Instance;
            _connection = _dbFactory.CreateConnection();
            _connection.ConnectionString = connectionString;
            _connectionString = connectionString;
            _provider = DatabaseProvider.ODBC;
        }

        private void CreateODBCConnection(string connectionString)
        {
            ConnectionString = ConnectionString;
            _dbFactory = System.Data.Odbc.OdbcFactory.Instance;
            _connection = _dbFactory.CreateConnection();
            _connection.ConnectionString = connectionString;
            _connectionString = connectionString;
            _provider = DatabaseProvider.ODBC;
        }

        private void CreateOracleConnection(string server, string database, string user, string password)
        {
            OracleConnectionStringBuilder oracleCSB = new OracleConnectionStringBuilder();
            if (server != null && server.Length > 0)
            {
                string tmpDataSource = server;
                if (database != null && database.Length > 0)
                    tmpDataSource += "/" + database;

                oracleCSB.DataSource = tmpDataSource;
            }
            if (user != null && user.Length > 0)
            {
                oracleCSB.UserID = user;
            }
            if (password != null && password.Length > 0)
            {
                oracleCSB.Password = password;
            }

            ConnectionString = oracleCSB.ConnectionString;
            _dbFactory = OracleClientFactory.Instance;
            _connection = _dbFactory.CreateConnection();
            _connection.ConnectionString = oracleCSB.ConnectionString;
            _connectionString = oracleCSB.ConnectionString;
            _provider = DatabaseProvider.ORACLE;
        }
        #endregion

        public void GetTables(string tableSearch)
        {
            if (!HaveConnection())
                return;

            SqlResult result = new SqlResult(SqlResult.ResultType.SCHEMA_INFO);
            result.Success = true;
            result.TableName = "SCHEMA_INFO_TABLES";
            result.StartExectionTimer();

            try
            {
                if (_schemaInfo != null)
                {
                    result.DataTable = _schemaInfo.GetTableInfo(tableSearch);
                    result.RowsAffected = result.DataTable.Rows.Count;
                }
                else if (_dbCache != null)
                {
                    List<string> tables = _dbCache.GetTables(tableSearch);
                    DataTable dt = new DataTable();
                    dt.Columns.Add("Table Name", typeof(string));
                    foreach (string table in tables)
                    {
                        DataRow dr = dt.NewRow();
                        dr["Table Name"] = table;
                        dt.Rows.Add(dr);
                    }
                    result.DataTable = dt;
                    result.RowsAffected = tables.Count;
                }
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
                result.Success = false;
            }
            result.StopExectionTimer();

            if (Executed != null)
            {
                List<SqlResult> resList = new List<SqlResult>();
                resList.Add(result);
                Executed(this, resList);
            }
        }

        private DataTable GetColumnsInternal(string tableSearch, string columnsSearch)
        {
            return _schemaInfo.GetColumnsInfo(tableSearch, columnsSearch);
        }

        public List<string> GetDatabases()
        {
            return _schemaInfo.GetDatabases();
        }

        public void GetColumns(string tableSearch, string columnSearch)
        {
            if (!HaveConnection())
                return;

            SqlResult result = new SqlResult(SqlResult.ResultType.SCHEMA_INFO);
            result.Success = true;
            result.TableName = "SCHEMA_INFO_COLUMNS";
            result.StartExectionTimer();

            try
            {
                result.DataTable = GetColumnsInternal(tableSearch, columnSearch);
                result.RowsAffected = result.DataTable.Rows.Count;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
                result.Success = false;
            }
            result.StopExectionTimer();

            if (Executed != null)
            {
                List<SqlResult> resList = new List<SqlResult>();
                resList.Add(result);
                Executed(this, resList);
            }
        }

        public void GetSchema(string schema, string[] restrictions)
        {
            if (!HaveConnection())
                return;

            SqlResult result = new SqlResult(SqlResult.ResultType.SCHEMA_INFO);
            result.Success = true;
            result.StartExectionTimer();

            try
            {
                if (schema == null)
                    result.DataTable = _schemaInfo.GetSchema();
                else if (restrictions == null || restrictions.Length < 1)
                    result.DataTable = _schemaInfo.GetSchema(schema);
                else
                    result.DataTable = _schemaInfo.GetSchema(schema, restrictions);

                result.RowsAffected = result.DataTable.Rows.Count;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
                result.Success = false;
            }
            result.StopExectionTimer();

            if (Executed != null)
            {
                List<SqlResult> resList = new List<SqlResult>();
                resList.Add(result);
                Executed(this, resList);
            }
        }

        public bool HaveConnection()
        {
            List<SqlResult> resList = new List<SqlResult>();
            if (_connection == null || _connection.State != ConnectionState.Open)
            {
                SqlResult noConnectionResult = new SqlResult();
                noConnectionResult.Message = "No connection exists";
                noConnectionResult.Success = false;
                resList.Add(noConnectionResult);
                if (Executed != null)
                    Executed(this, resList);
                return false;
            }
            return true;
        }

        public List<SqlResult> ExecuteSql(string[] sql)
        {
            if (sql == null || sql.Length < 1)
            {
                return null;
            }

            List<SqlResult> resList = new List<SqlResult>();
            if (!HaveConnection())
                return null;

            foreach (string sqlCmd in sql)
            {
                SqlResult res = ExecuteSql(sqlCmd);
                resList.Add(res);
            }

            return resList;
        }

        public void Cancel()
        {
            _currentCommand?.Cancel();
        }

        private DbCommand _currentCommand;
        public SqlResult ExecuteSql(string sql, DbTransaction transaction = null)
        {

            SqlResult result = new SqlResult();
            result.Message = "Executed OK";
            result.Success = true;
            result.SqlQuery = sql;
            result.StartExectionTimer();

            if (string.IsNullOrEmpty(sql))
            {
                result.Message = "No sql command to execute!";
                result.Success = false;
                return result;
            }

            try
            {
                string realSqlCmd = null;
                if (sql[0] == ':') //text output
                {
                    realSqlCmd = sql.Substring(1, sql.Length - 1).Trim();
                    result.DisplayAsText = true;
                }
                else
                {
                    realSqlCmd = sql;
                }

                _currentCommand = _dbFactory.CreateCommand();
                _currentCommand.CommandText = realSqlCmd;
                _currentCommand.Connection = _connection;
                if (_provider != DatabaseProvider.SQLSERVERCE)
                {
                    _currentCommand.CommandTimeout = _iCommandTimeout;
                }

                if (transaction != null)
                    _currentCommand.Transaction = transaction;

                if (realSqlCmd.ToLower().IndexOf("select") == 0)
                {
                    result.DataAdapter = _dbFactory.CreateDataAdapter();
                    result.DataAdapter.SelectCommand = _currentCommand;
                    result.DataAdapter.MissingSchemaAction = MissingSchemaAction.Add;

                    DbCommandBuilder dbCommandBuilder = _dbFactory.CreateCommandBuilder();
                    dbCommandBuilder.DataAdapter = result.DataAdapter;

                    result.TableName = GetTableName(realSqlCmd);
                    result.DataTable = new DataTable();
                    result.RowsAffected = result.DataAdapter.Fill(result.DataTable);
                    result.Connection = _connection;
                }
                else
                {
                    string blobIdParam = GetBlobIdParameter(_currentCommand.CommandText);
                    if (blobIdParam != null && CurrentScriptPath != null)
                    {
                        byte[] data = File.ReadAllBytes(CurrentScriptPath + blobIdParam + ".raw");
                        if (data != null)
                        {
                            DbParameter param = _currentCommand.CreateParameter();
                            param.ParameterName = blobIdParam;
                            param.DbType = DbType.Binary;
                            param.Value = data;
                            _currentCommand.Parameters.Add(param);
                        }
                    }

                    result.RowsAffected = _currentCommand.ExecuteNonQuery();
                    result.Connection = _connection;
                }
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
                result.Success = false;
            }
            finally
            {
                _currentCommand = null;
            }

            result.StopExectionTimer();
            return result;
        }

        public bool IsConnected => _connection != null && _connection.State == ConnectionState.Open;

        /// <summary>
        /// Runs one batch (the text between two GO lines) as a single command, the way SSMS does: variables,
        /// temp tables, IF/BEGIN/END and transactions all work inside it. Every result set is added to
        /// resultSets; PRINT output, row counts and errors go to message in the order the server sends them.
        /// scriptLineOffset is the 0-based script line the batch starts on, used in error line numbers.
        /// Returns false if the batch raised an error.
        /// </summary>
        public bool ExecuteBatch(string sql, int scriptLineOffset, List<SqlResult> resultSets, Action<string> message)
        {
            bool hadError = false;
            var command = _dbFactory.CreateCommand();
            command.CommandText = sql;
            command.Connection = _connection;
            if (_provider != DatabaseProvider.SQLSERVERCE)
                command.CommandTimeout = _iCommandTimeout;

            var sqlConnection = _connection as SqlConnection;
            var sqlCommand = command as SqlCommand;
            var pgConnection = _connection as Npgsql.NpgsqlConnection;
            bool oldFireOnUserErrors = false;

            // SQL Server: PRINT/RAISERROR come as InfoMessage. With FireInfoMessageEventOnUserErrors the errors
            // that do not end the batch come there as well instead of as an exception, so reading carries on
            // with the result sets that follow, just like SSMS.
            SqlInfoMessageEventHandler onInfo = (s, e) =>
            {
                foreach (SqlError err in e.Errors)
                {
                    if (err.Class > 10)
                    {
                        hadError = true;
                        message(FormatSqlError(err, scriptLineOffset));
                    }
                    else
                    {
                        message(err.Message);
                    }
                }
            };
            StatementCompletedEventHandler onStatementCompleted = (s, e) =>
                message($"({e.RecordCount} row{(e.RecordCount == 1 ? "" : "s")} affected)");
            Npgsql.NoticeEventHandler onNotice = (s, e) => message(e.Notice.MessageText);

            if (sqlConnection != null)
            {
                oldFireOnUserErrors = sqlConnection.FireInfoMessageEventOnUserErrors;
                sqlConnection.FireInfoMessageEventOnUserErrors = true;
                sqlConnection.InfoMessage += onInfo;
            }
            if (sqlCommand != null)
                sqlCommand.StatementCompleted += onStatementCompleted;
            if (pgConnection != null)
                pgConnection.Notice += onNotice;

            _currentCommand = command;
            try
            {
                int recordsAffected;
                using (var reader = command.ExecuteReader())
                {
                    do
                    {
                        if (reader.FieldCount > 0)
                        {
                            var result = new SqlResult(SqlResult.ResultType.SELECT);
                            result.StartExectionTimer();
                            result.SqlQuery = sql;
                            result.Connection = _connection;
                            result.DataTable = ReadResultSet(reader);
                            result.RowsAffected = result.DataTable.Rows.Count;
                            result.StopExectionTimer();
                            resultSets.Add(result);

                            if (sqlCommand == null)
                                message($"({result.RowsAffected} row{(result.RowsAffected == 1 ? "" : "s")})");
                        }
                    }
                    while (reader.NextResult());

                    recordsAffected = reader.RecordsAffected;
                }

                if (sqlCommand == null && recordsAffected > 0)
                    message($"({recordsAffected} row{(recordsAffected == 1 ? "" : "s")} affected)");
            }
            catch (SqlException ex)
            {
                hadError = true;
                foreach (SqlError err in ex.Errors)
                    message(FormatSqlError(err, scriptLineOffset));
            }
            catch (Exception ex)
            {
                hadError = true;
                message("Error: " + ex.Message);
            }
            finally
            {
                _currentCommand = null;
                if (sqlConnection != null)
                {
                    sqlConnection.InfoMessage -= onInfo;
                    sqlConnection.FireInfoMessageEventOnUserErrors = oldFireOnUserErrors;
                }
                if (sqlCommand != null)
                    sqlCommand.StatementCompleted -= onStatementCompleted;
                if (pgConnection != null)
                    pgConnection.Notice -= onNotice;
                command.Dispose();
            }

            return !hadError;
        }

        /// <summary>Open transactions left on the connection (SQL Server only), or null when unknown.</summary>
        public int? GetOpenTransactionCount()
        {
            if (_provider != DatabaseProvider.SQLSERVER || !IsConnected)
                return null;

            try
            {
                using (var command = _connection.CreateCommand())
                {
                    command.CommandText = "SELECT @@TRANCOUNT";
                    return Convert.ToInt32(command.ExecuteScalar());
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string FormatSqlError(SqlError err, int scriptLineOffset)
        {
            // SqlError.LineNumber is 1-based within the batch; add where the batch starts in the script.
            int line = err.LineNumber > 0 ? err.LineNumber + scriptLineOffset : 0;
            return $"Msg {err.Number}, Level {err.Class}, State {err.State}, Line {line}{Environment.NewLine}{err.Message}";
        }

        private static DataTable ReadResultSet(DbDataReader reader)
        {
            var table = new DataTable();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                string name = reader.GetName(i);
                if (string.IsNullOrEmpty(name))
                    name = "(No column name)";

                // A result set can repeat a column name (e.g. SELECT a.Id, b.Id); a DataTable can not.
                string unique = name;
                for (int n = 1; table.Columns.Contains(unique); n++)
                    unique = $"{name}{n}";

                Type type;
                try
                {
                    type = reader.GetFieldType(i) ?? typeof(object);
                }
                catch (Exception)
                {
                    type = typeof(object);
                }
                table.Columns.Add(unique, type);
            }

            var values = new object[reader.FieldCount];
            table.BeginLoadData();
            while (reader.Read())
            {
                reader.GetValues(values);
                table.Rows.Add(values);
            }
            table.EndLoadData();
            return table;
        }

        private Regex blobRegex = new Regex("[(,]@(?<param>[a-zA-Z]+_blob_id_[a-zA-Z0-9_-]+)[,)]");
        private readonly ILogger _logger;
        private readonly IDatabaseKeywordEscape _databaseKeywordEscape;

        private string GetBlobIdParameter(string sql)
        {
            Match m = blobRegex.Match(sql);
            if (m.Success)
            {
                return m.Groups["param"].Value;
            }
            return null;
        }

        private string GetTableName(string cmdText)
        {
            string tableName = "";
            Match m = Regex.Match(cmdText, @"from (?<table>\[{0,1}[a-zA-Z0-9_.]+\]{0,1})", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                tableName = m.Groups["table"].Value;
                if (tableName.StartsWith('[') && tableName.EndsWith("]"))
                {
                    tableName = tableName.Substring(1, tableName.Length - 2);
                }
            }
            return tableName;
        }

        public void SaveResults(SqlResult result)
        {
            result.DataAdapter.Update(result.DataTable);
        }

        public List<SqlResult> DeleteCascading(TableKeyValues tableKeyValues, bool onlyDisplayAffectedRows)
        {
            var deleter = new CascadingDeleter(this, this, _databaseKeywordEscape, _logger);
            return deleter.Delete(tableKeyValues, onlyDisplayAffectedRows);
        }


    }
}
