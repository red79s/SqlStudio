using Common;
using FormatTextControl;
using SqlCommandCompleter.Joins;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace SqlStudio
{
    /// <summary>
    /// "Add left join..." (Ctrl+J and context menu) for an SQL editor: lists the tables related by foreign key to the
    /// tables of the SELECT at the caret, and inserts the chosen LEFT JOIN.
    /// </summary>
    public class AddLeftJoinCommand
    {
        public const Keys ShortcutKeys = Keys.Control | Keys.J;

        private static readonly ToolTip MessageTip = new ToolTip();

        /// <summary>For tests: replaces showing the dialog (gets the dialog, returns its result).</summary>
        internal static Func<AddLeftJoinDialog, DialogResult> ShowDialogOverride { get; set; }

        /// <summary>For tests: the last message shown instead of a join.</summary>
        internal static string LastMessage { get; private set; }

        private readonly FormatTextControl.FormatTextControl _editor;
        private readonly Func<TextPos> _textStart;
        private readonly Func<bool> _canEdit;
        private readonly IDatabaseSchemaInfo _schema;
        private readonly IDatabaseKeywordEscape _escape;

        /// <param name="textStart">Where the editable SQL starts (the console prompt, or the start of a script).</param>
        /// <param name="canEdit">False while the editor does not accept input (e.g. a command is running).</param>
        public static void Attach(FormatTextControl.FormatTextControl editor, Func<TextPos> textStart, Func<bool> canEdit,
            IDatabaseSchemaInfo schema, IDatabaseKeywordEscape escape)
        {
            var command = new AddLeftJoinCommand(editor, textStart, canEdit, schema, escape);

            editor.CommandKey += (s, e) =>
            {
                if (e.KeyData == ShortcutKeys)
                {
                    e.Handled = true;
                    command.Execute();
                }
            };

            if (editor.ContextMenuStrip != null)
            {
                var item = new ToolStripMenuItem("Add left join...") { ShortcutKeyDisplayString = "Ctrl+J" };
                item.Click += (s, e) => command.Execute();
                editor.ContextMenuStrip.Items.Add(new ToolStripSeparator());
                editor.ContextMenuStrip.Items.Add(item);
            }
        }

        private AddLeftJoinCommand(FormatTextControl.FormatTextControl editor, Func<TextPos> textStart, Func<bool> canEdit,
            IDatabaseSchemaInfo schema, IDatabaseKeywordEscape escape)
        {
            _editor = editor;
            _textStart = textStart;
            _canEdit = canEdit;
            _schema = schema;
            _escape = escape;
        }

        public void Execute()
        {
            if (!_canEdit())
                return;

            var start = _textStart();
            var text = _editor.GetTextFrom(start);
            int caret = _editor.GetOffset(start, _editor.CaretPos);

            var analysis = SqlQueryAnalyzer.Analyze(text, caret);
            if (analysis.Query == null)
            {
                ShowMessage("Place the cursor in a SELECT ... FROM statement to add a join.");
                return;
            }

            var foreignKeys = _schema.ForeignKeys;
            var builder = new LeftJoinBuilder(_escape);
            var candidates = builder.GetCandidates(analysis, foreignKeys);
            if (candidates.Count == 0)
            {
                ShowMessage(foreignKeys == null || foreignKeys.Count == 0
                    ? "No foreign keys are loaded for this database (yet)."
                    : "No foreign key relations found for the tables in this query.");
                return;
            }

            var tables = _schema.Tables;
            JoinEdit edit;
            using (var dialog = new AddLeftJoinDialog(candidates, tables))
            {
                var result = ShowDialogOverride != null
                    ? ShowDialogOverride(dialog)
                    : dialog.ShowAt(_editor.FindForm(), _editor.GetCaretScreenLocation());
                if (result != DialogResult.OK)
                {
                    _editor.Focus();
                    return;
                }
                edit = builder.BuildEdit(analysis, dialog.SelectedCandidate, dialog.SelectedColumns, tables);
            }

            Apply(start, edit);
            _editor.Focus();
        }

        private void Apply(TextPos start, JoinEdit edit)
        {
            // From the end towards the start, so the offsets of the remaining edits stay valid. One undo step.
            _editor.BeginUndoGroup();
            try
            {
                foreach (var change in edit.OrderForApplying())
                {
                    var from = _editor.GetTextPos(start, change.Start);
                    if (change.Length == 0)
                    {
                        _editor.InsertTextAtPos(from, change.Text, true);
                    }
                    else
                    {
                        var to = _editor.GetTextPos(start, change.Start + change.Length);
                        _editor.ReplaceText(from, to, change.Text, true);
                    }
                }
            }
            finally
            {
                _editor.EndUndoGroup();
            }

            _editor.CaretPos = _editor.GetTextPos(start, edit.CaretOffset);
            _editor.Invalidate();
        }

        private void ShowMessage(string message)
        {
            LastMessage = message;
            if (ShowDialogOverride != null)
                return;

            var p = _editor.GetCaretLocation();
            MessageTip.Show(message, _editor, new Point(p.X, p.Y + _editor.Font.Height + 4), 3000);
        }
    }
}
