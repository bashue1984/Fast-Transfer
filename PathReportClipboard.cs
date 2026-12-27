using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FastTransfer
{
    internal enum PathClipboardWriteResult { Success, Changed, Busy, Failed }

    // Injectable for state/ownership tests without accessing the real clipboard.
    internal interface IPathReportClipboardBackend : IDisposable
    {
        // expected == null permits an explicit/initial replacement. An empty
        // replacement clears only after a successful ownership comparison.
        PathClipboardWriteResult TryWrite(string replacement, string expected);
    }

    internal sealed class PathReportClipboard : IDisposable
    {
        readonly Action<string> log;
        readonly IPathReportClipboardBackend backend;
        readonly int threadId = Thread.CurrentThread.ManagedThreadId;
        string latest, ownedText, applied;
        bool enabled, initialized, firstCopy = true, paused, appliedSet;
        bool problemLogged, disposed;

        internal PathReportClipboard(Action<string> log)
            : this(log, new NativePathReportClipboardBackend()) { }

        internal PathReportClipboard(Action<string> log, IPathReportClipboardBackend backend)
        {
            if (backend == null) throw new ArgumentNullException("backend");
            this.log = log ?? delegate { };
            this.backend = backend;
        }

        internal bool AutomaticCopyPaused { get { return paused; } }

        internal void Observe(string remainingPathText, bool automaticCopyEnabled)
        {
            CheckThread();
            latest = remainingPathText;
            if (!initialized || enabled != automaticCopyEnabled)
            {
                initialized = true;
                enabled = automaticCopyEnabled;
                if (enabled) ResetAutomaticCopy();
            }
            if (latest == null) return; // Unavailable is different from all gone.
            if (!ValidSnapshot()) return;
            if (!enabled || paused) return;
            if (appliedSet && String.Equals(latest, applied, StringComparison.Ordinal)) return;
            Attempt(!firstCopy);
        }

        internal void CopyNow()
        {
            CheckThread();
            if (latest == null) { log("The current path report is not available yet."); return; }
            if (!ValidSnapshot()) return;
            if (latest.Length == 0)
            {
                log("There are no remaining reported paths to copy.");
                if (ownedText != null) Attempt(true);
                return;
            }
            Attempt(false);
        }

        internal void ResetAutomaticCopy()
        {
            CheckThread();
            firstCopy = true;
            paused = false;
            appliedSet = false;
            problemLogged = false;
        }

        bool ValidSnapshot()
        {
            if (latest.IndexOf('\0') < 0 && Encoding.UTF8.GetByteCount(latest) <= 262144) return true;
            Problem("The remaining-path text is invalid or exceeds 256 KB; the clipboard was not changed.");
            return false;
        }

        void Attempt(bool requireOwnership)
        {
            bool clear = latest.Length == 0;
            if (clear)
            {
                if (ownedText == null)
                {
                    applied = latest; appliedSet = true;
                    return; // Never clear unrelated clipboard content.
                }
                requireOwnership = true;
            }
            if (requireOwnership && ownedText == null) { Pause(); return; }
            var result = backend.TryWrite(latest, requireOwnership ? ownedText : null);
            if (result == PathClipboardWriteResult.Busy)
            {
                if(!requireOwnership)paused=true;
                Problem(requireOwnership ? "The clipboard is busy; copying reported paths will retry on the next check."
                    : "The clipboard is busy. Choose Copy report paths to try again.");
                return;
            }
            if (result == PathClipboardWriteResult.Failed)
            {
                if(!requireOwnership)paused=true;
                Problem(requireOwnership ? "Reported paths could not be copied; the next check will retry."
                    : "Reported paths could not be copied. Choose Copy report paths to try again.");
                return;
            }
            if (result == PathClipboardWriteResult.Changed) { Pause(); return; }
            ownedText = clear ? null : latest;
            applied = latest; appliedSet = true;
            firstCopy = false; paused = false; problemLogged = false;
            log(clear ? "All reported paths are gone; the tool's previous path text was cleared from the clipboard."
                : "Remaining reported paths copied to the clipboard as text.");
        }

        void Pause()
        {
            if (!paused)
                log("Automatic path copying paused because the clipboard changed. Use Copy report paths or re-enable automatic copying to resume.");
            paused = true;
        }

        void Problem(string message)
        {
            if (!problemLogged) log(message);
            problemLogged = true;
        }

        void CheckThread()
        {
            if (disposed) throw new ObjectDisposedException("PathReportClipboard");
            if (Thread.CurrentThread.ManagedThreadId != threadId)
                throw new InvalidOperationException("Path clipboard updates must run on their creating UI thread.");
        }

        public void Dispose()
        {
            if (disposed) return;
            CheckThread();
            disposed = true;
            backend.Dispose(); // Does not clear or otherwise change the clipboard.
        }
    }

    // Holds the native clipboard lock across comparison and replacement, so
    // another application's copy cannot be overwritten between those steps.
    internal sealed class NativePathReportClipboardBackend : IPathReportClipboardBackend
    {
        const uint UnicodeText = 13, FileDrop = 15, Moveable = 2;
        NativeWindow owner;

        public PathClipboardWriteResult TryWrite(string replacement, string expected)
        {
            if (replacement == null) throw new ArgumentNullException("replacement");
            if (replacement.Length == 0 && expected == null) return PathClipboardWriteResult.Changed;
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("Clipboard updates require the STA UI thread.");
            if (owner == null)
            {
                owner = new NativeWindow();
                owner.CreateHandle(new CreateParams { Caption = "Fast Transfer path clipboard", Parent = new IntPtr(-3) });
            }
            IntPtr prepared = IntPtr.Zero;
            try
            {
                if (replacement.Length > 0)
                {
                    byte[] bytes = Encoding.Unicode.GetBytes(replacement + "\0");
                    prepared = GlobalAlloc(Moveable, new UIntPtr((uint)bytes.Length));
                    if (prepared == IntPtr.Zero) return PathClipboardWriteResult.Failed;
                    IntPtr pointer = GlobalLock(prepared);
                    if (pointer == IntPtr.Zero) return PathClipboardWriteResult.Failed;
                    try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
                    finally { GlobalUnlock(prepared); }
                }
                if (!OpenClipboard(owner.Handle)) return PathClipboardWriteResult.Busy;
                try
                {
                    if (expected != null && !StillOurText(expected)) return PathClipboardWriteResult.Changed;
                    if (!EmptyClipboard()) return PathClipboardWriteResult.Failed;
                    if (prepared != IntPtr.Zero)
                    {
                        if (SetClipboardData(UnicodeText, prepared) == IntPtr.Zero) return PathClipboardWriteResult.Failed;
                        prepared = IntPtr.Zero; // Windows now owns the allocated memory.
                    }
                    return PathClipboardWriteResult.Success;
                }
                finally { CloseClipboard(); }
            }
            finally { if (prepared != IntPtr.Zero) GlobalFree(prepared); }
        }

        bool StillOurText(string expected)
        {
            if (owner == null || GetClipboardOwner() != owner.Handle) return false;
            if (IsClipboardFormatAvailable(FileDrop) || !IsClipboardFormatAvailable(UnicodeText)) return false;
            IntPtr data = GetClipboardData(UnicodeText);
            if (data == IntPtr.Zero || GlobalSize(data).ToUInt64() < ((ulong)expected.Length + 1) * 2) return false;
            IntPtr pointer = GlobalLock(data);
            if (pointer == IntPtr.Zero) return false;
            try
            {
                // Read only enough to compare to our bounded previous text. No
                // unrelated clipboard content is retained, logged, or displayed.
                return Marshal.ReadInt16(pointer, expected.Length * 2) == 0 &&
                    String.Equals(Marshal.PtrToStringUni(pointer, expected.Length), expected, StringComparison.Ordinal);
            }
            finally { GlobalUnlock(data); }
        }

        public void Dispose()
        {
            if (owner == null) return;
            owner.DestroyHandle();
            owner = null;
        }

        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll", SetLastError = true)] static extern UIntPtr GlobalSize(IntPtr memory);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);
    }
}
