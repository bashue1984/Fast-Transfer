using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FastTransfer
{
    internal sealed class RenameEntry
    {
        internal readonly string Source, Target;
        internal readonly DuplicateCopyFinder.Stamp Original;

        internal RenameEntry(string source, string target, DuplicateCopyFinder.Stamp original)
        {
            Source = source;
            Target = target;
            Original = original;
        }
    }

    internal sealed class RenamePreview
    {
        internal readonly List<RenameEntry> Entries = new List<RenameEntry>();
        internal readonly List<string> Notes = new List<string>();
    }

    internal sealed class RenameOutcome
    {
        internal readonly List<RenameEntry> Completed = new List<RenameEntry>();
        internal readonly List<string> Notes = new List<string>();
        internal bool Cancelled;
    }

    internal static class FileRenameEngine
    {
        static readonly Regex Article = new Regex(@"(?:\s*,\s*|\s+)(the|an|a)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Track = new Regex(@"^[0-9]{1,3}(?:\s*[-.\u2013\u2014]\s+|\s+)");
        static readonly Regex Reserved = new Regex(@"^(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9\u00b9\u00b2\u00b3])$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly TextInfo English = CultureInfo.GetCultureInfo("en-US").TextInfo;
        static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
        static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

        internal static string Extension(string path)
        {
            string name = Path.GetFileName(path);
            int dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(dot) : "";
        }

        internal static string Stem(string path)
        {
            string name = Path.GetFileName(path);
            return name.Substring(0, name.Length - Extension(name).Length);
        }

        static string Suggest(string stem, bool includeAAn, bool titleCase)
        {
            Match match = Article.Match(stem);
            if (!match.Success || match.Index == 0) return stem;
            string article = match.Groups[1].Value;
            if (!includeAAn && !String.Equals(article, "the", StringComparison.OrdinalIgnoreCase)) return stem;
            string title = stem.Substring(0, match.Index);
            string track = Track.Match(title).Value;
            title = title.Substring(track.Length);
            if (String.IsNullOrWhiteSpace(title)) return stem;
            string moved = article + " " + title;
            return track + (titleCase ? English.ToTitleCase(English.ToLower(moved)) : moved);
        }

        static void ValidateName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 255 || name.IndexOfAny(InvalidNameChars) >= 0 ||
                name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal))
                throw new ArgumentException("Use a valid file name of up to 255 characters without paths, trailing spaces or trailing dots.");
            if (Reserved.IsMatch(name.Split('.')[0].TrimEnd(' ')))
                throw new ArgumentException("Windows reserves that device name. Choose another name.");
        }

        static string Normalize(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) throw new ArgumentException("Choose a file or folder.");
            string path = input.Replace('/', '\\');
            bool drive = path.Length >= 3 && Char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
            if (!drive && !unc) throw new ArgumentException("Use a full drive or network share path.");
            string[] parts = path.Substring(drive ? 3 : 2).Split('\\');
            if (unc && (parts.Length < 2 || String.IsNullOrWhiteSpace(parts[0]) || String.IsNullOrWhiteSpace(parts[1])))
                throw new ArgumentException("Use a full network share path.");
            foreach (string part in parts) if (part.Length != 0) ValidateName(part);
            string full = Path.GetFullPath(path);
            return full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\') : full;
        }

        internal static RenameEntry WithStem(RenameEntry entry, string stem)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            ValidateName(stem);
            string extension = Extension(entry.Source);
            string name = stem + extension;
            ValidateName(name);
            if (Extension(name) != extension)
                throw new ArgumentException("The file extension must stay the same.");
            string destination = Path.Combine(Path.GetDirectoryName(entry.Source), name);
            return new RenameEntry(entry.Source, destination, entry.Original);
        }

        internal static RenamePreview Preview(string[] inputs, bool recursive, bool includeAAn, bool titleCase,
            Action<string> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result = new RenamePreview();
            var seen = new HashSet<string>(Paths);
            var folders = new Queue<string>();
            var visited = new HashSet<string>(Paths);
            foreach (string input in inputs ?? new string[0])
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string path = Normalize(input);
                    var stamp = DuplicateCopyFinder.CurrentStamp(path);
                    if ((stamp.Attributes & (uint)FileAttributes.Directory) != 0) folders.Enqueue(path);
                    else if (seen.Add(path)) AddFile(result, path, stamp, includeAAn, titleCase, true);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { result.Notes.Add(input + ": " + ex.Message); }
            }
            while (folders.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                string folder = folders.Dequeue();
                if (!visited.Add(folder)) continue;
                if (progress != null) progress("Checking names in " + folder);
                try
                {
                    // Verify the entire path before descending into a folder. This also
                    // rejects junctions and symbolic links while permitting cloud files.
                    DuplicateCopyFinder.CurrentStamp(folder);
                    foreach (FileSystemInfo info in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            if ((info.Attributes & FileAttributes.Directory) != 0)
                            {
                                if (recursive) folders.Enqueue(info.FullName);
                                continue;
                            }
                            string stem = Stem(info.Name);
                            if (Suggest(stem, includeAAn, titleCase) == stem) continue;
                            string path = Normalize(info.FullName);
                            if (seen.Add(path))
                                AddFile(result, path, DuplicateCopyFinder.CurrentStamp(path), includeAAn, titleCase, false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { result.Notes.Add(info.FullName + ": " + ex.Message); }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { result.Notes.Add(folder + ": " + ex.Message); }
            }
            var targets = new HashSet<string>(Paths);
            foreach (var entry in result.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Source == entry.Target) continue;
                if (!targets.Add(entry.Target)) result.Notes.Add("Several files would use the same name: " + entry.Target);
                try { CheckDestination(entry); }
                catch (Exception ex) { result.Notes.Add(entry.Source + ": " + ex.Message); }
            }
            return result;
        }

        static void AddFile(RenamePreview result, string path, DuplicateCopyFinder.Stamp stamp,
            bool includeAAn, bool titleCase, bool explicitFile)
        {
            if ((stamp.Attributes & (uint)FileAttributes.Directory) != 0)
                throw new IOException("Only files can be renamed.");
            string stem = Stem(path);
            string suggestion = Suggest(stem, includeAAn, titleCase);
            var entry = new RenameEntry(path, path, stamp);
            if (suggestion != stem)
            {
                try { entry = WithStem(entry, suggestion); }
                catch (ArgumentException ex)
                {
                    if (!explicitFile) throw;
                    result.Notes.Add(path + ": " + ex.Message);
                }
            }
            if (explicitFile || entry.Source != entry.Target) result.Entries.Add(entry);
        }

        static void CheckDestination(RenameEntry entry)
        {
            if (Paths.Equals(entry.Source, entry.Target)) return;
            if (GetFileAttributesW(entry.Target) != UInt32.MaxValue)
                throw new IOException("The destination already exists: " + entry.Target);
            int error = Marshal.GetLastWin32Error();
            if (error != 2) throw new Win32Exception(error);
        }

        internal static RenameOutcome Apply(RenameEntry[] selected, Action<string> progress, CancellationToken token)
        {
            var result = new RenameOutcome();
            var sources = new HashSet<string>(Paths);
            var targets = new HashSet<string>(Paths);
            var repeatedSources = new HashSet<string>(Paths);
            var repeatedTargets = new HashSet<string>(Paths);
            var ready = new List<RenameEntry>();
            try
            {
                token.ThrowIfCancellationRequested();
                if (selected == null || selected.Length == 0) return result;
                foreach (var entry in selected)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry == null) continue;
                    if (!sources.Add(entry.Source)) repeatedSources.Add(entry.Source);
                    if (!targets.Add(entry.Target)) repeatedTargets.Add(entry.Target);
                }
                // Plan all conflicts before applying anything, so a previous rename
                // cannot make an initially occupied target appear available.
                foreach (var entry in selected)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry == null) { result.Notes.Add("An invalid selection was skipped."); continue; }
                    try
                    {
                        if (entry.Source == entry.Target) continue;
                        if (repeatedSources.Contains(entry.Source) || repeatedTargets.Contains(entry.Target))
                            throw new IOException("Several selected rows share a source or destination: " + entry.Target);
                        if (Normalize(entry.Source) != entry.Source || WithStem(entry, Stem(entry.Target)).Target != entry.Target)
                            throw new IOException("Choose a new name in the same folder without changing the extension.");
                        CheckDestination(entry);
                        ready.Add(entry);
                    }
                    catch (Exception ex) { result.Notes.Add(entry.Source + ": " + ex.Message); }
                }
                foreach (var entry in ready)
                {
                    token.ThrowIfCancellationRequested();
                    if (progress != null) progress("Renaming " + entry.Source + " to " + Path.GetFileName(entry.Target));
                    try
                    {
                        RenameOne(entry, token);
                        result.Completed.Add(entry);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { result.Notes.Add(entry.Source + ": " + ex.Message); }
                }
            }
            catch (OperationCanceledException) { result.Cancelled = true; }
            return result;
        }

        static void RenameOne(RenameEntry entry, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!DuplicateCopyFinder.CurrentStamp(entry.Source).Same(entry.Original))
                throw new IOException("The file changed after preview. Preview it again.");
            const uint deleteAccess = 0x10000, readAttributes = 0x80, shareRead = 1, openExisting = 3, openReparsePoint = 0x00200000;
            // Windows rename permission is DELETE. Use one protected handle for
            // the identity check and rename, without reading or copying the file.
            using (SafeFileHandle handle = CreateFileW(entry.Source, deleteAccess | readAttributes, shareRead,
                IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                DuplicateCopyFinder.Stamp current;
                if (!GetFileInformationByHandle(handle, out current)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((current.Attributes & (uint)FileAttributes.Directory) != 0 || !current.Same(entry.Original) ||
                    !DuplicateCopyFinder.CurrentStamp(entry.Source).Same(entry.Original))
                    throw new IOException("The selected file changed. Preview it again.");

                // FILE_RENAME_INFO has a zero ReplaceIfExists flag and NULL root,
                // then the byte count and UTF-16 absolute path. The filesystem
                // enforces no replacement even if a new file appears after preview.
                int lengthOffset = 2 * IntPtr.Size;
                int nameOffset = lengthOffset + sizeof(int);
                int nameBytes = checked(entry.Target.Length * sizeof(char));
                var buffer = new byte[nameOffset + nameBytes + sizeof(char)];
                Buffer.BlockCopy(BitConverter.GetBytes(nameBytes), 0, buffer, lengthOffset, sizeof(int));
                Buffer.BlockCopy(entry.Target.ToCharArray(), 0, buffer, nameOffset, nameBytes);
                token.ThrowIfCancellationRequested();
                if (!SetFileInformationByHandle(handle, 3, buffer, (uint)buffer.Length))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out DuplicateCopyFinder.Stamp stamp);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] info, uint length);
    }
}
