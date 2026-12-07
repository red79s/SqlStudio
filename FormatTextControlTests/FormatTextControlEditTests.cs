using FormatTextControl;

namespace FormatTextControlTests
{
    [TestClass]
    public class FormatTextControlEditTests
    {
        /// <summary>Exposes undo/redo for testing.</summary>
        private sealed class TestControl : FormatTextControl.FormatTextControl
        {
            public void Undo() => OnUndo();
            public void Redo() => OnRedo();
        }

        private static TestControl Create(string text)
        {
            var control = new TestControl();
            control.InsertTextAtPos(new TextPos(0, 0), text, false);
            control.ClearUndoHistory();
            return control;
        }

        private static string AllText(FormatTextControl.FormatTextControl control) => control.GetTextFrom(new TextPos(0, 0));

        [TestMethod]
        public void RemoveText_AcrossLines_JoinsTheLines()
        {
            // Same call as Backspace at the start of a line.
            var control = Create("hello\nworld");
            control.RemoveText(new TextPos(0, 5), new TextPos(1, 0), true);
            Assert.AreEqual("helloworld", AllText(control));

            control = Create("one\ntwo\nthree");
            control.RemoveText(new TextPos(0, 1), new TextPos(2, 2), true);
            Assert.AreEqual("oree", AllText(control));
            Assert.AreEqual(1, control.LineCount);
        }

        [TestMethod]
        public void UndoOfRemove_RestoresRemovedText()
        {
            var control = Create("hello\nworld");
            control.RemoveText(new TextPos(0, 2), new TextPos(1, 3), true);
            Assert.AreEqual("held", AllText(control));

            control.Undo();
            Assert.AreEqual("hello\nworld", AllText(control));

            control.Redo();
            Assert.AreEqual("held", AllText(control));
        }

        [TestMethod]
        public void ReplaceText_IsOneUndoStep()
        {
            var control = Create("SELECT a FROM t");
            control.ReplaceText(new TextPos(0, 7), new TextPos(0, 8), "b, c", true);
            Assert.AreEqual("SELECT b, c FROM t", AllText(control));

            control.Undo();
            Assert.AreEqual("SELECT a FROM t", AllText(control));

            control.Redo();
            Assert.AreEqual("SELECT b, c FROM t", AllText(control));
        }

        [TestMethod]
        public void UndoGroup_SeveralEditsUndoneAndRedoneTogether()
        {
            var control = Create("SELECT *\nFROM Customer");
            control.InsertTextAtPos(new TextPos(0, 0), "-- x\n", true); // separate step before the group
            control.BeginUndoGroup();
            control.InsertTextAtPos(new TextPos(2, 13), "\nLEFT JOIN o", true);
            control.InsertTextAtPos(new TextPos(2, 13), " c", true);
            control.ReplaceText(new TextPos(1, 7), new TextPos(1, 8), "*, o.X", true);
            control.EndUndoGroup();
            Assert.AreEqual("-- x\nSELECT *, o.X\nFROM Customer c\nLEFT JOIN o", AllText(control));

            control.Undo();
            Assert.AreEqual("-- x\nSELECT *\nFROM Customer", AllText(control));

            control.Redo();
            Assert.AreEqual("-- x\nSELECT *, o.X\nFROM Customer c\nLEFT JOIN o", AllText(control));

            control.Undo();
            control.Undo();
            Assert.AreEqual("SELECT *\nFROM Customer", AllText(control));
        }

        [TestMethod]
        public void UndoDoesNotAddHistory_SoRepeatedUndoRedoIsStable()
        {
            var control = Create("");
            control.InsertTextAtPos(new TextPos(0, 0), "a", true);
            control.InsertTextAtPos(new TextPos(0, 1), "b", true);

            control.Undo();
            control.Undo();
            Assert.AreEqual("", AllText(control));
            control.Redo();
            control.Redo();
            Assert.AreEqual("ab", AllText(control));
            control.Undo();
            Assert.AreEqual("a", AllText(control));
        }

        [TestMethod]
        public void OffsetsAndPositionsRoundTrip()
        {
            var control = Create("$ SELECT *\nFROM x\n\nWHERE y");
            var start = new TextPos(0, 2);
            var text = control.GetTextFrom(start);
            Assert.AreEqual("SELECT *\nFROM x\n\nWHERE y", text);

            for (int offset = 0; offset <= text.Length; offset++)
            {
                var pos = control.GetTextPos(start, offset);
                Assert.AreEqual(offset, control.GetOffset(start, pos), $"offset {offset}");
            }
            Assert.AreEqual(new TextPos(3, 0), control.GetTextPos(start, text.IndexOf("WHERE")));
        }
    }
}
