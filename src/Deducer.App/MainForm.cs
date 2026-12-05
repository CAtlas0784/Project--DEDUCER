using System.Collections.Concurrent;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Deducer.App;

internal sealed class MainForm : Form
{
    public const string Origin = "https://deducer.local/";

    private readonly string _dist;
    private readonly Backend _backend;
    private readonly SelfTest? _selfTest;
    private readonly FastRequestScheduler _fastHttp = new(2);
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(23, 23, 26) };

    public MainForm(string root, Backend backend, SelfTest? selfTest)
    {
        (_dist, _backend, _selfTest) = (Path.Combine(root, "web", "dist"), backend, selfTest);
        Text = "DEDUCER";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Color.FromArgb(23, 23, 26);
        var (area, scale) = (Screen.PrimaryScreen!.WorkingArea, DeviceDpi / 96f);
        Size = new Size(Math.Min((int)(1520 * scale), area.Width * 95 / 100), Math.Min((int)(940 * scale), area.Height * 95 / 100));
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_view);
        backend.SetPickers(PickFolder, PickFile);
        Load += async (_, _) =>
        {
            try { await Start(); }
            catch (Exception e)
            {
                if (_selfTest == null) MessageBox.Show(e.Message, "DEDUCER");
                else _selfTest.Fail(e);
                Close();
            }
        };
    }

    protected override bool ShowWithoutActivation => _selfTest != null;

    private string? PickFolder(string? title)
    {
        if (_selfTest != null) return null;
        return Invoke(() =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = string.IsNullOrWhiteSpace(title) ? "Select Silver Palace installation folder" : title,
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false,
            };
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
        });
    }

    private string? PickFile(string? title, string? filter)
    {
        if (_selfTest != null) return null;
        return Invoke(() =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = string.IsNullOrWhiteSpace(title) ? "Select file" : title,
                Filter = string.IsNullOrWhiteSpace(filter) ? "All files (*.*)|*.*" : filter,
                CheckFileExists = true,
            };
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
        });
    }

    private async Task Start()
    {
        // A fixed folder keeps compiled GPU shaders between runs. A self test uses other browser flags, which cannot share it.
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Deducer",
            _selfTest == null ? "WebView2" : "WebView2-selftest");
        var environment = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions(_selfTest == null ? null : SelfTest.BrowserFlags));
        await _view.EnsureCoreWebView2Async(environment);
        var web = _view.CoreWebView2;
        web.Settings.IsStatusBarEnabled = false;
        web.Settings.AreDevToolsEnabled = _selfTest != null;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;

        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested += OnRequest;
        web.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin);
        web.FrameNavigationStarting += (_, e) => e.Cancel = true;
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        web.DownloadStarting += (_, e) => e.Cancel = !e.DownloadOperation.Uri.StartsWith("data:image/png") && !e.DownloadOperation.Uri.StartsWith(Origin);

        if (_selfTest != null) _ = _selfTest.Run(web, Close);
        web.Navigate(Origin);
    }

    private async void OnRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var environment = _view.CoreWebView2.Environment;
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "data" or "blob") return;
        if (!e.Request.Uri.StartsWith(Origin))
        {
            e.Response = environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            return;
        }
        using var deferral = e.GetDeferral();
        // Request objects belong to the UI thread; only plain data goes to the worker.
        var request = Read(e.Request, uri);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        Reply reply;
        try
        {
            var isFast = !request.Path.StartsWith("api/") ||
                request.Path is "api/pipeline/status" or "api/status" or "api/timelines" or "api/system/memory"
                    or "api/pipeline/logs" or "api/pipeline/pause" or "api/pipeline/resume" or "api/pipeline/cancel";
            reply = isFast
                ? await Task.Factory.StartNew(() => Answer(request), CancellationToken.None, TaskCreationOptions.DenyChildAttach, _fastHttp).Unwrap()
                : await Task.Run(() => Answer(request));
        }
        catch (Exception x) { reply = Reply.Error(500, x.Message); }
        _selfTest?.Served(request, reply, started);
        var headers = $"Content-Type: {reply.ContentType}\r\nContent-Length: {reply.Body.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
        if (reply.ContentType.StartsWith("text/html")) headers += "\r\nContent-Security-Policy: " +
            "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; media-src 'self' blob:; connect-src 'self' data: blob:; worker-src 'self' blob:; frame-src 'none'; object-src 'none'; base-uri 'none'";
        if (reply.ExtraHeaders != "") headers += "\r\n" + reply.ExtraHeaders;
        e.Response = environment.CreateWebResourceResponse(Stream(reply.Body), reply.Status, reply.Reason, headers);
    }

    private static MemoryStream Stream(ReadOnlyMemory<byte> body) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(body, out var a) ? new MemoryStream(a.Array!, a.Offset, a.Count, false) : new MemoryStream(body.ToArray());

    private async Task<Reply> Answer(Request request) =>
        request.Path.StartsWith("api/") ? await _backend.Handle(request, request.Path[4..])
        : request.Method == "GET" ? Reply.StaticFile(_dist, request.Path) : Reply.Error(405, "method not allowed");

    private static Request Read(CoreWebView2WebResourceRequest request, Uri uri)
    {
        var body = new MemoryStream();
        request.Content?.CopyTo(body);
        var range = request.Headers.Contains("Range") ? request.Headers.GetHeader("Range") : null;
        return new Request(request.Method, Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')), ParseQuery(uri.Query), body.ToArray(), range);
    }

    internal static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>();
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
            result[Decode(parts[0])] = parts.Length > 1 ? Decode(parts[1]) : "";
        }
        return result;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _fastHttp.Dispose();
        base.Dispose(disposing);
    }

    private sealed class FastRequestScheduler : TaskScheduler, IDisposable
    {
        private readonly BlockingCollection<Task> _queue = new();
        private readonly Thread[] _threads;

        public FastRequestScheduler(int workerCount)
        {
            _threads = Enumerable.Range(0, workerCount).Select(i =>
            {
                var t = new Thread(RunWorker)
                {
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal,
                    Name = $"Deducer-FastHttp-{i}",
                };
                t.Start();
                return t;
            }).ToArray();
        }

        private void RunWorker()
        {
            foreach (var task in _queue.GetConsumingEnumerable())
                TryExecuteTask(task);
        }

        protected override void QueueTask(Task task) => _queue.Add(task);
        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
        protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();

        public void Dispose() => _queue.CompleteAdding();
    }
}
