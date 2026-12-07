using System;
using System.Windows.Forms;

namespace FormatTextControl
{
    public class CommandKeyEventArgs : EventArgs
    {
        public CommandKeyEventArgs(Keys keyData)
        {
            KeyData = keyData;
        }

        /// <summary>Key code combined with the modifier keys (e.g. Keys.Control | Keys.J).</summary>
        public Keys KeyData { get; }

        public bool Handled { get; set; }
    }
}
