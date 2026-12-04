using Microsoft.Web.WebView2.Core;

namespace Deducer.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("ต้องติดตั้ง Microsoft Edge WebView2 Runtime ก่อน\nMicrosoft Edge WebView2 Runtime is required.", "DEDUCER");
            return 2;
        }
        var root = GameServices.FindRoot(Path.Combine("web", "dist", "index.html"));
        if (root == null)
        {
            MessageBox.Show("ไม่พบ web/dist: เปิดด้วย DEDUCER.bat\nweb/dist was not found: start with DEDUCER.bat.", "DEDUCER");
            return 2;
        }
        // A fresh copy from a release has only the example; start from it so the app can say what to fill in.
        var settings = Path.Combine(root, "config", "settings.json");
        var example = Path.Combine(root, "config", "settings.example.json");
        if (!File.Exists(settings) && File.Exists(example)) File.Copy(example, settings);
        // The first scan fills the thread pool; spare threads keep the window answering meanwhile.
        ThreadPool.SetMinThreads(64, 64);
        var selfTest = SelfTest.FromArgs(args);
        using var backend = new Backend(root);
        using var form = new MainForm(root, backend, selfTest);
        Application.Run(form);
        return selfTest?.ExitCode ?? 0;
    }
}
