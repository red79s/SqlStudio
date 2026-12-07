using CfgDataStore;
using Common;
using Common.Model;
using LlmService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SqlCommandCompleter;
using SqlExecute;
using SqlStudio.CvsImport;
using SqlStudio.Interfaces;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SqlStudio
{
    public partial class DatabaseConnectionUserControl : UserControl, IExecuteQueryCallback, IDatabaseConnectionUserControl, ILogger
	{
		private Executer _executer = null;
		private IConfigDataStore _cfgDataStore = null;
		private SyntaxHighlight.SQLSyntaxHighlight _syntaxHighLight = null;
		private BuiltInCommands _builtIn = null;
		private List<string> _cmdBuffer = null;
		private Timer _executeTimer = new Timer();
		private bool _bulkExecute = false;
		private Stopwatch _bulkTimer = new Stopwatch();
		private int _bulkErrors = 0;
		private int _bulkOk = 0;
		private DateTime _excutionStarted;
		private string _userConfigDbFile;
		private IHost _host = null;
		private ILlmService _llmService = null;
		private IDatabaseKeywordEscape _databaseKeywordEscape;

		public DatabaseConnectionUserControl(IConfigDataStore cfgDataStore, IColumnValueDescriptionProvider columnValueDescriptionProvider)
		{
			InitializeComponent();

            HostApplicationBuilder builder = Host.CreateApplicationBuilder();

            _cfgDataStore = cfgDataStore;
			builder.Services.AddSingleton<IConfigDataStore>(cfgDataStore);
			builder.Services.AddSingleton<ILogger>(this);
			builder.Services.AddSingleton<IColumnValueDescriptionProvider>(columnValueDescriptionProvider);

            toolStripDatabaseConnectionsComboBox.SelectedIndexChanged += ToolStripDatabaseConnectionsComboBox_SelectedIndexChanged;

			var databaseKeywordEscape = new DatabaseKeywordEscapeManager();
			builder.Services.AddSingleton<IDatabaseKeywordEscape>(databaseKeywordEscape);

			_cmdBuffer = new List<string>();
			_userConfigDbFile = Directory.GetParent(Application.UserAppDataPath) + @"\sqlstudio.cfg";
			string defaultCfgPath = Application.StartupPath + @"\sqlstudio.cfg";
			if (!File.Exists(_userConfigDbFile))
			{
				if (File.Exists(defaultCfgPath))
					File.Copy(defaultCfgPath, _userConfigDbFile);
				else
				{
					MessageBox.Show($"Config file is missing: {_userConfigDbFile} and default config file is not found: {defaultCfgPath}");
					Application.Exit();
					return;
				}
			}

			_executer = new Executer(cmdLineControl, _cfgDataStore, databaseKeywordEscape, this);
			_executer.ExecutionFinished += _executer_ExecutionFinished;
			_executer.ScriptExecutionFinished += _executer_ScriptExecutionFinished;
			databaseKeywordEscape.ProviderSource = () => _executer.SqlExecuter.Provider;

			builder.Services.AddSingleton<IExecuteQueryCallback>(this);
			builder.Services.AddSingleton<IDatabaseSchemaInfo>(_executer.SqlExecuter);
			builder.Services.AddSingleton<ISqlCompleter,  SqlCompleter>();

			var llmOptions = LlmSettingsStore.Load(_cfgDataStore);
			if (LlmSettingsStore.IsConfigured(llmOptions))
			{
				builder.Services.AddLlmService(llmOptions);
			}

			_host = builder.Build();
			_llmService = _host.Services.GetService<ILlmService>();
			_syntaxHighLight = new SyntaxHighlight.SQLSyntaxHighlight();
			_syntaxHighLight.DefaultColor = cmdLineControl.ForeColor;
			_syntaxHighLight.IdentifiersColor = cmdLineControl.ForeColor;
			_syntaxHighLight.NumbersColor = Color.Green;
			_syntaxHighLight.StringsColor = Color.Red;
			_syntaxHighLight.KeyWordsColor = Color.Blue;

			cmdLineControl.CommandReady += new CommandPrompt.CmdLineControl.CommandReadyDelegate(cmdLineControl_CommandReady);
			cmdLineControl.CommandCompletion += new CommandPrompt.CmdLineControl.CommandCompletionDelegate(cmdLineControl_CommandCompletion);
			cmdLineControl.TextInserted += new FormatTextControl.FormatTextControl.TextInsertedDelegate(cmdLineControl_TextInserted);
			cmdLineControl.SetHistoryItems(_cfgDataStore);
			cmdLineControl.InsertSnipit += CmdLineControl_InsertSnipit;
			_databaseKeywordEscape = databaseKeywordEscape;
			AddLeftJoinCommand.Attach(cmdLineControl, () => cmdLineControl.CommandStartPos, () => cmdLineControl.AcceptsKeyInput,
				_executer.SqlExecuter, _databaseKeywordEscape);

			sqlOutput.SetDependencyObjects(_host.Services);
			sqlOutput.UpdatedResults += new SqlOutputTabContainer.UpdatedResultsDelegate(sqlOutput_UpdatedResults);
			sqlOutput.VisibleRowsChanged += (s, e) => { visibleRowsToolStripStatusLabel.Text = $"{e}"; };

			tabControlMainDocs.MouseDown += new MouseEventHandler(tabControlMainDocs_MouseDown);

			_builtIn = new BuiltInCommands(cmdLineControl, _cfgDataStore);

			_executeTimer.Interval = 1000;
			_executeTimer.Tick += ExecuteTimerOnTick;

			cmdLineControl.GetCommand();
		}

        public void ExecuteQueryAndDisplay(string query, bool inNewTab, string datatabLabel)
		{
			if (inNewTab)
			{
				sqlOutput.CreateNewDataTab(datatabLabel);
			}

			cmdLineControl.InsertCommandOutput(query);

			cmdLineControl_CommandReady(this, query);
		}

        public Task ExecuteCascadingDelete(TableKeyValues tableKeyValues, bool onlyExploreAffectedRows)
        {
			return _executer.DeleteCascading(tableKeyValues, onlyExploreAffectedRows);
        }

		public SqlResult ExecuteQuery(string query)
		{
			return _executer.Execute(query);
		}

		private bool _isSettingInitialDatabase = false;
        private void SetDatabasesOnToolsMenu(List<string> databases, string currentDatabase = null)
		{
			toolStripDatabaseConnectionsComboBox.Items.Clear();
            foreach (string database in databases)
            {
                toolStripDatabaseConnectionsComboBox.Items.Add(database);
            }

			if (string.IsNullOrEmpty(currentDatabase))
				return;

			var index = toolStripDatabaseConnectionsComboBox.Items.IndexOf(currentDatabase);
            if (index >= 0)
            {
                _isSettingInitialDatabase = true;
                toolStripDatabaseConnectionsComboBox.SelectedIndex = index;
                _isSettingInitialDatabase = false;
            }
        }

        private void ToolStripDatabaseConnectionsComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isSettingInitialDatabase)
                return;

            ConnectToDatabaseOnSameServer(toolStripDatabaseConnectionsComboBox.SelectedItem.ToString());
        }

        private void ConnectToDatabaseOnSameServer(string databaseName)
		{
			if (_executer.CurrentConnection == null)
			{
				MessageBox.Show("Not connected to server", "Error");
				return;
			}

			var index = toolStripDatabaseConnectionsComboBox.Items.IndexOf(databaseName);
			if (index >= 0) {
                toolStripDatabaseConnectionsComboBox.SelectedIndex = index;
			}
            
			_executer.CurrentConnection.db = databaseName;

            var connectionCommand = _cfgDataStore.GetConnectCommand(_executer.CurrentConnection);
			cmdLineControl.ExecuteCommand(connectionCommand);

			_cfgDataStore.UpdateDatabaseOnConnection(_executer.CurrentConnection, databaseName);
			_cfgDataStore.Save();
			
			UpdateTabText($"{_executer.CurrentConnection.server} - {databaseName}");
		}

		private void UpdateTabText(string text)
		{
			if (Parent != null && Parent is TabPage)
			{
				((TabPage)Parent).Text = text;
			}
		}

		private void CmdLineControl_InsertSnipit(object sender, CommandPrompt.InsertSnipitEventArgs e)
		{
			if (!e.Args.Control)
				return;

			var aliasName = "CTR+" + Char.ToUpper((char)e.Args.KeyValue);
			var alias = _cfgDataStore.GetAlias(aliasName);
			if (string.IsNullOrEmpty(alias))
				return;

			e.InsertText = alias;
			e.Handled = true;
		}

		void tabControlMainDocs_MouseDown(object sender, MouseEventArgs e)
		{
			if (e.Button == MouseButtons.Right)
			{
				for (int i = 1; i < tabControlMainDocs.TabPages.Count; i++)
				{
					if (tabControlMainDocs.GetTabRect(i).Contains(e.Location))
					{
						tabControlMainDocs.SelectedTab = tabControlMainDocs.TabPages[i];

						cmScriptTabs.Show(tabControlMainDocs, e.Location);

						return;
					}
				}
			}
		}

		void sqlOutput_UpdatedResults(object sender, int rows, string message)
		{
			toolStripMessageLabel.Text = message;
		}

		void cmdLineControl_TextInserted(object sender, FormatTextControl.TextPos start, FormatTextControl.TextPos end, string text)
		{
			for (int line = start.Line; line <= end.Line; line++)
			{
				List<SyntaxHighlight.Token> syntaxTokens = _syntaxHighLight.GetTokens(cmdLineControl.GetText(line));
				cmdLineControl.RemoveFormating(line);
				foreach (SyntaxHighlight.Token token in syntaxTokens)
				{
					if (token.Color != cmdLineControl.ForeColor)
						cmdLineControl.AddFormating(line, token.LineIndex, token.Value.Length, token.Color);
				}
				cmdLineControl.InvalidateLine(line);
			}
		}

		void cmdLineControl_CommandReady(object sender, string cmd)
		{
			if (cmd.TrimStart().StartsWith("?"))
			{
				HandleLlmCommandAsync(cmd);
				return;
			}

			try
			{
				CommandParser commandParser = new CommandParser();
				List<string> cmdLines = commandParser.GetCommands(cmd);

				if (!_bulkExecute)
				{
					_bulkExecute = _cmdBuffer.Count > 0;
					if (_bulkExecute)
					{
						_bulkTimer.Reset();
						_bulkTimer.Start();
						_bulkOk = 0;
						_bulkErrors = 0;
					}
				}

				var haveBuiltIn = _builtIn.HandleBuiltIn(ref cmdLines);

				if (cmdLines.Count > 0)
				{
					if (haveBuiltIn)
					{
						foreach (var cmdLine in cmdLines)
						{
							cmdLineControl.InsertCommandOutput(Environment.NewLine + cmdLine);
						}
					}
					_executer.Execute(cmdLines.ToArray());
					_excutionStarted = DateTime.Now;
					_executeTimer.Start();
				}
				else
					cmdLineControl.GetCommand();
			}
			catch (Exception ex)
			{
				cmdLineControl.InsertCommandOutput(Environment.NewLine + ex.Message);
				cmdLineControl.GetCommand();
			}
		}

		private async void HandleLlmCommandAsync(string cmd)
		{
			try
			{
				var request = cmd.TrimStart().Substring(1).Trim();
				if (string.IsNullOrWhiteSpace(request))
				{
					cmdLineControl.InsertCommandOutput(Environment.NewLine + "Usage: ?<describe the query>");
					cmdLineControl.GetCommand();
					return;
				}
				if (_llmService == null)
				{
					cmdLineControl.InsertCommandOutput(Environment.NewLine +
						"LLM not configured. Set 'gemini_api_key' in sqlstudio.cfg to enable '?' SQL generation.");
					cmdLineControl.GetCommand();
					return;
				}

				cmdLineControl.InsertCommandOutput(Environment.NewLine + "-- Generating SQL...");
				var schema = _host.Services.GetService<IDatabaseSchemaInfo>();
				var result = await _llmService.GenerateSqlAsync(request, schema);

				var sql = (result.Sql ?? string.Empty).Trim();
				if (sql.Length > 0 && !sql.EndsWith(";")) sql += ";";

				cmdLineControl.SetPendingCommand(sql);
			}
			catch (Exception ex)
			{
				cmdLineControl.InsertCommandOutput(Environment.NewLine + "SQL generation failed: " + ex.Message);
				cmdLineControl.GetCommand();
			}
		}

		CommandCompletionResult cmdLineControl_CommandCompletion(object sender, string cmd, int index)
		{
			int lastCmdSep = CommandParser.GetLastCmdSeperator(cmd, ';', index);

			string realCmd = cmd;
			int realIndex = index;
			if (lastCmdSep > 0)
			{
				realCmd = cmd.Substring(lastCmdSep + 1, cmd.Length - (lastCmdSep + 1));
				realIndex = index - (lastCmdSep + 1);
			}

			if (realCmd.Length > 0 && realCmd[0] == ':')
			{
				realCmd = realCmd.Substring(1, realCmd.Length - 1);
				realIndex--;
			}

			var sqlCompleter = _host.Services.GetService<ISqlCompleter>();
			var res = sqlCompleter.GetPossibleCompletions(realCmd, realIndex);
			if (realIndex != index)
			{
				res.CompletedTextStartIndex += (index - realIndex);
			}

			return res;
		}

		private void ExecuteTimerOnTick(object sender, EventArgs e)
		{
			toolStripMessageLabel.Text = $"Executing: {DateTime.Now.Subtract(_excutionStarted).ToString(@"hh\:mm\:ss")}";
		}

		void _executer_ExecutionFinished(object sender, IList<SqlResult> results)
		{
			if (InvokeRequired)
			{
				BeginInvoke(_executer_ExecutionFinished, new object[] { sender, results });
				return;
			}

			_executeTimer.Stop();

			if (results == null)
			{
				toolStripMessageLabel.Text = "Invalid result, not processing";

				cmdLineControl.ClearUndoHistory();
				return;
			}

			foreach (SqlResult res in results)
			{
				if (res.Success)
				{
					if (res.ResType == SqlResult.ResultType.CONNECT)
					{
						string msg = string.Format("Connected OK, took {0}", ConvertMillisecondsToHumanReadableString(res.ExecutionTimeMS));
						cmdLineControl.InsertCommandOutput("\n" + msg);
						toolStripMessageLabel.Text = msg;
						Text = "SqlStudio - " + res.ServerName + ":" + res.DataBaseName;

						var timeout = _cfgDataStore.GetLongValue("timeout");
						if (timeout > 0)
						{
							_cmdBuffer.Add($"set timeout {timeout}");
						}

						var databases = _executer.GetDatabases();
						SetDatabasesOnToolsMenu(databases, res.DataBaseName);
					}
					else if (res.ResType == SqlResult.ResultType.DISCONNECT)
					{
						string msg = string.Format("Disconnected OK, took {0}", ConvertMillisecondsToHumanReadableString(res.ExecutionTimeMS));
						cmdLineControl.InsertCommandOutput("\n" + msg);
						toolStripMessageLabel.Text = msg;
						Text = "SqlStudio";
						SetDatabasesOnToolsMenu(new List<string>());
					}
					else if (res.ResType == SqlResult.ResultType.INFO)
					{
						string msg = string.Format("{0}, took {1}", res.Message, ConvertMillisecondsToHumanReadableString(res.ExecutionTimeMS));
						cmdLineControl.InsertCommandOutput("\n" + msg);
						toolStripMessageLabel.Text = msg;
					}
					else if (res.ResType == SqlResult.ResultType.BACKGROUND_INFO)
					{
						toolStripMessageLabel.Text = string.Format("{0}, took {1}", res.Message, ConvertMillisecondsToHumanReadableString(res.ExecutionTimeMS));
						toolStripStatusLabelMetaData.Text = "Cache";
						return;
					}
					else
					{
						string msg = string.Format("Executed OK, affected {0} rows in {1}", res.RowsAffected, ConvertMillisecondsToHumanReadableString(res.ExecutionTimeMS));
						cmdLineControl.InsertCommandOutput("\n" + msg);
						toolStripMessageLabel.Text = msg;
					}
				}
				else
				{
					string msg = "Error: " + res.Message;
					cmdLineControl.InsertCommandOutput("\n" + msg);

					if (!string.IsNullOrEmpty(res.SqlQuery))
						msg += " (" + res.SqlQuery + ")";
					toolStripMessageLabel.Text = msg;
				}

				if (_bulkExecute)
				{
					if (res.Success)
					{
						_bulkOk++;
					}
					else
					{
						_bulkErrors++;
					}
				}
			}

			var sw = Stopwatch.StartNew();
			sqlOutput.DisplayResults(results);
			sw.Stop();

			//var infoMsg = $"Result have {results.Count} datasets. ";
			//foreach (var ds in results)
			//{
   //             infoMsg += $"{ds.DataTable.Rows.Count} rows ";
			//}
			//infoMsg += $"Displaying results took {sw.ElapsedMilliseconds}ms";

			//Log(LogLevel.Info, infoMsg);
			
			if (_bulkExecute && _cmdBuffer.Count < 1)
			{
				_bulkExecute = false;
				_bulkTimer.Stop();
				string msg = "";

				if (_bulkErrors > 0)
				{
					msg = string.Format("Script executed with {0} ERRORS, {1} statements in {2}", _bulkErrors, _bulkErrors + _bulkOk,
					ConvertMillisecondsToHumanReadableString(_bulkTimer.ElapsedMilliseconds));
				}
				else
				{
					msg = string.Format("Script executed {0} statements in {1}", _bulkErrors + _bulkOk,
					ConvertMillisecondsToHumanReadableString(_bulkTimer.ElapsedMilliseconds));
				}
				cmdLineControl.InsertCommandOutput(Environment.NewLine + "    ********************************" + Environment.NewLine + msg);
			}

			cmdLineControl.GetCommand();

			if (_cmdBuffer.Count > 0)
			{
				string cmd = _cmdBuffer[0];
				_cmdBuffer.RemoveAt(0);
				while (_executer.IsBussy)
					System.Threading.Thread.Sleep(1);
				cmdLineControl.ExecuteCommand(cmd);
			}

			cmdLineControl.ClearUndoHistory();
		}

		private TabPage CreateNewScriptTab(string name)
		{
			TabPage tp = new TabPage(name);

			CommandPrompt.SQLScript sqlScript = new CommandPrompt.SQLScript();
			sqlScript.Dock = DockStyle.Fill;
			tp.Controls.Add((Control)sqlScript);
			AddLeftJoinCommand.Attach(sqlScript.Editor, () => new FormatTextControl.TextPos(0, 0), () => true,
				_executer.SqlExecuter, _databaseKeywordEscape);

			return tp;
		}

		private void toolStripButtonNewScript_Click(object sender, EventArgs e)
		{
			TabPage tp = CreateNewScriptTab("sql script");
			tabControlMainDocs.TabPages.Add(tp);
		}

		private void toolStripButtonOpenScript_Click(object sender, EventArgs e)
		{
			openScriptToolStripMenuItem_Click(this, null);
		}

		private void openScriptToolStripMenuItem_Click(object sender, EventArgs e)
		{
			OpenFileDialog ofd = new OpenFileDialog();
			if (ofd.ShowDialog() == DialogResult.OK)
			{
				TabPage tp = CreateNewScriptTab(System.IO.Path.GetFileName(ofd.FileName));
				((CommandPrompt.SQLScript)tp.Controls[0]).Open(ofd.FileName);
				tabControlMainDocs.TabPages.Add(tp);
			}
		}

		private void toolStripButtoSaveScript_Click(object sender, EventArgs e)
		{
			object obj = tabControlMainDocs.SelectedTab.Controls[0];
			if (obj is CommandPrompt.SQLScript)
			{
				((CommandPrompt.SQLScript)obj).Save();
			}
		}

		// Runs the script (or the selection) in batches split on GO lines, like SSMS. Each batch goes to the
		// server whole, so variables, temp tables, IF/BEGIN/END blocks and transactions work.
		private void toolStripButtonRunScript_Click(object sender, EventArgs e)
		{
			CommandPrompt.SQLScript script = tabControlMainDocs.SelectedTab.Controls[0] as CommandPrompt.SQLScript;
			if (script == null)
				return;

			if (!_executer.SqlExecuter.IsConnected)
			{
				MessageBox.Show("Not connected to a database.", "Run script", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}

			if (_executer.IsBussy)
			{
				MessageBox.Show("A query is already running.", "Run script", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}

			var text = script.GetScriptToRun(out int startLine);
			var batches = CommandPrompt.SqlBatchSplitter.Split(text);
			if (batches.Count == 0)
				return;

			if (script.FileName != null)
			{
				_executer.CurrentScriptPath = new FileInfo(script.FileName).DirectoryName + @"\";
			}

			_executer.ExecuteScript(batches, startLine);
			_excutionStarted = DateTime.Now;
			toolStripMessageLabel.Text = "Executing script...";
			_executeTimer.Start();
		}

		void _executer_ScriptExecutionFinished(object sender, ScriptExecutionResult result)
		{
			if (InvokeRequired)
			{
				BeginInvoke(_executer_ScriptExecutionFinished, new object[] { sender, result });
				return;
			}

			_executeTimer.Stop();
			sqlOutput.DisplayScriptResults(result);
			toolStripMessageLabel.Text = string.Format("Script {0} in {1}, {2} result set(s)",
				result.HasErrors ? "completed with ERRORS" : "completed",
				ConvertMillisecondsToHumanReadableString(result.ElapsedMilliseconds),
				result.ResultSets.Count);
		}

		private void closeToolStripMenuItem_Click(object sender, EventArgs e)
		{
			tabControlMainDocs.TabPages.Remove(tabControlMainDocs.SelectedTab);
		}

		private void saveScriptToolStripMenuItem_Click(object sender, EventArgs e)
		{
			toolStripButtoSaveScript_Click(this, null);
		}

		private void saveScriptAsToolStripMenuItem_Click(object sender, EventArgs e)
		{
			object obj = tabControlMainDocs.SelectedTab.Controls[0];
			if (obj is CommandPrompt.SQLScript)
			{
				SaveFileDialog sfd = new SaveFileDialog();
				if (sfd.ShowDialog() == DialogResult.OK)
				{
					((CommandPrompt.SQLScript)obj).Save(sfd.FileName);
					tabControlMainDocs.SelectedTab.Text = System.IO.Path.GetFileName(sfd.FileName);
				}
			}
		}

		private string ConvertMillisecondsToHumanReadableString(long ms)
		{
			TimeSpan t = TimeSpan.FromMilliseconds(ms);
			if (t.Hours > 0)
			{
				return string.Format("{0:D2}h {1:D2}m {2:D2}s {3:D3}ms",
									t.Hours,
									t.Minutes,
									t.Seconds,
									t.Milliseconds);
			}
			else if (t.Minutes > 0)
			{
				return string.Format("{0:D2}m {1:D2}s {2:D3}ms",
									t.Minutes,
									t.Seconds,
									t.Milliseconds);
			}
			else if (t.Seconds > 0)
			{
				return string.Format("{0:D2}s {1:D3}ms",
									t.Seconds,
									t.Milliseconds);
			}

			return string.Format("{0}ms",
									t.Milliseconds);
		}

		public void Log(LogLevel logLevel, string message)
		{
			sqlOutput.BeginInvoke(new Action(() => { sqlOutput.SetOutputText($"{logLevel}: {message}"); }));
			
			//toolStripMessageLabel.Text = $"{logLevel}: {message}";
		}

		public void Log(LogLevel logLevel, string message, Exception ex)
		{
			sqlOutput.BeginInvoke(new Action(() => {sqlOutput.SetOutputText($"{logLevel}: {message}, {ex.Message}"); }));
			//toolStripMessageLabel.Text = $"{logLevel}: {message}, {ex.Message}";
		}

		public void Connect(Connection connection)
		{
			if (_executer.IsBussy)
			{
				MessageBox.Show("Executer is bussy");
				return;
			}
			cmdLineControl.ExecuteCommand(
				_cfgDataStore.GetConnectCommand(connection));

			cmdLineControl.BackColor = connection.IsProduction.HasValue && connection.IsProduction.Value ? Color.FromArgb(245, 235, 245) : Color.White;

            UpdateTabText($"{connection.server} - {connection.db}");
		}

		public void SetDislayFilterRow(bool showFilterRow)
		{
			sqlOutput.DisplayFilterRow = showFilterRow;
		}

		public void CreateNewScriptTab()
		{
			toolStripButtonNewScript_Click(this, null);
		}

		public void CloseScriptTab()
		{
			object obj = tabControlMainDocs.SelectedTab.Controls[0];
			if (obj is CommandPrompt.SQLScript)
			{
				tabControlMainDocs.TabPages.Remove(tabControlMainDocs.SelectedTab);
			}
		}

		public void OpenScriptFile()
		{
			toolStripButtonOpenScript_Click(this, null);
		}

		public void SaveScript()
		{
			toolStripButtoSaveScript_Click(this, null);
		}

		public void SaveScriptAs()
		{
			var sfd = new SaveFileDialog();
			if (sfd.ShowDialog() == DialogResult.OK)
			{
				object obj = tabControlMainDocs.SelectedTab.Controls[0];
				if (obj is CommandPrompt.SQLScript)
				{
					((CommandPrompt.SQLScript)obj).Save(sfd.FileName);
				}
			}
		}

		public void RunScript()
		{
			toolStripButtonRunScript_Click(this, null);
		}

		public void Cut()
		{
			cmdLineControl.Cut();
		}

		public void Copy()
		{
			cmdLineControl.Copy();
		}

		public void Paste()
		{
			cmdLineControl.Paste();
		}

		public void OpenSqlite()
		{
			OpenFileDialog ofd = new OpenFileDialog();
			ofd.CheckFileExists = false;
			if (ofd.ShowDialog() == DialogResult.OK)
			{
				cmdLineControl.ExecuteCommand(_cfgDataStore.GetConnectCommand("SQLite", null, ofd.FileName, null, null));
				UpdateTabText($"{ofd.FileName}");
			}
		}

		public void OpenSqlCet()
		{
			OpenFileDialog ofd = new OpenFileDialog();
			if (ofd.ShowDialog() == DialogResult.OK)
			{
				cmdLineControl.ExecuteCommand(_cfgDataStore.GetConnectCommand(SqlExecuter.GetProviderName(SqlExecuter.DatabaseProvider.SQLSERVERCE), null, ofd.FileName, null, null));
				UpdateTabText($"{ofd.FileName}");
			}
		}

		public void OpenConfigDb()
		{
			cmdLineControl.ExecuteCommand(_cfgDataStore.GetConnectCommand("SQLite", null, _userConfigDbFile, null, null));
			UpdateTabText($"{_userConfigDbFile}");
		}

        public void CloseConnection()
        {
            _executer.Execute(new string[] { "disconnect" });
        }

        public void CancelExecution()
        {
            _executer?.Cancel();
        }

        public void OpenCvsFile()
        {
            var ofd = new OpenFileDialog();
            if (ofd.ShowDialog() == DialogResult.OK)
            {
                var result = CsvImporter.ImportFromFile(ofd.FileName);
                _executer_ExecutionFinished(this, new List<SqlResult> { result });
            }
        }

        public void CopyConnectionStringToClipboard()
        {
			if (_executer?.SqlExecuter?.ConnectionString == null)
			{
				MessageBox.Show("Not able to get connection string", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
				return;
			}
			Clipboard.SetText(_executer.SqlExecuter.ConnectionString);
		}

        public void OpenGenerateDataTool()
        {
			var gdf = new GenerateDataForm(_executer.SqlExecuter);
			gdf.ShowDialog();
		}

		public void OpenSetUserPermissionsTool()
        {
			var sup = new SetUserPermissionsForm(_executer.SqlExecuter);
			sup.ShowDialog();
		}
        public void InsertNewDataTab()
        {
			sqlOutput.CreateNewDataTab(null);
        }

        public void WriteToOutput(string message)
        {
            sqlOutput.SetOutputText(message);
        }
    }
}
