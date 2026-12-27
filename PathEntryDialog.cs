using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FastTransfer
{
    // Manual text entry only. This dialog does not read reports or conversations,
    // inspect the clipboard automatically, or perform any file operation.
    internal sealed class PathEntryDialog : Form
    {
        readonly TextBox pathText = new TextBox();
        readonly Label status = new Label();

        internal string[] Paths { get; private set; }

        internal PathEntryDialog()
        {
            Paths = new string[0];
            Text = "Enter file paths";
            AccessibleName = Text;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(800, 450);
            MinimumSize = new Size(480, 300);
            ShowInTaskbar = false;
            MinimizeBox = false;

            var layout = new TableLayoutPanel {
                Dock = DockStyle.Fill, Padding = new Padding(12),
                ColumnCount = 1, RowCount = 4
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label {
                Text = "Paste or type one full file or folder path per line. Quotes around a path are optional. " +
                    "Add to source list adds these entries only; it does not start a file operation.",
                AutoSize = true, Dock = DockStyle.Fill,
                Margin = new Padding(3, 3, 3, 10)
            }, 0, 0);

            pathText.Multiline = true;
            pathText.AcceptsReturn = true;
            pathText.AcceptsTab = false;
            pathText.ShortcutsEnabled = true;
            pathText.WordWrap = false;
            pathText.ScrollBars = ScrollBars.Both;
            pathText.Dock = DockStyle.Fill;
            pathText.HideSelection = false;
            pathText.MaxLength = 262144;
            pathText.AccessibleName = "File and folder paths, one per line";
            pathText.AccessibleDescription = "Editable path text. Ctrl+A selects all; Ctrl+C copies; Ctrl+V pastes. Enter inserts a new line.";
            pathText.TabIndex = 0;
            pathText.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Control && e.KeyCode == Keys.A)
                {
                    pathText.SelectAll();
                    e.SuppressKeyPress = true;
                }
            };
            layout.Controls.Add(pathText, 0, 1);

            status.AutoSize = true;
            status.Dock = DockStyle.Fill;
            status.AccessibleName = "Path entry status";
            layout.Controls.Add(status, 0, 2);

            var buttons = new FlowLayoutPanel {
                AutoSize = true, Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight, TabIndex = 1
            };
            var add = new Button {
                Text = "&Add to source list", AccessibleName = "Add to source list",
                AutoSize = true, TabIndex = 0
            };
            add.Click += delegate {
                string[] parsed;
                string error;
                if (TryParsePaths(pathText.Text, out parsed, out error))
                {
                    Paths = parsed;
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else
                {
                    MessageBox.Show(this, error, "Check file paths",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    pathText.Focus();
                }
            };
            var copy = new Button {
                Text = "&Copy text", AccessibleName = "Copy path text",
                AutoSize = true, TabIndex = 1
            };
            copy.Click += delegate {
                if (pathText.TextLength == 0)
                {
                    status.Text = "Enter some paths to copy.";
                    return;
                }
                try
                {
                    Clipboard.SetText(pathText.Text, TextDataFormat.UnicodeText);
                    status.Text = "Path text copied to the clipboard.";
                }
                catch (ExternalException)
                {
                    status.Text = "The clipboard is busy. Try Copy text again.";
                }
            };
            var cancel = new Button {
                Text = "Cancel", AccessibleName = "Cancel path entry",
                AutoSize = true, DialogResult = DialogResult.Cancel, TabIndex = 2
            };
            buttons.Controls.Add(add);
            buttons.Controls.Add(copy);
            buttons.Controls.Add(cancel);
            layout.Controls.Add(buttons, 0, 3);
            Controls.Add(layout);
            CancelButton = cancel;
            // No AcceptButton: Enter in the edit box always inserts a new line.
            Shown += delegate { pathText.Focus(); };
        }

        // String validation only: no filesystem access, existence checks,
        // environment-variable expansion, shell evaluation, or network calls.
        internal static bool TryParsePaths(string text, out string[] paths, out string error)
        {
            try
            {
                paths = ParsePaths(text);
                error = null;
                return true;
            }
            catch (FormatException ex)
            {
                paths = new string[0];
                error = ex.Message;
                return false;
            }
        }

        internal static string[] ParsePaths(string text)
        {
            if (text != null && text.Length > 262144)
                throw new FormatException("The path list exceeds the 262,144-character limit.");
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string value = lines[lineIndex].TrimStart();
                if (String.IsNullOrWhiteSpace(value)) continue;
                if (value.StartsWith("\"", StringComparison.Ordinal)) value = value.TrimEnd();
                string prefix = "Line " + (lineIndex + 1) + ": ";
                if (value[0] == '"' || value[value.Length - 1] == '"')
                {
                    if (value.Length < 2 || value[0] != '"' || value[value.Length - 1] != '"')
                        throw new FormatException(prefix + "Use a matching pair of quotes around the whole path.");
                    value = value.Substring(1, value.Length - 2);
                }
                if (value.Length == 0)
                    throw new FormatException(prefix + "The quoted path is empty.");
                foreach (char character in value)
                    if (Char.IsControl(character) || character == '"' || character == '*' || character == '?' ||
                        character == '<' || character == '>' || character == '|')
                        throw new FormatException(prefix + "Enter a literal path without wildcards, extra quotes, or control characters.");

                value = value.Replace('/', '\\');
                if (value.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                    value.StartsWith(@"\\.\", StringComparison.Ordinal) ||
                    value.StartsWith(@"\??\", StringComparison.Ordinal))
                    throw new FormatException(prefix + "Device and extended-namespace paths are not supported.");

                bool drivePath = value.Length >= 3 &&
                    ((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')) &&
                    value[1] == ':' && value[2] == '\\';
                bool uncPath = value.StartsWith(@"\\", StringComparison.Ordinal);
                if (!drivePath && !uncPath)
                    throw new FormatException(prefix + "Enter a full path, such as C:\\Folder\\File.txt or \\\\server\\share\\Folder.");
                if (value.IndexOf(':', drivePath ? 2 : 0) >= 0)
                    throw new FormatException(prefix + "Alternate data streams and additional colons are not supported.");
                if (uncPath)
                {
                    string[] parts = value.Substring(2).Split('\\');
                    if (parts.Length < 2 || String.IsNullOrWhiteSpace(parts[0]) || String.IsNullOrWhiteSpace(parts[1]) ||
                        parts[0] == "." || parts[0] == ".." || parts[1] == "." || parts[1] == "..")
                        throw new FormatException(prefix + "A network path must include both a server and a share name.");
                }
                string[] components = value.Substring(drivePath ? 3 : 2).Split('\\');
                foreach (string component in components)
                {
                    if (component == "." || component == ".." ||
                        component.EndsWith(".", StringComparison.Ordinal) ||
                        component.EndsWith(" ", StringComparison.Ordinal))
                        throw new FormatException(prefix + "Use the exact path without dot segments or names ending in a dot or space.");
                }
                string full;
                try { full = Path.GetFullPath(value); }
                catch (Exception ex)
                {
                    if (!(ex is ArgumentException) && !(ex is NotSupportedException) && !(ex is PathTooLongException)) throw;
                    throw new FormatException(prefix + "This path is not supported. " + ex.Message);
                }
                if (seen.Add(full)) result.Add(full);
            }
            if (result.Count == 0)
                throw new FormatException("Enter at least one full file or folder path, one per line.");
            return result.ToArray();
        }
    }
}
