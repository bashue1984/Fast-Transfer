using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FastTransfer {
    static class Program {
        [STAThread]
        static int Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool created;
            using (var mutex = new Mutex(true, "Local\\FastTransfer-" + WindowsIdentity.GetCurrent().User.Value, out created)) {
                if (!created) { MessageBox.Show("Fast Transfer is already open.", "Fast Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information); return 1; }
                Application.Run(new TransferForm(args));
                return 0;
            }
        }
    }

    sealed class TransferForm : Form {
        readonly ListBox sources = new ListBox();
        readonly TextBox destination = new TextBox();
        readonly ComboBox operation = new ComboBox();
        readonly ComboBox conflict = new ComboBox();
        readonly NumericUpDown workers = new NumericUpDown();
        readonly TextBox activity = new TextBox();
        readonly Label status = new Label();
        readonly ProgressBar progressBar = new ProgressBar();
        readonly CheckBox background = new CheckBox();
        readonly CheckBox autoCopyReport = new CheckBox();
        readonly Button start = new Button(), cancel = new Button();
        readonly List<Control> editing = new List<Control>();
        readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer pathRefreshTimer = new System.Windows.Forms.Timer();
        readonly HashSet<string> pathRefreshErrors = new HashSet<string>(StringComparer.Ordinal);
        Task<MaintenanceResult> pathRefreshTask;
        CancellationTokenSource pathRefreshCancellation;
        int sourceRevision;
        bool closeAfterPathRefresh;
        readonly object progressLock = new object();
        TransferProgress pendingProgress;
        string lastMessage = "";
        CancellationTokenSource cancellation;
        Stopwatch elapsed;
        BandwidthController bandwidth;
        readonly IncomingPaths incoming = new IncomingPaths();
        bool pathEntryOpen, incomingScheduled, readyForPaths;
        PathReportClipboard reportClipboard;
        string lastReportPathText;
        bool closeAfterCancel, closing, testMode, fileActionActive;
        string[] clipboardMoveSources;
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

        public TransferForm(string[] args) {
            testMode = args.Contains("--ui-test");
            Text = "Fast Transfer";
            AccessibleName = "Fast Transfer";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(940, 750); MinimumSize = new Size(700, 620);
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Dpi;
            var menu = new MenuStrip { AccessibleName = "Application menu" };
            var file = new ToolStripMenuItem("&File");
            file.DropDownItems.Add("Add files...", null, (s,e) => AddFiles());
            file.DropDownItems.Add("Add folder...", null, (s,e) => AddFolder());
            var enterPaths = new ToolStripMenuItem("Add paths...", null, (s,e) => EnterPaths());
            enterPaths.ShortcutKeys = Keys.Control | Keys.Shift | Keys.V;
            file.DropDownItems.Add(enterPaths);
            file.DropDownItems.Add(new ToolStripMenuItem("Rename files...", null, (s,e) => OpenRenamer()) { ShortcutKeys = Keys.F2 });
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add("Find duplicate copies...", null, (s,e) => OpenDuplicateCleaner());
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add("Exit", null, (s,e) => Close());
            var help = new ToolStripMenuItem("&Help");
            help.DropDownItems.Add("How to use Fast Transfer", null, (s,e) => ShowHelp());
            help.DropDownItems.Add("Sync speed and bandwidth help", null, (s,e) => ShowBandwidthHelp());
            help.DropDownItems.Add("Open reported paths...", null, (s,e) => {
                if(incoming.Current()==null) { Log("No reported paths are available."); return; }
                incoming.Reopen();
                ScheduleIncoming();
            });
            menu.Items.Add(file); menu.Items.Add(help); MainMenuStrip = menu;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 12 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            for(int i=2;i<=8;i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = "Source files and folders:", AutoSize = true },0,0);
            sources.Dock = DockStyle.Fill; sources.SelectionMode = SelectionMode.MultiExtended;
            sources.HorizontalScrollbar = true; sources.AccessibleName = "Source files and folders";
            sources.AllowDrop = true;
            sources.DragEnter += (s,e) => { if(cancellation == null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            sources.DragDrop += (s,e) => { if(cancellation == null) QueuePaths((string[])e.Data.GetData(DataFormats.FileDrop)); };
            sources.KeyDown += SourceKeys;
            layout.Controls.Add(sources,0,1); editing.Add(sources);
            var sourceButtons = Flow();
            sourceButtons.Controls.Add(ActionButton("&Add files...", AddFiles));
            sourceButtons.Controls.Add(ActionButton("Add f&older...", AddFolder));
            sourceButtons.Controls.Add(ActionButton("Add paths...", EnterPaths));
            sourceButtons.Controls.Add(ActionButton("&Remove from list", RemoveSources));
            sourceButtons.Controls.Add(ActionButton("&Copy", () => PutClipboard(false)));
            sourceButtons.Controls.Add(ActionButton("Cu&t", () => PutClipboard(true)));
            sourceButtons.Controls.Add(ActionButton("Rename files...", OpenRenamer));
            sourceButtons.Controls.Add(ActionButton("Find duplicate copies...", OpenDuplicateCleaner));
            sourceButtons.Controls.Add(ActionButton("Copy report paths", () => { if(reportClipboard!=null)reportClipboard.CopyNow(); }));
            autoCopyReport.Text="Automatically copy remaining report paths";
            autoCopyReport.AccessibleName=autoCopyReport.Text;
            autoCopyReport.AutoSize=true;autoCopyReport.Checked=!testMode;
            sourceButtons.Controls.Add(autoCopyReport);
            autoCopyReport.CheckedChanged += (s,e) => {
                if(reportClipboard==null)return;
                if(autoCopyReport.Checked)reportClipboard.ResetAutomaticCopy();
                reportClipboard.Observe(lastReportPathText,autoCopyReport.Checked);
            };
            layout.Controls.Add(sourceButtons,0,2); editing.Add(sourceButtons);

            var destRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
            destRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            destRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            destRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            destRow.Controls.Add(new Label { Text = "&Destination folder:", AutoSize = true, Anchor = AnchorStyles.Left },0,0);
            destination.Dock = DockStyle.Fill; destination.AccessibleName = "Destination folder";
            destination.Text = Directory.Exists(@"D:\Dropbox") ? @"D:\Dropbox" : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            destRow.Controls.Add(destination,1,0);
            destRow.Controls.Add(ActionButton("&Browse...", BrowseDestination),2,0);
            layout.Controls.Add(destRow,0,3); editing.Add(destRow);

            var options = Flow();
            options.Controls.Add(new Label { Text = "Operation:", AutoSize = true, Margin = new Padding(3,8,3,3) });
            operation.DropDownStyle = ComboBoxStyle.DropDownList; operation.AccessibleName = "Operation";
            operation.Items.AddRange(new object[]{"Copy", "Move (cut)"}); operation.SelectedIndex = 0;
            options.Controls.Add(operation);
            options.Controls.Add(new Label { Text = "If a file &exists:", AutoSize = true, Margin = new Padding(12,8,3,3) });
            conflict.DropDownStyle = ComboBoxStyle.DropDownList; conflict.AccessibleName = "If a file already exists";
            conflict.Items.AddRange(new object[]{"Skip existing", "Replace existing", "Keep both"}); conflict.SelectedIndex = 0; conflict.Width = 150;
            options.Controls.Add(conflict);
            options.Controls.Add(new Label { Text = "Parallel &workers:", AutoSize = true, Margin = new Padding(12,8,3,3) });
            workers.Minimum = 1; workers.Maximum = 32; workers.Value = 8; workers.Width = 55;
            workers.AccessibleName = "Number of parallel files"; options.Controls.Add(workers);
            layout.Controls.Add(options,0,4); editing.Add(options);

            background.Text = "Prioritize active Windows BITS transfers while this app is open";
            background.AutoSize = true; background.Checked = !testMode;
            background.AccessibleName = "Prioritize active Windows BITS transfers while open";
            layout.Controls.Add(background,0,5);
            var bandwidthNote = new Label { Text = "Transfers have no speed cap. Cloud and browser apps keep their own speed limits.", AutoSize = true, MaximumSize = new Size(850,0) };
            layout.Controls.Add(bandwidthNote,0,6);
            var actions = Flow();
            var paste = ActionButton("&Paste here", PasteHere); editing.Add(paste); actions.Controls.Add(paste);
            start.Text = "&Start transfer"; start.AutoSize = true; start.Click += (s,e) => StartTransfer(); actions.Controls.Add(start);
            cancel.Text = "Ca&ncel transfer"; cancel.AutoSize = true; cancel.Enabled = false; cancel.Click += (s,e) => CancelTransfer(); actions.Controls.Add(cancel);
            layout.Controls.Add(actions,0,7);
            layout.Controls.Add(new Label { Text = "&Live activity (not saved):", AutoSize = true },0,8);
            activity.Dock = DockStyle.Fill; activity.Multiline = true; activity.ReadOnly = true; activity.ScrollBars = ScrollBars.Both;
            activity.WordWrap = false; activity.AccessibleName = "Live transfer activity"; layout.Controls.Add(activity,0,9);
            progressBar.Dock = DockStyle.Top; progressBar.Height = 18; progressBar.AccessibleName = "Transfer progress";
            layout.Controls.Add(progressBar,0,10);
            status.Text = "Ready. Add files or copy/cut them in Explorer, then choose Paste here.";
            status.AutoSize = true; status.MaximumSize = new Size(870,0); status.AccessibleName = "Transfer status"; layout.Controls.Add(status,0,11);
            Controls.Add(layout); Controls.Add(menu);
            updateTimer.Interval = 250; updateTimer.Tick += (s,e) => FlushProgress(); updateTimer.Start();
            pathRefreshTimer.Interval = 5000;
            pathRefreshTimer.Tick += (s,e) => RefreshListedPaths();
            FormClosing += OnClosing;
            Activated += (s,e) => ScheduleIncoming();
            Shown += (s,e) => {
                Log("Ready. Local transfers use Windows native file-copy operations with no rate limit.");
                Log("Copy/Cut in Explorer, choose a destination here, then Paste here. Or add sources and Start transfer.");
                readyForPaths = true;
                QueuePaths(args.Where(a => !a.StartsWith("--")).ToArray());
                bandwidth = new BandwidthController(LogFromWorker);
                if (background.Checked) bandwidth.Start();
                reportClipboard = new PathReportClipboard(Log);
                sources.Focus();
                pathRefreshTimer.Start();
                RefreshListedPaths();
            };
            background.CheckedChanged += (s,e) => { if(bandwidth != null) { if(background.Checked) bandwidth.Start(); else bandwidth.Stop(); } };
        }

        FlowLayoutPanel Flow() { return new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0,5,0,5) }; }
        Button ActionButton(string text, Action action) {
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(85,28) };
            b.Click += (s,e) => { if(cancellation == null) action(); }; return b;
        }
        void AddFiles() { if(cancellation!=null || fileActionActive)return; using(var dialog = new OpenFileDialog { Title="Add files to transfer", Multiselect=true, CheckFileExists=true }) if(dialog.ShowDialog(this)==DialogResult.OK) AddSources(dialog.FileNames); }
        void AddFolder() { if(cancellation!=null || fileActionActive)return; using(var dialog = new FolderBrowserDialog { Description="Choose a source folder", ShowNewFolderButton=false }) if(dialog.ShowDialog(this)==DialogResult.OK) AddSources(new[]{dialog.SelectedPath}); }
        void QueuePaths(string[] paths) {
            if(paths==null || paths.Length==0)return;
            var full = new List<string>();
            foreach(var path in paths) {
                if(String.IsNullOrWhiteSpace(path))continue;
                try { full.Add(Path.GetFullPath(path)); }
                catch(Exception ex) { Log("Could not open path: "+ex.Message); return; }
            }
            incoming.OpenFiles(full.ToArray());
            ScheduleIncoming();
        }
        bool CanEnterPaths() {
            return !pathEntryOpen && !closing && !closeAfterPathRefresh && !IsDisposed && Enabled
                && cancellation==null && !fileActionActive;
        }
        // Opening a modal form from a background timer would steal focus. Leave
        // the batch pending until this window is active and the user is free.
        void ScheduleIncoming() {
            if(!readyForPaths || incomingScheduled || !IsHandleCreated || !CanEnterPaths())return;
            incomingScheduled=true;
            BeginInvoke(new Action(delegate {
                incomingScheduled=false;
                if(!CanEnterPaths() || !ContainsFocus || WindowState==FormWindowState.Minimized)return;
                var text=incoming.Take();
                if(text!=null)EnterPaths(text);
            }));
        }
        void EnterPaths() { EnterPaths(null); }
        void EnterPaths(string initialText) {
            if(!CanEnterPaths())return;
            pathEntryOpen=true;
            try {
                using(var dialog = new PathEntryDialog(initialText)) {
                    if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                    ApplyPathEntry(dialog.Paths, dialog.RequestedAction, DeletePaths);
                    sources.Focus();
                }
            } finally {
                pathEntryOpen=false;
                ScheduleIncoming();
            }
        }
        internal void ApplyPathEntry(string[] paths, PathEntryAction action, Action<string[],bool> requestDelete) {
            if(cancellation!=null || fileActionActive || closing || closeAfterPathRefresh || paths.Length==0)return;
            int before=sources.Items.Count;
            if(action==PathEntryAction.Add) {
                AddSources(paths);
                Log((sources.Items.Count-before)+" path(s) added to the source list. No file operation started.");
                return;
            }
            if(action!=PathEntryAction.Recycle && action!=PathEntryAction.DeletePermanently)
                throw new ArgumentOutOfRangeException("action");

            // Selection mirrors the user's batch. Submit that exact snapshot,
            // never a previous selection or the entire transfer queue.
            sources.BeginUpdate();
            try {
                sources.ClearSelected();
                AddSources(paths);
                var remaining=new HashSet<string>(paths.Select(SourceKey),StringComparer.OrdinalIgnoreCase);
                for(int i=0;i<sources.Items.Count;i++)
                    if(remaining.Remove(SourceKey((string)sources.Items[i])))sources.SetSelected(i,true);
                if(remaining.Count!=0) {
                    sources.ClearSelected();
                    Log(status.Text="Could not add every path. Deletion stopped.");
                    return;
                }
            } finally { sources.EndUpdate(); }
            requestDelete(paths,action==PathEntryAction.DeletePermanently);
        }
        void OpenRenamer() {
            if(cancellation!=null || fileActionActive || closing || closeAfterPathRefresh)return;
            var selected=sources.SelectedItems.Cast<string>().ToArray();
            fileActionActive=true;
            try {
                using(var dialog=new FileRenameDialog(selected, UpdateRenamedSources))dialog.ShowDialog(this);
            }
            finally { fileActionActive=false; RefreshListedPaths(); }
        }
        void UpdateRenamedSources(List<RenameEntry> completed) {
            if(completed.Count==0)return;
            var changes=completed.ToDictionary(entry => entry.Source,entry => entry.Target,StringComparer.OrdinalIgnoreCase);
            sourceRevision++;
            sources.BeginUpdate();
            try {
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for(int i=0;i<sources.Items.Count;i++) {
                    string path=(string)sources.Items[i], replacement;
                    if(changes.TryGetValue(path,out replacement)) {
                        bool selected=sources.GetSelected(i);
                        sources.Items[i]=path=replacement;
                        sources.SetSelected(i,selected);
                    }
                    if(!seen.Add(path))sources.Items.RemoveAt(i--);
                }
            }
            finally { sources.EndUpdate(); }
            status.Text="Renamed "+completed.Count+" file(s).";
            Log(status.Text);
        }
        void OpenDuplicateCleaner() {
            if(cancellation!=null || fileActionActive || closing || closeAfterPathRefresh)return;
            string folder="";
            if(sources.SelectedItems.Count==1) {
                string selected=sources.SelectedItems[0] as string;
                if(!String.IsNullOrEmpty(selected))folder=Directory.Exists(selected) ? selected : Path.GetDirectoryName(selected);
            }
            fileActionActive=true;
            try { using(var dialog=new DuplicateCopyDialog(folder))dialog.ShowDialog(this); }
            finally { fileActionActive=false;RefreshListedPaths(); }
        }
        void BrowseDestination() { using(var dialog = new FolderBrowserDialog { Description="Choose the destination folder", SelectedPath=destination.Text }) if(dialog.ShowDialog(this)==DialogResult.OK) destination.Text=dialog.SelectedPath; }
        static string SourceKey(string path) { return path.TrimEnd('\\'); }
        void AddSources(IEnumerable<string> paths) {
            sourceRevision++;
            var seen=new HashSet<string>(sources.Items.Cast<string>().Select(SourceKey),StringComparer.OrdinalIgnoreCase);
            foreach(var value in paths) {
                try { var full=Path.GetFullPath(value); if(seen.Add(SourceKey(full)))sources.Items.Add(full); }
                catch(Exception ex) { Log("Could not add path: " + value + ". " + ex.Message); }
            }
            status.Text = sources.Items.Count + " source item(s) ready.";
        }
        void RemoveSources() { sourceRevision++; foreach(var item in sources.SelectedItems.Cast<string>().ToArray()) sources.Items.Remove(item); }
        async void RefreshListedPaths() {
            if(closing || closeAfterPathRefresh || cancellation!=null || fileActionActive || !Enabled || pathRefreshTask!=null)return;
            int revision=sourceRevision;
            string[] currentSources=sources.Items.Cast<string>().ToArray();
            string[] reports=testMode ? new string[0] : new[]{
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Blocked-paths-reference.txt"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Codex","FastTransfer","review-paths.txt")
            };
            pathRefreshCancellation=new CancellationTokenSource();
            var token=pathRefreshCancellation.Token;
            try {
                pathRefreshTask=Task.Run(() => ListedPathMaintenance.Refresh(currentSources,reports,token),token);
                var result=await pathRefreshTask;
                if(!closeAfterPathRefresh && !closing) {
                    if(revision==sourceRevision && cancellation==null && !fileActionActive) {
                        int before=sources.Items.Count;
                        sources.BeginUpdate();
                        try { foreach(var path in result.MissingSources)sources.Items.Remove(path); }
                        finally { sources.EndUpdate(); }
                        int removed=before-sources.Items.Count;
                        if(removed>0) {
                            sourceRevision++;
                            Log("Removed "+removed+" missing item(s) from the source list.");
                            status.Text=sources.Items.Count+" source item(s) remain.";
                        }
                    }
                    if(result.ReportEntriesRemoved>0)Log("Removed "+result.ReportEntriesRemoved+" missing path entries from the saved reports.");
                    incoming.Observe(result.ReferencePathsText,result.InboxPathsText);
                    ScheduleIncoming();
                    lastReportPathText=result.ReferencePathsText;
                    if(reportClipboard!=null)reportClipboard.Observe(lastReportPathText,autoCopyReport.Checked);
                    foreach(var error in result.Errors)if(pathRefreshErrors.Add(error))Log("Path list refresh: "+error);
                }
            } catch(OperationCanceledException) { }
            catch(Exception ex) { if(!closing && !closeAfterPathRefresh && pathRefreshErrors.Add(ex.Message))Log("Path list refresh: "+ex.Message); }
            finally {
                pathRefreshTask=null;
                pathRefreshCancellation.Dispose();pathRefreshCancellation=null;
                if(closeAfterPathRefresh && !IsDisposed)Close();
            }
        }
        void SourceKeys(object sender, KeyEventArgs e) {
            if(cancellation != null) return;
            if(e.Control && e.Shift && e.KeyCode == Keys.V) { EnterPaths(); e.SuppressKeyPress=true; }
            else if(e.Control && e.KeyCode == Keys.C) { PutClipboard(false); e.SuppressKeyPress=true; }
            else if(e.Control && e.KeyCode == Keys.X) { PutClipboard(true); e.SuppressKeyPress=true; }
            else if(e.Control && e.KeyCode == Keys.V) { PasteHere(); e.SuppressKeyPress=true; }
            else if(e.Control && e.KeyCode == Keys.A) { for(int i=0;i<sources.Items.Count;i++) sources.SetSelected(i,true); e.SuppressKeyPress=true; }
            else if(e.KeyCode == Keys.Delete) { DeleteSelected(e.Shift); e.SuppressKeyPress=true; }
        }
        void PutClipboard(bool move) {
            var chosen = sources.SelectedItems.Count > 0 ? sources.SelectedItems.Cast<string>().ToArray() : sources.Items.Cast<string>().ToArray();
            if(chosen.Length == 0) { Log("Add source files or folders first."); return; }
            try {
                var list = new StringCollection(); list.AddRange(chosen);
                var data = new DataObject(); data.SetFileDropList(list);
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(move ? 2 : 1)));
                Clipboard.SetDataObject(data,true,5,100);
                Log(chosen.Length + (move ? " item(s) cut. Choose a destination and Paste here to move them." : " item(s) copied to the clipboard."));
            } catch(Exception ex) { ShowError("Could not use the clipboard: " + ex.Message); }
        }
        void PasteHere() {
            try {
                var data=Clipboard.GetDataObject();
                if(data==null || !data.GetDataPresent(DataFormats.FileDrop)) { ShowError("The clipboard does not contain files or folders. Copy or cut files in Explorer first."); return; }
                var files=(string[])data.GetData(DataFormats.FileDrop);
                bool move=false;
                var stream=data.GetData("Preferred DropEffect") as MemoryStream;
                if(stream != null) { var bytes=stream.ToArray(); if(bytes.Length>=4) move=(BitConverter.ToInt32(bytes,0)&2)!=0; }
                sources.Items.Clear(); AddSources(files); operation.SelectedIndex=move ? 1 : 0;
                clipboardMoveSources=move ? files : null;
                StartTransfer();
            } catch(Exception ex) { ShowError("Could not paste files: " + ex.Message); }
        }
        void DeleteSelected(bool permanent) {
            if(cancellation!=null || fileActionActive)return;
            var selected=sources.SelectedItems.Cast<string>().ToArray();
            if(selected.Length==0){ShowError("Select the files or folders to delete in the source list first.");return;}
            DeletePaths(selected,permanent);
        }
        async void DeletePaths(string[] selected, bool permanent) {
            if(cancellation!=null || fileActionActive || closing || closeAfterPathRefresh || selected.Length==0)return;
            fileActionActive=true;
            try {
                // Validate the whole selection before prompting. Run checks it
                // again because the files can change during confirmation.
                var check=new DeleteResult();
                DeleteController.BuildPlan(selected,check);
                if(check.Errors.Count>0) {
                    foreach(var error in check.Errors)Log("DELETE: "+error);
                    status.Text="Deletion stopped. Check the paths in Live activity.";
                    ShowError("No items were deleted.\n\n"+check.Errors[0]+(check.Errors.Count>1 ? "\n\nSee Live activity for all errors." : ""));
                    return;
                }
                if(!ConfirmDelete(selected,permanent)) {
                    Log(status.Text="Deletion cancelled. The paths are still in the source list.");
                    return;
                }
                foreach(var control in editing)control.Enabled=false;start.Enabled=false;cancel.Enabled=false;
                Log((permanent ? "Permanent deletion requested for " : "Recycle Bin deletion requested for ")+selected.Length+" selected item(s).");
                var result=await DeleteController.RunAsync(Handle,selected,permanent,
                    shellFinished: () => status.Text="Windows finished. Checking the original paths.",
                    progress: new Progress<string>(message => Log(status.Text=message)));
                string warning=ApplyDeleteResult(result);
                if(warning!=null)ShowError(warning);
            } catch(Exception ex){Log("Deletion stopped: "+ex.Message);status.Text="Deletion stopped: "+ex.Message;}
            finally {
                fileActionActive=false;
                foreach(var control in editing)control.Enabled=true;
                start.Enabled=true;
                if(ContainsFocus) sources.Focus();
                RefreshListedPaths();
                ScheduleIncoming();
            }
        }
        // A completed batch returns directly to the source list. Keep the
        // count in Live activity without asking for another acknowledgement.
        internal string ApplyDeleteResult(DeleteResult result) {
            foreach(var error in result.Errors)Log("DELETE: "+error);
            string summary=(result.Cancelled ? "Deletion cancelled or incomplete. " :
                result.Errors.Count>0 ? "Deletion finished with errors. " : "Deletion finished. ")+
                result.Completed+" of "+result.Requested+" top-level items removed.";
            Log(summary);
            status.Text=summary;
            RemoveCompletedSources(result.CompletedPaths);
            return result.Errors.Count==0 ? null : summary+"\n\n"+result.Errors[0]+"\n\nSee Live activity for details.";
        }
        bool ConfirmDelete(string[] selected,bool permanent) {
            string question=permanent ? "Permanently delete "+selected.Length+" selected item(s)?\nThis bypasses the Recycle Bin and cannot be undone." : "Send "+selected.Length+" selected item(s) to the Recycle Bin?";
            question+="\nSelected folders include their contents.";
            string title=permanent ? "Confirm permanent deletion" : "Confirm Recycle Bin deletion";
            string names=String.Join(Environment.NewLine,selected);
            if(selected.Length<=5 && names.Length<=750)
                return MessageBox.Show(this,question+"\n\n"+names,title,MessageBoxButtons.YesNo,permanent ? MessageBoxIcon.Warning : MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
            using(var review=new BatchDeleteDialog(title,question,names))
                return review.ShowDialog(this)==DialogResult.Yes;
        }
        internal void RemoveCompletedSources(IEnumerable<string> completed) {
            var removed=new HashSet<string>(completed.Select(SourceKey),StringComparer.OrdinalIgnoreCase);
            if(removed.Count==0)return;
            sourceRevision++;
            sources.BeginUpdate();
            try {
                for(int i=sources.Items.Count-1;i>=0;i--) {
                    string path=SourceKey((string)sources.Items[i]);
                    // Windows reports a selected folder once, even when the
                    // entered list also contained some of its children.
                    while(!removed.Contains(path)) {
                        int slash=path.LastIndexOf('\\');
                        if(slash<0)break;
                        path=path.Substring(0,slash);
                    }
                    if(removed.Contains(path))sources.Items.RemoveAt(i);
                }
            } finally { sources.EndUpdate(); }
        }
        async void StartTransfer() {
            if(cancellation!=null || fileActionActive) return;
            if(sources.Items.Count==0) { ShowError("Add a source file or folder first, or use Paste here."); return; }
            if(String.IsNullOrWhiteSpace(destination.Text)) { ShowError("Choose a destination folder first."); return; }
            var request=new TransferRequest { Sources=sources.Items.Cast<string>().ToArray(), Destination=destination.Text.Trim(), Move=operation.SelectedIndex==1, Workers=(int)workers.Value, Conflict=(ConflictMode)conflict.SelectedIndex };
            cancellation=new CancellationTokenSource(); var token=cancellation.Token;
            foreach(var c in editing)c.Enabled=false; start.Enabled=false;cancel.Enabled=true;
            progressBar.Value=0; elapsed=Stopwatch.StartNew(); lastMessage="";
            SetThreadExecutionState(0x80000001); // Keep the system awake during this transfer only.
            Log((request.Move ? "Moving " : "Copying ")+request.Sources.Length+" source item(s) to "+request.Destination);
            try {
                var result=await Task.Run(() => TransferEngine.Run(request, p => { lock(progressLock)pendingProgress=p; },token));
                FlushProgress();
                foreach(var error in result.Errors)Log("ERROR: "+error);
                string summary=(result.Cancelled ? "Cancelled. " : result.Failed>0 ? "Finished with errors. " : "Finished. ")+"Items copied: "+result.Copied+"; moved: "+result.Moved+"; skipped: "+result.Skipped+"; failed: "+result.Failed+".";
                Log(summary);status.Text=summary;
                if(!result.Cancelled && result.Failed==0 && result.Skipped==0) { progressBar.Value=100; if(request.Move)ClearCompletedCutClipboard(); }
            } catch(Exception ex) { Log("ERROR: "+ex.Message);status.Text="Transfer stopped: "+ex.Message; }
            finally {
                SetThreadExecutionState(0x80000000); elapsed.Stop(); cancellation.Dispose(); cancellation=null; clipboardMoveSources=null;
                foreach(var c in editing)c.Enabled=true;start.Enabled=true;cancel.Enabled=false;
                if(closeAfterCancel)Close();
            }
        }
        void ClearCompletedCutClipboard() {
            if(clipboardMoveSources==null)return;
            try {
                if(!Clipboard.ContainsFileDropList())return;
                var current=Clipboard.GetFileDropList().Cast<string>().ToArray();
                if(current.SequenceEqual(clipboardMoveSources,StringComparer.OrdinalIgnoreCase))Clipboard.Clear();
            } catch { Log("The move finished; the clipboard could not be cleared."); }
        }
        void CancelTransfer() { if(cancellation!=null){ cancellation.Cancel();cancel.Enabled=false;Log("Cancellation requested. Waiting for current file operations to stop safely."); } }
        void FlushProgress() {
            TransferProgress current;lock(progressLock){current=pendingProgress;pendingProgress=null;}
            if(current==null)return;
            double seconds=elapsed==null ? 0 : elapsed.Elapsed.TotalSeconds;
            string rate=seconds>0 ? (current.BytesTransferred/1048576.0/seconds).ToString("0.0")+" MiB/s" : "0 MiB/s";
            if(current.TotalBytes>0)progressBar.Value=(int)Math.Max(0,Math.Min(100,current.BytesTransferred*100.0/current.TotalBytes));
            status.Text=current.FilesDone+" / "+current.TotalFiles+" items; "+FormatBytes(current.BytesTransferred)+" / "+FormatBytes(current.TotalBytes)+"; average "+rate+". "+current.Message;
            if(!String.IsNullOrEmpty(current.Message) && current.Message!=lastMessage){Log(current.Message);lastMessage=current.Message;}
        }
        static string FormatBytes(long bytes) { return bytes>=1073741824 ? (bytes/1073741824.0).ToString("0.00")+" GiB" : (bytes/1048576.0).ToString("0.0")+" MiB"; }
        void LogFromWorker(string message) { if(!closing && IsHandleCreated) { try { BeginInvoke((Action)(() => { if(!closing)Log(message); })); } catch(InvalidOperationException){} } }
        void Log(string message) {
            if(activity.TextLength>60000)activity.Text=activity.Text.Substring(activity.TextLength-40000);
            activity.AppendText("["+DateTime.Now.ToString("HH:mm:ss")+"] "+message+Environment.NewLine);
        }
        void ShowError(string message) { MessageBox.Show(this,message,"Fast Transfer",MessageBoxButtons.OK,MessageBoxIcon.Information); }
        void ShowHelp() {
            MessageBox.Show(this,"1. Copy or cut files/folders in Explorer.\n2. Choose Destination folder here.\n3. Select Paste here.\n\nOr use Add files/Add folder and Start transfer. Copy and Cut also work on the selected source list (Ctrl+C / Ctrl+X); Ctrl+V pastes into the selected destination when the source list has focus.\n\nPress F2 to preview new file names. Move a trailing The to the front or edit a name manually.\n\nIncoming lists open in Enter paths for editing. Use Help > Open reported paths to reopen the latest list. Press Ctrl+Shift+V for a blank Add paths box. Paste one path per line, then choose Delete (Alt+D) or Delete permanently (Alt+P). All entered paths are added and selected for confirmation. Deleted items leave the source list. Add to source list (Alt+A) adds them for later.\n\nIn the source list, press Delete for the Recycle Bin or Shift+Delete for permanent deletion. Remove from list only changes the list.\n\nSkip existing is the default. Replace and Keep both are available. Cancel stops active work; files already transferred remain.\n\nTransfers are uncapped. Parallel files is adjustable from 1 to 32; more workers do not always mean higher speed. Internet speed for cloud-only files still depends on the cloud client.\n\nThe live activity box is not saved. Read README.txt beside this program for limitations.","Fast Transfer help",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        void ShowBandwidthHelp() {
            MessageBox.Show(this,"This app does not add a bandwidth cap to transfers it manages. It can prioritize active Windows BITS downloads for the current user while open, restoring their previous priorities when disabled or closed. It does not resume paused jobs.\n\nBITS does not control Sync, Dropbox, web browsers or every Windows Update download. Those apps have their own bandwidth controls and server limits. See README.txt for the supported Sync/Dropbox settings.\n\nA local copy into a cloud folder is not proof that upload to the cloud has finished.","Background bandwidth",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        void OnClosing(object sender, FormClosingEventArgs e) {
            if(fileActionActive){e.Cancel=true;return;}
            if(cancellation!=null) {
                e.Cancel=true;
                if(!closeAfterCancel && MessageBox.Show(this,"Cancel the current transfer and close after it stops? Files already transferred will remain.","Fast Transfer",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes){closeAfterCancel=true;CancelTransfer();}
                return;
            }
            if(pathRefreshTask!=null) {
                e.Cancel=true;closeAfterPathRefresh=true;pathRefreshTimer.Stop();
                Enabled=false;
                pathRefreshCancellation.Cancel();
                return;
            }
            closing=true;updateTimer.Stop();pathRefreshTimer.Stop();pathRefreshTimer.Dispose();
            if(reportClipboard!=null)reportClipboard.Dispose();
            if(bandwidth!=null)bandwidth.Dispose();
        }
    }
}
