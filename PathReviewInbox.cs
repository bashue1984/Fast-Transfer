using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace FastTransfer
{
    // A read-only presentation inbox. This component has no connection to file
    // operations, the transfer selection, command execution, or another app's data.
    public sealed class PathReviewInbox : IDisposable
    {
        const int MaximumBytes = 256 * 1024;
        readonly Form owner;
        readonly Timer timer;
        readonly string inboxPath;
        ReviewWindow window;
        string lastShownHash;
        bool disposed, reading;

        public PathReviewInbox(Form owner)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            this.owner = owner;
            inboxPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Codex", "FastTransfer", "review-paths.txt");
            timer = new Timer { Interval = 5000 };
            timer.Tick += OnTick;
            timer.Start();
        }

        // User-invoked menu action; reopens the current report even when its
        // contents were already shown. A missing report is deliberately a no-op.
        public void ShowCurrent() { Poll(true); }

        void OnTick(object sender, EventArgs e) { Poll(false); }

        void Poll(bool requestedByUser)
        {
            if (disposed || reading || owner.IsDisposed || !owner.IsHandleCreated) return;
            if (owner.InvokeRequired)
            {
                if (requestedByUser) owner.BeginInvoke(new Action(ShowCurrent));
                return;
            }
            reading = true;
            try
            {
                string text, hash;
                if (!TryReadReport(out text, out hash)) return;
                if (!requestedByUser && String.Equals(hash, lastShownHash, StringComparison.Ordinal)) return;
                if (window == null || window.IsDisposed)
                {
                    window = new ReviewWindow();
                    window.FormClosed += delegate { window = null; };
                }
                window.SetPaths(text);
                if (!window.Visible) window.Show(owner);
                if (requestedByUser) window.FocusForReview();
                // No Activate, Focus, clipboard write, file mutation, or message
                // acknowledgement is performed when a report arrives.
                lastShownHash = hash;
            }
            catch (Exception ex)
            {
                // Missing, locked, partial, invalid UTF-8 or oversized reports do
                // not repeatedly interrupt the user during timer polling.
                if (requestedByUser && !disposed)
                    MessageBox.Show(owner, "The path review report could not be read. " + ex.Message,
                        "Review file paths", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally { reading = false; }
        }

        bool TryReadReport(out string text, out string hash)
        {
            text = null;
            hash = null;
            // Check the fixed directory chain without traversing any entries or
            // following a redirected inbox directory into a different location.
            string parent = Path.GetDirectoryName(inboxPath);
            while (!String.IsNullOrEmpty(parent))
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(parent); }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                    throw new IOException("The review inbox must be in an ordinary local directory.");
                parent = Path.GetDirectoryName(parent);
            }

            var before = new FileInfo(inboxPath);
            if (!before.Exists) return false;
            if ((before.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw new IOException("The review report must be an ordinary file, not a link.");
            if (before.Length > MaximumBytes) throw new IOException("The review report exceeds the 256 KB limit.");
            long length = before.Length;
            DateTime written = before.LastWriteTimeUtc;
            byte[] bytes;
            using (var input = new FileStream(inboxPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[8192];
                int count;
                while ((count = input.Read(chunk, 0, (int)Math.Min(chunk.Length, MaximumBytes + 1 - buffer.Length))) > 0)
                {
                    buffer.Write(chunk, 0, count);
                    if (buffer.Length > MaximumBytes) throw new IOException("The review report exceeds the 256 KB limit.");
                }
                bytes = buffer.ToArray();
            }
            before.Refresh();
            if (!before.Exists || before.Length != length || bytes.LongLength != length || before.LastWriteTimeUtc != written)
                return false; // The publisher is still writing; try the next tick.
            if ((before.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw new IOException("The review report is no longer an ordinary file.");

            text = new UTF8Encoding(false, true).GetString(bytes);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            if (text.IndexOf('\0') >= 0) throw new IOException("The review report contains unsupported null characters.");
            if (String.IsNullOrWhiteSpace(text)) return false;
            using (var sha = SHA256.Create()) hash = Convert.ToBase64String(sha.ComputeHash(bytes));
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            timer.Tick -= OnTick;
            timer.Dispose();
            if (window != null)
            {
                var closing = window;
                window = null;
                if (!closing.IsDisposed) closing.Close();
                closing.Dispose();
            }
        }

        sealed class ReviewWindow : Form
        {
            readonly TextBox paths = new TextBox();
            readonly Label status = new Label();
            string copyText = "";

            protected override bool ShowWithoutActivation { get { return true; } }

            internal ReviewWindow()
            {
                Text = "Review file paths";
                AccessibleName = Text;
                StartPosition = FormStartPosition.CenterScreen;
                Size = new Size(800, 450);
                MinimumSize = new Size(480, 300);
                Font = SystemFonts.MessageBoxFont;
                AutoScaleMode = AutoScaleMode.Dpi;
                ShowInTaskbar = true;
                MinimizeBox = true;

                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(new Label {
                    Text = "These paths are listed for review. No deletion is queued by this dialog.",
                    AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(3, 3, 3, 10)
                }, 0, 0);
                paths.Multiline = true;
                paths.ReadOnly = true;
                paths.WordWrap = false;
                paths.ScrollBars = ScrollBars.Both;
                paths.Dock = DockStyle.Fill;
                paths.AccessibleName = "File paths for review, read only";
                paths.HideSelection = false;
                paths.KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.Control && e.KeyCode == Keys.A)
                    {
                        paths.SelectAll();
                        e.SuppressKeyPress = true;
                    }
                };
                layout.Controls.Add(paths, 0, 1);
                status.AutoSize = true;
                status.Dock = DockStyle.Fill;
                status.AccessibleName = "Copy status";
                layout.Controls.Add(status, 0, 2);
                var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
                var copy = new Button { Text = "&Copy paths", AccessibleName = "Copy paths", AutoSize = true };
                copy.Click += delegate
                {
                    try
                    {
                        // Clipboard changes occur only in response to this user's
                        // button action (or normal explicit Ctrl+C in the textbox).
                        Clipboard.SetText(copyText, TextDataFormat.UnicodeText);
                        status.Text = "Paths copied to the clipboard.";
                    }
                    catch (ExternalException) { status.Text = "The clipboard is busy. Try Copy paths again."; }
                };
                var close = new Button { Text = "&Close", AccessibleName = "Close review", AutoSize = true };
                close.Click += delegate { Close(); };
                buttons.Controls.Add(copy);
                buttons.Controls.Add(close);
                CancelButton = close;
                layout.Controls.Add(buttons, 0, 3);
                Controls.Add(layout);
            }

            internal void SetPaths(string value)
            {
                copyText = value;
                paths.Text = value;
                paths.SelectionStart = 0;
                paths.SelectionLength = 0;
                status.Text = "";
            }
            internal void FocusForReview() { Activate(); paths.Focus(); }
        }
    }
}
