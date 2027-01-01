using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace FastTransfer
{
    // Build separately with build.ps1 -CheckPaths. No visible forms, real
    // clipboard operations, or calls to Shell deletion in these tests.
    internal static class PathEntryChecks
    {
        static int passed;
        static void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            passed++;
        }

        static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var part in Descendants(child)) yield return part;
            }
        }

        static void CheckEntry(string caption, PathEntryAction action, int index, string[] batch)
        {
            using (var dialog = new PathEntryDialog())
            {
                var edit = Descendants(dialog).OfType<TextBox>().Single();
                Check(edit.TextLength == 0 && edit.Multiline && edit.AcceptsReturn && !edit.AcceptsTab, "Editable blank path list");
                Check(dialog.AcceptButton == null && dialog.CancelButton != null, "Enter and Escape");
                Check(edit.MaxLength > 262144, "Overflow detected before path parsing");
                var button = Descendants(dialog).OfType<Button>().Single(b => b.AccessibleName == caption);
                Check(button.TabIndex == index && !String.IsNullOrEmpty(button.AccessibleDescription), "Button order and help");
                edit.Text = "\"" + batch[0] + "\"\r\n" + batch[1] + "\r\n\r\n" + batch[1].ToUpperInvariant() + "\\";
                typeof(Button).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(button, new object[] { EventArgs.Empty });
                Check(dialog.DialogResult == DialogResult.OK && dialog.RequestedAction == action, "Action mapping");
                Check(dialog.Paths.SequenceEqual(batch), "Exact pasted paths, quotes and duplicate lines");
            }
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            DeleteCompletionChecks.Run();
            IncomingPathChecks.Run();
            Console.WriteLine("Incoming report, batch and prefill checks passed.");
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "paths-" + Guid.NewGuid().ToString("N"));
            string keep = Path.Combine(root, "keep.txt");
            string first = Path.Combine(root, "one.txt");
            string folder = Path.Combine(root, "two");
            string nested = Path.Combine(folder, "inside.txt");
            string peer = Path.Combine(root, "two-extra.txt");
            string[] batch = { first, folder };
            Directory.CreateDirectory(folder);
            string[] files = { keep, first, nested, peer };
            try
            {
                foreach (string file in files) File.WriteAllText(file, "test");
                CheckEntry("Add to source list", PathEntryAction.Add, 0, batch);
                CheckEntry("Delete", PathEntryAction.Recycle, 1, batch);
                CheckEntry("Delete permanently", PathEntryAction.DeletePermanently, 2, batch);
                foreach (string bad in new [] { "", "  ", "relative", first + "\n*.txt", folder + "\\..", first + "\n" + new string(' ', 262144) })
                {
                    string[] paths;
                    string error;
                    Check(!PathEntryDialog.TryParsePaths(bad, out paths, out error) && paths.Length == 0 && error.Length > 0, "Reject entire invalid batch");
                }
                using (var form = new TransferForm(new [] { "--ui-test" }))
                {
                    var controls = Descendants(form).ToArray();
                    var list = controls.OfType<ListBox>().Single();
                    var actions = controls.OfType<Button>().Select(b => b.Text).ToArray();
                    Check(actions.Contains("Add paths...") && !actions.Any(s => s.StartsWith("Delete")), "Commands moved off main form");
                    var menu = ((ToolStripMenuItem)form.MainMenuStrip.Items[0]).DropDownItems.OfType<ToolStripMenuItem>();
                    Check(menu.Single(i => i.Text == "Add paths...").ShortcutKeys == (Keys.Control | Keys.Shift | Keys.V), "Shortcut kept");
                    Check(!menu.Any(i => i.Text.ToLowerInvariant().Contains("delete")), "Old menu locations removed");
                    list.Items.AddRange(new object[] { keep, first, peer });
                    list.SetSelected(0,true);
                    list.SetSelected(1,true);
                    int calls = 0;
                    Action<string[],bool> request = delegate(string[] paths, bool permanent) {
                        Check(paths.SequenceEqual(batch), "Unrelated source excluded from request");
                        Check(list.SelectedItems.Cast<string>().SequenceEqual(batch), "Only all entered paths selected");
                        Check(permanent == (calls == 1), "Correct deletion mode");
                        calls++;
                    };
                    form.ApplyPathEntry(batch, PathEntryAction.Add, request);
                    Check(calls == 0 && list.Items.Count == 4 && list.GetSelected(0), "Add only");
                    form.ApplyPathEntry(batch, PathEntryAction.Recycle, request);
                    Check(calls == 1 && list.Items.Count == 4, "Cancellation retains paths");
                    list.SetSelected(2,true);
                    form.ApplyPathEntry(batch, PathEntryAction.DeletePermanently, request);
                    Check(calls == 2 && list.Items.Count == 4, "Retry does not duplicate or expand the request");
                    var plan = new DeleteResult();
                    var targets = DeleteController.BuildPlan(new [] { first, folder, nested }, plan);
                    Check(plan.Errors.Count == 0 && targets.Count == 2, "Native plan handles a nested target once");
                    var invalid = new DeleteResult();
                    DeleteController.BuildPlan(new [] { first, Path.GetPathRoot(root), Path.Combine(root, "missing") }, invalid);
                    Check(invalid.Errors.Count == 2, "Invalid root and missing path block mixed batch");
                    list.Items.Add(nested);
                    form.RemoveCompletedSources(new string[0]);
                    Check(list.Items.Count == 5, "Nothing removed for empty result");
                    form.RemoveCompletedSources(new [] { folder + "\\" });
                    Check(list.Items.Cast<string>().SequenceEqual(new [] { keep, first, peer }), "Only successful folder and child pruned");
                    form.RemoveCompletedSources(new [] { first });
                    Check(list.Items.Cast<string>().SequenceEqual(new [] { keep, peer }), "Remaining completed file pruned");
                    Check(files.All(File.Exists), "No Shell changes from test callbacks");
                }
                string many = String.Join(Environment.NewLine, Enumerable.Repeat(first, 700));
                using (var review = new BatchDeleteDialog("Confirm", "Review these paths", many))
                {
                    var box = Descendants(review).OfType<TextBox>().Single();
                    Check(box.ReadOnly && box.Text == many, "Large selection displayed in full");
                    Check(review.AcceptButton == review.CancelButton && review.CancelButton.DialogResult == DialogResult.No, "Large confirmation defaults to No");
                }
                Console.WriteLine("Path entry checks passed: " + passed);
            }
            finally
            {
                foreach (string file in files) File.Delete(file);
                Directory.Delete(folder);
                Directory.Delete(root);
            }
        }
    }
}
