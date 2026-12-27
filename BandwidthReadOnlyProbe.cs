using System;
using System.Runtime.InteropServices;
using FastTransfer;
class BandwidthReadOnlyProbe
{
    static int Main()
    {
        IBackgroundCopyManager manager = null;
        IEnumBackgroundCopyJobs jobs = null;
        try
        {
            manager = (IBackgroundCopyManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("4991d34b-80a1-4291-83b6-3328366b9097"), true));
            manager.EnumJobs(0, out jobs);
            uint count;
            jobs.GetCount(out count);
            Console.WriteLine("Current-user BITS jobs (read only): " + count);
            IBackgroundCopyJob job;
            uint fetched;
            jobs.Next(1, out job, out fetched);
            if (fetched != 0 && job != null)
            {
                int priority, state; string owner; Guid id;
                job.GetPriority(out priority); job.GetState(out state); job.GetOwner(out owner); job.GetId(out id);
                Console.WriteLine("First job state: " + state + "; priority: " + priority);
                Marshal.ReleaseComObject(job);
            }
            Console.WriteLine("COM enumeration passed; no priority or transfer state was changed.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (jobs != null) Marshal.ReleaseComObject(jobs);
            if (manager != null) Marshal.ReleaseComObject(manager);
        }
    }
}
