using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using vShell.Core;
using vShell.Ui;

namespace VEncode
{
    /// <summary>A file being encoded now (/api/v1/overview's running).</summary>
    public sealed class VeJob
    {
        public string Id = "", Library = "", Title = "", File = "", Step = "", Device = "", Gpu = "", Now = "", From = "";
        public double Percent, Fps, Speed;
        /// <summary>Seconds left (-1 = not known yet).</summary>
        public double Left = -1;
        public long Size, Bytes;
        /// <summary>On the CPU (no GPU, or the GPU couldn't); Paused = held while Jellyfin transcodes for someone; Copy = only the tracks change.</summary>
        public bool OnCpu, Paused, Copy;
        public DateTime StartedUtc;

        public string Name { get { return Title.Length > 0 ? Title : File; } }
        /// <summary>"Encoding", "Checking the new file", "Changing the tracks".</summary>
        public string StepText { get { return Copy && Step == "Encoding" ? "Changing the tracks" : Step; } }
        /// <summary>"Intel Arc A380", "the CPU", or "" (vEncode before 0.1.8 doesn't say).</summary>
        public string Where { get { return OnCpu ? "the CPU" : Gpu; } }
        /// <summary>What the new file is heading for, from what's written so far (0 = too early to say).</summary>
        public long Heading { get { return Bytes > 0 && Percent > 3 ? (long)(Bytes / (Percent / 100)) : 0; } }
    }

    /// <summary>One of vEncode's GPUs (0.1.8's gpus) - or the one from the older gpu field.</summary>
    public sealed class VeGpu
    {
        public string Name = "", Device = "", Vendor = "", Api = "";
        public bool Works;
        public List<string> Codecs = new List<string>();
        /// <summary>Files running on it now, and how many it takes at once (Options › Encoder); -1 = not known (older vEncode).</summary>
        public int Running = -1, Places = -1;

        /// <summary>"H.264, HEVC, AV1".</summary>
        public string CodecText { get { return string.Join(", ", Codecs.Select(VeClient.CodecName)); } }
    }

    /// <summary>A library and its counts.</summary>
    public sealed class VeLibrary
    {
        public string Id = "", Name = "", Goal = "";
        public bool On;
        public int Todo, Done, Failed;
        public long Saved;
    }

    /// <summary>A finished file (0.1.8's recent): done, kept (the new one wasn't worth it), failed, or back (the original put back).</summary>
    public sealed class VeFinished
    {
        public string Id = "", Library = "", LibraryId = "", Title = "", File = "", Result = "", Why = "", From = "", To = "";
        public long Before, After, Saved;
        public bool Kept;
        public DateTime AtUtc;
        public double Minutes;

        public bool Failed { get { return Result == "failed"; } }
        /// <summary>A failed or kept file can go back in the queue.</summary>
        public bool CanAgain { get { return Result == "failed" || Result == "kept"; } }
        /// <summary>A done file whose original is still kept can have it put back.</summary>
        public bool CanBack { get { return Result == "done" && Kept; } }

        public string ResultText
        {
            get
            {
                switch (Result)
                {
                    case "done": return Saved > 0 ? VeClient.Size(Saved) + " saved" : "done";
                    case "kept": return "kept the original";
                    case "failed": return "couldn't be encoded";
                    case "back": return "original put back";
                    default: return Result;
                }
            }
        }
    }

    /// <summary>One look at vEncode.</summary>
    public sealed class VeSnapshot
    {
        public bool Ok, Checked;
        /// <summary>The last look failed (Error says why): this is the one before it, kept on show.</summary>
        public bool Stale;
        public string Error = "", Version = "", GivingWayTo = "";
        public bool Paused, UseCpu;
        public List<VeJob> Running = new List<VeJob>();
        public int Waiting;
        public long Saved24h, Saved7d;
        public List<VeGpu> Gpus = new List<VeGpu>();
        public List<VeLibrary> Libraries = new List<VeLibrary>();
        /// <summary>The newest finished files (vEncode 0.1.8; empty before).</summary>
        public List<VeFinished> Recent = new List<VeFinished>();
        /// <summary>vEncode 0.1.8 or newer: it sends recent, gpus and the job actions.</summary>
        public bool HasRecent;
        public long LastEvent;
        public DateTime AtUtc;

        public bool GivingWay { get { return GivingWayTo.Length > 0; } }
        public int Failed { get { return Libraries.Sum(l => l.Failed); } }
        public int Done { get { return Libraries.Sum(l => l.Done); } }
        public long SavedAll { get { return Libraries.Sum(l => l.Saved); } }
        public bool GpuWorks { get { return Gpus.Any(g => g.Works); } }
    }

