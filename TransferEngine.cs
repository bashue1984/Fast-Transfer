using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace FastTransfer
{
    public enum ConflictMode { Skip, Replace, KeepBoth }
    public sealed class TransferRequest
    {
        public string[] Sources;
        public string Destination;
        public bool Move;
        public int Workers = 8;
        public ConflictMode Conflict = ConflictMode.Skip;
    }
    public sealed class TransferProgress
    {
        public string Message;
        public long BytesTransferred, TotalBytes;
        public int FilesDone, TotalFiles;
    }
    public sealed class TransferResult
    {
        public int Copied, Moved, Skipped, Failed;
        public bool Cancelled;
        public List<string> Errors = new List<string>();
    }

    // The engine never mirrors, recursively deletes, takes ownership, or changes
    // system/network policy. Cloud hydration is performed by the file provider.
    public static class TransferEngine
    {
        const uint DirectoryAttribute = 0x10, ReparseAttribute = 0x400;
        const uint NameSurrogateTagBit = 0x20000000;
        const uint ShareRead = 1, ShareAll = 7, OpenExisting = 3;
        const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const uint GenericRead = 0x80000000, DeleteAccess = 0x10000;
        const uint ReadAttributes = 0x80;
        const uint MoveReplace = 1, MoveWriteThrough = 8;
        static readonly IntPtr InvalidFind = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)] struct TimeValue { public uint Low, High; }
        [StructLayout(LayoutKind.Sequential)] struct AttributesData
        {
            public uint Attributes;
            public TimeValue Created, Accessed, Written;
            public uint SizeHigh, SizeLow;
            public long Length { get { return ((long)SizeHigh << 32) | SizeLow; } }
            public bool IsDirectory { get { return (Attributes & DirectoryAttribute) != 0; } }
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct FindData
        {
            public uint Attributes;
            public TimeValue Created, Accessed, Written;
            public uint SizeHigh, SizeLow, Tag, Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateName;
        }
        [StructLayout(LayoutKind.Sequential)] struct TagInfo { public uint Attributes, Tag; }
        [StructLayout(LayoutKind.Sequential)] struct FileInfo
        {
            public uint Attributes;
            public TimeValue Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
            public long Length { get { return ((long)SizeHigh << 32) | SizeLow; } }
        }
        [StructLayout(LayoutKind.Sequential)] struct Disposition { [MarshalAs(UnmanagedType.Bool)] public bool Delete; }
        delegate uint CopyProgress(long total, long transferred, long streamSize, long streamTransferred,
            uint streamNumber, uint reason, IntPtr source, IntPtr destination, IntPtr data);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetFileAttributesExW(string path, int level, out AttributesData data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out TagInfo info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref Disposition info, uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileW(string path, out FindData data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextFileW(IntPtr handle, out FindData data);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool FindClose(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateDirectoryW(string path, IntPtr security);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool RemoveDirectoryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFileW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetFileAttributesW(string path, uint attributes);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileExW(string from, string to, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CopyFileExW(string from, string to, CopyProgress progress, IntPtr data,
            [MarshalAs(UnmanagedType.Bool)] ref bool cancelled, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFullPathNameW(string path, uint size, StringBuilder full, IntPtr filePart);

        sealed class Job { public string Source, Target; public long Length; }
        sealed class Folder { public string Source, Target; }
        sealed class RootPlan { public string Source, Target; public bool Directory; }
        sealed class Context
        {
            public TransferRequest Request;
            public CancellationToken Cancellation;
            public Action<TransferProgress> Report;
            public TransferResult Result = new TransferResult();
            public readonly object Sync = new object(), PublishSync = new object();
            public readonly List<Job> Jobs = new List<Job>();
            public readonly List<Folder> Folders = new List<Folder>();
            public readonly HashSet<string> Reservations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> PlannedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public long TotalBytes, Transferred;
            public int TotalFiles, Done;
            public DateTime LastReport = DateTime.MinValue;
            public void Progress(string message, bool force)
            {
                lock (Sync)
                {
                    if (!force && (DateTime.UtcNow - LastReport).TotalMilliseconds < 250) return;
                    LastReport = DateTime.UtcNow;
                    if (Report != null)
                    {
                        try { Report(new TransferProgress { Message = message, BytesTransferred = Math.Min(Transferred, TotalBytes),
                            TotalBytes = TotalBytes, FilesDone = Done, TotalFiles = TotalFiles }); }
                        catch { /* A closing UI must not interrupt file publication or recovery. */ }
                    }
                }
            }
            public void Error(string path, Exception exception)
            {
                string message = path + ": " + exception.Message;
                lock (Sync) { Result.Failed++; Result.Errors.Add(message); }
                Progress("Failed: " + message, true);
            }
        }

        public static TransferResult Run(TransferRequest request, Action<TransferProgress> progress, CancellationToken cancellation)
        {
            if (request == null) throw new ArgumentNullException("request");
            if (request.Sources == null || request.Sources.Length == 0) throw new ArgumentException("Add at least one source file or folder.");
            if (request.Workers < 1 || request.Workers > 32) throw new ArgumentException("Parallel transfers must be between 1 and 32.");
            if (!Enum.IsDefined(typeof(ConflictMode), request.Conflict)) throw new ArgumentException("Unknown existing-file choice.");
            string destination = Normalize(request.Destination);
            List<string> sources = new List<string>();
            List<RootPlan> roots = new List<RootPlan>();
            HashSet<string> rootTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string input in request.Sources)
            {
                string source = Normalize(input);
                if (Leaf(source).Length == 0) throw new ArgumentException("Select a file or folder, not an entire drive or share: " + source);
                foreach (string old in sources)
                    if (Equal(source, old) || Within(source, old) || Within(old, source))
                        throw new ArgumentException("Sources overlap. Select each folder tree only once: " + source);
                AttributesData info = Stat(source);
                AssertSafeChain(source);
                if (info.IsDirectory && (Equal(destination, source) || Within(destination, source)))
                    throw new ArgumentException("The destination cannot be inside a source folder: " + source);
                sources.Add(source);
            }
            AssertSafeChain(destination);
            AttributesData destinationInfo;
            if (TryStat(destination, out destinationInfo) && !destinationInfo.IsDirectory)
                throw new ArgumentException("The destination is a file, not a folder: " + destination);
            Context context = new Context { Request = request, Report = progress, Cancellation = cancellation };
            // Resolve every selected root before creating folders or moving anything.
            // No output tree may contain or sit inside another selected source.
            foreach (string source in sources)
            {
                AttributesData sourceInfo = Stat(source), targetInfo;
                string target = Join(destination, Leaf(source));
                bool targetExists = TryStat(target, out targetInfo);
                if (request.Conflict == ConflictMode.KeepBoth && (targetExists || rootTargets.Contains(target)))
                    target = UniqueName(context, target, sourceInfo.IsDirectory, rootTargets);
                else if (rootTargets.Contains(target))
                    throw new ArgumentException("Two selected sources have the same destination name. Choose Keep both or transfer them separately: " + target);
                foreach (string selected in sources)
                    if (Equal(target, selected) || Within(target, selected) || Within(selected, target))
                        throw new ArgumentException("A planned destination overlaps a selected source. Choose another destination or Keep both: " + target);
                rootTargets.Add(target);
                roots.Add(new RootPlan { Source = source, Target = target, Directory = sourceInfo.IsDirectory });
            }
            try
            {
                cancellation.ThrowIfCancellationRequested();
                EnsureDirectory(destination);
                foreach (RootPlan root in roots)
                {
                    cancellation.ThrowIfCancellationRequested();
                    try { PlanRoot(context, root.Source, root.Target); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) { context.Error(root.Source, error); }
                }
                context.Progress("Transferring " + context.Jobs.Count + " files with " + request.Workers + " workers; no rate limit.", true);
                Parallel.ForEach(context.Jobs, new ParallelOptions { MaxDegreeOfParallelism = request.Workers }, delegate(Job job)
                {
                    if (cancellation.IsCancellationRequested) return;
                    try { TransferFile(context, job); }
                    catch (OperationCanceledException) { lock (context.Sync) context.Result.Cancelled = true; }
                    catch (Exception error) { context.Error(job.Source, error); }
                    finally { lock (context.Sync) context.Done++; context.Progress("Processed: " + job.Source, false); }
                });
                if (request.Move && !cancellation.IsCancellationRequested)
                {
                    // Remove only empty source directories. A skipped, failed, newly
                    // added, or cancelled file keeps its containing source folder.
                    for (int i = context.Folders.Count - 1; i >= 0; i--)
                    {
                        Folder folder = context.Folders[i];
                        try
                        {
                            AssertSafeChain(folder.Source);
                            if (!RemoveDirectoryW(Native(folder.Source)))
                            {
                                int code = Marshal.GetLastWin32Error();
                                if (code != 145 && code != 2 && code != 3) throw WinError(code, "Could not remove empty source folder");
                            }
                        }
                        catch (Exception error) { context.Error(folder.Source, error); }
                    }
                }
            }
            catch (OperationCanceledException) { context.Result.Cancelled = true; }
            catch (Exception error) { context.Error(destination, error); }
            if (cancellation.IsCancellationRequested) context.Result.Cancelled = true;
            context.Progress(context.Result.Cancelled ? "Cancelled. Completed transfers remain; unfinished sources are retained."
                : (context.Result.Failed == 0 ? "Transfer complete." : "Transfer finished with errors. See the error list; affected sources were retained."), true);
            return context.Result;
        }

        static void PlanRoot(Context context, string source, string target)
        {
            AttributesData sourceInfo = Stat(source), targetInfo;
            if (!sourceInfo.IsDirectory)
            {
                AddJob(context, source, target, sourceInfo.Length);
                return;
            }
            bool exists = TryStat(target, out targetInfo);
            if (exists && !targetInfo.IsDirectory) throw new IOException("A file occupies the target folder name: " + target);
            if (Equal(source, target)) throw new IOException("Source and target are the same folder.");
            AssertSafeChain(target);
            // A same-volume rename moves the complete tree without reading its
            // contents or following links within it. It never replaces a directory.
            if (context.Request.Move && !TryStat(target, out targetInfo) && Equal(VolumeRoot(source), VolumeRoot(target)))
            {
                context.Cancellation.ThrowIfCancellationRequested();
                if (MoveFileExW(Native(source), Native(target), MoveWriteThrough))
                {
                    lock (context.Sync) { context.Result.Moved++; context.TotalFiles++; context.Done++; }
                    context.Progress("Moved folder without recopying: " + target, true);
                    return;
                }
                // Filesystems/providers can reject a fast rename. A normal copy
                // followed by verified source removal is the supported fallback.
            }
            Stack<Folder> pending = new Stack<Folder>();
            pending.Push(new Folder { Source = source, Target = target });
            while (pending.Count != 0)
            {
                context.Cancellation.ThrowIfCancellationRequested();
                Folder folder = pending.Pop();
                try
                {
                    AssertSafeChain(folder.Source);
                    EnsureDirectory(folder.Target);
                    context.Folders.Add(folder);
                    foreach (FindData item in Enumerate(folder.Source))
                    {
                        context.Cancellation.ThrowIfCancellationRequested();
                        string childSource = Join(folder.Source, item.Name), childTarget = Join(folder.Target, item.Name);
                        if ((item.Attributes & ReparseAttribute) != 0 && (item.Tag & NameSurrogateTagBit) != 0)
                        {
                            context.Error(childSource, new IOException("Symbolic links and junctions are not followed. The original link was retained."));
                            continue;
                        }
                        if ((item.Attributes & DirectoryAttribute) != 0) pending.Push(new Folder { Source = childSource, Target = childTarget });
                        else AddJob(context, childSource, childTarget, ((long)item.SizeHigh << 32) | item.SizeLow);
                    }
                    context.Progress("Scanning: " + folder.Source, false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { context.Error(folder.Source, error); }
            }
        }
        static void AddJob(Context context, string source, string target, long length)
        {
            if (!context.PlannedTargets.Add(target))
                throw new IOException("Two source files have the same planned target. The additional source was retained: " + target);
            context.Jobs.Add(new Job { Source = source, Target = target, Length = length });
            context.TotalFiles++;
            context.TotalBytes += length;
        }

        static void TransferFile(Context context, Job job)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            AssertSafeChain(job.Source);
            EnsureDirectory(Parent(job.Target));
            string target = job.Target;
            lock (context.PublishSync)
            {
                AttributesData existing;
                bool exists = TryStat(target, out existing) || context.Reservations.Contains(target);
                if (exists && context.Request.Conflict == ConflictMode.Skip)
                {
                    lock (context.Sync) context.Result.Skipped++;
                    context.Progress("Skipped existing target: " + target, true);
                    return;
                }
                if (exists && context.Request.Conflict == ConflictMode.KeepBoth) target = UniqueName(context, target, false);
                else if (exists && existing.IsDirectory) throw new IOException("A folder occupies the target file name: " + target);
                else if (context.Reservations.Contains(target))
                    throw new IOException("Two selected sources resolve to the same target; the second was retained: " + target);
                if (Equal(job.Source, target)) throw new IOException("The source and destination are the same file.");
                AssertSafeChain(target);
                context.Reservations.Add(target);
            }
            string temporary = null;
            try
            {
                context.Cancellation.ThrowIfCancellationRequested();
                if (context.Request.Move && Equal(VolumeRoot(job.Source), VolumeRoot(target)))
                {
                    lock (context.PublishSync)
                    {
                        context.Cancellation.ThrowIfCancellationRequested();
                        AssertSafeChain(job.Source);
                        AssertSafeChain(target);
                        if (MoveFileExW(Native(job.Source), Native(target), MoveWriteThrough | (context.Request.Conflict == ConflictMode.Replace ? MoveReplace : 0)))
                        {
                            lock (context.Sync) { context.Result.Moved++; context.Transferred += job.Length; }
                            context.Progress("Moved without recopying: " + target, false);
                            return;
                        }
                    }
                }
                temporary = Join(Parent(target), ".fasttransfer-" + Guid.NewGuid().ToString("N") + ".partial");
                FileInfo sourceSnapshot;
                // Holding a shared-read handle prevents other writers from changing
                // the source while CopyFileEx reads it. No write sharing is granted.
                using (SafeFileHandle sourceGuard = CreateFileW(Native(job.Source), GenericRead, ShareRead, IntPtr.Zero,
                    OpenExisting, 0x08000000, IntPtr.Zero))
                {
                    if (sourceGuard.IsInvalid) throw WinError(Marshal.GetLastWin32Error(), "Could not open source consistently; close any program modifying it");
                    sourceSnapshot = HandleInfo(sourceGuard);
                    long last = 0;
                    CopyProgress callback = delegate(long total, long transferred, long streamSize, long streamTransferred,
                        uint streamNumber, uint reason, IntPtr from, IntPtr to, IntPtr data)
                    {
                        if (context.Cancellation.IsCancellationRequested) return 1; // PROGRESS_CANCEL deletes partial copy.
                        long current = Math.Min(transferred, job.Length), delta = current - last;
                        if (delta > 0) { Interlocked.Add(ref context.Transferred, delta); last = current; }
                        context.Progress("Copying: " + job.Source, false);
                        return 0;
                    };
                    bool cancelled = false;
                    uint flags = 1; // COPY_FILE_FAIL_IF_EXISTS protects the unique staging file.
                    if (job.Length >= 64L * 1024 * 1024) flags |= 0x1000; // Large-file unbuffered I/O.
                    if (!CopyFileExW(Native(job.Source), Native(temporary), callback, IntPtr.Zero, ref cancelled, flags))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (context.Cancellation.IsCancellationRequested) throw new OperationCanceledException();
                        throw WinError(error, "Windows could not copy the file");
                    }
                    if (Stat(temporary).Length != sourceSnapshot.Length || !SameSnapshot(sourceSnapshot, HandleInfo(sourceGuard)))
                        throw new IOException("Copy verification failed; the source was retained.");
                    context.Cancellation.ThrowIfCancellationRequested();
                    lock (context.PublishSync)
                    {
                        AssertSafeChain(target);
                        context.Cancellation.ThrowIfCancellationRequested();
                        uint moveFlags = MoveWriteThrough | (context.Request.Conflict == ConflictMode.Replace ? MoveReplace : 0);
                        if (!MoveFileExW(Native(temporary), Native(target), moveFlags))
                            throw WinError(Marshal.GetLastWin32Error(), "Could not publish the completed copy; the source was retained");
                        temporary = null;
                    }
                }
                if (context.Request.Move)
                {
                    if (context.Cancellation.IsCancellationRequested)
                    {
                        lock (context.Sync) context.Result.Copied++;
                        throw new OperationCanceledException();
                    }
                    try { DeleteVerifiedSource(job.Source, sourceSnapshot); }
                    catch
                    {
                        lock (context.Sync) context.Result.Copied++;
                        throw;
                    }
                    lock (context.Sync) context.Result.Moved++;
                }
                else lock (context.Sync) context.Result.Copied++;
                context.Progress((context.Request.Move ? "Moved: " : "Copied: ") + target, false);
            }
            finally
            {
                if (temporary != null)
                {
                    try { RemoveOwnTemporary(temporary); }
                    catch (Exception error) { context.Error(temporary, error); }
                }
                lock (context.PublishSync) context.Reservations.Remove(target);
            }
        }
        static void DeleteVerifiedSource(string source, FileInfo snapshot)
        {
            AssertSafeChain(source);
            using (SafeFileHandle handle = CreateFileW(Native(source), ReadAttributes | DeleteAccess, ShareRead,
                IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw WinError(Marshal.GetLastWin32Error(), "The copy is complete, but the source could not be removed");
                if (!SameSnapshot(snapshot, HandleInfo(handle)))
                    throw new IOException("The source changed after copying, so it was not removed. The completed destination copy remains.");
                Disposition disposition = new Disposition { Delete = true };
                if (!SetFileInformationByHandle(handle, 4, ref disposition, (uint)Marshal.SizeOf(typeof(Disposition))))
                    throw WinError(Marshal.GetLastWin32Error(), "The copy is complete, but Windows refused source removal");
            }
        }
        static bool SameSnapshot(FileInfo a, FileInfo b)
        {
            return a.Volume == b.Volume && a.IndexHigh == b.IndexHigh && a.IndexLow == b.IndexLow &&
                a.SizeHigh == b.SizeHigh && a.SizeLow == b.SizeLow && a.Written.High == b.Written.High && a.Written.Low == b.Written.Low;
        }
        static FileInfo HandleInfo(SafeFileHandle handle)
        {
            FileInfo info;
            if (!GetFileInformationByHandle(handle, out info)) throw WinError(Marshal.GetLastWin32Error(), "Could not verify source metadata");
            return info;
        }
        static void RemoveOwnTemporary(string path)
        {
            AttributesData info;
            if (!TryStat(path, out info)) return;
            if ((info.Attributes & 1) != 0 && !SetFileAttributesW(Native(path), info.Attributes & ~1u))
                throw WinError(Marshal.GetLastWin32Error(), "Could not clear the temporary copy's read-only attribute");
            if (!DeleteFileW(Native(path))) throw WinError(Marshal.GetLastWin32Error(), "Could not remove incomplete temporary copy; remove this exact file manually");
        }
        static string UniqueName(Context context, string desired, bool directory)
        {
            return UniqueName(context, desired, directory, null);
        }
        static string UniqueName(Context context, string desired, bool directory, HashSet<string> extraReserved)
        {
            string parent = Parent(desired), name = Leaf(desired), extension = "";
            if (!directory)
            {
                int dot = name.LastIndexOf('.');
                if (dot > 0) { extension = name.Substring(dot); name = name.Substring(0, dot); }
            }
            for (int number = 2; number < 1000000; number++)
            {
                string candidate = Join(parent, name + " (" + number + ")" + extension);
                AttributesData unused;
                if (!TryStat(candidate, out unused) && !context.Reservations.Contains(candidate) &&
                    !context.PlannedTargets.Contains(candidate) && (extraReserved == null || !extraReserved.Contains(candidate))) return candidate;
            }
            throw new IOException("Could not find a free destination name: " + desired);
        }
        static IEnumerable<FindData> Enumerate(string folder)
        {
            FindData data;
            IntPtr handle = FindFirstFileW(Native(Join(folder, "*")), out data);
            if (handle == InvalidFind)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2) yield break;
                throw WinError(error, "Could not list source folder");
            }
            try
            {
                do { if (data.Name != "." && data.Name != "..") yield return data; }
                while (FindNextFileW(handle, out data));
                int error = Marshal.GetLastWin32Error();
                if (error != 18) throw WinError(error, "Could not finish listing source folder");
            }
            finally { FindClose(handle); }
        }
        static void EnsureDirectory(string path)
        {
            Stack<string> missing = new Stack<string>();
            string current = path;
            AttributesData data;
            while (!TryStat(current, out data))
            {
                missing.Push(current);
                string parent = Parent(current);
                if (Equal(parent, current)) throw new IOException("The destination drive or share is unavailable: " + path);
                current = parent;
            }
            if (!data.IsDirectory) throw new IOException("A file occupies a required folder path: " + current);
            AssertSafeChain(current);
            while (missing.Count != 0)
            {
                current = missing.Pop();
                if (!CreateDirectoryW(Native(current), IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 183) throw WinError(error, "Could not create destination folder: " + current);
                }
                AttributesData created = Stat(current);
                if (!created.IsDirectory) throw new IOException("A file appeared at a required folder path: " + current);
                AssertSafeChain(current);
            }
        }
        static void AssertSafeChain(string path)
        {
            for (string current = path; ; current = Parent(current))
            {
                AttributesData data;
                if (TryStat(current, out data) && (data.Attributes & ReparseAttribute) != 0)
                {
                    using (SafeFileHandle handle = CreateFileW(Native(current), 0, ShareAll, IntPtr.Zero,
                        OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero))
                    {
                        if (handle.IsInvalid) throw WinError(Marshal.GetLastWin32Error(), "Could not inspect reparse path: " + current);
                        TagInfo tag;
                        if (!GetFileInformationByHandleEx(handle, 9, out tag, (uint)Marshal.SizeOf(typeof(TagInfo))))
                            throw WinError(Marshal.GetLastWin32Error(), "Could not inspect reparse tag: " + current);
                        if ((tag.Tag & NameSurrogateTagBit) != 0)
                            throw new IOException("Symbolic links and junctions are not followed: " + current);
                    }
                }
                if (Equal(current, Parent(current))) break;
            }
        }
        static AttributesData Stat(string path)
        {
            AttributesData data;
            if (!TryStat(path, out data)) throw new FileNotFoundException("File or folder does not exist.", path);
            return data;
        }
        static bool TryStat(string path, out AttributesData data)
        {
            if (GetFileAttributesExW(Native(path), 0, out data)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == 2 || error == 3) return false;
            throw WinError(error, "Could not inspect " + path);
        }
        static string Normalize(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("A source or destination path is empty.");
            path = path.Trim().Trim('"').Replace('/', '\\');
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path.Substring(8);
            else if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase)) path = path.Substring(4);
            if (path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
                !(path.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length >= 3 && Char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\')))
                throw new ArgumentException("Use an absolute drive or network-share path: " + path);
            for (int i = 0; i < path.Length; i++)
                if (path[i] < 32 || "<>|\"*?".IndexOf(path[i]) >= 0 || (path[i] == ':' && i != 1))
                    throw new ArgumentException("Unsupported path character or alternate data-stream path: " + path);
            StringBuilder buffer = new StringBuilder(32768);
            uint length = GetFullPathNameW(path, (uint)buffer.Capacity, buffer, IntPtr.Zero);
            if (length == 0 || length >= buffer.Capacity) throw new ArgumentException("Windows could not resolve the complete path: " + path);
            string full = buffer.ToString();
            string root = VolumeRoot(full);
            return full.Length > root.Length ? full.TrimEnd('\\') : root;
        }
        static string Native(string path) { return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path; }
        static string VolumeRoot(string path)
        {
            if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return path.Substring(0, 3);
            int serverEnd = path.IndexOf('\\', 2);
            if (serverEnd < 3) throw new ArgumentException("A network path must include its share.");
            int shareEnd = path.IndexOf('\\', serverEnd + 1);
            if (shareEnd == serverEnd + 1 || serverEnd + 1 == path.Length) throw new ArgumentException("A network path must include its share.");
            return shareEnd < 0 ? path : path.Substring(0, shareEnd);
        }
        static string Parent(string path)
        {
            string root = VolumeRoot(path);
            if (path.Length <= root.Length) return root;
            int slash = path.LastIndexOf('\\');
            return slash < root.Length ? root : path.Substring(0, slash);
        }
        static string Leaf(string path)
        {
            if (path.Length <= VolumeRoot(path).Length) return "";
            return path.Substring(path.LastIndexOf('\\') + 1);
        }
        static string Join(string a, string b) { return a.TrimEnd('\\') + "\\" + b; }
        static bool Equal(string a, string b) { return String.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        static bool Within(string path, string parent) { return path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }
        static IOException WinError(int code, string context) { return new IOException(context + ": " + new Win32Exception(code).Message + " (Windows error " + code + ")"); }
    }
}
