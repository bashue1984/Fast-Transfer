using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FastTransfer
{
    internal sealed class DuplicateCopyEntry
    {
        internal string Path, Keeper;
        internal long Length;
        internal DuplicateCopyFinder.Stamp CandidateStamp, KeeperStamp;
        internal string Digest;
    }

    internal sealed class DuplicateCopyScan
    {
        internal readonly List<DuplicateCopyEntry> Duplicates = new List<DuplicateCopyEntry>();
        internal readonly List<string> Notes = new List<string>();
    }

    internal sealed class DuplicateCopyLease : IDisposable
    {
        internal string[] Paths;
        internal readonly List<FileStream> Handles = new List<FileStream>();
        internal readonly Dictionary<string, DuplicateCopyFinder.Stamp> Expected =
            new Dictionary<string, DuplicateCopyFinder.Stamp>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, string> KeeperPaths =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, DuplicateCopyFinder.Stamp> KeeperExpected =
            new Dictionary<string, DuplicateCopyFinder.Stamp>(StringComparer.OrdinalIgnoreCase);
        internal string LastValidationError { get; private set; }
        bool disposed;

        // Optional last-moment callback for the Shell. This checks path identity
        // against the files whose bytes were compared while write locks are held.
        internal bool ValidatePath(string path)
        {
            LastValidationError = null;
            if (disposed) { LastValidationError = "The duplicate protection handles are closed."; return false; }
            DuplicateCopyFinder.Stamp expected;
            string keeper;
            if (!Expected.TryGetValue(path, out expected) || !KeeperPaths.TryGetValue(path, out keeper))
            { LastValidationError = "The path was not part of the verified duplicate selection: " + path; return false; }
            try
            {
                DuplicateCopyFinder.AssertNoNamedStreams(path, CancellationToken.None);
                DuplicateCopyFinder.AssertNoNamedStreams(keeper, CancellationToken.None);
                if (!DuplicateCopyFinder.CurrentStamp(path).Same(expected) ||
                    !DuplicateCopyFinder.CurrentStamp(keeper).Same(KeeperExpected[keeper]))
                    throw new IOException("The duplicate or retained file changed: " + path);
                return true;
            }
            catch (Exception ex) { LastValidationError = ex.Message; return false; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            for (int i = Handles.Count - 1; i >= 0; i--) Handles[i].Dispose();
            Handles.Clear();
        }
    }

    // Finds named copy variants only. This class never removes or changes files.
    internal static class DuplicateCopyFinder
    {
        const uint Reparse = 0x400, DirectoryFlag = 0x10, NameSurrogate = 0x20000000;
        const int BufferSize = 1024 * 1024;
        static readonly Regex[] Suffixes = {
            new Regex(@"[ _-]*\(\s*conflict[ _-]*(\d+)\s*\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"[ _-]*\[\s*conflict[ _-]*(\d+)\s*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"[ _-]*conflict[ _-]*(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex(@"[ _-]*\(\s*(\d+)\s*\)$", RegexOptions.CultureInvariant),
            new Regex(@"[ _-]*\[\s*(\d+)\s*\]$", RegexOptions.CultureInvariant)
        };

        internal sealed class NameFamily
        {
            internal string Canonical;
            internal int SuffixCount;
            internal decimal Number;
        }
        sealed class Item
        {
            internal string Path, Digest;
            internal NameFamily Family;
            internal Stamp Stamp;
        }

        internal static NameFamily ParseName(string name)
        {
            string value = name;
            int count = 0;
            decimal number = 0;
            bool changed;
            do
            {
                changed = Strip(ref value, ref count, ref number);
                if (changed) continue;
                // Try every extension boundary so copy (1).tar.gz and copy.tar.gz (1)
                // share a family. Only explicit copy suffixes are removed.
                int extensionStart = value.LastIndexOf('.');
                while (extensionStart > 0)
                {
                    string stem = value.Substring(0, extensionStart);
                    if (Strip(ref stem, ref count, ref number))
                    { value = stem + value.Substring(extensionStart); changed = true; break; }
                    extensionStart = value.LastIndexOf('.', extensionStart - 1);
                }
            } while (changed);
            return new NameFamily { Canonical = value, SuffixCount = count, Number = number };
        }

        static bool Strip(ref string value, ref int count, ref decimal number)
        {
            foreach (Regex expression in Suffixes)
            {
                Match match = expression.Match(value);
                if (!match.Success || match.Index == 0) continue;
                string prefix = value.Substring(0, match.Index);
                if (String.IsNullOrWhiteSpace(prefix)) continue;
                decimal parsed;
                if (!Decimal.TryParse(match.Groups[1].Value, out parsed)) parsed = Decimal.MaxValue;
                number = count == 0 ? parsed : Math.Min(number, parsed);
                value = prefix;
                count++;
                return true;
            }
            return false;
        }

        internal static DuplicateCopyScan Scan(string root, bool recursive, Action<string> progress, CancellationToken token)
        {
            root = Normalize(root);
            AssertSafeChain(root);
            if ((File.GetAttributes(root) & FileAttributes.Directory) == 0) throw new IOException("Choose a folder to scan.");
            var result = new DuplicateCopyScan();
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                string folder = pending.Pop();
                if (progress != null) progress("Checking folder: " + folder);
                try
                {
                    AssertSafeChain(folder);
                    var groups = new Dictionary<string, List<Item>>(StringComparer.OrdinalIgnoreCase);
                    foreach (string path in System.IO.Directory.EnumerateFiles(folder))
                    {
                        token.ThrowIfCancellationRequested();
                        var family = ParseName(System.IO.Path.GetFileName(path));
                        List<Item> group;
                        if (!groups.TryGetValue(family.Canonical, out group)) groups[family.Canonical] = group = new List<Item>();
                        group.Add(new Item { Path = path, Family = family });
                    }
                    foreach (var group in groups.Values)
                    {
                        token.ThrowIfCancellationRequested();
                        if (group.Count < 2 || !group.Any(i => i.Family.SuffixCount > 0)) continue;
                        CompareGroup(group, result, progress, token);
                    }
                    if (recursive)
                        foreach (string child in System.IO.Directory.EnumerateDirectories(folder))
                        {
                            token.ThrowIfCancellationRequested();
                            try { AssertSafeChain(child); pending.Push(child); }
                            catch (Exception ex) { if (ex is OperationCanceledException) throw; result.Notes.Add(child + ": " + ex.Message); }
                        }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { result.Notes.Add(folder + ": " + ex.Message); }
            }
            return result;
        }

        static void CompareGroup(List<Item> group, DuplicateCopyScan result, Action<string> progress, CancellationToken token)
        {
            var keepers = new List<Item>();
            foreach (Item item in group.OrderBy(i => i.Family.SuffixCount).ThenBy(i => i.Family.Number)
                .ThenBy(i => System.IO.Path.GetFileName(i.Path), StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Path, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (progress != null) progress("Comparing copy: " + item.Path);
                    using (FileStream candidate = Open(item.Path, false, token))
                    {
                        Stamp initial = ReadStamp(candidate);
                        item.Digest = Hash(candidate, token);
                        if (!ReadStamp(candidate).Same(initial) || !CurrentStamp(item.Path).Same(initial))
                            throw new IOException("The file changed during scanning.");
                        item.Stamp = initial;
                        Item matching = null;
                        if (item.Family.SuffixCount > 0)
                            foreach (Item keeper in keepers)
                            {
                                if (keeper.Stamp.Length != initial.Length || keeper.Digest != item.Digest) continue;
                                using (FileStream retained = Open(keeper.Path, false, token))
                                {
                                    if (!ReadStamp(retained).Same(keeper.Stamp)) continue;
                                    if (EqualBytes(candidate, retained, token) && ReadStamp(candidate).Same(initial) &&
                                        ReadStamp(retained).Same(keeper.Stamp) && CurrentStamp(keeper.Path).Same(keeper.Stamp))
                                    {
                                        AssertNoNamedStreams(item.Path, token);
                                        AssertNoNamedStreams(keeper.Path, token);
                                        matching = keeper; break;
                                    }
                                }
                            }
                        if (matching == null) keepers.Add(item);
                        else if (item.Path.Length >= 260)
                            result.Notes.Add(item.Path + ": retained because this Windows Shell delete action requires a path shorter than 260 characters.");
                        else result.Duplicates.Add(new DuplicateCopyEntry {
                            Path = item.Path, Keeper = matching.Path, Length = initial.Length,
                            CandidateStamp = initial, KeeperStamp = matching.Stamp, Digest = item.Digest
                        });
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { result.Notes.Add(item.Path + ": " + ex.Message); }
            }
        }

        internal static DuplicateCopyLease PrepareRecycle(DuplicateCopyEntry[] entries, CancellationToken token)
        {
            if (entries == null || entries.Length == 0) throw new IOException("Select at least one duplicate copy.");
            var lease = new DuplicateCopyLease();
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keepers = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry == null || !selected.Add(Normalize(entry.Path))) throw new IOException("The duplicate selection contains an invalid or repeated path.");
                }
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    string candidatePath = Normalize(entry.Path), keeperPath = Normalize(entry.Keeper);
                    if (candidatePath.Length >= 260 || selected.Contains(keeperPath)) throw new IOException("A retained copy must not be selected for deletion.");
                    var candidateName = ParseName(System.IO.Path.GetFileName(candidatePath));
                    var keeperName = ParseName(System.IO.Path.GetFileName(keeperPath));
                    if (candidateName.SuffixCount == 0 || !String.Equals(candidateName.Canonical, keeperName.Canonical, StringComparison.OrdinalIgnoreCase) ||
                        !String.Equals(System.IO.Path.GetDirectoryName(candidatePath), System.IO.Path.GetDirectoryName(keeperPath), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The selected files no longer form a named copy pair.");
                    FileStream keeper;
                    if (!keepers.TryGetValue(keeperPath, out keeper))
                    {
                        keeper = Open(keeperPath, false, token); lease.Handles.Add(keeper); keepers.Add(keeperPath, keeper);
                    }
                    FileStream candidate = Open(candidatePath, true, token); lease.Handles.Add(candidate);
                    if (!ReadStamp(candidate).Same(entry.CandidateStamp) || !ReadStamp(keeper).Same(entry.KeeperStamp))
                        throw new IOException("A file changed since the preview. Scan again: " + candidatePath);
                    if (Hash(candidate, token) != entry.Digest || Hash(keeper, token) != entry.Digest || !EqualBytes(candidate, keeper, token))
                        throw new IOException("The files no longer have identical contents: " + candidatePath);
                    AssertNoNamedStreams(candidatePath, token);
                    AssertNoNamedStreams(keeperPath, token);
                    if (!ReadStamp(candidate).Same(entry.CandidateStamp) || !ReadStamp(keeper).Same(entry.KeeperStamp) ||
                        !CurrentStamp(candidatePath).Same(entry.CandidateStamp) || !CurrentStamp(keeperPath).Same(entry.KeeperStamp))
                        throw new IOException("A file changed during the final comparison: " + candidatePath);
                    lease.Expected.Add(candidatePath, entry.CandidateStamp);
                    lease.KeeperPaths.Add(candidatePath, keeperPath);
                    lease.KeeperExpected[keeperPath] = entry.KeeperStamp;
                }
                lease.Paths = entries.Select(e => Normalize(e.Path)).ToArray();
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        static string Hash(FileStream stream, CancellationToken token)
        {
            stream.Position = 0;
            byte[] buffer = new byte[BufferSize];
            using (var hash = SHA256.Create())
            {
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                { token.ThrowIfCancellationRequested(); hash.TransformBlock(buffer, 0, read, buffer, 0); }
                token.ThrowIfCancellationRequested(); hash.TransformFinalBlock(new byte[0], 0, 0);
                return Convert.ToBase64String(hash.Hash);
            }
        }

        static bool EqualBytes(FileStream first, FileStream second, CancellationToken token)
        {
            first.Position = second.Position = 0;
            byte[] a = new byte[BufferSize], b = new byte[BufferSize];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int n = ReadBlock(first, a, token), m = ReadBlock(second, b, token);
                if (n != m) return false;
                if (n == 0) return true;
                for (int i = 0; i < n; i++) if (a[i] != b[i]) return false;
            }
        }

        static int ReadBlock(FileStream stream, byte[] buffer, CancellationToken token)
        {
            int total = 0, read;
            while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) != 0)
            { total += read; token.ThrowIfCancellationRequested(); }
            return total;
        }

        static FileStream Open(string path, bool allowDeletion, CancellationToken token)
        {
            AssertSafeChain(path);
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                allowDeletion ? FileShare.Read | FileShare.Delete : FileShare.Read, BufferSize, FileOptions.SequentialScan);
            try
            {
                Stamp stamp = ReadStamp(stream);
                if ((stamp.Attributes & DirectoryFlag) != 0) throw new IOException("Only files can be offered as duplicate copies.");
                AssertSafeChain(path);
                AssertNoNamedStreams(path, token);
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        internal static Stamp CurrentStamp(string path)
        {
            AssertSafeChain(path);
            using (SafeFileHandle handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                Stamp stamp;
                if (!GetFileInformationByHandle(handle, out stamp)) throw new Win32Exception(Marshal.GetLastWin32Error());
                return stamp;
            }
        }

        static Stamp ReadStamp(FileStream stream)
        {
            Stamp stamp;
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out stamp)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return stamp;
        }

        internal static void AssertNoNamedStreams(string path, CancellationToken token)
        {
            // Main-stream equality does not prove equality of alternate data streams.
            // Retain every file with named streams, including Zone.Identifier.
            token.ThrowIfCancellationRequested();
            AssertSafeChain(path);
            StreamInfo info;
            IntPtr search = FindFirstStreamW(path, 0, out info, 0);
            if (search == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 38) return; // ERROR_HANDLE_EOF: documented no-stream result.
                throw new IOException("Retained because alternate data streams could not be inspected: " +
                    path + " (Windows error " + error + ": " + new Win32Exception(error).Message + ").");
            }
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (!String.Equals(info.Name, "::$DATA", StringComparison.Ordinal))
                        throw new IOException("Retained because the file contains an alternate data stream " + info.Name + ": " + path);
                    if (FindNextStreamW(search, out info)) continue;
                    int error = Marshal.GetLastWin32Error();
                    if (error == 38) break;
                    throw new IOException("Retained because alternate data stream enumeration did not complete: " +
                        path + " (Windows error " + error + ": " + new Win32Exception(error).Message + ").");
                }
            }
            finally { FindClose(search); }
        }

        static string Normalize(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) throw new IOException("A path is missing.");
            string value = input.Replace('/', '\\');
            bool drive = value.Length >= 3 && Char.IsLetter(value[0]) && value[1] == ':' && value[2] == '\\';
            bool unc = value.StartsWith(@"\\", StringComparison.Ordinal);
            if ((!drive && !unc) || value.StartsWith(@"\\?\", StringComparison.Ordinal) || value.StartsWith(@"\\.\", StringComparison.Ordinal))
                throw new IOException("Use an ordinary absolute folder path.");
            int offset = drive ? 3 : 2;
            if (value.IndexOf(':', offset) >= 0 || value.IndexOfAny(new[]{'\0','*','?','"','<','>','|'}) >= 0)
                throw new IOException("The path contains unsupported characters.");
            foreach (string part in value.Substring(offset).Split('\\'))
                if (part == "." || part == ".." || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal))
                    throw new IOException("Use an exact path without dot segments or trailing dots/spaces.");
            string full = System.IO.Path.GetFullPath(value), root = System.IO.Path.GetPathRoot(value);
            return full.Length > root.Length ? full.TrimEnd('\\') : full;
        }

        static void AssertSafeChain(string path)
        {
            // Check from the drive/share outward, before following child paths.
            var chain = new Stack<string>();
            string current = path;
            while (!String.IsNullOrEmpty(current))
            { chain.Push(current); string parent = System.IO.Path.GetDirectoryName(current); if (parent == current) break; current = parent; }
            while (chain.Count > 0)
            {
                current = chain.Pop();
                uint attributes = GetFileAttributesW(current);
                if (attributes == 0xffffffff) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not inspect " + current);
                if ((attributes & Reparse) == 0) continue;
                using (SafeFileHandle handle = CreateFileW(current, 0, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
                {
                    TagInfo tag;
                    if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out tag, (uint)Marshal.SizeOf(typeof(TagInfo))))
                        throw new IOException("Could not inspect a link or cloud path: " + current);
                    if ((tag.Tag & NameSurrogate) != 0) throw new IOException("Symbolic links and junctions are skipped: " + current);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)] internal struct TimeValue { internal uint Low, High; }
        [StructLayout(LayoutKind.Sequential)] internal struct Stamp
        {
            internal uint Attributes;
            internal TimeValue Created, Accessed, Written;
            internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
            internal long Length { get { return ((long)SizeHigh << 32) | SizeLow; } }
            internal bool Same(Stamp other)
            {
                return Volume == other.Volume && IndexHigh == other.IndexHigh && IndexLow == other.IndexLow &&
                    SizeHigh == other.SizeHigh && SizeLow == other.SizeLow && Written.Low == other.Written.Low &&
                    Written.High == other.Written.High && Created.Low == other.Created.Low && Created.High == other.Created.High;
            }
        }
        [StructLayout(LayoutKind.Sequential)] struct TagInfo { internal uint Attributes, Tag; }
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct StreamInfo
        {
            internal long Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=296)] internal string Name;
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern uint GetFileAttributesW(string path);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Stamp information);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out TagInfo information,uint size);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)] static extern IntPtr FindFirstStreamW(string path,int level,out StreamInfo info,uint flags);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)] static extern bool FindNextStreamW(IntPtr search,out StreamInfo info);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool FindClose(IntPtr search);
    }
}
