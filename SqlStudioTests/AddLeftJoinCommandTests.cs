using Common;
using Common.Model;
using CommandPrompt;
using FormatTextControl;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SqlExecute;
using SqlStudio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace SqlStudioTests
{
    /// <summary>
    /// Drives the real editor controls: Ctrl+J goes through ProcessCmdKey like a key press, the command analyses the
    /// editor text and fills the real dialog; only showing the dialog is replaced by a simulated user.
    /// </summary>
    [TestClass]
    public class AddLeftJoinCommandTests
    {
        private static IDatabaseSchemaInfo Schema()
        {
            var schema = new Mock<IDatabaseSchemaInfo>();
            schema.Setup(s => s.ForeignKeys).Returns(new List<ForeignKeyInfo>
            {
                new ForeignKeyInfo { ConstraintName = "FK_1", TableName = "Order", ColumnName = "CustomerId", ForeignTableName = "Customer", ForeignColumnName = "Id" },
                new ForeignKeyInfo { ConstraintName = "FK_2", TableName = "OrderLine", ColumnName = "OrderId", ForeignTableName = "Order", ForeignColumnName = "Id" },
            });
            schema.Setup(s => s.Tables).Returns(new List<TableInfo>
            {
                new TableInfo { TableName = "Customer", Columns = new List<ColumnInfo> { new ColumnInfo { ColumnName = "Id" }, new ColumnInfo { ColumnName = "Name" } } },
                new TableInfo { TableName = "Order", Columns = new List<ColumnInfo> { new ColumnInfo { ColumnName = "Id" }, new ColumnInfo { ColumnName = "CustomerId" }, new ColumnInfo { ColumnName = "OrderDate" }, new ColumnInfo { ColumnName = "Name" } } },
            });
            return schema.Object;
        }

        private static IDatabaseKeywordEscape Escape() =>
            new DatabaseKeywordEscapeManager { ProviderSource = () => SqlExecuter.DatabaseProvider.SQLITE };

        /// <summary>Sends a key combination the way Windows does before the control's own key handling.</summary>
        private static bool PressKeys(Control control, Keys keys)
        {
            var msg = Message.Create(control.Handle, 0x0100 /* WM_KEYDOWN */, (IntPtr)(keys & Keys.KeyCode), IntPtr.Zero);
            var method = typeof(Control).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic);
            return (bool)method.Invoke(control, new object[] { msg, keys });
        }

        private static void Undo(FormatTextControl.FormatTextControl control) =>
            typeof(FormatTextControl.FormatTextControl).GetMethod("OnUndo", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(control, null);

        [TestCleanup]
        public void Cleanup() => AddLeftJoinCommand.ShowDialogOverride = null;

        [STATestMethod]
        public void ScriptEditor_CtrlJ_InsertsJoinAndColumns_OneUndoStep()
        {
            using var form = new Form();
            var editor = new FormatTextControl.FormatTextControl();
            form.Controls.Add(editor);
            var original = "SELECT *\nFROM Customer c\nWHERE c.Active = 1";
            editor.InsertTextAtPos(new TextPos(0, 0), original, false);
            editor.ClearUndoHistory();
            editor.CaretPos = new TextPos(1, 5);

            AddLeftJoinCommand.Attach(editor, () => new TextPos(0, 0), () => true, Schema(), Escape());

            List<(string Table, string Condition)> rows = null;
            List<string> columns = null;
            AddLeftJoinCommand.ShowDialogOverride = dialog =>
            {
                rows = dialog.Rows;
                dialog.SimulateUser("ord", 0, "OrderDate", "Name");
                columns = dialog.ColumnItems;
                return dialog.DialogResult;
            };

            Assert.IsTrue(PressKeys(editor, Keys.Control | Keys.J), "Ctrl+J should be handled");

            Assert.AreEqual("Order o | o.CustomerId = c.Id", string.Join("; ", rows.Select(r => r.Table + " | " + r.Condition)));
            CollectionAssert.AreEqual(new[] { "Id", "CustomerId", "OrderDate", "Name" }, columns);
            Assert.AreEqual("SELECT *, o.OrderDate, o.Name AS OrderName\nFROM Customer c\nLEFT JOIN [Order] o ON o.CustomerId = c.Id\nWHERE c.Active = 1",
                editor.GetTextFrom(new TextPos(0, 0)));
            Assert.AreEqual(new TextPos(2, "LEFT JOIN [Order] o ON o.CustomerId = c.Id".Length), editor.CaretPos);

            Undo(editor);
            Assert.AreEqual(original, editor.GetTextFrom(new TextPos(0, 0)));
        }

        [STATestMethod]
        public void ScriptEditor_ContextMenuHasItem()
        {
            var editor = new FormatTextControl.FormatTextControl();
            AddLeftJoinCommand.Attach(editor, () => new TextPos(0, 0), () => true, Schema(), Escape());
            var item = editor.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Add left join...");
            Assert.AreEqual("Ctrl+J", item.ShortcutKeyDisplayString);
        }

        [STATestMethod]
        public void ConsolePrompt_CtrlJ_EditsOnlyTheCommand()
        {
            using var form = new Form();
            var console = new CmdLineControl();
            form.Controls.Add(console);
            console.InsertTextAtPos(new TextPos(0, 0), "SELECT * FROM Old o;", false);
            console.GetCommand();
            var start = console.CommandStartPos;
            console.InsertTextAtPos(start, "SELECT * FROM Customer", true);

            AddLeftJoinCommand.Attach(console, () => console.CommandStartPos, () => console.AcceptsKeyInput, Schema(), Escape());
            AddLeftJoinCommand.ShowDialogOverride = dialog =>
            {
                dialog.SimulateUser("", 0);
                return dialog.DialogResult;
            };

            Assert.IsTrue(PressKeys(console, Keys.Control | Keys.J));

            Assert.AreEqual("SELECT * FROM Customer c LEFT JOIN [Order] o ON o.CustomerId = c.Id", console.GetTextFrom(start));
            StringAssert.StartsWith(console.GetTextFrom(new TextPos(0, 0)), "SELECT * FROM Old o;");
        }

        [STATestMethod]
        public void NotInSelect_ShowsMessageAndChangesNothing()
        {
            var editor = new FormatTextControl.FormatTextControl();
            editor.InsertTextAtPos(new TextPos(0, 0), "UPDATE Customer SET Name = 'x'", false);
            AddLeftJoinCommand.Attach(editor, () => new TextPos(0, 0), () => true, Schema(), Escape());
            bool dialogShown = false;
            AddLeftJoinCommand.ShowDialogOverride = dialog => { dialogShown = true; return DialogResult.Cancel; };

            PressKeys(editor, Keys.Control | Keys.J);

            Assert.IsFalse(dialogShown);
            StringAssert.Contains(AddLeftJoinCommand.LastMessage, "SELECT ... FROM");
            Assert.AreEqual("UPDATE Customer SET Name = 'x'", editor.GetTextFrom(new TextPos(0, 0)));
        }

        [STATestMethod]
        public void OtherCtrlKeysAreNotHandled()
        {
            var editor = new FormatTextControl.FormatTextControl();
            AddLeftJoinCommand.Attach(editor, () => new TextPos(0, 0), () => true, Schema(), Escape());
            Assert.IsFalse(PressKeys(editor, Keys.Control | Keys.K));
        }
    }
}
