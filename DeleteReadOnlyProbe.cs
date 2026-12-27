using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using FastTransfer;

static class DeleteReadOnlyProbe
{
    static int checks;
    static void Require(bool condition, string name) { if (!condition) throw new Exception(name); checks++; }
    [STAThread]
    static int Main()
    {
        string folder = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\');
        string file = Path.Combine(folder, "DeleteController.cs");
        var result = new DeleteResult();
        var plan = DeleteController.BuildPlan(new[] { file, folder, file }, result);
        Require(result.Errors.Count == 0 && result.Requested == 1 && plan.Count == 1 && plan[0].Path == folder, "Duplicate and ordinary nested selection");
        foreach (string bad in new[] { @"C:\", @"\\server\share", @"C:relative", @"relative.txt", @"C:\path\..\file", @"\\?\C:\file", @"C:\file:stream", @"C:\path\*", @"C:\trailing.", "C:\\" + new string('a', 260) })
        {
            result = new DeleteResult();
            DeleteController.BuildPlan(new[] { bad }, result);
            Require(result.Errors.Count > 0, "Rejected " + bad);
        }
        result = DeleteController.Run(IntPtr.Zero, new[] { @"C:\" }, false);
        Require(result.Completed == 0 && result.Errors.Count > 0, "Run rejected unsafe path without creating an operation");

        // Bind a Shell item read-only and configure an EMPTY IFileOperation.
        // No DeleteItem, DeleteItems, PerformOperations or other mutation is called.
        Guid iid = typeof(DeleteController.IShellItem).GUID;
        object[] bindArgs = { file, IntPtr.Zero, iid, null };
        var bind = typeof(DeleteController).GetMethod("SHCreateItemFromParsingName", BindingFlags.NonPublic | BindingFlags.Static);
        Require((int)bind.Invoke(null, bindArgs) == 0, "SHCreateItemFromParsingName binding");
        var item = (DeleteController.IShellItem)bindArgs[3];
        IntPtr text;
        Require(item.GetDisplayName(0x80058000, out text) == 0, "IShellItem display-name vtable");
        Require(String.Equals(Marshal.PtrToStringUni(text), file, StringComparison.OrdinalIgnoreCase), "Exact filesystem Shell identity");
        Marshal.FreeCoTaskMem(text);
        int validationCalls = 0;
        var allowed = new DeleteController.DeleteProgressSink(file, path => { validationCalls++; return path == file; });
        Require(allowed.PreDeleteItem(0, item) == 0 && validationCalls == 1, "Matching Shell item is revalidated before deletion");
        var refused = new DeleteController.DeleteProgressSink(file, path => false);
        Require(refused.PreDeleteItem(0, item) < 0 && refused.Errors.Count == 1, "Failed revalidation aborts the item");
        var changedIdentity = new DeleteController.DeleteProgressSink(file + ".different", path => { validationCalls++; return true; });
        Require(changedIdentity.PreDeleteItem(0, item) < 0 && validationCalls == 1, "Unexpected Shell item rejected before validator");
        var failedCheck = new DeleteController.DeleteProgressSink(file, path => { throw new IOException("Unavailable"); });
        Require(failedCheck.PreDeleteItem(0, item) < 0 && failedCheck.Errors.Count == 1, "Validator exception is reported and aborts");
        Require(new DeleteController.DeleteProgressSink(file).PreDeleteItem(0, item) == 0, "Ordinary delete behavior unchanged without validator");
        Marshal.ReleaseComObject(item);

        object operation = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true));
        Type api = typeof(DeleteController).GetNestedType("IFileOperation", BindingFlags.NonPublic);
        Require((int)api.GetMethod("SetOwnerWindow").Invoke(operation, new object[] { IntPtr.Zero }) == 0, "IFileOperation owner vtable");
        Require((int)api.GetMethod("SetOperationFlags").Invoke(operation, new object[] { (uint)0x20086040 }) == 0, "IFileOperation recycle flags");
        var sink = new DeleteController.DeleteProgressSink(file);
        object[] advise = { sink, (uint)0 };
        Require((int)api.GetMethod("Advise").Invoke(operation, advise) == 0, "Native Shell accepts managed completion sink");
        Require((int)api.GetMethod("Unadvise").Invoke(operation, new[] { advise[1] }) == 0, "Native sink release");
        object[] aborted = { false };
        Require((int)api.GetMethod("GetAnyOperationsAborted").Invoke(operation, aborted) == 0, "Final IFileOperation BOOL vtable");
        Marshal.ReleaseComObject(operation);
        Console.WriteLine("PASS: " + checks + " read-only validation and native COM checks. No deletion operation was queued or performed.");
        return 0;
    }
}
