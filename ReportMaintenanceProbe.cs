using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
namespace FastTransfer {
    internal static class ReportMaintenanceProbe {
        static int checks;
        static void Check(bool condition,string message) { if(!condition)throw new Exception(message); checks++; }
        static int Main(string[] args) {
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"maintenance-checks");
            Directory.CreateDirectory(folder);
            string existing=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"PathEntryDialog.cs");
            string missing=Path.Combine(folder,"never-created-1ea65838943c4f39a8bc193d138c4aef.bin");
            string network=@"\\unreachable.invalid\share\retain.txt";
            string report=Path.Combine(folder,"reference.txt");
            string text="Reference heading\r\n"+existing+"\r\n"+missing+"\r\n"+network+"\r\n";
            File.WriteAllText(report,text,new UTF8Encoding(false));
            var result=ListedPathMaintenance.Refresh(new[]{existing,missing,network},new[]{report},CancellationToken.None);
            Check(result.Errors.Count==0,"Unexpected refresh errors");
            Check(result.MissingSources.SequenceEqual(new[]{missing}),"Missing-source selection");
            Check(result.ReportEntriesRemoved==1,"Report removal count");
            Check(File.ReadAllText(report)==text.Replace(missing+"\r\n",""),"Only missing path line may change");
            Check(result.ReferencePathsText==existing+"\r\n"+network,"Clipboard snapshot excludes headings and missing paths");
            DateTime written=File.GetLastWriteTimeUtc(report);
            result=ListedPathMaintenance.Refresh(new string[0],new[]{report},CancellationToken.None);
            Check(result.ReportEntriesRemoved==0 && result.Errors.Count==0,"Repeated refresh idempotence");
            Check(File.GetLastWriteTimeUtc(report)==written,"Unchanged report must not be rewritten");
            using(var locked=new FileStream(report,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
                result=ListedPathMaintenance.Refresh(new string[0],new[]{report},CancellationToken.None);
                Check(result.Errors.Count==1 && result.ReferencePathsText==null,"Locked report retained");
            }
            Check(File.ReadAllText(report)==text.Replace(missing+"\r\n",""),"Locked report unchanged");
            string emptyReport=Path.Combine(folder,"all-missing.txt");
            File.WriteAllText(emptyReport,missing+"\r\n");
            result=ListedPathMaintenance.Refresh(new string[0],new[]{emptyReport},CancellationToken.None);
            Check(result.ReportEntriesRemoved==1 && result.ReferencePathsText=="","All-missing report gives empty path snapshot");
            Check(File.ReadAllText(emptyReport).Contains("No reported paths remain."),"Empty review has a readable message");
            string invalid=Path.Combine(folder,"invalid-utf8.txt");
            File.WriteAllBytes(invalid,new byte[]{255});
            result=ListedPathMaintenance.Refresh(new string[0],new[]{invalid},CancellationToken.None);
            Check(result.Errors.Count==1 && File.ReadAllBytes(invalid).SequenceEqual(new byte[]{255}),"Invalid text must remain unchanged");
            var cancellation=new CancellationTokenSource();cancellation.Cancel();
            bool cancelled=false;
            try { ListedPathMaintenance.Refresh(new[]{missing},new[]{report},cancellation.Token); }
            catch(OperationCanceledException) {cancelled=true;}
            Check(cancelled,"Cancellation before work");
            Console.WriteLine(checks+" report maintenance checks passed; no listed file was deleted.");
            return 0;
        }
    }
}
