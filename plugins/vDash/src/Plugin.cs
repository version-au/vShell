using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using vShell.Core;
using vShell.Ui;

[assembly: VShellPlugin("vdash", "vDash",
    Description = "Your vShell colours on vDash's pages (the nzb360-style dashboard for your home server), kept in step when you change them.",
    Glyph = "", Group = "Servers & network", Author = "version", Adds = "vShell's colours on vDash's pages", Types = "")]

namespace VDash
{
    /// <summary>Settings > Plugins > vDash.</summary>
    public sealed class VhSettings
    {
        readonly SettingsBag _b;
        VhSettings(SettingsBag b) { _b = b; }
        public static VhSettings Of(BarSettings s) { return new VhSettings(s.Integration(Plugin.Id)); }

        public string Url { get { return _b.Get("Url", ""); } set { _b.Set("Url", (value ?? "").Trim()); } }
        /// <summary>The app key (protected).</summary>
        public string Key { get { return _b.Get("Key", ""); } set { _b.Set("Key", string.IsNullOrEmpty(value) ? "" : Secret.Protect(value.Trim())); } }
        public bool SendColours { get { return _b.Get("SendColours", true); } set { _b.Set("SendColours", value); } }

        public bool Configured { get { return Url.Length > 0 && Key.Length > 0; } }
    }

    /// <summary>
    /// Keep it simple (V, 2026-12-06): only the colours. They go on every settings change that alters them, and - until vDash has taken
    /// them once - on a slow timer, so a vDash that was off when vShell started still gets them.
    /// </summary>
    public sealed class Plugin : IPlugin
    {
        public const string Id = "vdash";
        public const string Source = "vDash";

        static BarSettings _settings;
        static string _sent;
        static DateTime _tried = DateTime.MinValue;
        static Poller _poll;

