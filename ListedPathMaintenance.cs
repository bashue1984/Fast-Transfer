using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FastTransfer
{
    internal sealed class MaintenanceResult
    {
        internal string[] MissingSources = new string[0];
        internal int ReportEntriesRemoved;
        internal string ReferencePathsText;
        internal string InboxPathsText;
        internal readonly List<string> Errors = new List<string>();
    }

    // Maintains display entries and the application's text reports only. None of
    // the paths named in either list are deleted, moved or otherwise modified.
    internal static class ListedPathMaintenance
    {
        const uint InvalidAttributes = 0xffffffff;
        const uint DirectoryAttribute = 0x10;
        const uint ReparseAttribute = 0x400;
        const uint UncertainAttributes = ReparseAttribute | 0x1000 | 0x40000 | 0x400000;
        const int MaximumReportBytes = 256 * 1024;

        internal enum PathState { Unknown, Present, Missing }

        internal struct AttributeQuery
        {
            internal uint Attributes;
            internal int Error;
            internal AttributeQuery(uint attributes, int error)
            {
                Attributes = attributes;
                Error = error;
            }
        }

        internal static MaintenanceResult Refresh(string[] sourcePaths, string[] reportPaths, CancellationToken token)
        {
            var result = new MaintenanceResult();
            var missing = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in sourcePaths ?? new string[0])
            {
                token.ThrowIfCancellationRequested();
                if (path != null && seen.Add(path) && GetPathState(path, token) == PathState.Missing)
                    missing.Add(path);
            }
            result.MissingSources = missing.ToArray();

            seen.Clear();
            string[] reports = reportPaths ?? new string[0];
            for (int reportIndex = 0; reportIndex < reports.Length; reportIndex++)
            {
                string reportPath = reports[reportIndex];
                token.ThrowIfCancellationRequested();
                if (String.IsNullOrEmpty(reportPath) || !seen.Add(reportPath)) continue;
                try
                {
                    result.ReportEntriesRemoved += PruneReport(reportPath, token);
                    if (reportIndex == 0) result.ReferencePathsText = ReadReferencePaths(reportPath, token);
                    if (reportIndex == 1) result.InboxPathsText = ReadReferencePaths(reportPath, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { result.Errors.Add(reportPath + ": " + ex.Message); }
            }
            return result;
        }

        internal static PathState GetPathState(string path, CancellationToken token)
        {
            try { return ClassifyPath(path, GetDriveType, ReadAttributes, token); }
            catch (OperationCanceledException) { throw; }
            catch { return PathState.Unknown; }
        }

        // Injectable metadata probes keep absence/error decisions testable
        // without deleting fixtures or contacting an unavailable network share.
        internal static PathState ClassifyPath(string path, Func<string, uint> driveType,
            Func<string, AttributeQuery> attributes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string full, root;
            if (!TryLocalPath(path, out full, out root)) return PathState.Unknown;
            uint drive = driveType(root);
            if (drive != 2 && drive != 3) return PathState.Unknown;
            if (!OrdinaryDirectory(attributes(root))) return PathState.Unknown;
            if (String.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return PathState.Present;

            string parent = root;
            string relative = full.Substring(root.Length);
            string[] parts = relative.Split('\\');
            for (int i = 0; i < parts.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                string current = Path.Combine(parent, parts[i]);
                AttributeQuery query = attributes(current);
                if (query.Attributes == InvalidAttributes)
                {
                    if (query.Error != 2 && query.Error != 3) return PathState.Unknown;
                    // A missing child of a disconnected drive, inaccessible
                    // folder, link or offline cloud parent is not proof of absence.
                    uint confirmedDrive = driveType(root);
                    if (confirmedDrive != drive || !OrdinaryDirectory(attributes(root)) ||
                        !OrdinaryDirectory(attributes(parent))) return PathState.Unknown;
                    AttributeQuery confirm = attributes(current);
                    return confirm.Attributes == InvalidAttributes && (confirm.Error == 2 || confirm.Error == 3)
                        ? PathState.Missing : PathState.Unknown;
                }
                if (i == parts.Length - 1) return PathState.Present;
                if (!OrdinaryDirectory(query)) return PathState.Unknown;
                parent = current;
            }
            return PathState.Unknown;
        }

        static bool OrdinaryDirectory(AttributeQuery query)
        {
            return query.Attributes != InvalidAttributes &&
                (query.Attributes & DirectoryAttribute) != 0 &&
                (query.Attributes & UncertainAttributes) == 0;
        }

        static bool TryLocalPath(string path, out string full, out string root)
        {
            full = root = null;
            if (String.IsNullOrEmpty(path) || path.Length < 3 ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
            string value = path.Replace('/', '\\');
            for (int i = 0; i < value.Length; i++)
                if (Char.IsControl(value[i]) || value[i] == '"' || value[i] == '*' || value[i] == '?' ||
                    value[i] == '<' || value[i] == '>' || value[i] == '|' || (value[i] == ':' && i != 1))
                    return false;
            foreach (string part in value.Substring(3).Split('\\'))
                if (part == "." || part == ".." || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal)) return false;
            try
            {
                full = Path.GetFullPath(value);
                root = Path.GetPathRoot(full);
                if (root == null || root.Length != 3) return false;
                if (full.Length > root.Length) full = full.TrimEnd('\\');
                return true;
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (PathTooLongException) { return false; }
        }

        static int PruneReport(string reportPath, CancellationToken token)
        {
            string full, root;
            if (!TryLocalPath(reportPath, out full, out root))
                throw new IOException("The reference report must have an ordinary local path.");
            if (!ReportPathAvailable(full, token)) return 0;

            byte[] original;
            using (var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                original = ReadBounded(input);
            bool bom = original.Length >= 3 && original[0] == 0xef && original[1] == 0xbb && original[2] == 0xbf;
            string text = new UTF8Encoding(false, true).GetString(original);
            if (bom) text = text.Substring(1);
            if (text.IndexOf('\0') >= 0) throw new IOException("The report contains unsupported null characters.");

            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines)
            {
                token.ThrowIfCancellationRequested();
                string candidate, candidateRoot;
                // Only whole literal path lines qualify. Headings, quoted prose,
                // bullets and other report text are never treated as paths.
                if (TryLocalPath(line, out candidate, out candidateRoot) &&
                    GetPathState(line, token) == PathState.Missing) candidates.Add(line);
            }
            if (candidates.Count == 0) return 0;

            // This handle excludes concurrent writers and atomic replacement by
            // editors until the update has finished. Use the same locked handle
            // for byte comparison and writing, instead of racing a pathname swap.
            using (var current = new FileStream(full, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                    if (!SameBytes(original, ReadBounded(current))) return 0;
                    if (!ReportPathAvailable(full, token)) return 0;
                    var kept = new List<string>();
                    int removed = 0;
                    foreach (string line in lines)
                    {
                        token.ThrowIfCancellationRequested();
                        if (candidates.Contains(line) && GetPathState(line, token) == PathState.Missing) removed++;
                        else kept.Add(line);
                    }
                    if (removed == 0) return 0;
                    string updated = String.Join("\r\n", kept.ToArray());
                    if (String.IsNullOrWhiteSpace(updated)) updated = "No reported paths remain.\r\n";
                    byte[] body = new UTF8Encoding(false, true).GetBytes(updated);
                    byte[] output;
                    if (bom)
                    {
                        output = new byte[body.Length + 3];
                        output[0] = 0xef; output[1] = 0xbb; output[2] = 0xbf;
                        Buffer.BlockCopy(body, 0, output, 3, body.Length);
                    }
                    else output = body;
                    if (output.Length > MaximumReportBytes) throw new IOException("The updated report exceeds its 256 KB limit.");

                    token.ThrowIfCancellationRequested();
                    try
                    {
                        current.Position = 0;
                        current.Write(output, 0, output.Length);
                        current.SetLength(output.Length);
                        current.Flush(true);
                    }
                    catch (Exception writeError)
                    {
                        try
                        {
                            current.Position = 0;
                            current.Write(original, 0, original.Length);
                            current.SetLength(original.Length);
                            current.Flush(true);
                        }
                        catch (Exception restoreError)
                        {
                            throw new IOException("The report update failed and its original contents could not be restored: " +
                                restoreError.Message, writeError);
                        }
                        throw new IOException("The report update failed; its original contents were restored.", writeError);
                    }
                    return removed;
            }
        }

        // This exception to strict missing-path ancestry applies to the known
        // report files only. Available cloud metadata is allowed, but namespace
        // links/junctions, offline placeholders and inaccessible paths are not.
        internal static bool ReportPathAvailable(string path, CancellationToken token)
        {
            string full, root;
            if (!TryLocalPath(path, out full, out root))
                throw new IOException("The report must have a fully qualified local path.");
            uint drive = GetDriveType(root);
            if (drive != 2 && drive != 3) throw new IOException("The report drive is unavailable or is not a local disk.");
            string current = root;
            string[] parts = full.Substring(root.Length).Split('\\');
            for (int i = -1; i < parts.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (i >= 0) current = Path.Combine(current, parts[i]);
                AttributeQuery query = ReadAttributes(current);
                if (query.Attributes == InvalidAttributes)
                {
                    if (query.Error == 2 || query.Error == 3) return false;
                    throw new IOException("The report path could not be checked: " + new Win32Exception(query.Error).Message);
                }
                bool leaf = i == parts.Length - 1;
                if (((query.Attributes & DirectoryAttribute) != 0) == leaf ||
                    (query.Attributes & (UncertainAttributes & ~ReparseAttribute)) != 0)
                    throw new IOException("The report or its parent is not an available file/folder.");
                if ((query.Attributes & ReparseAttribute) != 0)
                {
                    using (SafeFileHandle handle = CreateFile(current, 0, 7, IntPtr.Zero, 3,
                        0x02000000 | 0x00200000, IntPtr.Zero))
                    {
                        if (handle.IsInvalid) throw new IOException("The report's cloud metadata could not be checked.");
                        TagInfo tag;
                        if (!GetFileInformationByHandleEx(handle, 9, out tag, (uint)Marshal.SizeOf(typeof(TagInfo))) ||
                            (tag.Tag & 0x20000000) != 0 ||
                            (tag.Attributes & (UncertainAttributes & ~ReparseAttribute)) != 0)
                            throw new IOException("The report must not use a namespace link or unavailable cloud placeholder.");
                    }
                }
            }
            return true;
        }

        static byte[] ReadBounded(FileStream stream)
        {
            if (stream.Length > MaximumReportBytes) throw new IOException("The report exceeds its 256 KB limit.");
            using (var output = new MemoryStream())
            {
                var block = new byte[8192];
                int read;
                while ((read = stream.Read(block, 0, (int)Math.Min(block.Length, MaximumReportBytes + 1 - output.Length))) > 0)
                {
                    output.Write(block, 0, read);
                    if (output.Length > MaximumReportBytes) throw new IOException("The report exceeds its 256 KB limit.");
                }
                return output.ToArray();
            }
        }

        static bool SameBytes(byte[] left, byte[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }

        static string ReadReferencePaths(string reportPath, CancellationToken token)
        {
            if (!ReportPathAvailable(reportPath, token)) return null;
            byte[] bytes;
            using (var input = new FileStream(reportPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                bytes = ReadBounded(input);
            string text = new UTF8Encoding(false, true).GetString(bytes);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            if (text.IndexOf('\0') >= 0) throw new IOException("The report contains unsupported null characters.");
            var lines = new List<string>();
            foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                token.ThrowIfCancellationRequested();
                string[] parsed;
                string error;
                if (PathEntryDialog.TryParsePaths(line, out parsed, out error) && parsed.Length == 1) lines.Add(line);
            }
            return String.Join("\r\n", lines.ToArray());
        }

        static AttributeQuery ReadAttributes(string path)
        {
            uint attributes = GetFileAttributes(path);
            return new AttributeQuery(attributes, attributes == InvalidAttributes ? Marshal.GetLastWin32Error() : 0);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TagInfo { internal uint Attributes; internal uint Tag; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        static extern SafeFileHandle CreateFile(string path, uint access, uint sharing, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out TagInfo info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
        static extern uint GetFileAttributes(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDriveTypeW")]
        static extern uint GetDriveType(string root);
    }
}
