using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FastTransfer
{
    // UI thread only. The maintenance worker supplies complete, validated path
    // lines. Merely receiving a report must never submit a file operation.
    internal sealed class IncomingPaths
    {
        const int EditLimit = 262144;
        readonly string[][] latest = { new string[0], new string[0] };
        readonly bool[] waiting = new bool[2];
        readonly Queue<string> batches = new Queue<string>();

        internal void Observe(string reference, string inbox)
        {
            Update(0, reference);
            Update(1, inbox);
        }

        void Update(int slot, string text)
        {
            // A temporarily unavailable file does not count as a cleared list.
            if (text == null) return;
            string[] lines = text.Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            var previous = new HashSet<string>(latest[slot], StringComparer.OrdinalIgnoreCase);
            if (lines.Length == 0) waiting[slot] = false;
            else if (lines.Any(line => !previous.Contains(line))) waiting[slot] = true;
            latest[slot] = lines;
        }

        static IEnumerable<string> Unique(IEnumerable<string> paths)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                string key = path.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
                if (key.Length > 0 && seen.Add(key)) yield return path;
            }
        }

        internal string Current()
        {
            string text = String.Join("\r\n", Unique(latest[0].Concat(latest[1])));
            return text.Length == 0 ? null : text;
        }

        // A new prompt is always a separate batch from the one being edited.
        internal void OpenFiles(string[] paths)
        {
            if (paths == null) return;
            Enqueue(Unique(paths.Where(p => !String.IsNullOrWhiteSpace(p))));
        }

        void Enqueue(IEnumerable<string> lines)
        {
            var batch = new List<string>();
            int length = 0;
            foreach (string line in lines)
            {
                if (length > 0 && length + 2 + line.Length > EditLimit)
                {
                    batches.Enqueue(String.Join("\r\n", batch));
                    batch.Clear();
                    length = 0;
                }
                length += (length > 0 ? 2 : 0) + line.Length;
                batch.Add(line);
            }
            if (batch.Count > 0) batches.Enqueue(String.Join("\r\n", batch));
        }

        internal void Reopen()
        {
            for (int i = 0; i < latest.Length; i++) waiting[i] = latest[i].Length != 0;
        }

        internal string Take()
        {
            if (batches.Count != 0) return batches.Dequeue();
            if (!waiting[0] && !waiting[1]) return null;
            var first = waiting[0] ? latest[0] : new string[0];
            var second = waiting[1] ? latest[1] : new string[0];
            waiting[0] = waiting[1] = false;
            int count = first.Length + second.Length;
            if (first.Sum(s => s.Length) + second.Sum(s => s.Length) + (count - 1) * 2 <= EditLimit)
                Enqueue(Unique(first.Concat(second)));
            else
            {
                Enqueue(Unique(first));
                Enqueue(Unique(second).Except(first, StringComparer.OrdinalIgnoreCase));
            }
            return batches.Count == 0 ? null : batches.Dequeue();
        }
    }
}
