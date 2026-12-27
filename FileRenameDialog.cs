using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FastTransfer
{
    internal sealed class FileRenameDialog : Form
    {
        readonly Action<List<RenameEntry>> onRenamed;
        readonly TextBox paths = TextArea("Files and folders to rename, one path per line", false);
        readonly TextBox activity = TextArea("Live rename activity", true);
        readonly ListView list = new ListView();
        readonly Label status = new Label { AutoSize = true, Dock = DockStyle.Fill, AccessibleName = "Rename status" };
        readonly CheckBox recurse = Option("Include &subfolders");
        readonly CheckBox includeAAn = Option("Also move &A and An");
        readonly CheckBox titleCase = Option("Use &Title Case for moved titles");
        readonly Button preview, cancel, edit, all, none, apply;
        readonly FlowLayoutPanel browse, options;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 250 };
        CancellationTokenSource work;
        bool closePending, updating;
        string latest;

        internal FileRenameDialog(string[] selected, Action<List<RenameEntry>> onRenamed)
        {
            this.onRenamed = onRenamed;
            Text = AccessibleName = "Rename files";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Size = new Size(980, 690);
            MinimumSize = new Size(700, 540);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 10 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < layout.RowCount; row++)
            {
                if (row == 1) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
                else if (row == 5 || row == 8) layout.RowStyles.Add(new RowStyle(SizeType.Percent, row == 5 ? 65 : 35));
                else layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            AddRow(layout, 0, Caption("&Files and folders, one path per line. Choose individual files to edit any name."));
            paths.MaxLength = 262144;
            paths.Lines = selected;
            AddRow(layout, 1, paths);
            preview = Command("&Preview", PreviewFiles);
            cancel = Command("&Cancel operation", StopWork);
            browse = Row(Command("Choose f&iles...", ChooseFiles), Command("Choose f&older...", ChooseFolder));
            AddRow(layout, 2, browse);
            options = Row(recurse, includeAAn, titleCase);
            AddRow(layout, 3, options);
            AddRow(layout, 4, Row(preview, cancel, new Label {
                Text = "Move a trailing \"the\" to the front. Check changes with Space or edit a name with F2.",
                Margin = new Padding(6, 9, 3, 3), AutoSize = true
            }));
            list.View = View.Details;
            list.Dock = DockStyle.Fill;
            list.CheckBoxes = true;
            list.FullRowSelect = true;
            list.MultiSelect = false;
            list.HideSelection = false;
            list.AccessibleName = "Rename preview";
            list.AccessibleDescription = "Current name, proposed name and folder. Press F2 to edit or Space to check.";
            list.Columns.Add("Current name", 300);
            list.Columns.Add("Proposed name", 300);
            list.Columns.Add("Folder", 310);
            list.KeyDown += (s,e) => {
                if (e.KeyCode == Keys.F2 || e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; EditName(); }
            };
            list.ItemCheck += (s,e) => {
                if (e.NewValue == CheckState.Checked && !HasChange(list.Items[e.Index]))
                    e.NewValue = CheckState.Unchecked;
            };
            list.SelectedIndexChanged += (s,e) => { if (!updating) edit.Enabled = work == null && list.SelectedItems.Count == 1; };
            list.ItemChecked += (s,e) => { if (!updating && work == null) UpdateChecks(); };
            AddRow(layout, 5, list);
            edit = Command("&Edit name...", EditName);
            all = Command("Check all chan&ges", () => CheckAll(true));
            none = Command("Check &none", () => CheckAll(false));
            apply = Command("&Rename checked...", ApplyFiles);
            AddRow(layout, 6, Row(edit, all, none, apply));
            AddRow(layout, 7, Caption("&Live activity"));
            AddRow(layout, 8, activity);
            var close = Command("Close", Close);
            var footer = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            status.TextAlign = ContentAlignment.MiddleLeft;
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(close, 1, 0);
            AddRow(layout, 9, footer);
            Controls.Add(layout);
            CancelButton = close;
            paths.TextChanged += (s,e) => InvalidatePreview();
            foreach (var option in new[] { recurse, titleCase, includeAAn })
                option.CheckedChanged += (s,e) => InvalidatePreview();
            timer.Tick += (s,e) => {
                string progress = Interlocked.Exchange(ref latest, null);
                if (progress != null) Log(progress);
            };
            FormClosing += (s,e) => {
                if (work == null) return;
                e.Cancel = true;
                closePending = true;
                StopWork();
            };
            FormClosed += (s,e) => timer.Dispose();
            Shown += (s,e) => { if (selected.Length == 0) paths.Focus(); else preview.Focus(); };
            InvalidatePreview();
        }

        static TextBox TextArea(string name, bool readOnly)
        {
            return new TextBox { AccessibleName = name, Multiline = true, ReadOnly = readOnly, Dock = DockStyle.Fill,
                WordWrap = false, ScrollBars = ScrollBars.Both, AcceptsReturn = true };
        }
        static Label Caption(string text) { return new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill }; }
        static CheckBox Option(string text)
        {
            return new CheckBox { Text = text, AccessibleName = text.Replace("&",""), AutoSize = true };
        }
        static Button Command(string text, Action action)
        {
            var button = new Button { Text = text, AccessibleName = text.Replace("&",""), MinimumSize = new Size(84, 28), AutoSize = true };
            button.Click += (s,e) => action();
            return button;
        }
        static FlowLayoutPanel Row(params Control[] children)
        {
            var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
            row.Controls.AddRange(children);
            return row;
        }
        static void AddRow(TableLayoutPanel layout, int row, Control control)
        {
            control.TabIndex = row;
            layout.Controls.Add(control, 0, row);
        }
        void ChooseFiles()
        {
            using (var picker = new OpenFileDialog { Title = "Choose files to rename", Multiselect = true,
                CheckFileExists = true, DereferenceLinks = false })
                if (picker.ShowDialog(this) == DialogResult.OK) paths.Lines = picker.FileNames;
        }
        void ChooseFolder()
        {
            using (var picker = new FolderBrowserDialog { Description = "Choose a folder to check for titles", ShowNewFolderButton = false })
                if (picker.ShowDialog(this) == DialogResult.OK) paths.Text = picker.SelectedPath;
        }
        void InvalidatePreview()
        {
            if (work != null) return;
            list.Items.Clear();
            status.Text = String.IsNullOrWhiteSpace(paths.Text) ? "Choose files or a folder." : "Choose Preview to review names.";
            UpdateActions();
        }
        static bool HasChange(ListViewItem row)
        {
            var entry = (RenameEntry)row.Tag;
            return entry.Source != entry.Target;
        }
        void UpdateChecks()
        {
            int count = list.CheckedItems.Count;
            apply.Enabled = work == null && count > 0;
            none.Enabled = apply.Enabled;
            if (work == null && list.Items.Count > 0)
                status.Text = count + " checked for renaming out of " + list.Items.Count + " files.";
        }
        void UpdateActions()
        {
            bool ready = work == null;
            paths.Enabled = options.Enabled = browse.Enabled = list.Enabled = ready;
            preview.Enabled = ready && !String.IsNullOrWhiteSpace(paths.Text);
            cancel.Enabled = !ready && !work.IsCancellationRequested;
            edit.Enabled = ready && list.SelectedItems.Count == 1;
            all.Enabled = ready && list.Items.Count > 0;
            UpdateChecks();
        }
        void CheckAll(bool value)
        {
            updating = true;
            list.BeginUpdate();
            try { foreach (ListViewItem row in list.Items) row.Checked = value && HasChange(row); }
            finally { list.EndUpdate(); updating = false; }
            UpdateChecks();
        }

        void EditName()
        {
            if (work != null || list.SelectedItems.Count != 1) return;
            var row = list.SelectedItems[0];
            var entry = (RenameEntry)row.Tag;
            using (var editor = new Form { Text = "Edit proposed name", Font = Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(590, 168), MinimumSize = new Size(450, 205), ShowInTaskbar = false })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var original = new TextBox { AccessibleName = "Current file", Text = entry.Source, ReadOnly = true, Dock = DockStyle.Top };
                var input = new TextBox { AccessibleName = "New name without extension", Text = FileRenameEngine.Stem(entry.Target),
                    Dock = DockStyle.Top, MaxLength = 255 };
                var suffix = FileRenameEngine.Extension(entry.Source);
                AddRow(layout, 0, original);
                AddRow(layout, 1, Caption(suffix.Length == 0 ? "&New name" : "&New name without the " + suffix.Replace("&","&&") + " extension"));
                AddRow(layout, 2, input);
                var save = Command("&Update preview", () => {
                    try {
                        var next = FileRenameEngine.WithStem(entry, input.Text);
                        row.Tag = next;
                        row.SubItems[1].Text = Path.GetFileName(next.Target);
                        row.Checked = HasChange(row);
                        editor.DialogResult = DialogResult.OK;
                    }
                    catch (ArgumentException ex) { MessageBox.Show(editor, ex.Message, "Invalid name", MessageBoxButtons.OK, MessageBoxIcon.Warning); input.Focus(); }
                });
                var discard = Command("Cancel", () => editor.DialogResult = DialogResult.Cancel);
                AddRow(layout, 3, Row(save, discard));
                editor.Controls.Add(layout);
                editor.AcceptButton = save;
                editor.CancelButton = discard;
                editor.Shown += (s,e) => { input.Focus(); input.SelectAll(); };
                editor.ShowDialog(this);
            }
            list.Focus();
            UpdateChecks();
        }

        async void PreviewFiles()
        {
            if (work != null) return;
            string[] inputs;
            string error;
            if (!PathEntryDialog.TryParsePaths(paths.Text, out inputs, out error))
            {
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                paths.Focus();
                return;
            }
            bool recursive = recurse.Checked, articles = includeAAn.Checked, title = titleCase.Checked;
            var token = StartWork("Checking file names...");
            list.Items.Clear();
            string message;
            try
            {
                var result = await Task.Run(() => FileRenameEngine.Preview(inputs, recursive, articles, title, Progress, token), token);
                token.ThrowIfCancellationRequested();
                list.BeginUpdate();
                try
                {
                    foreach (var entry in result.Entries)
                    {
                        list.Items.Add(new ListViewItem(new[] { Path.GetFileName(entry.Source), Path.GetFileName(entry.Target),
                            Path.GetDirectoryName(entry.Source) }) { Tag = entry });
                    }
                }
                finally { list.EndUpdate(); }
                LogNotes(result.Notes);
                int changes = result.Entries.Count(item => item.Source != item.Target);
                message = list.Items.Count == 0 ? "No matching names found." :
                    changes + " proposed changes in " + list.Items.Count + " files. Use Space to check or F2 to edit.";
                if (result.Notes.Count > 0) message += " See Live activity for details.";
            }
            catch (OperationCanceledException) { message = "Preview cancelled."; }
            catch (Exception ex) { message = "Preview stopped. " + ex.Message; }
            FinishWork(message);
        }

        async void ApplyFiles()
        {
            if (work != null) return;
            var selected = list.CheckedItems.Cast<ListViewItem>().Where(HasChange).Select(row => (RenameEntry)row.Tag).ToArray();
            if (selected.Length == 0) return;
            string sample = String.Join(Environment.NewLine, selected.Take(4).Select(entry =>
                Path.GetFileName(entry.Source) + "  to  " + Path.GetFileName(entry.Target)));
            if (selected.Length > 4) sample += Environment.NewLine + "And " + (selected.Length - 4) + " more.";
            if (MessageBox.Show(this, "Rename " + selected.Length + " checked file(s) in place?\r\n\r\n" + sample +
                "\r\n\r\nExisting files will be skipped. Renames in synced folders also sync to other devices.",
                "Confirm file names", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var token = StartWork("Renaming checked files...");
            string message;
            try
            {
                var outcome = await Task.Run(() => FileRenameEngine.Apply(selected, Progress, token));
                LogNotes(outcome.Notes);
                foreach (var entry in outcome.Completed) Log("Renamed " + entry.Source + " to " + Path.GetFileName(entry.Target));
                if (outcome.Completed.Count != 0)
                {
                    onRenamed(outcome.Completed);
                    var changes = outcome.Completed.ToDictionary(entry => entry.Source, entry => entry.Target, StringComparer.OrdinalIgnoreCase);
                    string[] inputs;
                    string error;
                    if (PathEntryDialog.TryParsePaths(paths.Text, out inputs, out error))
                        paths.Lines = inputs.Select(p => changes.ContainsKey(p) ? changes[p] : p).ToArray();
                    list.BeginUpdate();
                    try
                    {
                        for (int i = list.Items.Count - 1; i >= 0; i--)
                            if (changes.ContainsKey(((RenameEntry)list.Items[i].Tag).Source)) list.Items.RemoveAt(i);
                    }
                    finally { list.EndUpdate(); }
                }
                message = (outcome.Cancelled ? "Cancelled. " : "") + "Renamed " + outcome.Completed.Count + " of " + selected.Length + " checked files.";
                if (outcome.Notes.Count > 0) message += " See Live activity for skipped files.";
            }
            catch (Exception ex) { message = "Renaming stopped. " + ex.Message; }
            FinishWork(message);
        }

        CancellationToken StartWork(string message)
        {
            work = new CancellationTokenSource();
            status.Text = message;
            UpdateActions();
            timer.Start();
            Log(message);
            return work.Token;
        }
        void StopWork()
        {
            if (work == null) return;
            work.Cancel();
            cancel.Enabled = false;
            status.Text = "Stopping after the current file operation.";
        }
        void FinishWork(string message)
        {
            timer.Stop();
            latest = null;
            work.Dispose();
            work = null;
            UpdateActions();
            status.Text = message;
            Log(message);
            if (closePending) { Close(); return; }
            if (list.Items.Count == 0) activity.Focus();
            else
            {
                list.Focus();
                if (list.SelectedItems.Count == 0) list.Items[0].Selected = list.Items[0].Focused = true;
            }
        }
        void Progress(string message) { Interlocked.Exchange(ref latest, message); }
        void LogNotes(List<string> notes)
        {
            if (notes.Count > 0) Log(String.Join(Environment.NewLine, notes));
        }
        void Log(string message)
        {
            if (activity.TextLength > 60000) activity.Text = activity.Text.Substring(activity.TextLength - 40000);
            activity.AppendText(message + Environment.NewLine);
        }
    }
}
