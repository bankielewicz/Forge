// Forge's own classes (see Forge.ps1). Built with FinalPath.cs and KillJob.cs into lib\Forge.Native.dll by
// tools\Build-Native.ps1. Output handlers run on .NET threads, so they only fill a queue; the UI timer drains it.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

// Reads the loading progress that llama-server sends on /models/sse while a model loads.
// With no key given it asks again until the server answers. With a key it makes ONE request and
// never a second one: the caller gives a key only for the server this window started, after it
// checked that this server owns the port. Forge sends the key only here and in LlamaStats (the live
// numbers, below), both times on a connection that the caller checked (Open-CheckedConnection).
public class LlamaLoadProgress {
    public volatile int Status;        // 0 = no answer yet, 200 = events arrive, other = the HTTP code of a refusal
    public volatile string Stage = "";
    public volatile int StageIndex;
    public volatile int StageCount;
    double val;
    public double Value { get { return System.Threading.Volatile.Read(ref val); } }
    System.Threading.CancellationTokenSource cts;

    // Each start and each stop makes a new run number. A reader of an older run can still be on
    // its way out; what it reads is dropped, so the values here are always those of the current run.
    // The run number changes, and every value is written, only while this lock is held. A reader
    // gives its own run number with each write; the write happens only if that is still the
    // current run. So a reader that was stopped cannot write over the values of the next load,
    // not even when it was between its check and its write at the moment of the stop.
    int run;
    readonly object gate = new object();

    void Reset() {
        Status = 0; Stage = ""; StageIndex = 0; StageCount = 0;
        System.Threading.Volatile.Write(ref val, 0.0);
    }

    bool SetStatus(int mine, int code) {
        lock (gate) { if (mine != run) return false; Status = code; return true; }
    }

    public void Start(string url) { Start(url, null, null); }

    // key and sock: see Run. Give them only for the server this window started.
    public void Start(string url, string key, System.Net.Sockets.Socket sock) {
        Stop();
        cts = new System.Threading.CancellationTokenSource();
        var tok = cts.Token;
        int mine;
        lock (gate) { mine = run; }
        System.Threading.Tasks.Task.Run(() => Run(url, key, sock, mine, tok));
    }

    public void Stop() {
        try { if (cts != null) cts.Cancel(); } catch { }
        lock (gate) { run++; Reset(); }
    }

    bool Current(int mine) { lock (gate) { return mine == run; } }

