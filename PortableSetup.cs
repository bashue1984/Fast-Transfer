using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace FastTransfer
{
    internal static class PortableSetup
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length != 0)
            {
                if (args.Length != 2 || !String.Equals(args[0], "--extract", StringComparison.OrdinalIgnoreCase))
                    return 2;
                try { return Install(args[1], null) ? 0 : 1; }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var window = new SetupWindow()) Application.Run(window);
            return 0;
        }

        sealed class SetupWindow : Form
        {
            readonly TextBox folder = new TextBox();
            readonly Button browse = new Button(), install = new Button(), close = new Button();
            readonly Label status = new Label();
            bool installing;

            internal SetupWindow()
            {
                Text = "Fast Transfer " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + " Portable Setup";
                AccessibleName = Text;
                Font = SystemFonts.MessageBoxFont;
                AutoScaleMode = AutoScaleMode.Dpi;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(640, 210);
                MinimumSize = new Size(520, 260);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
                    ColumnCount = 2, RowCount = 5, Padding = new Padding(12) };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var explanation = new Label { AutoSize = true, Dock = DockStyle.Fill,
                    Text = "Choose where to put Fast Transfer.exe, its configuration file and README.txt. To move Fast Transfer later, copy these three files together." };
                layout.Controls.Add(explanation, 0, 0);
                layout.SetColumnSpan(explanation, 2);
                layout.Controls.Add(new Label { AutoSize = true, Text = "Install &folder:", Margin = new Padding(3,12,3,3) }, 0, 1);
                folder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Fast Transfer");
                folder.AccessibleName = "Installation folder";
                folder.Dock = DockStyle.Fill;
                folder.TabIndex = 0;
                layout.Controls.Add(folder, 0, 2);
                browse.Text = "&Browse...";
                browse.AutoSize = true;
                browse.TabIndex = 1;
                browse.Click += delegate {
                    using (var picker = new FolderBrowserDialog { Description = "Choose a folder for Fast Transfer", SelectedPath = folder.Text })
                        if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
                };
                layout.Controls.Add(browse, 1, 2);
                status.AccessibleName = "Installation status";
                status.Text = "Ready to install.";
                status.AutoSize = true;
                status.Dock = DockStyle.Fill;
                layout.Controls.Add(status, 0, 3);
                layout.SetColumnSpan(status, 2);
                var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, TabIndex = 2 };
                install.Text = "&Install Fast Transfer";
                install.AccessibleName = "Install Fast Transfer";
                install.AutoSize = true;
                install.TabIndex = 0;
                install.Click += InstallClick;
                close.Text = "&Close";
                close.AutoSize = true;
                close.TabIndex = 1;
                close.Click += delegate { Close(); };
                buttons.Controls.AddRange(new Control[] { install, close });
                layout.Controls.Add(buttons, 0, 4);
                layout.SetColumnSpan(buttons, 2);
                Controls.Add(layout);
                CancelButton = close;
                FormClosing += delegate(object sender, FormClosingEventArgs e) { if (installing) e.Cancel = true; };
                Shown += delegate { folder.Focus(); };
            }

            bool Confirm(string[] paths)
            {
                return (bool)Invoke(new Func<bool>(() => MessageBox.Show(this,
                    "Replace these existing files? Close Fast Transfer before continuing.\r\n\r\n" +
                    String.Join(Environment.NewLine, paths), "Confirm replacement", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes));
            }

            async void InstallClick(object sender, EventArgs args)
            {
                if (installing) return;
                string location = folder.Text;
                installing = true;
                folder.Enabled = browse.Enabled = install.Enabled = close.Enabled = false;
                status.Text = "Checking the folder and installing the files...";
                try
                {
                    if (!await Task.Run(() => Install(location, Confirm)))
                    {
                        status.Text = "Installation cancelled.";
                        return;
                    }
                    status.Text = "Installation complete. All three files were verified.";
                    MessageBox.Show(this, status.Text + "\r\n\r\nOpen " + Path.Combine(Path.GetFullPath(location), "Fast Transfer.exe") +
                        " to start the program.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    status.Text = "Installation could not be completed.";
                    MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    installing = false;
                    folder.Enabled = browse.Enabled = install.Enabled = close.Enabled = true;
                    close.Focus();
                }
            }
        }

        sealed class Payload
        {
            internal readonly string Target, Pending, Backup;
            internal readonly byte[] Bytes;
            internal bool Existing, Staged, Published;

            internal Payload(string folder, string name, string resource)
            {
                Target = Path.Combine(folder, name);
                Pending = Path.Combine(folder, ".fast-transfer-" + Guid.NewGuid().ToString("N") + ".tmp");
                Backup = Pending + ".bak";
                using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream("Payload." + resource))
                using (var data = new MemoryStream())
                {
                    if (input == null || input.Length == 0) throw new IOException("The package is missing " + name);
                    input.CopyTo(data);
                    Bytes = data.ToArray();
                }
                Existing = Inspect(Target, false);
            }

            internal void Verify(string file)
            {
                if (!Inspect(file, false)) throw new IOException("File missing after installation: " + file);
                using (var source = File.OpenRead(file))
                {
                    if (source.Length != Bytes.Length) throw new IOException("File size verification failed for " + file);
                    var buffer = new byte[8192];
                    int offset = 0, count;
                    while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        for (int i = 0; i < count; i++)
                            if (buffer[i] != Bytes[offset + i]) throw new IOException("File verification failed for " + file);
                        offset += count;
                    }
                    if (offset != Bytes.Length) throw new IOException("Incomplete file: " + file);
                }
            }
        }

        // The unattended mode has no confirmation callback and accepts empty folders only.
        static bool Install(string path, Func<string[], bool> confirm)
        {
            string folder = Destination(path);
            var handles = new List<SafeFileHandle>();
            try
            {
                var chain = new Stack<string>();
                for (string current = folder; current != null; current = Path.GetDirectoryName(current))
                    chain.Push(current);
                while (chain.Count != 0)
                {
                    string current = chain.Pop();
                    if (!Inspect(current, true)) Directory.CreateDirectory(current);
                    // Open the directory itself and deny attempts to move it during setup.
                    var pin = OpenNode(current, true);
                    handles.Add(pin);
                    CheckNode(current, pin, true);
                }
                if (confirm == null && Directory.EnumerateFileSystemEntries(folder).Any())
                    throw new IOException("Unattended extraction requires a new or empty directory.");
                var parts = new[] {
                    new Payload(folder, "Fast Transfer.exe", "Executable"),
                    new Payload(folder, "Fast Transfer.exe.config", "Config"),
                    new Payload(folder, "README.txt", "Readme")
                };
                string[] existing = parts.Where(p => p.Existing).Select(p => p.Target).ToArray();
                if (existing.Length > 0 && (confirm == null || !confirm(existing))) return false;
                Publish(parts);
                return true;
            }
            finally { for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose(); }
        }

        static void Publish(Payload[] parts)
        {
            var errors = new List<string>();
            try
            {
                foreach (var part in parts)
                {
                    using (var file = new FileStream(part.Pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        part.Staged = true;
                        file.Write(part.Bytes, 0, part.Bytes.Length);
                        file.Flush(true);
                    }
                    part.Verify(part.Pending);
                }
                foreach (var part in parts)
                {
                    if (part.Existing)
                    {
                        if (!Inspect(part.Target, false)) throw new IOException("File changed during setup: " + part.Target);
                        File.Replace(part.Pending, part.Target, part.Backup);
                    }
                    else File.Move(part.Pending, part.Target);
                    part.Published = true;
                    part.Staged = false;
                    part.Verify(part.Target);
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                foreach (var part in parts.Reverse())
                {
                    try
                    {
                        if (part.Published)
                        {
                            // Leave externally modified files alone and identify any retained backup.
                            part.Verify(part.Target);
                            if (part.Existing) File.Replace(part.Backup, part.Target, null);
                            else File.Delete(part.Target);
                        }
                    }
                    catch (Exception undo) { errors.Add("Could not undo " + part.Target + ". " + undo.Message); }
                    if (File.Exists(part.Backup)) errors.Add("Previous file retained at " + part.Backup);
                }
            }
            bool installed = errors.Count == 0;
            foreach (var part in parts)
            {
                if (part.Staged) Clean(part.Pending, errors);
                if (installed && part.Existing) Clean(part.Backup, errors);
            }
            if (errors.Count != 0) throw new IOException(String.Join(Environment.NewLine, errors));
        }

        static void Clean(string file, List<string> errors)
        {
            try { File.Delete(file); }
            catch (Exception ex) { errors.Add("Could not remove " + file + ". " + ex.Message); }
        }

        static string Destination(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose an installation folder.");
            path = path.Replace('/', '\\');
            bool drive = path.Length >= 3 && Char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            if (!drive && !path.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("Use a full folder path.");
            string[] parts = path.Substring(drive ? 3 : 2).Split('\\');
            if (!drive && (parts.Length < 2 || parts[0] == "" || parts[1] == ""))
                throw new ArgumentException("Enter the server and share name.");
            foreach (string component in parts)
                if (component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || component.EndsWith(".", StringComparison.Ordinal) ||
                    component.EndsWith(" ", StringComparison.Ordinal)) throw new ArgumentException("Use an exact folder path without dot segments or trailing spaces.");
            string full = Path.GetFullPath(path);
            return full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\') : full;
        }

        static bool Inspect(string path, bool directory)
        {
            using (var node = OpenNode(path, false))
            {
                if (node == null) return false;
                CheckNode(path, node, directory);
                return true;
            }
        }

        static SafeFileHandle OpenNode(string path, bool pin)
        {
            const uint openExisting = 3, backupSemantics = 0x02000000, openReparse = 0x00200000;
            var handle = CreateFileW(path, pin ? 1U : 0U, pin ? 3U : 7U, IntPtr.Zero,
                openExisting, backupSemantics | openReparse, IntPtr.Zero);
            if (!handle.IsInvalid) return handle;
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (!pin && (error == 2 || error == 3)) return null;
            throw new IOException(path + ": " + new Win32Exception(error).Message);
        }

        static void CheckNode(string path, SafeFileHandle node, bool directory)
        {
            TagInfo info;
            if (!GetFileInformationByHandleEx(node, 9, out info, (uint)Marshal.SizeOf(typeof(TagInfo))))
                throw new IOException(path + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            if ((info.Tag & 0x20000000) != 0) throw new IOException("Choose a folder without symbolic links or junctions. " + path);
            if (((info.Attributes & 0x10) != 0) != directory) throw new IOException("Unexpected file or directory at " + path);
        }

        [StructLayout(LayoutKind.Sequential)] struct TagInfo { internal uint Attributes, Tag; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out TagInfo info, uint size);
    }
}
