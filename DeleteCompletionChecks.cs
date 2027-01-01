using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FastTransfer
{
    // Simulate the final filesystem state by moving only our own fixtures.
    // No IFileOperation is created and no Shell deletion is queued.
    internal static class DeleteCompletionChecks
    {
        static int passed;

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Delete completion: " + message);
            passed++;
        }

        static List<DeleteController.DeleteProgressSink> Sinks(List<DeleteController.DeleteTarget> plan)
        {
            return plan.Select(target => new DeleteController.DeleteProgressSink(target.Path)).ToList();
        }

        static void ReportExactSuccess(DeleteController.DeleteProgressSink sink, string path, int status = 0)
        {
            // Obtain a read-only Shell identity while the fixture still exists.
            var bind = typeof(DeleteController).GetMethod("SHCreateItemFromParsingName",
                BindingFlags.NonPublic | BindingFlags.Static);
            object[] args = { path, IntPtr.Zero, typeof(DeleteController.IShellItem).GUID, null };
            Check((int)bind.Invoke(null, args) == 0, "Bind fixture for exact callback");
            var item = (DeleteController.IShellItem)args[3];
            try
            {
                sink.PostDeleteItem(0, item, status, null);
                Check(sink.TopLevelSucceeded && sink.Errors.Count == 0, "Exact callback matched");
            }
            finally { Marshal.ReleaseComObject(item); }
        }

        static DeleteResult Verify(string name, List<DeleteController.DeleteTarget> plan,
            List<DeleteController.DeleteProgressSink> sinks, bool cleanBatch, params string[] expected)
        {
            var result = new DeleteResult { Requested = plan.Count };
            DeleteController.Reconcile(result, plan, sinks, cleanBatch);
            Check(result.Requested == plan.Count && result.Completed == expected.Length, name + " count");
            Check(result.CompletedPaths.Count == expected.Length &&
                new HashSet<string>(result.CompletedPaths, StringComparer.OrdinalIgnoreCase).SetEquals(expected),
                name + " exact completed paths");
            return result;
        }

        internal static void Run()
        {
            passed = 0;
            string root = Path.Combine(Path.GetTempPath(), "ft-check-" + Guid.NewGuid().ToString("N"));
            string source = Path.Combine(root, "source");
            string holding = Path.Combine(root, "holding");
            var paths = new List<string>();
            try
            {
                Directory.CreateDirectory(source);
                Directory.CreateDirectory(holding);
                for (int i = 0; i < 19; i++)
                {
                    string path = Path.Combine(source, i % 2 == 0 ? i + ".txt" : "folder " + i);
                    paths.Add(path);
                    if (i % 2 == 0) File.WriteAllText(path, "fixture");
                    else
                    {
                        Directory.CreateDirectory(path);
                        File.WriteAllText(Path.Combine(path, "child.txt"), "fixture");
                    }
                }
                var initial = new DeleteResult();
                var plan = DeleteController.BuildPlan(paths.ToArray(), initial);
                Check(initial.Errors.Count == 0 && initial.Requested == 19 && plan.Count == 19,
                    "All 19 files and folders existed before the simulated operation");
                var single = plan.GetRange(0, 1);
                var exact = Sinks(single);
                ReportExactSuccess(exact[0], single[0].Path);
                var native = Sinks(plan);
                for (int i = 0; i < native.Count; i++)
                    ReportExactSuccess(native[i], plan[i].Path, 0x00270008);
                Check(Verify("Shell status with originals present", plan, native, true).Errors.Count == 19,
                    "A Shell status cannot prove removal by itself");
                Check(Verify("Still present despite callback", single, exact, true).Errors.Count > 0,
                    "Existing item reported");
                Check(Verify("Still present without callback", single, Sinks(single), true).Errors.Count > 0,
                    "Missing callback does not hide existing item");

                foreach (string path in paths)
                {
                    string destination = Path.Combine(holding, Path.GetFileName(path));
                    if (Directory.Exists(path)) Directory.Move(path, destination);
                    else File.Move(path, destination);
                }
                Check(Verify("Windows permanent delete status", plan, native, true, paths.ToArray()).Errors.Count == 0,
                    "All 19 disappearances agree with the Windows callbacks");
                var clean = Sinks(plan);
                for (int i = 0; i < clean.Count; i += 2) clean[i].PostDeleteItem(0, null, 0, null);
                var all = Verify("No callback or no display path", plan, clean, true, paths.ToArray());
                Check(all.Errors.Count == 0 && !all.Cancelled, "No false warnings for 19 missing items");
                using (var form = new TransferForm(new [] { "--ui-test" }))
                {
                    form.ApplyPathEntry(paths.ToArray(), PathEntryAction.Add, null);
                    var list = (ListBox)typeof(TransferForm).GetField("sources", BindingFlags.NonPublic |
                        BindingFlags.Instance).GetValue(form);
                    Check(list.Items.Count == 19, "Loaded all test paths");
                    Check(form.ApplyDeleteResult(all) == null && list.Items.Count == 0,
                        "Return to the empty source list without a completion prompt");
                    var activity = (TextBox)typeof(TransferForm).GetField("activity", BindingFlags.NonPublic |
                        BindingFlags.Instance).GetValue(form);
                    Check(activity.Text.Contains("19 of 19 top-level items removed.") &&
                        !activity.Text.Contains("finished with errors"), "Accurate activity count");
                    form.ApplyPathEntry(new[] { holding }, PathEntryAction.Add, null);
                    var realError = new DeleteResult { Requested = 1 };
                    realError.Errors.Add("Access denied");
                    Check(form.ApplyDeleteResult(realError).Contains("Access denied") && list.Items.Count == 1,
                        "Genuine errors still warn and retain the item");
                }
                Check(Verify("Exact callback", single, exact, true, single[0].Path).Errors.Count == 0,
                    "Confirmed item has no errors");

                var skip = Sinks(single);
                skip[0].PostDeleteItem(0, null, 0x00270005, null); // COPYENGINE_S_USER_IGNORED
                var skipped = Verify("Explicit skip", single, skip, true);
                Check(skipped.Errors.Count > 0 || skipped.Cancelled, "Skip cannot be presented as success");
                var pending = Sinks(single);
                pending[0].PostDeleteItem(0, null, 0x00270010, null); // COPYENGINE_S_PENDING_DELETE
                Verify("Asynchronous operation still pending", single, pending, true);
                Verify("Unsuccessful batch without callbacks", single, Sinks(single), false);

                var partial = plan.GetRange(0, 3);
                var cancelled = Sinks(partial);
                cancelled[0] = exact[0];
                cancelled[2].PostDeleteItem(0, null, unchecked((int)0x800704C7), null);
                Check(Verify("Later cancellation", partial, cancelled, true, partial[0].Path).Cancelled,
                    "Cancellation retained with only the confirmed item counted");
                var failed = Sinks(partial);
                failed[0] = exact[0];
                failed[2].PostDeleteItem(0, null, unchecked((int)0x80070005), null);
                var failure = Verify("Later error", partial, failed, true, partial[0].Path);
                Check(failure.Errors.Any(error => error.Contains(partial[2].Path)),
                    "Later failure retained and earlier unconfirmed path excluded");
            }
            finally
            {
                foreach (string parent in new[] { source, holding })
                {
                    foreach (string original in paths)
                    {
                        string path = Path.Combine(parent, Path.GetFileName(original));
                        if (Directory.Exists(path))
                        {
                            File.Delete(Path.Combine(path, "child.txt"));
                            Directory.Delete(path);
                        }
                        else if (File.Exists(path)) File.Delete(path);
                    }
                    if (Directory.Exists(parent)) Directory.Delete(parent);
                }
                if (Directory.Exists(root)) Directory.Delete(root);
            }
            Console.WriteLine("Delete completion checks passed: " + passed);
        }
    }
}