    // With a key, the caller gives a connection that is open already. The caller looked up which
    // process holds its server side and gives the key only when that is the server this window
    // started. The request goes out on that connection and on no other, so a program that takes
    // the port later cannot receive the key.
    async System.Threading.Tasks.Task Run(string url, string key, System.Net.Sockets.Socket sock, int mine, System.Threading.CancellationToken tok) {
        var h = new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        if (!string.IsNullOrEmpty(key)) {
            int used = 0;
            h.ConnectCallback = (ctx, ct) => {
                // one use: a second connection is never made with the key
                if (sock == null || System.Threading.Interlocked.Exchange(ref used, 1) != 0) throw new System.IO.IOException("no checked connection");
                return new System.Threading.Tasks.ValueTask<System.IO.Stream>(new System.Net.Sockets.NetworkStream(sock, true));
            };
        }
        using (var c = new System.Net.Http.HttpClient(h)) {
            c.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            bool withKey = !string.IsNullOrEmpty(key);
            while (!tok.IsCancellationRequested) {
                try {
                    var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
                    if (withKey) { req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key); key = null; }
                    using (var r = await c.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, tok)) {
                        int code = (int)r.StatusCode;
                        if (!SetStatus(mine, code)) return;
                        if (code != 200) {
                            if (code == 401 || code == 403 || code == 404) return;   // refused: do not ask again
                        } else {
                            using (var st = await r.Content.ReadAsStreamAsync(tok))
                            using (var rd = new System.IO.StreamReader(st)) {
                                string line;
                                while ((line = await rd.ReadLineAsync(tok)) != null) { if (!Feed(line, mine)) return; }
                            }
                        }
                    }
                } catch (OperationCanceledException) { return; } catch { if (withKey) { lock (gate) { if (mine == run && Status == 0) Status = -1; } } }
                if (withKey) return;          // one request with the key, whatever its result
                try { await System.Threading.Tasks.Task.Delay(400, tok); } catch { return; }
            }
        }
    }

    // one line of the event stream: "data: {json}". For a test: it writes as the current run.
    public void Feed(string line) { int mine; lock (gate) { mine = run; } Feed(line, mine); }

    // false = this reader is not the current run any more, and nothing was written
    bool Feed(string line, int mine) {
        if (!Current(mine)) return false;
        if (line == null || line.Length > 200000) return true;
        int i = line.IndexOf('{');
        if (i < 0) return true;
        try {
            using (var doc = System.Text.Json.JsonDocument.Parse(line.Substring(i))) {
                System.Text.Json.JsonElement data, prog, e;
                if (!doc.RootElement.TryGetProperty("data", out data) || data.ValueKind != System.Text.Json.JsonValueKind.Object) return true;
                if (data.TryGetProperty("status", out e) && e.ValueKind == System.Text.Json.JsonValueKind.String && e.GetString() == "loaded") {
                    lock (gate) {
                        if (mine != run) return false;
                        System.Threading.Volatile.Write(ref val, 1.0);
                        if (StageCount > 0) StageIndex = StageCount - 1;
                    }
                    return true;
                }
                if (!data.TryGetProperty("progress", out prog) || prog.ValueKind != System.Text.Json.JsonValueKind.Object) return true;
                string cur = "";
                if (prog.TryGetProperty("current", out e) && e.ValueKind == System.Text.Json.JsonValueKind.String) cur = e.GetString() ?? "";
                // a stage name is shown in the window: take only a short plain word
                if (cur.Length > 40 || !System.Text.RegularExpressions.Regex.IsMatch(cur, "^[a-z_]*$")) cur = "";
                int count = 0, index = 0;
                if (prog.TryGetProperty("stages", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Array) {
                    foreach (var x in e.EnumerateArray()) {
                        if (x.ValueKind == System.Text.Json.JsonValueKind.String && x.GetString() == cur) index = count;
                        count++;
                        if (count >= 16) break;
                    }
                }
                double v = 0.0;
                if (prog.TryGetProperty("value", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Number) v = e.GetDouble();
                if (double.IsNaN(v) || v < 0) v = 0; if (v > 1) v = 1;
                lock (gate) {
                    if (mine != run) return false;
                    Stage = cur; StageCount = count; StageIndex = index;
                    System.Threading.Volatile.Write(ref val, v);
                }
            }
        } catch { }
        return true;
    }
}

// The live numbers of the server this window started: /metrics and /slots (plan item 3). The caller opens a
// connection and looks up the process that holds its server side (Open-CheckedConnection); only when that is
// the server this window started does it make this client, with that connection. The client never opens a
// connection of its own: when the connection ends, each later request fails and Spent is true, and the caller
// makes a new checked connection. So the key goes only to the process that was checked.
public class LlamaStats : IDisposable {
    readonly System.Net.Http.HttpClient client;
    readonly System.Net.Sockets.Socket sock;
    int used;
    // true when the connection ended (the server closed it, or said that it will): make a new checked one
    public volatile bool Spent;

    public LlamaStats(System.Net.Sockets.Socket sock) {
        this.sock = sock;
        var h = new System.Net.Http.SocketsHttpHandler {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            MaxConnectionsPerServer = 1,
            PooledConnectionIdleTimeout = System.TimeSpan.FromMinutes(10),
            PooledConnectionLifetime = System.Threading.Timeout.InfiniteTimeSpan
        };
        h.ConnectCallback = (ctx, ct) => {
            // the checked connection, one time; never a second one
            if (System.Threading.Interlocked.Exchange(ref used, 1) != 0) { Spent = true; throw new System.IO.IOException("no checked connection"); }
            return new System.Threading.Tasks.ValueTask<System.IO.Stream>(new System.Net.Sockets.NetworkStream(sock, true));
        };
        client = new System.Net.Http.HttpClient(h) { Timeout = System.TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 << 20 };
    }

    // the answer as { HTTP code, body }; code 0: no answer (the connection ended, the time ran out, or the body was too large)
    public async System.Threading.Tasks.Task<string[]> Get(string url, string key) {
        try {
            using (var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url)) {
                if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                using (var r = await client.SendAsync(req)) {
                    if (r.Headers.ConnectionClose == true) Spent = true;
                    string body = await r.Content.ReadAsStringAsync();
                    return new string[] { ((int)r.StatusCode).ToString(), body };
                }
            }
        } catch { return new string[] { "0", "" }; }
    }

    public void Dispose() {
        try { client.Dispose(); } catch { }
        // a socket that the client never took is closed here
        if (System.Threading.Interlocked.Exchange(ref used, 1) == 0) { try { sock.Dispose(); } catch { } }
    }
}

public sealed class LlamaProcessLine {
    public readonly string Text;
    public readonly bool StandardError;