        public void Load(PluginHost host)
        {
            host.AddIntegration(Source, BuildConnection);
            host.SetUpWhen(delegate (BarSettings s) { return VhSettings.Of(s).Configured; });
            host.OnSettings(delegate (BarSettings s)
            {
                _settings = s;
                if (VhSettings.Of(s).Configured && _poll != null && !_poll.Running) _poll.Start();
                SendTheme(false);
            });
            host.AddCommands(Source, Commands);
            // nothing to show, so one slow pace: only tries again while vDash hasn't taken the colours
            _poll = new Poller(Source, delegate { if (_sent == null) SendTheme(false); return Task.CompletedTask; }, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }

        public void Unload()
        {
            if (_poll != null) { _poll.Stop(); _poll.Dispose(); _poll = null; }
            _sent = null;
        }

        // ---------- the colours ----------

        /// <summary>vShell's colours in vSuite.Web's WebTheme fields (the same as vProxy's, vPatch's and vDeploy's plugins send).</summary>
        static string ThemeJson(BarSettings s)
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

        static async void SendTheme(bool always)
        {
            BarSettings s = _settings;
            if (s == null) return;
            VhSettings c = VhSettings.Of(s);
            if (!c.Configured || !c.SendColours) return;
            string json;
            try { json = ThemeJson(s); } catch (Exception ex) { Log.Write("vDash: theme: " + ex.Message); return; }
            if (!always && (json == _sent || DateTime.UtcNow - _tried < TimeSpan.FromSeconds(3))) return;
            _tried = DateTime.UtcNow;
            string err = await PutThemeAsync(c, json);
            if (err == null) _sent = json;
            else Log.Write("vDash: couldn't send the colours: " + err);
        }

        static HttpClient Http { get { return PluginHttp.Client("vdash", false, 20); } }

        static string BaseUrl(VhSettings c)
        {
            string u = (c.Url ?? "").Trim().TrimEnd('/');
            if (u.Length > 0 && !u.Contains("://")) u = "http://" + u;
            return u;
        }

        static HttpRequestMessage Req(HttpMethod m, VhSettings c, string path)
        {
            var r = new HttpRequestMessage(m, BaseUrl(c) + path);
            string key = Secret.Unprotect(c.Key ?? "");
            if (!string.IsNullOrEmpty(key)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return r;
        }

        /// <summary>Sends a request; the answer's body, or throws with words for the page.</summary>
        static async Task<string> Send(HttpRequestMessage r)
        {
            using (r)
            using (HttpResponseMessage res = await Http.SendAsync(r, CancellationToken.None).ConfigureAwait(false))
            {
                string body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                if ((int)res.StatusCode == 401) throw new InvalidOperationException("vDash didn't take the key - make one in vDash's Options > Sign-in > Apps (it starts vh_)");
                if ((int)res.StatusCode == 302 || body.Contains("<html", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("That address answered with a page, not vDash's API - is it vDash's own address (port 8430)?");
                if (!res.IsSuccessStatusCode)
                {
                    string why = "";
                    try { using (var d = JsonDocument.Parse(body)) why = JsonValue.Str(d.RootElement, "message"); } catch { }
                    throw new InvalidOperationException(why.Length > 0 ? why : "vDash said " + (int)res.StatusCode);
                }
                return body;
            }
        }

        static async Task<string> PutThemeAsync(VhSettings c, string json)
        {
            try
            {
                var r = Req(HttpMethod.Put, c, "/api/v1/theme");
                r.Content = new StringContent(json, Encoding.UTF8, "application/json");
                await Send(r).ConfigureAwait(false);
                return null;
            }
            catch (Exception ex) { return Plain(ex); }
        }

        static string Plain(Exception ex)
        {
            if (ex is TaskCanceledException) return "vDash didn't answer in time";
            if (ex is HttpRequestException h) return "Couldn't reach vDash" + (h.InnerException != null ? ": " + h.InnerException.Message : ": " + h.Message);
            if (ex is JsonException) return "vDash's answer wasn't what was expected";
            return ex.Message;
        }

        // ---------- Settings > Plugins > vDash ----------

        static void BuildConnection(SettingsWindow.SettingsPage p)
        {
            VhSettings c = VhSettings.Of(p.Settings);
            p.Header("vDash");
            p.Note("vDash is the dashboard for your home server: downloads, your library, servers and alerts, on your phone and in a browser. This plugin sends it your vShell colours, so its pages look like your theme.");
            p.Text("Address", delegate { return c.Url; }, delegate (string v) { c.Url = v; }, "e.g. http://192.168.2.80:8430 - vDash's own address, port 8430");
            p.Secret("App key", "app key", delegate { return c.Key; }, delegate (string v) { c.Key = v; },
                     "In vDash: Options > Sign-in > Apps > Make a key (it starts vh_). Kept encrypted for your Windows user.");
            p.Check("Send vShell's colours to vDash", delegate { return c.SendColours; }, delegate (bool v) { c.SendColours = v; if (v) { _sent = null; SendTheme(true); } });
            p.Note("vDash's pages then look like your vShell theme, and follow it when you change it (vDash: Options > Look).");
            p.Test(delegate { }, TestAsync);
        }

        static async Task<KeyValuePair<bool, string>> TestAsync()
        {
            if (_settings == null || !VhSettings.Of(_settings).Configured) return new KeyValuePair<bool, string>(false, "Fill in the address and key first.");
            VhSettings c = VhSettings.Of(_settings);
            try
            {
                string version;
                using (var d = JsonDocument.Parse(await Send(Req(HttpMethod.Get, c, "/api/v1/overview"))))
                    version = JsonValue.Str(d.RootElement, "version");
                _sent = null;
                SendTheme(true);
                return new KeyValuePair<bool, string>(true, "vDash " + version + (c.SendColours ? " - your colours are on their way" : ""));
            }
            catch (Exception ex) { return new KeyValuePair<bool, string>(false, Plain(ex)); }
        }

        // ---------- the command palette ----------

        static void Commands(BarSettings s, List<PaletteCommand> into)
        {
            VhSettings c = VhSettings.Of(s);
            if (!c.Configured) return;
            into.Add(new PaletteCommand
            {
                Title = "Open vDash", Detail = "Downloads, library, servers and alerts", Glyph = "", Source = Source, Words = "dash dashboard downloads nzb360",
                Run = delegate (double n) { try { RunPanel.Open(BaseUrl(c) + "/"); } catch { } return Task.FromResult<string>(null); }
            });
        }
    }
}
