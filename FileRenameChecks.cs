using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace FastTransfer
{
    // Compile with FileRenameEngine.cs and DuplicateCopyFinder.cs as a separate console program.
    internal static class FileRenameChecks
    {
        static readonly HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly List<string> folders = new List<string>();
        static readonly string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rename-check-" + Guid.NewGuid().ToString("N"));
        static int passed;

        static int Main()
        {
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Fixture already exists.");
            Directory.CreateDirectory(root);
            folders.Add(root);
            try
            {
                CheckPreview();
                CheckRenames();
                CheckConflicts();
                CheckCancellation();
                Console.WriteLine("PASS: " + passed + " file renamer checks on temporary fixtures.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failure after " + passed + " checks: " + ex);
                return 1;
            }
            finally
            {
                // Only clean up paths explicitly owned by these tests. Never recurse into other paths.
                foreach (string path in files)
                {
                    EnsureInside(path);
                    if (File.Exists(path)) File.Delete(path);
                }
                foreach (string folder in folders.OrderByDescending(p => p.Length))
                {
                    if (folder != root) EnsureInside(folder);
                    Directory.Delete(folder, false);
                }
            }
        }

        static void CheckPreview()
        {
            string folder = Folder(root, "titles");
            var titles = new Dictionary<string, string> {
                { "jungle book the.mp3", "the jungle book.mp3" },
                { "Wind in the Willows, The.MP3", "The Wind in the Willows.MP3" },
                { "Song, tHE.flac", "tHE Song.flac" },
                { "01 - jungle book the.mp3", "01 - the jungle book.mp3" },
                { "02 trail the.wav", "02 the trail.wav" },
                { "Caf\u00e9 \u97f3 The.txt", "The Caf\u00e9 \u97f3.txt" },
                { "Volume 1.2 the.OGG", "the Volume 1.2.OGG" },
                { "Diary the", "the Diary" }
            };
            foreach (string name in titles.Keys) Put(folder, name);
            string[] ignored = { "Breathe.mp3", "The.mp3", "The Tree House.mp3", "The song.m4a",
                "Irving theater.mp3", "Swathe.mp3", "Dawn A.flac", "Apple, An.FLAC", "the middle of the story.mp3" };
            foreach (string name in ignored) Put(folder, name);
            string nested = Folder(folder, "Album the");
            string child = Put(nested, "Sonata the.wav");
            var preview = Preview(folder);
            Require(preview.Notes.Count == 0, "No read errors in ordinary preview", preview.Notes);
            foreach (var expected in titles)
            {
                string full = Path.Combine(folder, expected.Key);
                Require(preview.Entries.Any(e => e.Source == full && e.Target == Path.Combine(folder, expected.Value)),
                    "Expected automatic proposal for " + expected.Key);
            }
            Require(preview.Entries.Count == titles.Count, "Default folder scan excludes unmatched files, A/An, and subfolders");
            Require(titles.Keys.All(n => File.Exists(Path.Combine(folder, n))), "Preview leaves source paths untouched");
            var includingChildren = FileRenameEngine.Preview(new[] {folder, child, nested}, true, false, false, null, CancellationToken.None);
            Require(includingChildren.Entries.Count == titles.Count + 1 && includingChildren.Entries.Count(e => e.Source == child) == 1,
                "Recursive preview includes each matched child exactly once under overlapping inputs");
            var aAn = FileRenameEngine.Preview(new[] {folder}, false, true, false, null, CancellationToken.None);
            Require(aAn.Entries.Any(e => Path.GetFileName(e.Target) == "A Dawn.flac") &&
                aAn.Entries.Any(e => Path.GetFileName(e.Target) == "An Apple.FLAC"), "A and An are opt-in");
            string jungle = Path.Combine(folder, "jungle book the.mp3");
            var titleCase = FileRenameEngine.Preview(new[] {jungle}, false, false, true, null, CancellationToken.None);
            Require(titleCase.Entries.Single().Target == Path.Combine(folder, "The Jungle Book.mp3"), "Optional title case");
            string manual = Path.Combine(folder, ignored[0]);
            var explicitFiles = Preview(manual, manual);
            Require(explicitFiles.Entries.Count == 1 && explicitFiles.Entries.Single().Target == manual,
                "An unmatched explicit file is editable and repeated inputs do not add duplicate rows");
        }

        static void CheckRenames()
        {
            string folder = Folder(root, "rename");
            string sample = Put(folder, "Jungle Book, The.MP3");
            byte[] bytes = new byte[] { 0, 1, 9, 19, 123, 0, 255, 202 };
            File.WriteAllBytes(sample, bytes);
            string manual = Put(folder, "original.wav", "original data");
            var proposal = Preview(sample, manual);
            RenameEntry moved = proposal.Entries.Single(e => e.Source == sample);
            RenameEntry editable = proposal.Entries.Single(e => e.Source == manual);
            RenameEntry renamed = FileRenameEngine.WithStem(editable, "My recording \u97f3 2.0");
            Require(moved.Target == Path.Combine(folder, "The Jungle Book.MP3"), "Comma removed from moved title");
            Require(renamed.Target == Path.Combine(folder, "My recording \u97f3 2.0.wav"), "Editing stem preserves folder and extension");
            foreach (string invalid in new[] { "", "   ", "CON", "NUL", "aux.foo", "PRN", "LPT1", "..", ".", "..\\outside",
                "in/folder", "alternate:stream", "bad*name", "bad?name", "bad|name", "bad<name", "bad\"name", "a\0b" })
            {
                bool rejected = false;
                try { FileRenameEngine.WithStem(editable, invalid); }
                catch (ArgumentException) { rejected = true; }
                catch (IOException) { rejected = true; }
                Require(rejected, "Unsafe manual stem rejected: " + invalid);
            }
            RenameOutcome outcome = Apply(moved, renamed);
            Require(!outcome.Cancelled && outcome.Completed.Count == 2 && outcome.Notes.Count == 0,
                "Two selected files renamed", outcome.Notes);
            Require(!File.Exists(sample) && File.ReadAllBytes(moved.Target).SequenceEqual(bytes),
                "Automatic rename preserves original bytes");
            Require(!File.Exists(manual) && File.ReadAllText(renamed.Target) == "original data", "Manual rename preserves contents");
            RenameEntry casing = FileRenameEngine.WithStem(Preview(renamed.Target).Entries.Single(), "MY RECORDING \u97f3 2.0");
            var caseOutcome = Apply(casing);
            Require(caseOutcome.Completed.Count == 1 && Directory.GetFiles(folder).Contains(casing.Target),
                "Case-only rename changes the actual directory entry", caseOutcome.Notes);
        }

        static void CheckConflicts()
        {
            string folder = Folder(root, "collisions");
            string first = Put(folder, "track the.mp3", "first");
            string second = Put(folder, "track, The.mp3", "second");
            var duplicateTarget = Preview(first, second);
            Require(duplicateTarget.Entries.Count == 2, "Collision test has two selected rows");
            var collisions = Apply(duplicateTarget.Entries.ToArray());
            Require(collisions.Completed.Count == 0 && collisions.Notes.Count > 0 &&
                File.ReadAllText(first) == "first" && File.ReadAllText(second) == "second", "No winner on case-insensitive target collision");
            RenameEntry collision = Preview(first).Entries.Single();
            string taken = Put(folder, "the track.mp3", "existing");
            var occupied = Apply(collision);
            Require(occupied.Completed.Count == 0 && occupied.Notes.Count > 0 &&
                File.ReadAllText(first) == "first" && File.ReadAllText(taken) == "existing", "Target appearing after preview retained");

            string late = Put(folder, "late the.mp3", "keep source");
            RenameEntry race = Preview(late).Entries.Single();
            Own(race.Target);
            // The progress callback runs after batch planning and before the operating system rename.
            var atCommit = FileRenameEngine.Apply(new[] { race }, message => {
                if (!File.Exists(race.Target)) Put(folder, Path.GetFileName(race.Target), "keep destination");
            }, CancellationToken.None);
            Require(atCommit.Completed.Count == 0 && atCommit.Notes.Count > 0 && File.ReadAllText(late) == "keep source"
                && File.ReadAllText(race.Target) == "keep destination", "Target created after preflight is never replaced");

            string stale = Put(folder, "stale the.mp3", "same");
            RenameEntry replacedEntry = Preview(stale).Entries.Single();
            DateTime created = File.GetCreationTimeUtc(stale), modified = File.GetLastWriteTimeUtc(stale);
            string retained = Own(Path.Combine(folder, "retained-source.mp3"));
            File.Move(stale, retained);
            Put(folder, "stale the.mp3", "size");
            File.SetCreationTimeUtc(stale, created);
            File.SetLastWriteTimeUtc(stale, modified);
            var staleResult = Apply(replacedEntry);
            Require(staleResult.Completed.Count == 0 && staleResult.Notes.Count > 0 && !File.Exists(replacedEntry.Target) &&
                File.ReadAllText(stale) == "size" && File.ReadAllText(retained) == "same",
                "Replacement file rejected even if file size and timestamps match");

            string busy = Put(folder, "busy the.mp3");
            RenameEntry locked = Preview(busy).Entries.Single();
            using (var handle = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failed = Apply(locked);
                Require(failed.Completed.Count == 0 && failed.Notes.Count > 0 && File.Exists(busy) && !File.Exists(locked.Target),
                    "Locked file is kept and reported");
            }
        }

        static void CheckCancellation()
        {
            string sample = Put(root, "cancel the.flac");
            RenameEntry pending = Preview(sample).Entries.Single();
            var stopped = new CancellationToken(true);
            bool cancelled = false;
            try
            {
                var preview = FileRenameEngine.Preview(new[] { sample }, false, false, false, null, stopped);
                cancelled = preview.Entries.Count == 0;
            }
            catch (OperationCanceledException) { cancelled = true; }
            Require(cancelled, "Cancelled preview produces no proposals");
            cancelled = false;
            Own(pending.Target);
            try
            {
                var result = FileRenameEngine.Apply(new[] { pending }, null, stopped);
                cancelled = result.Cancelled && result.Completed.Count == 0;
            }
            catch (OperationCanceledException) { cancelled = true; }
            Require(cancelled && File.Exists(sample) && !File.Exists(pending.Target), "Cancelled batch retains the source");
            RenameEntry next = Preview(Put(root, "remaining the.wav")).Entries.Single();
            Own(next.Target);
            using (var stop = new CancellationTokenSource())
            {
                var partial = FileRenameEngine.Apply(new[] { pending, next }, message => {
                    if (File.Exists(pending.Target)) stop.Cancel();
                }, stop.Token);
                Require(partial.Cancelled && partial.Completed.Count == 1 && partial.Completed.Single().Source == pending.Source
                    && !File.Exists(sample) && File.Exists(pending.Target) && File.Exists(next.Source) && !File.Exists(next.Target),
                    "Cancellation after first rename reports completed work and preserves remaining files");
            }
        }

        static RenamePreview Preview(params string[] inputs)
        {
            return FileRenameEngine.Preview(inputs, false, false, false, null, CancellationToken.None);
        }

        static RenameOutcome Apply(params RenameEntry[] selected)
        {
            foreach (var entry in selected) { EnsureInside(entry.Source); Own(entry.Target); }
            return FileRenameEngine.Apply(selected, null, CancellationToken.None);
        }

        static void EnsureInside(string path)
        {
            if (!Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Test path is outside the fixture: " + path);
        }

        static string Own(string path) { EnsureInside(path); files.Add(path); return path; }
        static string Folder(string parent, string name)
        {
            string path = Path.Combine(parent, name);
            EnsureInside(path);
            Directory.CreateDirectory(path);
            folders.Add(path);
            return path;
        }

        static string Put(string parent, string name, string content = "sample")
        {
            string path = Own(Path.Combine(parent, name));
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(file)) writer.Write(content);
            return path;
        }

        static void Require(bool ok, string expectation, IEnumerable<string> notes = null)
        {
            if (!ok) throw new Exception(expectation + (notes == null ? "" : Environment.NewLine + String.Join(Environment.NewLine, notes)));
            passed++;
        }
    }
}
