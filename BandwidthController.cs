using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace FastTransfer
{
    // Only active jobs owned by this Windows user are eligible. This is not a
    // network accelerator for Dropbox, Sync.com, browsers or Delivery Optimization.
    public sealed class BandwidthController : IDisposable
    {
        private readonly Action<string> report;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Thread worker;
        private readonly string ownerSid;
        private readonly string journalPath;
        private readonly Dictionary<Guid, int> originals = new Dictionary<Guid, int>();
        private readonly HashSet<Guid> externallyChanged = new HashSet<Guid>();
        private volatile bool enabled;
        private volatile bool disposed;
        private string lastMessage;
        private Mutex instanceMutex;
        private bool ownsMutex;
        private IBackgroundCopyManager manager;

        public BandwidthController(Action<string> report)
        {
            this.report = report;
            ownerSid = WindowsIdentity.GetCurrent().User.Value;
            journalPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Codex", "FastTransfer", "bits-priorities.txt");
            worker = new Thread(WorkerMain);
            worker.Name = "Fast Transfer BITS priorities";
            // Normal app shutdown lets restoration finish without blocking the UI.
            // A forced termination is recovered from the tiny journal next start.
            worker.IsBackground = false;
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        public void Start()
        {
            if (disposed) return;
            enabled = true;
            try { wake.Set(); } catch (ObjectDisposedException) { }
        }

        public void Stop()
        {
            enabled = false;
            if (!disposed) try { wake.Set(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            enabled = false;
            disposed = true;
            try { wake.Set(); } catch (ObjectDisposedException) { }
        }

        private void Say(string message)
        {
            if (message == lastMessage) return;
            lastMessage = message;
            try { if (report != null) report(message); } catch { }
        }

        private void WorkerMain()
        {
            try
            {
                while (!disposed)
                {
                    if (enabled)
                    {
                        try
                        {
                            if (manager == null && !Connect()) { enabled = false; continue; }
                            if (enabled) BoostActiveJobs();
                        }
                        catch (Exception ex)
                        {
                            Say("BITS prioritization stopped: " + ex.Message);
                            enabled = false;
                        }
                    }
                    if (!enabled && manager != null) Disconnect();
                    wake.WaitOne(enabled ? 5000 : Timeout.Infinite);
                }
            }
            finally
            {
                Disconnect();
                wake.Dispose();
            }
        }

        private bool Connect()
        {
            instanceMutex = new Mutex(false, "Local\\CodexFastTransferBits-" + ownerSid);
            try { ownsMutex = instanceMutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex)
            {
                instanceMutex.Dispose(); instanceMutex = null;
                Say("BITS prioritization is already managed by another Fast Transfer window.");
                return false;
            }
            try
            {
                AssertLocalJournal();
                externallyChanged.Clear();
                LoadJournal();
                manager = (IBackgroundCopyManager)Activator.CreateInstance(Type.GetTypeFromCLSID(
                    new Guid("4991d34b-80a1-4291-83b6-3328366b9097"), true));
                if (originals.Count > 0)
                {
                    RestoreJobs();
                    if (originals.Count > 0)
                        throw new IOException("Some previous BITS priorities could not be restored. Recovery record: " + journalPath);
                }
                return true;
            }
            catch
            {
                Disconnect();
                throw;
            }
        }

        private void Disconnect()
        {
            try
            {
                if (manager != null && originals.Count > 0)
                {
                    RestoreJobs();
                    if (originals.Count > 0)
                        Say("BITS priority restoration is incomplete; recovery information remains at " + journalPath);
                    else Say("Original BITS priorities restored.");
                }
            }
            catch (Exception ex) { Say("BITS priorities could not all be restored: " + ex.Message + ". Recovery: " + journalPath); }
            finally
            {
                Release(manager); manager = null;
                if (ownsMutex && instanceMutex != null) instanceMutex.ReleaseMutex();
                ownsMutex = false;
                if (instanceMutex != null) instanceMutex.Dispose();
                instanceMutex = null;
            }
        }

        private Dictionary<Guid, IBackgroundCopyJob> ReadJobs()
        {
            var jobs = new Dictionary<Guid, IBackgroundCopyJob>();
            IEnumBackgroundCopyJobs iterator = null;
            try
            {
                manager.EnumJobs(0, out iterator); // Never enumerate other users/system jobs.
                while (true)
                {
                    IBackgroundCopyJob job = null;
                    uint fetched;
                    iterator.Next(1, out job, out fetched);
                    if (fetched == 0) { Release(job); break; }
                    try
                    {
                        Guid id; string owner;
                        job.GetId(out id); job.GetOwner(out owner);
                        if (owner == ownerSid && !jobs.ContainsKey(id)) { jobs.Add(id, job); job = null; }
                    }
                    finally { Release(job); }
                }
                return jobs;
            }
            catch { foreach (var job in jobs.Values) Release(job); throw; }
            finally { Release(iterator); }
        }

        private void BoostActiveJobs()
        {
            Dictionary<Guid, IBackgroundCopyJob> jobs = ReadJobs();
            int active = 0;
            try
            {
                foreach (var pair in jobs)
                {
                    if (!enabled || disposed) break;
                    if (externallyChanged.Contains(pair.Key)) continue;
                    int state, priority;
                    pair.Value.GetState(out state); pair.Value.GetPriority(out priority);
                    bool eligible = state == 0 || state == 1 || state == 2 || state == 5;
                    int original;
                    if (originals.TryGetValue(pair.Key, out original))
                    {
                        if (priority != 0)
                        {
                            // The owning app changed it; its choice wins.
                            externallyChanged.Add(pair.Key);
                            originals.Remove(pair.Key); SaveJournal();
                            continue;
                        }
                        if (!eligible)
                        {
                            if (state == 3 || state == 4) pair.Value.SetPriority(original);
                            originals.Remove(pair.Key); SaveJournal();
                            continue;
                        }
                    }
                    else if (eligible && priority >= 1 && priority <= 3)
                    {
                        originals.Add(pair.Key, priority);
                        SaveJournal(); // Durable recovery precedes the only BITS mutation.
                        pair.Value.SetPriority(0);
                    }
                    if (eligible) active++;
                }
                var gone = new List<Guid>();
                foreach (Guid id in originals.Keys) if (!jobs.ContainsKey(id)) gone.Add(id);
                foreach (Guid id in gone) originals.Remove(id);
                if (gone.Count > 0) SaveJournal();
                if (active == 0)
                    Say("No active Windows BITS transfers for your account. This feature does not control Sync.com, Dropbox or browser downloads.");
                else
                    Say("Windows BITS foreground priority active for " + active.ToString(CultureInfo.InvariantCulture) +
                        " transfer(s). Original priorities are restored when this option or the app closes.");
            }
            finally { foreach (var job in jobs.Values) Release(job); }
        }

        private void RestoreJobs()
        {
            Dictionary<Guid, IBackgroundCopyJob> jobs = ReadJobs();
            var completed = new List<Guid>();
            try
            {
                foreach (var pair in originals)
                {
                    IBackgroundCopyJob job;
                    if (!jobs.TryGetValue(pair.Key, out job)) { completed.Add(pair.Key); continue; }
                    try
                    {
                        int priority, state;
                        job.GetPriority(out priority); job.GetState(out state);
                        if (priority == 0 && state < 6) job.SetPriority(pair.Value);
                        // Changed priorities and completed jobs need no alteration.
                        completed.Add(pair.Key);
                    }
                    catch (Exception ex) { Say("Could not restore BITS job " + pair.Key.ToString("D") + ": " + ex.Message); }
                }
                foreach (Guid id in completed) originals.Remove(id);
                SaveJournal();
            }
            finally { foreach (var job in jobs.Values) Release(job); }
        }

        private void AssertLocalJournal()
        {
            string directory = Path.GetDirectoryName(journalPath);
            for (string current = directory; !String.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("BITS recovery directory must not be a redirected folder: " + current);
            }
            if (File.Exists(journalPath) && (File.GetAttributes(journalPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("BITS recovery journal must not be a link: " + journalPath);
        }

        private void LoadJournal()
        {
            originals.Clear();
            if (!File.Exists(journalPath)) return;
            var info = new FileInfo(journalPath);
            if (info.Length > 1024 * 1024) throw new IOException("BITS recovery journal is unexpectedly large.");
            string[] lines = File.ReadAllLines(journalPath, Encoding.UTF8);
            if (lines.Length == 0 || lines[0] != "FastTransfer BITS v1 " + ownerSid)
                throw new IOException("BITS recovery journal has an unexpected format or owner.");
            for (int i = 1; i < lines.Length; i++)
            {
                if (String.IsNullOrWhiteSpace(lines[i])) continue;
                string[] values = lines[i].Split('|');
                Guid id; int priority;
                if (values.Length != 2 || !Guid.TryParse(values[0], out id) ||
                    !Int32.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out priority) ||
                    priority < 1 || priority > 3 || originals.ContainsKey(id))
                    throw new IOException("BITS recovery journal contains an invalid record.");
                originals.Add(id, priority);
            }
        }

        private void SaveJournal()
        {
            AssertLocalJournal();
            string directory = Path.GetDirectoryName(journalPath);
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, ".bits-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var content = new StringBuilder("FastTransfer BITS v1 " + ownerSid + Environment.NewLine);
                foreach (var pair in originals)
                    content.Append(pair.Key.ToString("D")).Append('|').Append(pair.Value.ToString(CultureInfo.InvariantCulture)).AppendLine();
                byte[] bytes = new UTF8Encoding(false).GetBytes(content.ToString());
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (File.Exists(journalPath)) File.Replace(temp, journalPath, null);
                else File.Move(temp, journalPath);
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (Exception ex) { Say("Could not remove temporary recovery file " + temp + ": " + ex.Message); }
            }
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }

    [ComImport, Guid("5ce34c0d-0dc9-4c1f-897c-daa1b78cee7c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IBackgroundCopyManager
    {
        void CreateJob([MarshalAs(UnmanagedType.LPWStr)] string name, int type, out Guid id, out IBackgroundCopyJob job);
        void GetJob(ref Guid id, out IBackgroundCopyJob job);
        void EnumJobs(uint flags, out IEnumBackgroundCopyJobs jobs);
        void GetErrorDescription(int result, uint language, [MarshalAs(UnmanagedType.LPWStr)] out string description);
    }

    [ComImport, Guid("1af4f612-3b71-466f-8f58-7b6f73ac57ad"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumBackgroundCopyJobs
    {
        void Next(uint count, out IBackgroundCopyJob job, out uint fetched);
        void Skip(uint count);
        void Reset();
        void Clone(out IEnumBackgroundCopyJobs jobs);
        void GetCount(out uint count);
    }

    [ComImport, Guid("37668d37-507e-4160-9316-26306d150b12"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IBackgroundCopyJob
    {
        void AddFileSet(uint count, IntPtr files);
        void AddFile([MarshalAs(UnmanagedType.LPWStr)] string remote, [MarshalAs(UnmanagedType.LPWStr)] string local);
        void EnumFiles(out IntPtr files);
        void Suspend();
        void Resume();
        void Cancel();
        void Complete();
        void GetId(out Guid id);
        void GetJobType(out int type);
        void GetProgress(IntPtr progress);
        void GetTimes(IntPtr times);
        void GetState(out int state);
        void GetError(out IntPtr error);
        void GetOwner([MarshalAs(UnmanagedType.LPWStr)] out string owner);
        void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] out string description);
        void SetPriority(int priority);
        void GetPriority(out int priority);
    }
}
