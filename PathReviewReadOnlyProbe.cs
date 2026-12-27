using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using FastTransfer;

static class PathReviewReadOnlyProbe
{
    [STAThread]
    static int Main()
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var owner = new Form())
        {
            var inbox = new PathReviewInbox(owner);
            var type = typeof(PathReviewInbox);
            string actual = (string)type.GetField("inboxPath", PrivateInstance).GetValue(inbox);
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Codex", "FastTransfer", "review-paths.txt");
            if (actual != expected) throw new Exception("Unexpected report path.");
            var timer = (Timer)type.GetField("timer", PrivateInstance).GetValue(inbox);
            if (timer.Interval != 5000) throw new Exception("Unexpected polling interval.");
            Type windowType = type.GetNestedType("ReviewWindow", BindingFlags.NonPublic);
            var review = (Form)Activator.CreateInstance(windowType, true);
            if (review.Text != "Review file paths") throw new Exception("Unexpected caption.");
            if (!(bool)windowType.GetProperty("ShowWithoutActivation", PrivateInstance).GetValue(review, null)) throw new Exception("Unexpected automatic activation.");
            windowType.GetMethod("SetPaths", PrivateInstance).Invoke(review, new object[] { @"C:\example\review-only.txt" });
            var paths = (TextBox)windowType.GetField("paths", PrivateInstance).GetValue(review);
            if (!paths.ReadOnly || paths.Text != @"C:\example\review-only.txt") throw new Exception("The path display is not read-only.");
            type.GetField("window", PrivateInstance).SetValue(inbox, review);
            inbox.Dispose();
            if (timer.Enabled || !review.IsDisposed) throw new Exception("Dispose did not stop and close owned controls.");
        }
        Console.WriteLine("PASS: fixed path, polling interval, caption, nonactivation, read-only display and disposal. No dialog shown, report read/written, or clipboard access.");
        return 0;
    }
}