    /// <summary>Something vEncode did or saw (/api/v1/events).</summary>
    public sealed class VeEvent
    {
        public long Id;
        public string Kind = "", Title = "", Detail = "", Group = "", Link = "", Look = "";
        public bool ToVShell;
    }

    /// <summary>vEncode's API (/api/v1) with the app key from Settings > Plugins > vEncode.</summary>
    public static class VeClient
    {
        static HttpClient Http { get { return PluginHttp.Client("vencode", false, 20); } }

        public static string BaseUrl(VeSettings c)
        {
            string u = (c.Url ?? "").Trim().TrimEnd('/');
            if (u.Length > 0 && !u.Contains("://")) u = "http://" + u;
            return u;
        }

        static HttpRequestMessage Req(HttpMethod m, VeSettings c, string path)
        {
            var r = new HttpRequestMessage(m, BaseUrl(c) + path);
            string key = Secret.Unprotect(c.Key ?? "");
            if (!string.IsNullOrEmpty(key)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return r;
        }

        static async Task<string> Send(HttpRequestMessage r, CancellationToken ct)
        {
            using (r)
            using (HttpResponseMessage res = await Http.SendAsync(r, ct).ConfigureAwait(false))
            {
                string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if ((int)res.StatusCode == 401) throw new InvalidOperationException("vEncode didn't take the key - make one in vEncode's Options > Sign-in > Keys for apps (it starts ve_)");
                if ((int)res.StatusCode == 302 || body.Contains("<html", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("That address answered with a page, not vEncode's API - is it vEncode's own address (port 8440)?");
                if (!res.IsSuccessStatusCode)
                {
                    string why = "";
                    try { using (var d = JsonDocument.Parse(body)) why = JsonValue.Str(d.RootElement, "message"); } catch { }
                    if (why.Length == 0 && (int)res.StatusCode == 404) why = "This vEncode doesn't know that yet - it needs vEncode 0.1.8 or newer";
                    throw new InvalidOperationException(why.Length > 0 ? why : "vEncode said " + (int)res.StatusCode);
                }
                return body;
            }
        }

        static DateTime When(JsonElement e, string name)
        {
            string s = JsonValue.Str(e, name);
            return s.Length > 0 && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset t) ? t.UtcDateTime : DateTime.MinValue;
        }

        static double Num(JsonElement e, string name, double none = 0)
        {
            double v = JsonValue.Num(e, name);
            return double.IsNaN(v) ? none : v;
        }

        static bool Has(JsonElement e, string name) { return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind != JsonValueKind.Null; }

        static List<string> Strings(JsonElement e, string name)
        {
            var l = new List<string>();
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement a) && a.ValueKind == JsonValueKind.Array)
                foreach (JsonElement x in a.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) l.Add(x.GetString());
            return l;
        }

        public static async Task<VeSnapshot> OverviewAsync(VeSettings c, CancellationToken ct)
        {
            return ParseOverview(await Send(Req(HttpMethod.Get, c, "/api/v1/overview"), ct).ConfigureAwait(false));
        }

