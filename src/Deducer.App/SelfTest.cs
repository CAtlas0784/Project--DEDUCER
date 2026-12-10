using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Deducer.App;

/// <summary>
/// <c>--selftest OUT [--script FILE.js]</c> drives the real window and saves pictures and a log in OUT.
/// The script runs inside the page with <c>await shot(name)</c>, <c>log(value)</c>, <c>sleep(ms)</c>,
/// <c>until(fn, ms)</c> and <c>cdp(method, params)</c>.
/// </summary>
internal sealed class SelfTest
{
    public const string BrowserFlags = "--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --autoplay-policy=no-user-gesture-required";

    private readonly string _output;
    private readonly string? _script;
    private readonly long _launched = Stopwatch.GetTimestamp();
    private readonly StreamWriter _log;

    public int ExitCode { get; private set; } = 1;

    private SelfTest(string output, string? script)
    {
        Directory.CreateDirectory(output);
        (_output, _script) = (output, script);
        _log = new StreamWriter(Path.Combine(output, "selftest.log"), false, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public static SelfTest? FromArgs(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        return args.Contains("--selftest") ? new SelfTest(Path.GetFullPath(Value("--selftest") ?? "selftest"), Value("--script")) : null;
    }

    public void Fail(Exception e) => Write($"FAILED {e.Message}");

    public void Served(Request request, Reply reply, long started, long began = 0)
    {
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // Textures are logged every time, with where the time went: waiting for a worker (q), the handler (run), and the
        // thread pool / GC state when the answer was ready.
        var texture = request.Path == "api/texture";
        if (reply.Status >= 400 || ms > 300 || texture)
        {
            var q = began == 0 ? 0 : Stopwatch.GetElapsedTime(started, began).TotalMilliseconds;
            var extra = texture ? $" q={q:F0}ms run={ms - q:F0}ms pool={ThreadPool.PendingWorkItemCount}/{ThreadPool.ThreadCount} gc2={GC.CollectionCount(2)}" : "";
            Write($"http {reply.Status} {ms:F0}ms {reply.Body.Length}B {request.Method} {request.Path} {request.Query.GetValueOrDefault("path")}{extra}");
        }
    }

    public async Task Run(CoreWebView2 web, Action close)
    {
        var loaded = new TaskCompletionSource();
        web.NavigationCompleted += (_, e) => { Write($"page loaded={e.IsSuccess}"); loaded.TrySetResult(); };
        web.WebMessageReceived += async (_, e) =>
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            var m = message.RootElement;
            var value = m.TryGetProperty("value", out var v) ? v : default;
            switch (m.GetProperty("type").GetString())
            {
                case "log": Write(value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText()); break;
                case "shot": await Finish(web, m, await Shot(web, value.GetString()!)); break;
                case "cdp":
                    string result;
                    try { result = await web.CallDevToolsProtocolMethodAsync(m.GetProperty("method").GetString()!, value.GetRawText()); }
                    catch (Exception x) { result = JsonSerializer.Serialize(new { error = x.Message }); }
                    await Finish(web, m, result);
                    break;
                case "done":
                    ExitCode = value.GetString() == "ok" ? 0 : 1;
                    Write("done " + value.GetString());
                    close();
                    break;
            }
        };
        await loaded.Task;
        await web.ExecuteScriptAsync(Bridge + "(async()=>{try{" + (_script == null ? Tour : await File.ReadAllTextAsync(_script)) +
                                     "\n;send('done','ok')}catch(e){send('done','error '+(e&&e.stack||e))}})()");
    }

    private static Task Finish(CoreWebView2 web, JsonElement message, string json) =>
        web.ExecuteScriptAsync($"__reply({message.GetProperty("id").GetInt32()},{json})");

    private async Task<string> Shot(CoreWebView2 web, string name)
    {
        var file = Path.Combine(_output, string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".png");
        await using (var stream = File.Create(file)) await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        Write($"shot {file}");
        return "true";
    }

    private void Write(string line) => _log.WriteLine($"{Stopwatch.GetElapsedTime(_launched).TotalSeconds,7:F2} {line}");

    private const string Bridge = """
        (()=>{let n=0;const waiting=new Map();
        window.send=(type,value,more)=>chrome.webview.postMessage({type,value,...more});
        const ask=(type,value,more)=>new Promise(r=>{waiting.set(++n,r);send(type,value,{id:n,...more})});
        window.__reply=(id,value)=>{waiting.get(id)?.(value);waiting.delete(id)};
        window.log=v=>send('log',v===undefined?'undefined':v);
        window.sleep=ms=>new Promise(r=>setTimeout(r,ms));
        window.until=async(f,ms=60000)=>{const end=performance.now()+ms;for(;;){const v=await f();if(v)return v;if(performance.now()>end)throw new Error('timeout: '+f);await sleep(50)}};
        window.shot=async name=>{await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));return ask('shot',name)};
        window.cdp=(method,value={})=>ask('cdp',value,{method});
        window.api=async(route,params={})=>{const r=await fetch('/api/'+route+'?'+new URLSearchParams(params));return r.ok?r.json():{error:r.status,...await r.json().catch(()=>({}))}};
        window.page=async(id,params)=>{location.hash='#/'+id+(params?'?'+new URLSearchParams(params):'');await sleep(600);await until(()=>!document.querySelector('.animate-spin'))};
        addEventListener('error',e=>log('page error '+e.message));
        addEventListener('unhandledrejection',e=>log('unhandled '+(e.reason&&e.reason.stack||e.reason)));
        const old=console.error;console.error=(...a)=>{log('console '+a.map(x=>x&&x.stack||String(x)).join(' ').slice(0,600));old(...a)};
        })();
        """;

    /// <summary>Every page, with the first entry of each list. Holds no game names.</summary>
    private const string Tour = """
        log(await api('status'));
        log(await api('pipeline/status'));
        for(const id of ['home','library','locked','diagnostics','files','tables','patches','protocol','settings']){await page(id);await shot('page-'+id)}
        for(const [id,route,kind] of [['models','models','skeletal'],['models','models','static'],['timeline','sequences',''],['videos','videos','']]){
          const list=await api(route,{kind,limit:1}), first=(list.items??list)[0];
          if(!first){log('empty '+route);continue}
          await page(id,{path:first.path});await sleep(1500);await shot('page-'+id+(kind&&'-'+kind));
        }
        """;
}
