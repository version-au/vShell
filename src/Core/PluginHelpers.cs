using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace vShell.Core
{
    /// <summary>Reading values out of JSON without the checks every time: a missing or odd value is NaN / "".</summary>
    [PluginApi]
    public static class JsonValue
    {
        /// <summary>A number (also "12.5" as text, true / false as 1 / 0), or NaN.</summary>
        public static double Num(JsonElement e, string name)
        {
            JsonElement v;
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out v)) return double.NaN;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            if (v.ValueKind == JsonValueKind.True) return 1;
            if (v.ValueKind == JsonValueKind.False) return 0;
            double d;
            if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return double.NaN;
        }

        /// <summary>Text (a number as it's written), or "".</summary>
        public static string Str(JsonElement e, string name)
        {
            JsonElement v;
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out v)) return "";
            return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "";
        }

        /// <summary>true / false (also "true", "on", 1), or the fallback.</summary>
        public static bool Bool(JsonElement e, string name, bool fallback = false)
        {
            JsonElement v;
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out v)) return fallback;
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble() != 0;
            if (v.ValueKind == JsonValueKind.String)
            {
                string s = (v.GetString() ?? "").Trim().ToLowerInvariant();
                if (s == "true" || s == "on" || s == "yes" || s == "1") return true;
                if (s == "false" || s == "off" || s == "no" || s == "0") return false;
            }
            return fallback;
        }
    }

    /// <summary>
    /// HttpClients for plugins: one per name (and certificate setting), kept for the whole run like vShell's own - making a new one per
    /// request uses up sockets. They send vShell's User-Agent.
    /// </summary>
    [PluginApi]
    public static class PluginHttp
    {
        static readonly Dictionary<string, HttpClient> Clients = new Dictionary<string, HttpClient>();

        /// <summary>
        /// The client for name ("uptimekuma"). ignoreCert = accept a self-signed certificate (a server at home). followRedirects: it follows
        /// them itself, as Handler does (not https -> http; a key header stays with the server it was meant for) - false for one that
        /// GetFollowAsync steers (it decides each hop, and where an API key header may go).
        /// </summary>
        public static HttpClient Client(string name, bool ignoreCert = false, int timeoutSeconds = 15, bool followRedirects = true)
        {
            string key = (name ?? "") + "|" + ignoreCert + "|" + timeoutSeconds + "|" + followRedirects;
            lock (Clients)
            {
                HttpClient c;
                if (Clients.TryGetValue(key, out c)) return c;
                HttpMessageHandler h;
                if (followRedirects) h = Handler(ignoreCert);
                else
                {
                    var plain = new HttpClientHandler { AllowAutoRedirect = false };
                    if (ignoreCert) plain.ServerCertificateCustomValidationCallback = delegate { return true; };
                    h = plain;
                }
                c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)) };
                c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "vShell/" + Updater.CurrentText);
                Clients[key] = c;
                return c;
            }
        }

        sealed class Kept { public HttpClient Client; public string Made; }
        static readonly Dictionary<string, Kept> Own = new Dictionary<string, Kept>();

        /// <summary>
        /// A plugin's one client for its server, with headers sent on every request (an API key; null = none): the same client every
        /// time, made again only when the headers, ignoreCert or the timeout change (a new key in Settings). Built on Handler, so a
        /// redirect to another server goes without the headers. A replaced client is closed a couple of minutes later, so a request
        /// still on its way isn't cut off.
        /// </summary>
        public static HttpClient Client(string name, IDictionary<string, string> headers, bool ignoreCert = false, int timeoutSeconds = 15)
        {
            var made = new System.Text.StringBuilder();
            made.Append(ignoreCert).Append('|').Append(timeoutSeconds);
            if (headers != null) foreach (KeyValuePair<string, string> kv in headers) made.Append('\n').Append(kv.Key).Append('\n').Append(kv.Value);
            string key = made.ToString();
            HttpClient old = null, c;
            lock (Own)
            {
                Kept k;
                if (Own.TryGetValue(name ?? "", out k) && k.Made == key) return k.Client;
                if (k != null) old = k.Client;
                c = new HttpClient(Handler(ignoreCert)) { Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)) };
                c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "vShell/" + Updater.CurrentText);
                if (headers != null)
                    foreach (KeyValuePair<string, string> kv in headers)
                    {
                        if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                        if (kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) c.DefaultRequestHeaders.Remove("User-Agent");
                        c.DefaultRequestHeaders.TryAddWithoutValidation(kv.Key, kv.Value);
                    }
                Own[name ?? ""] = new Kept { Client = c, Made = key };
            }
            if (old != null) Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(delegate { try { old.Dispose(); } catch { } });
            return c;
        }

        /// <summary>
        /// The handler for a plugin's own HttpClient (`new HttpClient(PluginHttp.Handler(ignoreCert))`) when it puts an API key in a header
        /// of every request: it follows redirects itself (not https -> http), and a redirect to another host - or another port, other than
        /// plain http to https - gets the request without the key headers (only Accept*, User-Agent and the like go along) and without
        /// its body. .NET's own redirects send every header but Authorization wherever the server points. ignoreCert = accept a
        /// self-signed certificate.
        /// </summary>
        public static HttpMessageHandler Handler(bool ignoreCert = false)
        {
            var h = new HttpClientHandler { AllowAutoRedirect = false };
            if (ignoreCert) h.ServerCertificateCustomValidationCallback = delegate { return true; };
            return new KeysStayHome(h);
        }

        /// <summary>
        /// GET, following redirects - also https -> http, which .NET won't (a reverse proxy in front of a device often does that). headers:
        /// extra request headers (an API key), or null - sent only to the same host and port, and never over plain http after https (a
        /// redirect elsewhere gets the request without them). Use a client with followRedirects: false so every hop comes through here.
        /// </summary>
        public static async Task<HttpResponseMessage> GetFollowAsync(HttpClient client, string url, IDictionary<string, string> headers = null, CancellationToken ct = default(CancellationToken))
        {
            Uri first = new Uri(url), at = first;
            for (int i = 0; i < 6; i++)
            {
                var req = new HttpRequestMessage(HttpMethod.Get, at);
                bool sameServer = string.Equals(at.Host, first.Host, StringComparison.OrdinalIgnoreCase) && at.Port == first.Port &&
                                  !(first.Scheme == Uri.UriSchemeHttps && at.Scheme != Uri.UriSchemeHttps);
                if (headers != null && sameServer) foreach (KeyValuePair<string, string> kv in headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                HttpResponseMessage r = await client.SendAsync(req, ct);
                int code = (int)r.StatusCode;
                if (code < 300 || code > 399 || r.Headers.Location == null) return r;
                Uri next = r.Headers.Location.IsAbsoluteUri ? r.Headers.Location : new Uri(at, r.Headers.Location);
                r.Dispose();
                at = next;
            }
            throw new HttpRequestException("too many redirects");
        }

        /// <summary>GET as text (following redirects); throws on an error status.</summary>
        public static async Task<string> GetStringAsync(HttpClient client, string url, IDictionary<string, string> headers = null, CancellationToken ct = default(CancellationToken))
        {
            using (HttpResponseMessage r = await GetFollowAsync(client, url, headers, ct))
            {
                r.EnsureSuccessStatusCode();
                return await r.Content.ReadAsStringAsync(ct);
            }
        }
    }

    /// <summary>
    /// Follows redirects the way .NET does (up to 8; never https -> http; POST becomes GET on 301 / 302 / 303), but what was meant for one
    /// server stays there: a hop to another host or port (plain http -> https on the same host is the same server) goes without the
    /// request's own headers - API keys, cookies set by hand - and is not made at all when it would carry the body along (307 / 308).
    /// </summary>
    internal sealed class KeysStayHome : DelegatingHandler
    {
        static readonly HashSet<string> Harmless = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Accept", "Accept-Charset", "Accept-Encoding", "Accept-Language", "User-Agent", "Cache-Control", "Pragma", "Connection"
        };

        public KeysStayHome(HttpMessageHandler inner) : base(inner) { }

        /// <summary>Is `to` the same server as `from` (same host and port, or its https door)?</summary>
        internal static bool SameServer(Uri from, Uri to)
        {
            if (!string.Equals(from.Host, to.Host, StringComparison.OrdinalIgnoreCase)) return false;
            if (from.Scheme == Uri.UriSchemeHttps && to.Scheme != Uri.UriSchemeHttps) return false;
            if (from.Port == to.Port) return true;
            return from.Scheme == Uri.UriSchemeHttp && to.Scheme == Uri.UriSchemeHttps && from.IsDefaultPort && to.IsDefaultPort;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            for (int hop = 0; ; hop++)
            {
                HttpResponseMessage r = await base.SendAsync(request, ct).ConfigureAwait(false);
                int code = (int)r.StatusCode;
                bool redirect = code == 300 || code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
                if (!redirect || hop >= 8 || r.Headers.Location == null) return r;
                Uri at = request.RequestUri;
                Uri next = r.Headers.Location.IsAbsoluteUri ? r.Headers.Location : new Uri(at, r.Headers.Location);
                if (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps) return r;
                if (at.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps) return r;        // never down to plain http
                bool same = SameServer(at, next);
                bool keepsBody = code == 307 || code == 308;
                if (keepsBody && !same && request.Content != null) return r;                               // the body isn't for anyone else
                if (!keepsBody && (request.Method == HttpMethod.Post || (code == 303 && request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)))
                {
                    request.Method = HttpMethod.Get;
                    request.Content = null;
                }
                request.Headers.Authorization = null;
                if (!same)
                {
                    var drop = new List<string>();
                    foreach (KeyValuePair<string, IEnumerable<string>> h in request.Headers) if (!Harmless.Contains(h.Key)) drop.Add(h.Key);
                    foreach (string name in drop) request.Headers.Remove(name);
                }
                r.Dispose();
                request.RequestUri = next;
            }
        }
    }

    /// <summary>
    /// Asks a server for news in the background: quickly while a module shows it (call Want() each time the module reads the data), slowly
    /// otherwise (for notifications). The poll runs on a worker thread; an exception is logged and it tries again next time.
    /// </summary>
    [PluginApi]
    public sealed class Poller : IDisposable
    {
        readonly Func<Task> _poll;
        readonly string _name;
        CancellationTokenSource _stop;
        readonly SemaphoreSlim _wake = new SemaphoreSlim(0, 1);      // at most one "poll now" waiting: pressing it 5 times is one poll
        long _wantedAt;

        /// <summary>How often while wanted, and while not (TimeSpan.Zero = not at all).</summary>
        public TimeSpan Fast { get; set; }
        public TimeSpan Slow { get; set; }
        /// <summary>How long Want() keeps it fast (30 s).</summary>
        public TimeSpan WantedFor { get; set; }
        /// <summary>When the last poll finished (UTC; MinValue = not yet).</summary>
        public DateTime LastPoll { get; private set; }

        public Poller(string name, Func<Task> poll, TimeSpan fast, TimeSpan slow)
        {
            _name = name ?? "Poller";
            _poll = poll;
            Fast = fast;
            Slow = slow;
            WantedFor = TimeSpan.FromSeconds(30);
            LastPoll = DateTime.MinValue;
        }

        /// <summary>A module wants the data: fast for the next WantedFor (the first call after a quiet spell polls straight away).</summary>
        public void Want()
        {
            bool was = Wanted;
            Interlocked.Exchange(ref _wantedAt, DateTime.UtcNow.Ticks);
            if (!was) PollNow();
        }

        public bool Wanted { get { return DateTime.UtcNow.Ticks - Interlocked.Read(ref _wantedAt) < WantedFor.Ticks; } }

        public bool Running { get { return _stop != null; } }

        /// <summary>Poll now (a setting changed, a button was pressed) instead of waiting.</summary>
        public void PollNow() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

        public void Start()
        {
            if (_stop != null) return;
            var stop = _stop = new CancellationTokenSource();
            Task.Run(async delegate
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        try { await _poll(); }
                        catch (Exception ex) { Log.Write(_name + ": " + ex.Message); }
                        LastPoll = DateTime.UtcNow;
                        if (stop.IsCancellationRequested) return;       // stopped during the poll
                        TimeSpan wait = Wanted ? Fast : Slow;
                        try
                        {
                            if (wait <= TimeSpan.Zero) await _wake.WaitAsync(stop.Token);
                            else await _wake.WaitAsync(wait, stop.Token);
                        }
                        catch (OperationCanceledException) { return; }
                    }
                }
                finally { stop.Dispose(); }     // the loop owns it: Stop only cancels (a poll may still be running)
            });
        }

        public void Stop()
        {
            CancellationTokenSource s = _stop;
            _stop = null;
            if (s != null) s.Cancel();
        }

        public void Dispose() { Stop(); }
    }
}