        public static VeSnapshot ParseOverview(string json)
        {
            var snap = new VeSnapshot { Ok = true, Checked = true, AtUtc = DateTime.UtcNow };
            using (JsonDocument d = JsonDocument.Parse(json))
            {
                JsonElement r = d.RootElement;
                snap.Version = JsonValue.Str(r, "version");
                snap.LastEvent = (long)Num(r, "lastEvent");
                snap.Paused = JsonValue.Bool(r, "paused", false);
                snap.UseCpu = JsonValue.Bool(r, "useCpu", false);
                snap.GivingWayTo = JsonValue.Str(r, "givingWayTo");
                snap.Waiting = (int)Num(r, "waiting");
                snap.Saved24h = (long)Num(r, "saved24h");
                snap.Saved7d = (long)Num(r, "saved7d");
                if (r.TryGetProperty("running", out JsonElement run) && run.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement j in run.EnumerateArray())
                        snap.Running.Add(new VeJob
                        {
                            Id = JsonValue.Str(j, "id"), Library = JsonValue.Str(j, "library"), Title = JsonValue.Str(j, "title"), File = JsonValue.Str(j, "file"),
                            Step = JsonValue.Str(j, "step"), Percent = Num(j, "percent"), Fps = Num(j, "fps"), Speed = Num(j, "speed"), Left = Num(j, "left", -1),
                            Device = JsonValue.Str(j, "device"), Gpu = JsonValue.Str(j, "gpu"), OnCpu = JsonValue.Bool(j, "onCpu", false), Paused = JsonValue.Bool(j, "paused", false),
                            StartedUtc = When(j, "started"), Size = (long)Num(j, "size"), Bytes = (long)Num(j, "bytes"), Now = JsonValue.Str(j, "now"),
                            Copy = JsonValue.Bool(j, "copy", false), From = JsonValue.Str(j, "from"),
                        });
                // the most done first, as Tdarr's
                snap.Running.Sort(delegate (VeJob a, VeJob b) { return b.Percent.CompareTo(a.Percent); });
                if (r.TryGetProperty("gpus", out JsonElement gpus) && gpus.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement g in gpus.EnumerateArray())
                        snap.Gpus.Add(new VeGpu
                        {
                            Name = JsonValue.Str(g, "name"), Device = JsonValue.Str(g, "device"), Vendor = JsonValue.Str(g, "vendor"), Api = JsonValue.Str(g, "api"),
                            Works = JsonValue.Bool(g, "works", false), Codecs = Strings(g, "codecs"), Running = (int)Num(g, "running", -1), Places = (int)Num(g, "places", -1),
                        });
                else if (r.TryGetProperty("gpu", out JsonElement gpu) && gpu.ValueKind == JsonValueKind.Object)
                    // vEncode before 0.1.8: one GPU (its name may be "A and B")
                    snap.Gpus.Add(new VeGpu { Name = JsonValue.Str(gpu, "name"), Device = JsonValue.Str(gpu, "device"), Works = JsonValue.Bool(gpu, "works", false), Codecs = Strings(gpu, "codecs") });
                if (r.TryGetProperty("libraries", out JsonElement libs) && libs.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement l in libs.EnumerateArray())
                        snap.Libraries.Add(new VeLibrary
                        {
                            Id = JsonValue.Str(l, "id"), Name = JsonValue.Str(l, "name"), Goal = JsonValue.Str(l, "goal"), On = JsonValue.Bool(l, "on", true),
                            Todo = (int)Num(l, "todo"), Done = (int)Num(l, "done"), Failed = (int)Num(l, "failed"), Saved = (long)Num(l, "saved"),
                        });
                snap.HasRecent = Has(r, "recent");
                if (snap.HasRecent && r.GetProperty("recent").ValueKind == JsonValueKind.Array)
                    foreach (JsonElement h in r.GetProperty("recent").EnumerateArray())
                        snap.Recent.Add(new VeFinished
                        {
                            Id = JsonValue.Str(h, "id"), AtUtc = When(h, "at"), Library = JsonValue.Str(h, "library"), LibraryId = JsonValue.Str(h, "libraryId"),
                            Title = JsonValue.Str(h, "title"), File = JsonValue.Str(h, "file"), Result = JsonValue.Str(h, "result"), Why = JsonValue.Str(h, "why"),
                            Before = (long)Num(h, "before"), After = (long)Num(h, "after"), Saved = (long)Num(h, "saved"), From = JsonValue.Str(h, "from"), To = JsonValue.Str(h, "to"),
                            Kept = JsonValue.Bool(h, "kept", false), Minutes = Num(h, "minutes"),
                        });
            }
            return snap;
        }

        public static async Task<List<VeEvent>> EventsAsync(VeSettings c, long after, CancellationToken ct)
        {
            return ParseEvents(await Send(Req(HttpMethod.Get, c, "/api/v1/events?after=" + after.ToString(CultureInfo.InvariantCulture)), ct).ConfigureAwait(false));
        }

        public static List<VeEvent> ParseEvents(string json)
        {
            var list = new List<VeEvent>();
            using (JsonDocument d = JsonDocument.Parse(json))
            {
                if (!d.RootElement.TryGetProperty("events", out JsonElement ev) || ev.ValueKind != JsonValueKind.Array) return list;
                foreach (JsonElement e in ev.EnumerateArray())
                    list.Add(new VeEvent
                    {
                        Id = (long)Num(e, "id"), Kind = JsonValue.Str(e, "kind"), Title = JsonValue.Str(e, "title"), Detail = JsonValue.Str(e, "detail"),
                        Group = JsonValue.Str(e, "group"), Link = JsonValue.Str(e, "link"), Look = JsonValue.Str(e, "look"), ToVShell = JsonValue.Bool(e, "toVShell", false),
                    });
            }
            return list;
        }

        // ---------- actions: null = done, else why not ----------

        static async Task<string> Post(VeSettings c, string path)
        {
            try { await Send(Req(HttpMethod.Post, c, path), CancellationToken.None).ConfigureAwait(false); return null; }
            catch (Exception ex) { return Plain(ex); }
        }

