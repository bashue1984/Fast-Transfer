using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FastTransfer
{
    internal static class DuplicateCopyChecks
    {
        static string root;
        static readonly List<string> files = new List<string>();
        static readonly List<string> folders = new List<string>();
        static int passed;

        static int Main()
        {
            root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "duplicate-copy-check-fixture"));
            if (Directory.Exists(root)) { Console.Error.WriteLine("Fixture already exists; refusing to overwrite: " + root); return 2; }
            try
            {
                Directory.CreateDirectory(root); folders.Add(root);
                Run();
                Console.WriteLine(passed + " duplicate-copy assertions passed. No Shell deletion was invoked.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally
            {
                foreach (string path in files)
                {
                    if (!Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("Fixture cleanup escaped its root.");
                    if (File.Exists(path)) File.Delete(path);
                }
                foreach (string path in folders.OrderByDescending(p => p.Length))
                {
                    string full = Path.GetFullPath(path);
                    if (full != root && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("Fixture cleanup escaped its root.");
                    if (Directory.Exists(full)) Directory.Delete(full, false);
                }
            }
        }

        static void Run()
        {
            string standard = Folder("names");
            string original = Put(standard, "song.txt", "same content");
            string[] names = { "song-conflict1.txt", "song(conflict2).txt", "song (conflict 3).txt", "song_conflict_4.txt", "songconflict5.txt", "song [conflict-6].txt", "song (1).txt", "song [2].txt", "song.txt (3)", "song (4).txt (5)", "song (6) (7).txt", "song-CONFLICT8.txt" };
            foreach (string name in names) Put(standard, name, "same content");
            var found = Scan(standard);
            Assert(found.Duplicates.Count == names.Length, "all supported conflict and numbered formats found");
            foreach (string name in names) Assert(found.Duplicates.Any(e => e.Path == Path.Combine(standard, name) && e.Keeper == original), "original retained for " + name);
            Assert(found.Duplicates.All(e => e.Path != original), "plain original never selected");
            Assert(found.Notes.Count == 0, "ordinary scan has no unexplained errors");

            string distinct = Folder("different-content");
            Put(distinct, "doc.txt", "AAAA");
            Put(distinct, "doc (1).txt", "BBBB");
            Put(distinct, "doc (2).txt", "AAAA-longer");
            Assert(Scan(distinct).Duplicates.Count == 0, "same-size and different-size content are retained");
            Put(distinct, "doc (3).txt", "BBBB");
            var distinctFound = Scan(distinct);
            Assert(distinctFound.Duplicates.Count == 1 && Path.GetFileName(distinctFound.Duplicates[0].Keeper) == "doc (1).txt", "each content group retains a copy when original differs");

            string variants = Folder("variants-only");
            Put(variants, "file (9).bin", "payload");
            string variantKeeper = Put(variants, "file (2).bin", "payload");
            Put(variants, "file (4).bin", "payload");
            var variantFound = Scan(variants);
            Assert(variantFound.Duplicates.Count == 2 && variantFound.Duplicates.All(e => e.Keeper == variantKeeper), "lowest numbered copy kept when original is absent");

            string versions = Folder("real-versions");
            Put(versions, "app.exe", "same");
            Put(versions, "app-1.exe", "same");
            Put(versions, "app_2.exe", "same");
            Put(versions, "app3.exe", "same");
            Put(versions, "app v4.exe", "same");
            Assert(Scan(versions).Duplicates.Count == 0, "bare integer version names are preserved");

            string nested = Folder("nested");
            Put(nested, "cross.txt", "same");
            string child = Folder("nested\\child");
            Put(child, "cross (1).txt", "same");
            Put(child, "inside.txt", "nested");
            Put(child, "inside (1).txt", "nested");
            Assert(Scan(nested).Duplicates.Count == 0, "nonrecursive scan leaves child files alone");
            var recursive = DuplicateCopyFinder.Scan(nested, true, null, CancellationToken.None);
            Assert(recursive.Duplicates.Count == 1 && Path.GetFileName(recursive.Duplicates[0].Path) == "inside (1).txt", "recursive scan groups only sibling files");

            string empty = Folder("empty-files");
            Put(empty, "empty.dat", ""); Put(empty, "empty (1).dat", "");
            Assert(Scan(empty).Duplicates.Count == 1, "empty duplicates compare correctly");
            string unicode = Folder("unicode");
            Put(unicode, "musique é音.txt", "abc"); Put(unicode, "musique é音 (1).txt", "abc");
            Assert(Scan(unicode).Duplicates.Count == 1, "Unicode names compare correctly");

            string compound = Folder("compound-extensions");
            string compoundOriginal = Put(compound, "archive.tar.gz", "archive");
            Put(compound, "archive (1).tar.gz", "archive");
            Put(compound, "archive-conflict2.tar.gz", "archive");
            Put(compound, "archive.tar (3).gz", "archive");
            var compoundFound = Scan(compound);
            Assert(compoundFound.Duplicates.Count == 3 && compoundFound.Duplicates.All(e => e.Keeper == compoundOriginal), "copy markers before compound extensions retain original");

            string streamsSame = Folder("streams-same-data");
            Put(streamsSame, "file.txt", "data");
            string streamsSameCopy = Put(streamsSame, "file (1).txt", "data");
            WriteNamedStream(streamsSameCopy);
            var streamsSameFound = Scan(streamsSame);
            Assert(streamsSameFound.Duplicates.Count == 0 && streamsSameFound.Notes.Count > 0, "matching main data with a named stream retained and reported");
            string streamsDifferent = Folder("streams-different-data");
            Put(streamsDifferent, "file.txt", "AAAA");
            string streamsDifferentCopy = Put(streamsDifferent, "file (1).txt", "BBBB");
            WriteNamedStream(streamsDifferentCopy);
            Assert(Scan(streamsDifferent).Duplicates.Count == 0, "different main data with a named stream retained");
            string streamsKeeper = Folder("streams-keeper");
            string streamsKeeperPath = Put(streamsKeeper, "file.txt", "data");
            Put(streamsKeeper, "file (1).txt", "data");
            WriteNamedStream(streamsKeeperPath);
            Assert(Scan(streamsKeeper).Duplicates.Count == 0, "keeper with named stream excluded from pairs");

            string streamsAfter = Folder("streams-after-preview");
            Put(streamsAfter, "file.txt", "data");
            string streamsAfterPath = Put(streamsAfter, "file (1).txt", "data");
            var streamsAfterEntries = Scan(streamsAfter).Duplicates.ToArray();
            WriteNamedStream(streamsAfterPath);
            Assert(PrepareRejected(streamsAfterEntries), "candidate named stream added after preview blocks preparation");
            string streamsKeeperAfter = Folder("streams-keeper-after-preview");
            string streamsKeeperAfterPath = Put(streamsKeeperAfter, "file.txt", "data");
            Put(streamsKeeperAfter, "file (1).txt", "data");
            var streamsKeeperAfterEntries = Scan(streamsKeeperAfter).Duplicates.ToArray();
            WriteNamedStream(streamsKeeperAfterPath);
            Assert(PrepareRejected(streamsKeeperAfterEntries), "keeper named stream added after preview blocks preparation");

            string streamsDuringLease = Folder("streams-during-lease");
            Put(streamsDuringLease, "file.txt", "data");
            string streamsDuringLeasePath = Put(streamsDuringLease, "file (1).txt", "data");
            var streamsDuringLeaseEntries = Scan(streamsDuringLease).Duplicates.ToArray();
            using (var streamLease = DuplicateCopyFinder.PrepareRecycle(streamsDuringLeaseEntries, CancellationToken.None))
            {
                bool streamWriteBlocked = false;
                try { WriteNamedStream(streamsDuringLeasePath); }
                catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 32) throw; streamWriteBlocked = true; }
                Assert(streamWriteBlocked || !streamLease.ValidatePath(streamsDuringLeasePath), "named stream added during lease is blocked or rejected by final validation");
                Console.WriteLine(streamWriteBlocked ? "INFO stream write was blocked by Windows sharing." : "INFO final ValidatePath rejected the new named stream.");
            }

            using (var lease = DuplicateCopyFinder.PrepareRecycle(found.Duplicates.ToArray(), CancellationToken.None))
            {
                Assert(lease.Paths.Length == names.Length, "lease returns exact selected candidates");
                Assert(lease.Paths.All(lease.ValidatePath), "lease validates unchanged candidate identities");
                Assert(!lease.ValidatePath(original), "keeper is not an authorized candidate");
                Assert(WriteBlocked(original), "keeper protected against writes");
                Assert(WriteBlocked(found.Duplicates[0].Path), "candidate protected against writes");
                Assert(DeleteAccessBlocked(original), "keeper protected against DELETE access");
            }
            using (var writable = new FileStream(original, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                Assert(writable.CanWrite, "lease releases locks after disposal");

            string changed = Folder("changed-keeper");
            string changedKeeper = Put(changed, "file.txt", "AAAA"); Put(changed, "file (1).txt", "AAAA");
            var changedEntries = Scan(changed).Duplicates.ToArray();
            DateTime priorTime = File.GetLastWriteTimeUtc(changedKeeper);
            File.WriteAllText(changedKeeper, "BBBB"); File.SetLastWriteTimeUtc(changedKeeper, priorTime);
            Assert(PrepareRejected(changedEntries), "same-size keeper modification rejected even with restored timestamp");

            string changedCandidate = Folder("changed-candidate");
            Put(changedCandidate, "file.txt", "AAAA"); string changedPath = Put(changedCandidate, "file (1).txt", "AAAA");
            var changedCandidateEntries = Scan(changedCandidate).Duplicates.ToArray();
            File.WriteAllText(changedPath, "changed");
            Assert(PrepareRejected(changedCandidateEntries), "changed candidate rejected");

            string missing = Folder("missing-keeper");
            string missingKeeper = Put(missing, "file.txt", "data"); Put(missing, "file (1).txt", "data");
            var missingEntries = Scan(missing).Duplicates.ToArray();
            File.Delete(missingKeeper);
            Assert(PrepareRejected(missingEntries), "missing keeper rejected");
            string missingCandidate = Folder("missing-candidate");
            Put(missingCandidate, "file.txt", "data"); string missingCopy = Put(missingCandidate, "file (1).txt", "data");
            var missingCandidateEntries = Scan(missingCandidate).Duplicates.ToArray();
            File.Delete(missingCopy);
            Assert(PrepareRejected(missingCandidateEntries), "missing candidate rejected");

            var first = found.Duplicates[0];
            Assert(PrepareRejected(new[] { first, first }), "repeated selected path rejected");
            Assert(PrepareRejected(new DuplicateCopyEntry[0]), "empty selection rejected");
            var originalAsCandidate = new DuplicateCopyEntry { Path = first.Keeper, Keeper = first.Path, Length = first.Length, CandidateStamp = first.KeeperStamp, KeeperStamp = first.CandidateStamp, Digest = first.Digest };
            Assert(PrepareRejected(new[] { originalAsCandidate }), "unmarked original cannot be selected for recycling");

            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                bool thrown = false;
                try { DuplicateCopyFinder.Scan(standard, true, null, cancelled.Token); }
                catch (OperationCanceledException) { thrown = true; }
                Assert(thrown, "pre-cancelled scan stops");
                thrown = false;
                try { using (DuplicateCopyFinder.PrepareRecycle(new[] { first }, cancelled.Token)) { } }
                catch (OperationCanceledException) { thrown = true; }
                Assert(thrown, "pre-cancelled preparation stops");
            }
            using (var during = new CancellationTokenSource())
            {
                bool thrown = false;
                try { DuplicateCopyFinder.Scan(standard, true, message => { if (message.StartsWith("Comparing")) during.Cancel(); }, during.Token); }
                catch (OperationCanceledException) { thrown = true; }
                Assert(thrown, "cancellation during comparison stops");
            }
        }

        static string Folder(string name)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(path); folders.Add(path); return path;
        }
        static string Put(string folder, string name, string contents)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, contents); files.Add(path); return path;
        }
        static DuplicateCopyScan Scan(string folder) { return DuplicateCopyFinder.Scan(folder, false, null, CancellationToken.None); }
        static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("FAILED: " + message);
            passed++; Console.WriteLine("PASS " + message);
        }
        static bool PrepareRejected(DuplicateCopyEntry[] entries)
        {
            try { using (DuplicateCopyFinder.PrepareRecycle(entries, CancellationToken.None)) { } return false; }
            catch (IOException) { return true; }
            catch (System.ComponentModel.Win32Exception) { return true; }
        }
        static bool WriteBlocked(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) { } return false; }
            catch (IOException) { return true; }
        }
        static bool DeleteAccessBlocked(string path)
        {
            using (var handle = CreateFile(path, 0x00010000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
                return handle.IsInvalid && Marshal.GetLastWin32Error() == 32;
        }
        static void WriteNamedStream(string path)
        {
            using (var handle = CreateFile(path + ":extra", 0x40000000, 7, IntPtr.Zero, 2, 0, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                using (var stream = new FileStream(handle, FileAccess.Write))
                {
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes("Extra data that must be preserved.");
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    }
}
