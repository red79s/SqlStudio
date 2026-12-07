using Common;
using SqlCommandCompleter.Joins;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SqlStudio
{
    /// <summary>
    /// Lets the user pick a related table to LEFT JOIN, and columns of it to add to the SELECT list.
    /// </summary>
    public class AddLeftJoinDialog : Form
    {
        private readonly List<JoinCandidate> _candidates;
        private readonly IList<TableInfo> _tables;

        private readonly TextBox _filter = new TextBox();
        private readonly ListView _relations = new ListView();
        private readonly Label _columnsLabel = new Label();
        private readonly CheckedListBox _columns = new CheckedListBox();
        private readonly Button _insert = new Button();
        private readonly Button _cancel = new Button();

        public JoinCandidate SelectedCandidate { get; private set; }

        public IList<string> SelectedColumns => _columns.CheckedItems.Cast<string>().ToList();

        public AddLeftJoinDialog(IEnumerable<JoinCandidate> candidates, IList<TableInfo> tables)
        {
            _candidates = candidates.ToList();
            _tables = tables ?? new List<TableInfo>();

            Text = "Add left join";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            MinimumSize = new Size(360, 300);
            ClientSize = new Size(560, 400);
            Font = SystemFonts.MessageBoxFont;

            _filter.PlaceholderText = "Filter";
            _filter.Dock = DockStyle.Top;
            _filter.TextChanged += (s, e) => FillRelations();
            _filter.KeyDown += Filter_KeyDown;

            _relations.View = View.Details;
            _relations.FullRowSelect = true;
            _relations.HideSelection = false;
            _relations.MultiSelect = false;
            _relations.ShowItemToolTips = true;
            _relations.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _relations.Columns.Add("Table", 150);
            _relations.Columns.Add("Join condition", 380);
            _relations.Dock = DockStyle.Fill;
            _relations.SelectedIndexChanged += (s, e) => FillColumns();
            _relations.DoubleClick += (s, e) => Accept();

            _columnsLabel.Dock = DockStyle.Top;
            _columnsLabel.AutoSize = false;
            _columnsLabel.Height = 22;
            _columnsLabel.TextAlign = ContentAlignment.BottomLeft;

            _columns.Dock = DockStyle.Fill;
            _columns.CheckOnClick = true;
            _columns.MultiColumn = true;
            _columns.ColumnWidth = 170;
            _columns.IntegralHeight = false;

            _insert.Text = "Insert";
            _insert.Click += (s, e) => Accept();
            _cancel.Text = "Cancel";
            _cancel.DialogResult = DialogResult.Cancel;
            CancelButton = _cancel;

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Padding = new Padding(0, 4, 0, 0)
            };
            buttons.Controls.Add(_cancel);
            buttons.Controls.Add(_insert);

            var columnsPanel = new Panel { Dock = DockStyle.Fill };
            columnsPanel.Controls.Add(_columns);
            columnsPanel.Controls.Add(_columnsLabel);

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 200
            };
            split.Panel1.Controls.Add(_relations);
            split.Panel2.Controls.Add(columnsPanel);

            var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            root.Controls.Add(split);
            root.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
            root.Controls.Add(_filter);
            root.Controls.Add(buttons);
            Controls.Add(root);

            FillRelations();
        }

        /// <summary>Shows the dialog with its top left corner at the given screen point, kept on screen.</summary>
        public DialogResult ShowAt(IWin32Window owner, Point screenLocation)
        {
            var area = Screen.FromPoint(screenLocation).WorkingArea;
            int x = Math.Max(area.Left, Math.Min(screenLocation.X, area.Right - Width));
            int y = screenLocation.Y;
            if (y + Height > area.Bottom)
                y = Math.Max(area.Top, area.Bottom - Height);
            Location = new Point(x, y);
            return ShowDialog(owner);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Selecting list items only sticks once the list has a window handle.
            FillRelations();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _filter.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Enter inserts from anywhere; in the column list Space toggles the column.
            if (keyData == Keys.Enter)
            {
                Accept();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Filter_KeyDown(object sender, KeyEventArgs e)
        {
            if (_relations.Items.Count == 0)
                return;

            int index = _relations.SelectedIndices.Count > 0 ? _relations.SelectedIndices[0] : 0;
            if (e.KeyCode == Keys.Down)
                index = Math.Min(index + 1, _relations.Items.Count - 1);
            else if (e.KeyCode == Keys.Up)
                index = Math.Max(index - 1, 0);
            else
                return;

            e.Handled = true;
            e.SuppressKeyPress = true;
            Select(index);
        }

        private void Select(int index)
        {
            _relations.SelectedIndices.Clear();
            _relations.Items[index].Selected = true;
            _relations.Items[index].Focused = true;
            _relations.EnsureVisible(index);
        }

        private void FillRelations()
        {
            var filter = _filter.Text.Trim();
            var previous = SelectedFromList();

            _relations.BeginUpdate();
            _relations.Items.Clear();
            _relations.Groups.Clear();

            var groups = new Dictionary<string, ListViewGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in _candidates.Where(c => Matches(c, filter)))
            {
                var existing = candidate.ExistingTable;
                var groupKey = existing.TableName + "|" + candidate.ExistingReference;
                if (!groups.TryGetValue(groupKey, out var group))
                {
                    group = new ListViewGroup($"Related to {existing.TableName} ({candidate.ExistingReference})");
                    groups[groupKey] = group;
                    _relations.Groups.Add(group);
                }

                var item = new ListViewItem(new[] { $"{candidate.TableName} {candidate.Alias}", candidate.OnCondition }, group)
                {
                    Tag = candidate,
                    ToolTipText = candidate.ConstraintName
                };
                _relations.Items.Add(item);
            }
            _relations.EndUpdate();

            if (_relations.Items.Count > 0)
            {
                int index = 0;
                for (int i = 0; i < _relations.Items.Count; i++)
                {
                    if (_relations.Items[i].Tag == previous)
                        index = i;
                }
                Select(index);
            }
            FillColumns();
        }

        private static bool Matches(JoinCandidate candidate, string filter)
        {
            if (string.IsNullOrEmpty(filter))
                return true;

            return Contains(candidate.TableName, filter) || Contains(candidate.Alias, filter) ||
                   Contains(candidate.OnCondition, filter) || Contains(candidate.ConstraintName, filter) ||
                   Contains(candidate.ExistingTable.TableName, filter);
        }

        private static bool Contains(string value, string filter) =>
            value != null && value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        private JoinCandidate SelectedFromList() =>
            _relations.SelectedItems.Count > 0 ? (JoinCandidate)_relations.SelectedItems[0].Tag : null;

        private JoinCandidate _columnsFor;

        private void FillColumns()
        {
            var candidate = SelectedFromList();
            if (candidate == _columnsFor)
                return;
            _columnsFor = candidate;

            _columns.BeginUpdate();
            _columns.Items.Clear();
            if (candidate != null)
            {
                _columnsLabel.Text = $"Columns of {candidate.TableName} ({candidate.Alias}) to add to SELECT:";
                var table = _tables.FirstOrDefault(t => string.Equals(t.TableName, candidate.TableName, StringComparison.OrdinalIgnoreCase));
                if (table != null)
                {
                    foreach (var column in table.Columns)
                        _columns.Items.Add(column.ColumnName);
                }
            }
            else
            {
                _columnsLabel.Text = "No relation matches the filter.";
            }
            _columns.EndUpdate();
            _insert.Enabled = candidate != null;
        }

        /// <summary>For tests: the relation rows as shown ("table alias", "condition").</summary>
        internal List<(string Table, string Condition)> Rows =>
            _relations.Items.Cast<ListViewItem>().Select(i => (i.SubItems[0].Text, i.SubItems[1].Text)).ToList();

        /// <summary>For tests: the columns offered for the selected relation.</summary>
        internal List<string> ColumnItems => _columns.Items.Cast<string>().ToList();

        /// <summary>For tests: types in the filter, selects a row, ticks columns and presses Enter.</summary>
        internal void SimulateUser(string filter, int row, params string[] columns)
        {
            // What showing the dialog does: create the window handles and load.
            _ = _relations.Handle;
            _ = _columns.Handle;
            OnLoad(EventArgs.Empty);

            _filter.Text = filter;
            Select(row);
            FillColumns();
            foreach (var column in columns)
                _columns.SetItemChecked(_columns.Items.IndexOf(column), true);
            Accept();
        }

        private void Accept()
        {
            SelectedCandidate = SelectedFromList();
            if (SelectedCandidate == null)
                return;
            // Closes the modal dialog.
            DialogResult = DialogResult.OK;
        }
    }
}
