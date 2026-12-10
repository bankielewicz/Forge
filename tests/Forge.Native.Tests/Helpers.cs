using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Forge.Native.Tests {
    // Waits by asking again, with an end: no fixed sleeps.
    static class Wait {
        public static bool Until(Func<bool> f, int ms = 10000) {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { if (f()) return true; Thread.Sleep(20); }
            return f();
        }
    }

    // A small HTTP server on 127.0.0.1 only, on a port that Windows picks. For each request it calls Respond with
    // the number of the request (from 0) and its head; the answer is written as it is. An answer that holds
    // "<HOLD>" is written up to that mark, then the rest when Release is called. null: the connection closes with
    // no answer. After an answer with "Connection: close" the connection closes.
    sealed class TinyServer : IDisposable {
        readonly TcpListener listener;
        readonly Func<int, string, string> respond;
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        readonly TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count;
        public int Port;
        public int Connections;
        public int ClosedByClient;
        public readonly ConcurrentQueue<string> Heads = new ConcurrentQueue<string>();
        public int Count { get { return Volatile.Read(ref count); } }

        public TinyServer(Func<int, string, string> respond) {
            this.respond = respond;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task.Run(AcceptLoop);
        }

        public string Url(string path) { return "http://127.0.0.1:" + Port + path; }
        public void Release() { release.TrySetResult(true); }

        async Task AcceptLoop() {
            while (!cts.IsCancellationRequested) {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync(); } catch { return; }
                Interlocked.Increment(ref Connections);
                _ = Task.Run(() => Serve(c));
            }
        }

        async Task Serve(TcpClient c) {
            using (c) {
                var s = c.GetStream();
                while (true) {
                    string head = await ReadHead(s);
                    if (head == null) { Interlocked.Increment(ref ClosedByClient); return; }
                    int i = Interlocked.Increment(ref count) - 1;
                    Heads.Enqueue(head);
                    string r = respond(i, head);
                    if (r == null) return;
                    int hold = r.IndexOf("<HOLD>", StringComparison.Ordinal);
                    try {
                        if (hold >= 0) {
                            await Write(s, r.Substring(0, hold));
                            await Task.WhenAny(release.Task, Task.Delay(Timeout.Infinite, cts.Token));
                            await Write(s, r.Substring(hold + 6));
                            return;
                        }
                        await Write(s, r);
                    } catch { return; }
                    if (r.IndexOf("Connection: close", StringComparison.OrdinalIgnoreCase) >= 0) return;
                }
            }
        }

        static async Task Write(Stream s, string t) {
            var b = Encoding.UTF8.GetBytes(t);
            await s.WriteAsync(b, 0, b.Length);
            await s.FlushAsync();
        }

        static async Task<string> ReadHead(Stream s) {
            var sb = new StringBuilder();
            var one = new byte[1];
            while (true) {
                int n;
                try { n = await s.ReadAsync(one, 0, 1); } catch { return null; }
                if (n == 0) return null;
                sb.Append((char)one[0]);
                if (sb.Length >= 4 && sb.ToString(sb.Length - 4, 4) == "\r\n\r\n") return sb.ToString();
            }
        }

        public void Dispose() {
            cts.Cancel();
            release.TrySetResult(true);
            try { listener.Stop(); } catch { }
        }

        // an answer with a body of a known length (the connection stays open)
        public static string Ok(string body, string extra = "") {
            return "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n" + extra + "\r\n" + body;
        }
        public static string Code(int code, string body = "") {
            return "HTTP/1.1 " + code + " X\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body;
        }
        // an event stream that ends when the connection closes
        public static string Events(params string[] lines) {
            return "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n" + string.Join("", Array.ConvertAll(lines, l => l + "\n\n"));
        }
        public static Socket Connect(int port) {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            s.Connect(new IPEndPoint(IPAddress.Loopback, port));
            return s;
        }
    }

    // harmless child processes: pwsh that prints, sleeps or exits; never llama-server
    static class Child {
        public static readonly string Pwsh = FindPwsh();
        static string FindPwsh() {
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
                try { var p = Path.Combine(d.Trim('"'), "pwsh.exe"); if (File.Exists(p)) return p; } catch { }
            }
            return "pwsh.exe";
        }
        public static string[] Cmd(string command) { return new[] { "-NoProfile", "-NonInteractive", "-Command", command }; }
        public static string Temp { get { return Path.GetTempPath(); } }
        public static Process Sleeper() {
            var psi = new ProcessStartInfo(Pwsh) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var a in Cmd("Start-Sleep -Seconds 60")) psi.ArgumentList.Add(a);
            return Process.Start(psi);
        }
        public static void Kill(Process p) { try { if (p != null && !p.HasExited) p.Kill(true); } catch { } }
    }
}
