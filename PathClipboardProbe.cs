using System;
namespace FastTransfer {
    internal static class PathClipboardProbe {
        sealed class Fake : IPathReportClipboardBackend {
            internal string Text="user clipboard"; internal bool Owned,Files,Disposed; internal int Calls;
            internal PathClipboardWriteResult? Next;
            public PathClipboardWriteResult TryWrite(string replacement,string expected) {
                Calls++; if(Next.HasValue){var result=Next.Value;Next=null;return result;}
                if(expected!=null && (!Owned || Files || Text!=expected))return PathClipboardWriteResult.Changed;
                Text=replacement;Owned=replacement.Length>0;Files=false;return PathClipboardWriteResult.Success;
            }
            public void Dispose(){Disposed=true;}
        }
        static int checks;
        static void Check(bool condition,string message){if(!condition)throw new Exception(message);checks++;}
        static int Main() {
            var fake=new Fake();var helper=new PathReportClipboard(null,fake);
            helper.Observe(null,true);Check(fake.Calls==0,"Unavailable snapshot");
            helper.Observe(@"C:\one",true);Check(fake.Text==@"C:\one" && fake.Calls==1,"Initial copy");
            helper.Observe(@"C:\one",true);Check(fake.Calls==1,"Unchanged snapshot");
            helper.Observe(@"C:\two",true);Check(fake.Text==@"C:\two","Owned update");
            fake.Text="new user text";fake.Owned=false;
            helper.Observe(@"C:\three",true);Check(helper.AutomaticCopyPaused && fake.Text=="new user text","Preserve newer user copy");
            int before=fake.Calls;helper.Observe(@"C:\four",true);Check(fake.Calls==before,"Paused means no retries");
            helper.CopyNow();Check(fake.Text==@"C:\four" && !helper.AutomaticCopyPaused,"Explicit resume");
            helper.Observe("",true);Check(fake.Text=="","Clear owned text on empty report");
            fake.Text="unrelated";fake.Owned=false;before=fake.Calls;
            helper.Observe("",true);Check(fake.Text=="unrelated" && fake.Calls==before,"Do not clear unrelated text");
            helper.Dispose();Check(fake.Disposed && fake.Calls==before,"Dispose does not copy or clear");
            fake=new Fake();helper=new PathReportClipboard(null,fake);
            helper.Observe("",true);Check(fake.Calls==0,"Initially empty report");helper.Dispose();
            fake=new Fake();helper=new PathReportClipboard(null,fake);
            helper.Observe(@"C:\one",false);Check(fake.Calls==0,"Disabled automatic copying");
            helper.CopyNow();Check(fake.Text==@"C:\one","Explicit copying while automatic disabled");
            helper.Observe(@"C:\two",false);Check(fake.Text==@"C:\one","Disabled update");helper.Dispose();
            fake=new Fake();fake.Next=PathClipboardWriteResult.Busy;helper=new PathReportClipboard(null,fake);
            helper.Observe(@"C:\one",true);Check(helper.AutomaticCopyPaused,"Initial busy pauses");
            before=fake.Calls;fake.Text="later user copy";helper.Observe(@"C:\one",true);
            Check(fake.Calls==before && fake.Text=="later user copy","No delayed unconditional retry");
            helper.CopyNow();Check(fake.Text==@"C:\one","Busy recovery is explicit");
            fake.Next=PathClipboardWriteResult.Busy;helper.Observe(@"C:\two",true);
            Check(!helper.AutomaticCopyPaused && fake.Text==@"C:\one","Owned busy retry allowed");
            fake.Text="user changed";fake.Owned=false;helper.Observe(@"C:\two",true);
            Check(helper.AutomaticCopyPaused && fake.Text=="user changed","Owned retry rechecks ownership");
            helper.CopyNow();fake.Text=@"C:\two";fake.Owned=false;helper.Observe(@"C:\three",true);
            Check(helper.AutomaticCopyPaused && fake.Text==@"C:\two","Equal text from a different owner preserved");
            helper.CopyNow();fake.Files=true;helper.Observe(@"C:\four",true);
            Check(helper.AutomaticCopyPaused,"Explorer file clipboard preserved");helper.Dispose();
            fake=new Fake();helper=new PathReportClipboard(null,fake);helper.Observe("bad\0text",true);
            Check(fake.Calls==0,"Invalid text rejected");helper.Dispose();
            Console.WriteLine(checks+" clipboard state checks passed; the real clipboard was not accessed.");return 0;
        }
    }
}