        /// <summary>Pause the queue (what runs finishes, nothing new starts) or let it go on.</summary>
        public static Task<string> PauseAsync(VeSettings c, bool pause) { return Post(c, pause ? "/api/v1/pause" : "/api/v1/resume"); }

        /// <summary>Stop a running file: back to waiting, or (skip) left alone until you say. vEncode 0.1.8.</summary>
        public static Task<string> StopAsync(VeSettings c, VeJob j, bool skip) { return Post(c, "/api/v1/jobs/" + Uri.EscapeDataString(j.Id) + "/stop" + (skip ? "?skip=true" : "")); }

        /// <summary>"Run it anyway" on a file paused while Jellyfin transcodes. vEncode 0.1.8.</summary>
        public static Task<string> RunAnywayAsync(VeSettings c, VeJob j) { return Post(c, "/api/v1/jobs/" + Uri.EscapeDataString(j.Id) + "/resume"); }

        /// <summary>A failed or kept file back in the queue, first. vEncode 0.1.8.</summary>
        public static Task<string> AgainAsync(VeSettings c, VeFinished f) { return Post(c, "/api/v1/history/" + Uri.EscapeDataString(f.Id) + "/again"); }

        /// <summary>Put the original back in place of the new file. vEncode 0.1.8.</summary>
        public static Task<string> BackAsync(VeSettings c, VeFinished f) { return Post(c, "/api/v1/history/" + Uri.EscapeDataString(f.Id) + "/back"); }

        /// <summary>vShell's colours, for vEncode's pages (vSuite.Web's WebTheme fields - the same as the vProxy / vDeploy plugins send).</summary>
        public static string ThemeJson(BarSettings s)
        {
            Theme t = Theme.From(s, 12.5, s.WidgetStyle != null ? s.WidgetStyle.CornerRadius : 8);
            string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
            var o = new Dictionary<string, object>
            {
                ["Background"] = Hex(t.BgColor), ["Background2"] = Hex(t.Bg2Color), ["Foreground"] = Hex(t.Fg.Color),
                ["MainAccent"] = Hex(t.MainAccent.Color), ["SecondaryAccent"] = Hex(t.SecondaryAccent.Color),
                ["Gradient"] = t.Gradient, ["GradientAngle"] = t.GradientAngle, ["Radius"] = Math.Round(t.Radius, 1),
            };
            return JsonSerializer.Serialize(o);
        }

        public static async Task<string> SendThemeAsync(VeSettings c, string json)
        {
            try
            {
                var r = Req(HttpMethod.Put, c, "/api/v1/theme");
                r.Content = new StringContent(json, Encoding.UTF8, "application/json");
                await Send(r, CancellationToken.None).ConfigureAwait(false);
                return null;
            }
            catch (Exception ex) { return Plain(ex); }
        }

        public static string Plain(Exception ex)
        {
            if (ex is TaskCanceledException) return "vEncode didn't answer in time";
            if (ex is HttpRequestException h) return "Couldn't reach vEncode" + (h.InnerException != null ? ": " + h.InnerException.Message : ": " + h.Message);
            if (ex is JsonException) return "vEncode's answer wasn't what was expected";
            return ex.Message;
        }

        // ---------- words ----------

        /// <summary>Bytes as vEncode shows them: "38 GB", "1.2 TB", "640 MB".</summary>
        public static string Size(long bytes)
        {
            double b = Math.Abs((double)bytes);
            if (b >= 1e12) return (bytes / 1e12).ToString("0.##") + " TB";
            if (b >= 1e9) return (bytes / 1e9).ToString(b >= 1e11 ? "0" : "0.#") + " GB";
            if (b >= 1e6) return (bytes / 1e6).ToString("0") + " MB";
            return (bytes / 1e3).ToString("0") + " KB";
        }

        /// <summary>Seconds left as "under a minute", "12 min", "1 h 5 min".</summary>
        public static string Left(double seconds)
        {
            if (seconds < 0) return "";
            if (seconds < 60) return "under a minute";
            var t = TimeSpan.FromSeconds(seconds);
            if (t.TotalHours < 1) return (int)Math.Ceiling(t.TotalMinutes) + " min";
            return (int)t.TotalHours + " h " + t.Minutes + " min";
        }

        public static string CodecName(string key)
        {
            switch ((key ?? "").ToLowerInvariant())
            {
                case "h264": return "H.264";
                case "hevc": return "HEVC";
                case "av1": return "AV1";
                default: return key ?? "";
            }
        }
    }
}
