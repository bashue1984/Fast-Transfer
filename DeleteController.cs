using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FastTransfer
{
    public sealed class DeleteResult
    {
        public bool Cancelled;
        // Counts are selected top-level items after duplicate/overlap removal,
        // never an estimate of every file contained in selected directories.
        public int Requested;
        public int Completed;
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> CompletedPaths = new List<string>();
    }

    public static class DeleteController
    {
        const uint InvalidAttributes = 0xffffffff;
        const uint DirectoryAttribute = 0x10;
        const uint ReparseAttribute = 0x400;
        const uint FileSystemPath = 0x80058000;
        const uint NoConnectedElements = 0x2000;
        const uint WantPermanentDeleteWarning = 0x4000;
        const uint AllowUndo = 0x40;
        const uint RecycleOnDelete = 0x00080000;
        const uint AddUndoRecord = 0x20000000;
        // sherrors.h: COPYENGINE_S_DONT_PROCESS_CHILDREN. Windows can return
        // this for files as well as folders after a permanent deletion.
        const int DontProcessChildren = 0x00270008;
        const int VerificationTimeoutMs = 20000;
        const int PollIntervalMs = 200;

        // sherrors.h: while walking a populated directory, the Shell can send
        // NOT_HANDLED for the directory and then process its children. These
        // codes alone establish neither a user skip nor a completed deletion.
        static bool NeedsVerification(int hr)
        {
            return hr == 0x00270003 || // COPYENGINE_S_NOT_HANDLED
                   hr == 0x0027000A || // COPYENGINE_S_ALREADY_DONE
                   hr == 0x0027000B || // COPYENGINE_S_PENDING
                   hr == 0x00270010;   // COPYENGINE_S_PENDING_DELETE
        }

        // Native confirmation/progress/error UI remains enabled. The caller
        // supplies its own explicit default-No confirmation for permanent mode.
        // Run on the WinForms STA thread; IFileOperation is not MTA compatible.
        // https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-ifileoperation
        public static DeleteResult Run(IntPtr owner, string[] paths, bool permanent)
        {
            return RunAsync(owner, paths, permanent).GetAwaiter().GetResult();
        }

        internal static Task<DeleteResult> RunAsync(IntPtr owner, string[] paths, bool permanent,
            Func<string, bool> validatePath = null, Action shellFinished = null, IProgress<string> progress = null)
        {
            var result = new DeleteResult();
            var plan = BuildPlan(paths, result);
            if (result.Errors.Count != 0 || plan.Count == 0) return Task.FromResult(result);
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                result.Errors.Add("Delete must run on the application's Windows STA UI thread.");
                return Task.FromResult(result);
            }

            IFileOperation operation = null;
            var items = new List<IShellItem>();
            var sinks = new List<DeleteProgressSink>();
            bool performed = false, cleanBatch = false;
            try
            {
                operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(
                    new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true));
                Check(operation.SetOwnerWindow(owner));
                // NO_CONNECTED_ELEMENTS prevents Shell adding unselected HTML
                // companion folders. Do not opt into walking namespace junctions.
                uint flags = NoConnectedElements | WantPermanentDeleteWarning;
                if (!permanent) flags |= AllowUndo | RecycleOnDelete | AddUndoRecord;
                Check(operation.SetOperationFlags(flags));

                // Resolve the entire exact selection before declaring operations.
                // A validation/resolution failure performs no deletion at all.
                foreach (var target in plan)
                {
                    if (validatePath != null && !validatePath(target.Path)) throw new IOException("The checked duplicate changed: " + target.Path);
                    IShellItem item;
                    Guid iid = typeof(IShellItem).GUID;
                    Check(SHCreateItemFromParsingName(target.Path, IntPtr.Zero, ref iid, out item));
                    items.Add(item);
                    sinks.Add(new DeleteProgressSink(target.Path, validatePath));
                }
                for (int i = 0; i < items.Count; i++) Check(operation.DeleteItem(items[i], sinks[i]));

                performed = true;
                int operationResult = operation.PerformOperations();
                bool aborted;
                int abortedResult = operation.GetAnyOperationsAborted(out aborted);
                cleanBatch = operationResult == 0 && abortedResult == 0 && !aborted;
                if (abortedResult >= 0) result.Cancelled = aborted;
                else result.Errors.Add("Windows could not report whether deletion was cancelled: " + Describe(abortedResult));
                if (operationResult < 0)
                {
                    if (IsCancellation(operationResult)) result.Cancelled = true;
                    else result.Errors.Add("Windows could not complete deletion: " + Describe(operationResult));
                }
            }
            catch (Exception ex)
            {
                if (IsCancellation(ex.HResult)) result.Cancelled = true;
                else result.Errors.Add("Delete could not complete: " + ex.Message);
            }
            finally
            {
                if (operation != null && Marshal.IsComObject(operation)) Marshal.ReleaseComObject(operation);
                foreach (var item in items) if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                GC.KeepAlive(sinks);
            }

            if (!performed) return Task.FromResult(result);
            // Only now has the Shell returned, including all native dialogs.
            // Release duplicate-check handles on the caller's thread first.
            if (shellFinished != null) shellFinished();
            return Task.Run(() => {
                Reconcile(result, plan, sinks, cleanBatch, progress);
                return result;
            });
        }

        // BuildPlan saw each target before the operation. Some Shell providers
        // omit a per-item callback or can no longer name the item after deletion.
        // Collect all errors first so the order of the callbacks cannot turn a
        // partially failed or cancelled batch into a clean one.
        internal static void Reconcile(DeleteResult result, List<DeleteTarget> plan,
            List<DeleteProgressSink> sinks, bool cleanBatch, IProgress<string> progress = null,
            Func<long> milliseconds = null, Action<int> pause = null)
        {
            var clock = Stopwatch.StartNew();
            if (milliseconds == null) milliseconds = () => clock.ElapsedMilliseconds;
            if (pause == null) pause = Thread.Sleep;
            foreach (var sink in sinks)
            {
                result.Cancelled |= sink.Cancelled;
                result.Errors.AddRange(sink.Errors);
            }
            cleanBatch &= !result.Cancelled && result.Errors.Count == 0;
            for (int i = 0; i < plan.Count; i++)
            {
                string path = plan[i].Path;
                var sink = sinks[i];
                if (sink.Cancelled || sink.Errors.Count != 0) continue;
                if (sink.Skipped || (!cleanBatch && !sink.TopLevelSucceeded))
                {
                    if (!result.Cancelled) result.Errors.Add(path + (sink.Skipped
                        ? ": Windows did not complete this item (0x" + sink.SkipStatus.ToString("X8") + ")."
                        : ": Windows did not confirm this item's completion."));
                    continue;
                }

                // Each top-level target gets its own budget. Poll metadata
                // only, never queue another delete or follow a replacement.
                long started = milliseconds();
                bool waiting = false;
                while (true)
                {
                    uint attributes = GetFileAttributes(path);
                    int error = attributes == InvalidAttributes ? Marshal.GetLastWin32Error() : 0;
                    bool missing = attributes == InvalidAttributes && (error == 2 || error == 3);
                    if (missing && (sink.TopLevelSucceeded || (cleanBatch &&
                        ListedPathMaintenance.GetPathState(path, CancellationToken.None) == ListedPathMaintenance.PathState.Missing)))
                    {
                        result.Completed++;
                        result.CompletedPaths.Add(path);
                        break;
                    }
                    long left = VerificationTimeoutMs - (milliseconds() - started);
                    if (result.Cancelled) break;
                    if (left <= 0)
                    {
                        string reason = attributes != InvalidAttributes ? "The item still exists after 20 seconds."
                            : !missing ? "Windows could not verify removal after 20 seconds. " + new Win32Exception(error).Message
                            : "The location could not be verified as accessible after 20 seconds.";
                        result.Errors.Add(path + ": " + reason);
                        break;
                    }
                    if (!waiting && progress != null)
                        progress.Report("Checking removal of item " + (i + 1) + " of " + plan.Count +
                            " (up to 20 seconds): " + path);
                    waiting = true;
                    pause((int)Math.Min(PollIntervalMs, left));
                }
            }
        }

        internal sealed class DeleteTarget
        {
            internal string Path;
            internal uint Attributes;
        }

        // Read-only planning: inspect only named items and their parent paths.
        // Never recursively enumerate a directory or resolve a junction target.
        internal static List<DeleteTarget> BuildPlan(string[] paths, DeleteResult result)
        {
            var candidates = new List<DeleteTarget>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            result.Requested = paths == null ? 0 : paths.Length;
            if (paths == null || paths.Length == 0)
            {
                result.Errors.Add("Choose at least one file or folder to delete.");
                return candidates;
            }
            foreach (string input in paths)
            {
                try
                {
                    string path = NormalizePath(input);
                    if (!seen.Add(path)) continue;
                    uint attributes = GetFileAttributes(path);
                    if (attributes == InvalidAttributes) throw new Win32Exception(Marshal.GetLastWin32Error());
                    candidates.Add(new DeleteTarget { Path = path, Attributes = attributes });
                }
                catch (Exception ex) { result.Errors.Add((input ?? "(empty path)") + ": " + ex.Message); }
            }
            candidates.Sort(delegate(DeleteTarget a, DeleteTarget b) { return a.Path.Length.CompareTo(b.Path.Length); });
            var selected = new List<DeleteTarget>();
            foreach (var candidate in candidates)
            {
                bool covered = false;
                foreach (var parent in selected)
                {
                    if ((parent.Attributes & DirectoryAttribute) == 0 ||
                        !candidate.Path.StartsWith(parent.Path + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        // A link selected along with a path through that link is
                        // not ordinary folder overlap. Keep the request explicit.
                        AssertNoReparseParents(candidate.Path, parent.Path);
                        covered = true;
                    }
                    catch (Exception ex) { result.Errors.Add(candidate.Path + ": " + ex.Message); }
                    break;
                }
                if (!covered) selected.Add(candidate);
            }
            result.Requested = selected.Count;
            return selected;
        }

        static string NormalizePath(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) throw new ArgumentException("The path is empty.");
            string path = input.Replace('/', '\\');
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
                path.StartsWith(@"\??\", StringComparison.Ordinal))
                throw new ArgumentException("Extended and device paths are not supported by this Windows Shell delete action.");
            bool drive = path.Length >= 3 && Char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
            if (!drive && !unc) throw new ArgumentException("Use a fully qualified drive or network-share path.");
            int start = drive ? 3 : 2;
            if (path.IndexOf(':', start) >= 0 || path.IndexOfAny(new[] { '\0', '*', '?', '"', '<', '>', '|' }) >= 0)
                throw new ArgumentException("Device names, streams and wildcard paths are not supported.");
            foreach (string part in path.Substring(start).Split('\\'))
            {
                if (part == "." || part == ".." || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal))
                    throw new ArgumentException("Use the item's exact path without dot segments or trailing dots/spaces.");
            }
            path = System.IO.Path.GetFullPath(path).TrimEnd('\\');
            string root = System.IO.Path.GetPathRoot(path).TrimEnd('\\');
            if (String.Equals(path, root, StringComparison.OrdinalIgnoreCase) || String.IsNullOrEmpty(root))
                throw new ArgumentException("Deleting an entire drive or network-share root is not supported.");
            if (unc && path.Substring(2).Split('\\').Length < 3)
                throw new ArgumentException("Deleting a server or network-share root is not supported.");
            // Shell support is distinct from longPathAware Win32 APIs. Avoid
            // claiming general long-path support merely because the app opts in.
            if (path.Length >= 260)
                throw new PathTooLongException("Delete supports selected Windows Shell paths up to 259 characters. Shorten this path first; longer descendants may also be refused by Windows.");
            return path;
        }

        static void AssertNoReparseParents(string child, string ancestor)
        {
            string parent = System.IO.Path.GetDirectoryName(child);
            while (!String.IsNullOrEmpty(parent))
            {
                uint attributes = GetFileAttributes(parent);
                if (attributes == InvalidAttributes) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((attributes & ReparseAttribute) != 0)
                    throw new IOException("The selected paths overlap through a link or cloud reparse folder. Select the folder or its child separately.");
                if (String.Equals(parent, ancestor, StringComparison.OrdinalIgnoreCase)) return;
                parent = System.IO.Path.GetDirectoryName(parent);
            }
            throw new IOException("The selected parent path could not be confirmed.");
        }

        static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
        static bool IsCancellation(int hr)
        {
            return hr == unchecked((int)0x800704C7) || hr == unchecked((int)0x800704D3) || hr == unchecked((int)0x80270000);
        }
        static string Describe(int hr)
        {
            Exception ex = Marshal.GetExceptionForHR(hr);
            return (ex == null ? "Windows returned a non-completion status" : ex.Message) + " (0x" + hr.ToString("X8") + ")";
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        public sealed class DeleteProgressSink : IFileOperationProgressSink
        {
            readonly string expectedPath;
            readonly Func<string, bool> validatePath;
            internal bool TopLevelSucceeded, Cancelled, Skipped;
            internal int SkipStatus;
            internal readonly List<string> Errors = new List<string>();
            internal DeleteProgressSink(string path, Func<string, bool> validator = null) { expectedPath = path; validatePath = validator; }
            public int PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem newlyCreated)
            {
                string path = null;
                try { path = DisplayPath(item); }
                catch (COMException) { } // The deleted Shell item may already be unavailable.
                if (IsCancellation(hr)) Cancelled = true;
                else if (hr < 0) Errors.Add((path ?? expectedPath) + ": " + Describe(hr));
                else if (NeedsVerification(hr)) return 0;
                else if (hr != 0 && hr != DontProcessChildren) { Skipped = true; SkipStatus = hr; }
                else if (String.Equals(path, expectedPath, StringComparison.OrdinalIgnoreCase)) TopLevelSucceeded = true;
                return 0;
            }
            static string DisplayPath(IShellItem item)
            {
                if (item == null) return null;
                IntPtr text;
                int hr = item.GetDisplayName(FileSystemPath, out text);
                if (hr < 0) return null;
                try { return Marshal.PtrToStringUni(text); }
                finally { if (text != IntPtr.Zero) Marshal.FreeCoTaskMem(text); }
            }
            public int StartOperations() { return 0; }
            public int FinishOperations(int hr)
            {
                if (IsCancellation(hr)) Cancelled = true;
                else if (hr < 0) Errors.Add(expectedPath + ": " + Describe(hr));
                else if (hr != 0 && hr != DontProcessChildren && !NeedsVerification(hr)) { Skipped = true; SkipStatus = hr; }
                return 0;
            }
            public int PreRenameItem(uint f, IShellItem i, string n) { return 0; }
            public int PostRenameItem(uint f, IShellItem i, string n, int h, IShellItem c) { return 0; }
            public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) { return 0; }
            public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int h, IShellItem c) { return 0; }
            public int PreCopyItem(uint f, IShellItem i, IShellItem d, string n) { return 0; }
            public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int h, IShellItem c) { return 0; }
            public int PreDeleteItem(uint f, IShellItem i)
            {
                if (validatePath == null) return 0;
                try
                {
                    string path = DisplayPath(i);
                    if (!String.Equals(path, expectedPath, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Windows requested a different item from the checked duplicate.");
                    if (!validatePath(path)) throw new IOException("The checked duplicate changed or is unavailable.");
                    return 0;
                }
                catch (Exception ex)
                {
                    Errors.Add(expectedPath + ": Recycling stopped because the file could not be revalidated: " + ex.Message);
                    return unchecked((int)0x80004004);
                }
            }
            public int PreNewItem(uint f, IShellItem d, string n) { return 0; }
            public int PostNewItem(uint f, IShellItem d, string n, string t, uint a, int h, IShellItem c) { return 0; }
            public int UpdateProgress(uint total, uint completed) { return 0; }
            public int ResetTimer() { return 0; }
            public int PauseTimer() { return 0; }
            public int ResumeTimer() { return 0; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
        static extern uint GetFileAttributes(string path);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            [PreserveSig] int GetParent(out IShellItem parent);
            [PreserveSig] int GetDisplayName(uint type, out IntPtr name);
            [PreserveSig] int GetAttributes(uint mask, out uint attributes);
            [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
        }

        // Method order and PreserveSig match the SDK vtables, including unused slots.
        [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOperation
        {
            [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
            [PreserveSig] int Unadvise(uint cookie);
            [PreserveSig] int SetOperationFlags(uint flags);
            [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
            [PreserveSig] int SetProgressDialog(IntPtr dialog);
            [PreserveSig] int SetProperties(IntPtr properties);
            [PreserveSig] int SetOwnerWindow(IntPtr owner);
            [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
            [PreserveSig] int ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
            [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
            [PreserveSig] int RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
            [PreserveSig] int MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
            [PreserveSig] int CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
            [PreserveSig] int CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
            [PreserveSig] int DeleteItem(IShellItem item, IFileOperationProgressSink sink);
            [PreserveSig] int DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
            [PreserveSig] int NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, IFileOperationProgressSink sink);
            [PreserveSig] int PerformOperations();
            [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }

        [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileOperationProgressSink
        {
            [PreserveSig] int StartOperations();
            [PreserveSig] int FinishOperations(int hr);
            [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IShellItem created);
            [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IShellItem created);
            [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IShellItem created);
            [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
            [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem created);
            [PreserveSig] int PreNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int hr, IShellItem created);
            [PreserveSig] int UpdateProgress(uint total, uint completed);
            [PreserveSig] int ResetTimer();
            [PreserveSig] int PauseTimer();
            [PreserveSig] int ResumeTimer();
        }
    }
}
