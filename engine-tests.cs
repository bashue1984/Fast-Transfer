using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using FastTransfer;
using Microsoft.Win32.SafeHandles;

class EngineTests
{
    static int assertions;
    static string root;
    static void Check(bool test, string name) { assertions++; if (!test) throw new Exception("FAILED: " + name); Console.WriteLine("PASS: " + name); }
    static string P(params string[] parts) { string path = root; foreach (string part in parts) path = Path.Combine(path, part); return path; }
    static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, text); }
    static TransferResult Run(string source, string destination, bool move, ConflictMode conflict, Action<TransferProgress> progress)
    {
        return TransferEngine.Run(new TransferRequest { Sources = new[] { source }, Destination = destination, Move = move, Conflict = conflict, Workers = 4 }, progress, CancellationToken.None);
    }
    static string Hash(string path) { using (SHA256 sha = SHA256.Create()) using (FileStream stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)); }
    static void Main(string[] args)
    {
        if (args.Length != 1) throw new Exception("Pass the absolute fixture base directory.");
        string fixtureBase = Path.GetFullPath(args[0]);
        string expected = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        if (!String.Equals(fixtureBase.TrimEnd('\\'), expected.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new Exception("Fixture path is outside this task's exact work directory.");
        root = Path.Combine(fixtureBase, "fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Console.WriteLine("Fixture: " + root);
        Write(P("source", "nested", "music-ü.txt"), "UNICODE TEST DATA");
        Directory.CreateDirectory(P("source", "empty"));
        for (int i = 0; i < 100; i++) Write(P("source", "files", i + ".txt"), "file " + i);
        TransferResult result = Run(P("source"), P("copy"), false, ConflictMode.Skip, null);
        Check(result.Copied == 101 && result.Failed == 0, "parallel folder copy count");
        Check(Hash(P("source", "nested", "music-ü.txt")) == Hash(P("copy", "source", "nested", "music-ü.txt")), "Unicode copy matches SHA256");
        Check(Directory.Exists(P("copy", "source", "empty")), "empty folders copied");
        Write(P("existing", "music-ü.txt"), "KEEP ME");
        result = Run(P("source", "nested", "music-ü.txt"), P("existing"), false, ConflictMode.Skip, null);
        Check(result.Skipped == 1 && File.ReadAllText(P("existing", "music-ü.txt")) == "KEEP ME", "Skip preserves existing destination");
        result = Run(P("source", "nested", "music-ü.txt"), P("existing"), false, ConflictMode.Replace, null);
        Check(result.Copied == 1 && File.ReadAllText(P("existing", "music-ü.txt")) == "UNICODE TEST DATA", "Replace publishes complete copy");
        result = Run(P("source", "nested", "music-ü.txt"), P("existing"), false, ConflictMode.KeepBoth, null);
        Check(result.Copied == 1 && File.ReadAllText(P("existing", "music-ü (2).txt")) == "UNICODE TEST DATA", "KeepBoth preserves both names");
        result = Run(P("source", "nested", "music-ü.txt"), P("source", "nested"), false, ConflictMode.KeepBoth, null);
        Check(result.Copied == 1 && File.Exists(P("source", "nested", "music-ü (2).txt")), "copy in same folder gets separate name");
        bool overlapRejected = false;
        try { Run(P("source"), P("source", "bad-child"), false, ConflictMode.Skip, null); }
        catch (ArgumentException) { overlapRejected = true; }
        Check(overlapRejected && !Directory.Exists(P("source", "bad-child")), "self-descendant rejected before mutation");
        bool sourceOverlapRejected = false;
        try { TransferEngine.Run(new TransferRequest { Sources = new[] { P("source"), P("source", "nested") }, Destination = P("bad-overlap") }, null, CancellationToken.None); }
        catch (ArgumentException) { sourceOverlapRejected = true; }
        Check(sourceOverlapRejected && !Directory.Exists(P("bad-overlap")), "overlapping sources rejected before mutation");
        Write(P("cross-selection", "input", "tree", "a.txt"), "FIRST SOURCE");
        Write(P("cross-selection", "dest", "tree", "a.txt"), "SECOND SOURCE");
        bool outputOverlapRejected = false;
        try { TransferEngine.Run(new TransferRequest { Sources = new[] { P("cross-selection", "input", "tree"), P("cross-selection", "dest", "tree", "a.txt") }, Destination = P("cross-selection", "dest"), Conflict = ConflictMode.Replace }, null, CancellationToken.None); }
        catch (ArgumentException) { outputOverlapRejected = true; }
        Check(outputOverlapRejected && File.ReadAllText(P("cross-selection", "dest", "tree", "a.txt")) == "SECOND SOURCE", "outputs cannot overwrite another selected source");
        Write(P("same-name", "one", "file.txt"), "ONE");
        Write(P("same-name", "two", "file.txt"), "TWO");
        bool duplicateTargetRejected = false;
        try { TransferEngine.Run(new TransferRequest { Sources = new[] { P("same-name", "one", "file.txt"), P("same-name", "two", "file.txt") }, Destination = P("same-name", "replace"), Conflict = ConflictMode.Replace }, null, CancellationToken.None); }
        catch (ArgumentException) { duplicateTargetRejected = true; }
        Check(duplicateTargetRejected && !Directory.Exists(P("same-name", "replace")), "duplicate Replace target rejected before any mutation");
        result = TransferEngine.Run(new TransferRequest { Sources = new[] { P("same-name", "one", "file.txt"), P("same-name", "two", "file.txt") }, Destination = P("same-name", "both"), Conflict = ConflictMode.KeepBoth }, null, CancellationToken.None);
        Check(result.Copied == 2 && File.ReadAllText(P("same-name", "both", "file.txt")) == "ONE" && File.ReadAllText(P("same-name", "both", "file (2).txt")) == "TWO", "duplicate root names allocated distinct KeepBoth targets");
        Write(P("move-source", "item.txt"), "MOVE TREE");
        result = Run(P("move-source"), P("moved"), true, ConflictMode.Skip, null);
        Check(result.Moved == 1 && !Directory.Exists(P("move-source")) && File.ReadAllText(P("moved", "move-source", "item.txt")) == "MOVE TREE", "same-volume whole-tree move");
        Write(P("move-file", "item.txt"), "MOVE FILE");
        result = Run(P("move-file", "item.txt"), P("moved-file"), true, ConflictMode.Skip, null);
        Check(result.Moved == 1 && !File.Exists(P("move-file", "item.txt")) && File.ReadAllText(P("moved-file", "item.txt")) == "MOVE FILE", "same-volume file move");
        Write(P("locked", "item.txt"), "SOURCE LOCK TEST");
        using (FileStream blocker = new FileStream(P("locked", "item.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = Run(P("locked", "item.txt"), P("lock-destination"), false, ConflictMode.Replace, null);
            Check(result.Failed == 1 && result.Copied == 0 && !File.Exists(P("lock-destination", "item.txt")), "locked source reported without incomplete destination");
        }
        Write(P("delete-source", "item.txt"), "SOURCE DELETE TEST");
        result = Run(P("delete-source", "item.txt"), P("delete-copy"), false, ConflictMode.Skip, null);
        Type engine = typeof(TransferEngine);
        MethodInfo nativeOpen = engine.GetMethod("CreateFileW", BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo handleInfo = engine.GetMethod("HandleInfo", BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo deleteVerified = engine.GetMethod("DeleteVerifiedSource", BindingFlags.Static | BindingFlags.NonPublic);
        object snapshot;
        using (SafeFileHandle handle = (SafeFileHandle)nativeOpen.Invoke(null, new object[] { @"\\?\" + P("delete-source", "item.txt"), 0x80000000u, 1u, IntPtr.Zero, 3u, 0u, IntPtr.Zero })) snapshot = handleInfo.Invoke(null, new object[] { handle });
        deleteVerified.Invoke(null, new object[] { P("delete-source", "item.txt"), snapshot });
        Check(!File.Exists(P("delete-source", "item.txt")) && File.ReadAllText(P("delete-copy", "item.txt")) == "SOURCE DELETE TEST", "verified native source deletion retains completed copy");
        Write(P("changed-source", "item.txt"), "BEFORE");
        using (SafeFileHandle handle = (SafeFileHandle)nativeOpen.Invoke(null, new object[] { @"\\?\" + P("changed-source", "item.txt"), 0x80000000u, 1u, IntPtr.Zero, 3u, 0u, IntPtr.Zero })) snapshot = handleInfo.Invoke(null, new object[] { handle });
        File.AppendAllText(P("changed-source", "item.txt"), " AFTER");
        bool changedRejected = false;
        try { deleteVerified.Invoke(null, new object[] { P("changed-source", "item.txt"), snapshot }); }
        catch (TargetInvocationException error) { changedRejected = error.InnerException is IOException; }
        Check(changedRejected && File.Exists(P("changed-source", "item.txt")), "changed source is never removed");
        byte[] big = new byte[8 * 1024 * 1024];
        for (int i = 0; i < big.Length; i++) big[i] = (byte)(i % 251);
        File.WriteAllBytes(P("cancel-source.bin"), big);
        CancellationTokenSource cancel = new CancellationTokenSource();
        result = TransferEngine.Run(new TransferRequest { Sources = new[] { P("cancel-source.bin") }, Destination = P("cancel-dest"), Workers = 1 },
            delegate(TransferProgress item) { if (item.Message.StartsWith("Transferring ")) cancel.Cancel(); }, cancel.Token);
        Check(result.Cancelled && File.Exists(P("cancel-source.bin")), "cancellation retains source");
        Check(!Directory.EnumerateFiles(P("cancel-dest"), ".fasttransfer-*.partial").Any(), "cancellation leaves no owned partial file");
        Check(result.Failed == 0, "cancellation is not misreported as copy failure");
        Check(!Directory.EnumerateFiles(root, ".fasttransfer-*.partial", SearchOption.AllDirectories).Any(), "no staging leftovers after all fixtures");
        Console.WriteLine("PASS: " + assertions + " assertions. Fixture data retained only at " + root);
    }
}
