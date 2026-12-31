using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace FastTransfer
{
    // PathEntryChecks owns the STA. Never show a window or invoke an action here.
    internal static class IncomingPathChecks
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Incoming paths: " + message);
        }

        static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control sub in Descendants(child)) yield return sub;
            }
        }

        static void CheckChanges(string first, string second, string third)
        {
            var queue = new IncomingPaths();
            string pair = first + "\r\n" + second;
            queue.Observe(null, "");
            Check(queue.Current() == null && queue.Take() == null, "No paths at startup");
            queue.Observe(first + "\n" + second, second + "\r\n" + third);
            string combined = pair + "\r\n" + third;
            Check(queue.Take() == combined && queue.Take() == null, "Simultaneous reports merge once, in order");
            Check(queue.Current() == combined, "A consumed preview remains available for manual review");

            queue.Observe(pair, second + "\n" + third);
            queue.Observe(null, null);
            queue.Observe(pair, second + "\n" + third);
            Check(queue.Take() == null, "Newline changes and transient outages do not reopen reports");
            queue.Observe(first, third);
            Check(queue.Take() == null, "Removing paths does not open a preview");
            Check(queue.Current() == first + "\r\n" + third, "Manual review reflects removals");

            queue.Observe(pair, third);
            Check(queue.Take() == pair && queue.Take() == null, "Re-adding a reference path opens its whole report only");
            queue.Observe(pair, third + "\n" + second);
            Check(queue.Take() == third + "\r\n" + second && queue.Take() == null, "Inbox changes open the whole inbox only");
            queue.Observe("", "");
            Check(queue.Current() == null && queue.Take() == null, "Clearing both reports resets review");
            queue.Observe(null, third);
            Check(queue.Take() == third && queue.Take() == null, "The same path can arrive again after a reset");
        }

        static string LargeReport(string root, string prefix)
        {
            // Synthetic path strings only. Neither report exceeds the edit limit on its own.
            string stem = Path.Combine(root, prefix);
            int count = 145000 / (stem.Length + 10) + 1;
            return String.Join("\r\n", Enumerable.Range(0, count).Select(i => stem + i.ToString("D4") + ".txt"));
        }

        static void CheckOverflow(string root)
        {
            string a = LargeReport(root, "source-");
            string b = LargeReport(root, "inbox-");
            Check(a.Length < 262144 && b.Length < 262144 && a.Length + b.Length > 262144, "Fixture sizes");
            var queue = new IncomingPaths();
            queue.Observe(a, b);
            string one = queue.Take();
            string two = queue.Take();
            Check((one == a && two == b) || (one == b && two == a), "Oversized pair keeps both complete reports");
            Check(queue.Take() == null, "No duplicate overflow preview");
        }

        static void CheckPrefill(string first, string second)
        {
            var queue = new IncomingPaths();
            queue.OpenFiles(new[] { first, second });
            string paths = queue.Take();
            Check(paths == first + "\r\n" + second && queue.Take() == null, "Dropped or command-line paths, not file contents");
            using (var dialog = new PathEntryDialog(paths))
            {
                var box = Descendants(dialog).OfType<TextBox>().Single();
                Check(box.Text == paths && box.Multiline && !box.ReadOnly && box.AcceptsReturn, "Editable prefill");
                Check(!dialog.Visible && dialog.AcceptButton == null && dialog.DialogResult == DialogResult.None,
                    "No automatic command or default Enter action");
                box.Text = second;
                Check(dialog.Paths.Length == 0 && dialog.DialogResult == DialogResult.None, "Editing submits nothing");
            }
        }

        internal static void Run()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "incoming-" + Guid.NewGuid().ToString("N"));
            string first = Path.Combine(root, "one file.txt");
            string second = Path.Combine(root, "dos-\u00F1.bin");
            string reference = Path.Combine(root, "Blocked-paths-reference.txt");
            string inbox = Path.Combine(root, "review-paths.txt");
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(first, "ordinary file");
                File.WriteAllText(second, "another file");
                File.WriteAllText(reference, "Heading\n" + first + "\n\n" + second + "\n");
                File.WriteAllText(inbox, "Not a path\r\n" + second + "\r\n" + root + "\r\n");
                var snapshot = ListedPathMaintenance.Refresh(new string[0], new[] { reference, inbox }, CancellationToken.None);
                Check(snapshot.Errors.Count == 0 && snapshot.ReportEntriesRemoved == 0, "Test reports are intact");
                Check(snapshot.ReferencePathsText == first + "\r\n" + second, "Only reference paths, normalized");
                Check(snapshot.InboxPathsText == second + "\r\n" + root, "Only inbox paths, normalized");
                CheckChanges(first, second, root);
                CheckOverflow(root);
                CheckPrefill(first, second);
                Check(File.ReadAllText(first) == "ordinary file" && File.ReadAllText(second) == "another file",
                    "Review leaves the listed files unchanged");
            }
            finally
            {
                foreach (string path in new[] { first, second, reference, inbox }) File.Delete(path);
                Directory.Delete(root);
            }
        }
    }
}
