using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FastTransfer
{
    internal sealed class DuplicateCopyDialog : Form
    {
        readonly TextBox folder = new TextBox();
        readonly CheckBox recursive = new CheckBox();
        readonly ListView results = new ListView();
        readonly TextBox details = new TextBox();
        readonly TextBox activity = new TextBox();
        readonly Label status = new Label();
        readonly Button browse = new Button(), scan = new Button(), cancel = new Button();
        readonly Button selectAll = new Button(), selectNone = new Button(), recycle = new Button(), close = new Button();
        readonly System.Windows.Forms.Timer progressTimer = new System.Windows.Forms.Timer();
        readonly object progressLock = new object();
        CancellationTokenSource cancellation;
        string pendingProgress;
        bool busy, shellDeleting, closeAfterWork;

        internal DuplicateCopyDialog(string initialFolder = "")
        {
            Text = "Find duplicate copies";
            AccessibleName = Text;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1100, 750);
            MinimumSize = new Size(760, 600);
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Dpi;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 9 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label {
                Text = "Find conflict and numbered copies with identical contents in the same folder. Review which file is kept, then check the copies you want to recycle.",
                AutoSize = true, Dock = DockStyle.Fill
            }, 0, 0);

            var pathRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, TabIndex = 0 };
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathRow.Controls.Add(new Label { Text = "&Folder:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            folder.Text = initialFolder ?? "";
            folder.Dock = DockStyle.Fill;
            folder.AccessibleName = "Folder to check for duplicate copies";
            folder.TabIndex = 0;
            pathRow.Controls.Add(folder, 1, 0);
            SetupButton(browse, "&Browse...", "Browse for duplicate search folder", 1, Browse);
            pathRow.Controls.Add(browse, 2, 0);
            layout.Controls.Add(pathRow, 0, 1);

            var scanRow = Flow();
            scanRow.TabIndex = 1;
            recursive.Text = "Include &subfolders";
            recursive.AccessibleName = "Include subfolders";
            recursive.Checked = true;
            recursive.AutoSize = true;
            recursive.TabIndex = 2;
            scanRow.Controls.Add(recursive);
            SetupButton(scan, "S&can", "Scan for duplicate copies", 3, Scan);
            SetupButton(cancel, "Cancel c&heck", "Cancel duplicate check", 4, CancelWork);
            scanRow.Controls.Add(scan);
            scanRow.Controls.Add(cancel);
            layout.Controls.Add(scanRow, 0, 2);

            results.Dock = DockStyle.Fill;
            results.View = View.Details;
            results.CheckBoxes = true;
            results.FullRowSelect = true;
            results.HideSelection = false;
            results.MultiSelect = false;
            results.AccessibleName = "Identical copies; check the files to recycle";
            results.AccessibleDescription = "Use arrow keys to choose a row and Space to check or uncheck its duplicate file. The retained file appears in the second column and in the details box.";
            results.Columns.Add("Copy to recycle", 440);
            results.Columns.Add("File to keep", 440);
            results.Columns.Add("Size", 110);
            results.TabIndex = 2;
            results.ItemChecked += delegate { UpdateButtons(); };
            results.SelectedIndexChanged += delegate { ShowDetails(); };
            layout.Controls.Add(results, 0, 3);

            details.Multiline = true;
            details.ReadOnly = true;
            details.ScrollBars = ScrollBars.Both;
            details.WordWrap = false;
            details.Dock = DockStyle.Fill;
            details.AccessibleName = "Selected duplicate and retained file paths";
            details.TabIndex = 3;
            layout.Controls.Add(details, 0, 4);

            var selectionRow = Flow();
            selectionRow.TabIndex = 4;
            SetupButton(selectAll, "Select &all copies", "Check all duplicate copies", 7, delegate { CheckAll(true); });
            SetupButton(selectNone, "Select &none", "Uncheck all duplicate copies", 8, delegate { CheckAll(false); });
            SetupButton(recycle, "&Recycle checked...", "Recycle checked duplicate copies", 9, Recycle);
            selectionRow.Controls.Add(selectAll);
            selectionRow.Controls.Add(selectNone);
            selectionRow.Controls.Add(recycle);
            layout.Controls.Add(selectionRow, 0, 5);

            activity.Multiline = true;
            activity.ReadOnly = true;
            activity.ScrollBars = ScrollBars.Both;
            activity.WordWrap = false;
            activity.Dock = DockStyle.Fill;
            activity.AccessibleName = "Duplicate check live activity, not saved";
            activity.TabIndex = 5;
            layout.Controls.Add(activity, 0, 6);
            status.AutoSize = true;
            status.Dock = DockStyle.Fill;
            status.AccessibleName = "Duplicate check status";
            status.Text = "Choose a folder and start the check.";
            layout.Controls.Add(status, 0, 7);
            var closeRow = Flow();
            closeRow.TabIndex = 6;
            SetupButton(close, "C&lose", "Close duplicate copies", 11, Close);
            closeRow.Controls.Add(close);
            layout.Controls.Add(closeRow, 0, 8);
            Controls.Add(layout);
            CancelButton = close;
            // No AcceptButton: merely pressing Enter must not recycle files.
            progressTimer.Interval = 250;
            progressTimer.Tick += delegate { FlushProgress(); };
            progressTimer.Start();
            FormClosing += HandleFormClosing;
            FormClosed += delegate { progressTimer.Stop(); progressTimer.Dispose(); };
            Shown += delegate { folder.Focus(); };
            UpdateButtons();
        }

        static FlowLayoutPanel Flow() { return new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true }; }
        static void SetupButton(Button button, string text, string accessibleName, int tabIndex, Action action)
        {
            button.Text = text; button.AccessibleName = accessibleName; button.AutoSize = true;
            button.MinimumSize = new Size(85, 28); button.TabIndex = tabIndex;
            button.Click += delegate { action(); };
        }
        void Browse()
        {
            if (busy) return;
            using (var dialog = new FolderBrowserDialog { Description = "Choose the folder to check for conflict and numbered copies", ShowNewFolderButton = false, SelectedPath = folder.Text })
                if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
        }
        async void Scan()
        {
            if (busy) return;
            if (String.IsNullOrWhiteSpace(folder.Text)) { MessageBox.Show(this, "Choose a folder first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            string root = folder.Text.Trim();
            bool includeChildren = recursive.Checked;
            BeginWork("Checking file names and contents...");
            results.Items.Clear(); details.Clear(); activity.Clear();
            var token = cancellation.Token;
            try
            {
                var found = await Task.Run(() => DuplicateCopyFinder.Scan(root, includeChildren, ReportProgress, token), token);
                token.ThrowIfCancellationRequested();
                results.BeginUpdate();
                try
                {
                    foreach (var entry in found.Duplicates)
                    {
                        var row = new ListViewItem(new[] { entry.Path, entry.Keeper, FormatSize(entry.Length) });
                        row.Tag = entry;
                        row.Checked = false;
                        results.Items.Add(row);
                    }
                }
                finally { results.EndUpdate(); }
                foreach (string note in found.Notes) Log(note);
                status.Text = found.Duplicates.Count + " identical copy/copies found. Check the copies you want to recycle.";
                Log(status.Text);
            }
            catch (OperationCanceledException) { status.Text = "Duplicate check cancelled."; Log(status.Text); }
            catch (Exception ex) { status.Text = "Duplicate check stopped: " + ex.Message; Log(status.Text); }
            finally { EndWork(); }
        }
        async void Recycle()
        {
            if (busy) return;
            var selected = results.CheckedItems.Cast<ListViewItem>().Select(item => (DuplicateCopyEntry)item.Tag).ToArray();
            if (selected.Length == 0) return;
            string preview = String.Join(Environment.NewLine, selected.Take(4).Select(entry => entry.Path));
            if (selected.Length > 4) preview += Environment.NewLine + "... and " + (selected.Length - 4) + " more.";
            if (MessageBox.Show(this, "Send " + selected.Length + " checked duplicate file(s) to the Recycle Bin?\r\n\r\n" + preview +
                "\r\n\r\nThe retained files shown in the second column will be kept. Contents will be checked again before recycling.",
                "Confirm duplicate recycling", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            BeginWork("Checking the selected copies again...");
            var token = cancellation.Token;
            DuplicateCopyLease lease = null;
            try
            {
                lease = await Task.Run(() => DuplicateCopyFinder.PrepareRecycle(selected, token), token);
                token.ThrowIfCancellationRequested();
                shellDeleting = true;
                UpdateButtons();
                status.Text = "Windows is recycling the checked copies. Use the Windows dialog to cancel.";
                var outcome = await DeleteController.RunAsync(Handle, lease.Paths, false, path => {
                    if (!lease.ValidatePath(path)) throw new System.IO.IOException(lease.LastValidationError ?? "The checked duplicate is no longer valid.");
                    return true;
                }, () => {
                    lease.Dispose();
                    lease = null;
                    status.Text = "Windows finished. Checking the original paths.";
                }, new Progress<string>(message => Log(status.Text = message)));
                var completed = new System.Collections.Generic.HashSet<string>(outcome.CompletedPaths, StringComparer.OrdinalIgnoreCase);
                foreach (ListViewItem row in results.Items.Cast<ListViewItem>().ToArray())
                    if (completed.Contains(((DuplicateCopyEntry)row.Tag).Path)) results.Items.Remove(row);
                foreach (string error in outcome.Errors) Log(error);
                status.Text = (outcome.Cancelled ? "Recycling cancelled or incomplete. " : outcome.Errors.Count != 0 ? "Recycling finished with errors. " : "Recycling finished. ") +
                    outcome.Completed + " of " + outcome.Requested + " checked copies removed.";
                Log(status.Text);
                ShowDetails();
            }
            catch (OperationCanceledException) { status.Text = "Recycling preparation cancelled. No recycling was started."; Log(status.Text); }
            catch (Exception ex) { status.Text = "Recycling stopped: " + ex.Message; Log(status.Text); }
            finally
            {
                shellDeleting = false;
                try { if (lease != null) lease.Dispose(); }
                finally { EndWork(); }
            }
        }
        void BeginWork(string message)
        {
            busy = true;
            cancellation = new CancellationTokenSource();
            status.Text = message;
            UpdateButtons();
        }
        void EndWork()
        {
            FlushProgress();
            cancellation.Dispose(); cancellation = null;
            busy = false;
            UpdateButtons();
            if (closeAfterWork) Close();
        }
        void CancelWork()
        {
            if (cancellation == null || shellDeleting) return;
            cancellation.Cancel(); cancel.Enabled = false;
            status.Text = "Cancellation requested; waiting for the check to stop.";
        }
        void HandleFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!busy) return;
            e.Cancel = true;
            closeAfterWork = true;
            if (shellDeleting) return;
            CancelWork();
        }
        void UpdateButtons()
        {
            folder.Enabled = browse.Enabled = recursive.Enabled = scan.Enabled = !busy;
            results.Enabled = !busy;
            selectAll.Enabled = selectNone.Enabled = !busy && results.Items.Count > 0;
            recycle.Enabled = !busy && results.CheckedItems.Count > 0;
            cancel.Enabled = busy && !shellDeleting && cancellation != null && !cancellation.IsCancellationRequested;
        }
        void CheckAll(bool value)
        {
            if (busy) return;
            foreach (ListViewItem row in results.Items) row.Checked = value;
        }
        void ShowDetails()
        {
            if (results.SelectedItems.Count == 0) { details.Clear(); return; }
            var entry = (DuplicateCopyEntry)results.SelectedItems[0].Tag;
            details.Text = "Copy to recycle: " + entry.Path + Environment.NewLine + "File to keep: " + entry.Keeper + Environment.NewLine + "Size: " + FormatSize(entry.Length);
        }
        static string FormatSize(long length) { return length.ToString("N0") + " bytes"; }
        void ReportProgress(string message) { lock (progressLock) pendingProgress = message; }
        void FlushProgress()
        {
            string message;
            lock (progressLock) { message = pendingProgress; pendingProgress = null; }
            if (!String.IsNullOrEmpty(message)) Log(message);
        }
        void Log(string message)
        {
            if (activity.TextLength > 60000) activity.Text = activity.Text.Substring(activity.TextLength - 40000);
            activity.AppendText(message + Environment.NewLine);
        }
    }
}