    public LlamaProcessLine(string text, bool standardError) {
        Text = text;
        StandardError = standardError;
    }
}

public class LlamaProcRunner {
    public Process P;
    public ConcurrentQueue<string> Lines = new ConcurrentQueue<string>();
    // Set this before Start to receive each line here with its source. Leave it null for Lines.
    public ConcurrentQueue<LlamaProcessLine> TaggedLines;
    System.Threading.Tasks.Task<bool>[] readers;

    // Called right after each start, or null. Forge sets it for the server and the test server: it puts the
    // process in the job that ends it with Forge (LlamaKillJob, in an Add-Type of its own). It gives "" or why
    // not. The step runner has none: a build that the end of Forge kills in the middle is worse than one that
    // completes.
    public Func<Process, string> OnStart;
    public string JobError = "";

    public void Start(string exe, string[] args, string cwd, string apiKey) {
        Start(exe, args, cwd, apiKey, null);
    }

    // env, if given, changes the environment of the child (the Visual Studio variables, the Setup test).
    // A null value removes the name, so the child does not get it from Forge's own environment.
    public void Start(string exe, string[] args, string cwd, string apiKey, System.Collections.IDictionary env) {
        // Even a failed start must forget the previous result. Late lines keep their original queue.
        readers = null;
        bool split = SplitOnCr;
        var lines = Lines;
        var tagged = TaggedLines;
        var psi = new ProcessStartInfo(exe) {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = cwd,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env != null) {
            foreach (System.Collections.DictionaryEntry e in env) {
                if (e.Value == null) psi.Environment.Remove((string)e.Key); else psi.Environment[(string)e.Key] = (string)e.Value;
            }
        }
        // the key goes in the child's environment: it does not depend on a file read later
        if (!string.IsNullOrEmpty(apiKey)) psi.Environment["LLAMA_API_KEY"] = apiKey;
        P = new Process { StartInfo = psi };
        P.Start();
        JobError = "";
        if (OnStart != null) { try { JobError = OnStart(P) ?? ""; } catch (Exception e) { JobError = e.Message; } }
        ReadOutput(P.StandardOutput, P.StandardError, split, lines, tagged);
    }

    // True: a line also ends at a carriage return alone (git and cmake draw progress that way).
    // False: a line ends only at a line feed. The server log needs this: one printed line then
    // stays one line here, whatever characters a value in it holds.
    public bool SplitOnCr = true;

    void ReadOutput(System.IO.StreamReader stdout, System.IO.StreamReader stderr, bool split,
                    ConcurrentQueue<string> lines, ConcurrentQueue<LlamaProcessLine> tagged) {
        void Emit(StringBuilder sb, bool standardError) {
            string s = sb.ToString();
            sb.Clear();
            if (s.EndsWith("\r")) s = s.Substring(0, s.Length - 1);
            if (tagged == null) lines.Enqueue(s);
            else tagged.Enqueue(new LlamaProcessLine(s, standardError));
        }

        bool Pump(System.IO.StreamReader r, bool standardError) {
            var sb = new StringBuilder();
            bool eof;
            try {
                int c;
                while ((c = r.Read()) >= 0) {
                    if (c == '\n' || (split && c == '\r')) {
                        if (c == '\r' && r.Peek() == '\n') r.Read();
                        Emit(sb, standardError);
                    } else sb.Append((char)c);
                }
                eof = true;
            } catch { eof = false; }
            // Keep the last text for the log even if the stream failed.
            if (sb.Length > 0) Emit(sb, standardError);
            return eof;
        }

        readers = new[] {
            System.Threading.Tasks.Task.Run(() => Pump(stdout, false)),
            System.Threading.Tasks.Task.Run(() => Pump(stderr, true))
        };
    }

    bool WaitForOutput(int ms) {
        var pair = readers;
        if (pair == null) return false;
        try {
            if (!System.Threading.Tasks.Task.WaitAll(pair, ms)) return false;
            return pair[0].Result && pair[1].Result;
        } catch { return false; }
    }

    // True only after both streams reached their end and queued their last lines.
    // Zero polls. Check the process exit separately and drain the queue after success.
    public bool TryWaitOutput(int ms) { return ms >= 0 && WaitForOutput(ms); }
    public void WaitOutput(int ms) { WaitForOutput(ms); }

    public bool Running { get { return P != null && !P.HasExited; } }
    public int ExitCode { get { return (P != null && P.HasExited) ? P.ExitCode : 0; } }

    // set while a step runs that must not be killed (git writes the source folder)
    public bool Protected;

    public void Stop() {
        if (Protected) return;
        try { if (Running) P.Kill(true); } catch { }
    }
}
