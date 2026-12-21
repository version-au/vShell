using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using vShell.Core;
using vShell.Ui;

[assembly: VShellPlugin("vencode", "vEncode",
    Description = "Your vEncode server (makes videos smaller with the GPU): the files encoding now, what's waiting, the GPUs, what finished and the space saved - on a bar or widget, pause or go on, vEncode's notifications here, !ve in the run box, and your vShell colours on its pages.",
    Glyph = "", Group = "Media", Author = "version", Adds = "!ve in the run box, notifications, palette commands, vShell's colours on vEncode's pages", Types = "vEncode")]

namespace VEncode
{
    /// <summary>Settings > Plugins > vEncode (the integration bag "vencode").</summary>
    public sealed class VeSettings
    {
        readonly SettingsBag _b;
        VeSettings(SettingsBag b) { _b = b; }
        public static VeSettings Of(BarSettings s) { return new VeSettings(s.Integration(Plugin.Id)); }

        public string Url { get { return _b.Get("Url", ""); } set { _b.Set("Url", (value ?? "").Trim()); } }
        /// <summary>The app key (protected).</summary>
        public string Key { get { return _b.Get("Key", ""); } set { _b.Set("Key", string.IsNullOrEmpty(value) ? "" : Secret.Protect(value.Trim())); } }
        public bool SendColours { get { return _b.Get("SendColours", true); } set { _b.Set("SendColours", value); } }
        /// <summary>vEncode's own notifications (the ones its Options › Notifications sends to vShell).</summary>
        public bool Notifications { get { return _b.Get("Notifications", true); } set { _b.Set("Notifications", value); } }
        /// <summary>vShell's own: vEncode worked through everything waiting.</summary>
        public bool NotifyDone { get { return _b.Get("NotifyDone", false); } set { _b.Set("NotifyDone", value); } }
        /// <summary>vShell's own: once a day (the first look after 9 AM) what vEncode did.</summary>
        public bool NotifySummary { get { return _b.Get("NotifySummary", false); } set { _b.Set("NotifySummary", value); } }
        /// <summary>The run box keyword (without the !).</summary>
        public string Bang
        {
            get { string v = _b.Get("Bang", "ve").Trim().TrimStart('!').ToLowerInvariant(); return v.Length == 0 ? "ve" : v; }
            set { _b.Set("Bang", value ?? ""); }
        }

        public bool Configured { get { return Url.Length > 0 && Key.Length > 0; } }
    }

    /// <summary>
    /// The vEncode plugin, made like the Tdarr one: the module (running files, the GPUs, what finished, the totals), vEncode's events as
    /// notifications (never replayed at start) plus "finished everything" and a daily summary of vShell's own, !ve in the run box, palette
    /// commands, and vShell's colours on vEncode's pages. Looks every 5 seconds while something shows it, every 30 otherwise.
    /// </summary>
    public sealed class Plugin : IPlugin
    {
        public const string Id = "vencode";
        public const string Source = "vEncode";
        public const string Type = "vEncode";
        /// <summary>Segoe Fluent's TV monitor - a screen, as vEncode's own "Squeeze" icon (the module draws the real one).</summary>
        public const string Glyph = "";
        public const string KindFailed = "vEncode.Failed", KindGpu = "vEncode.Gpu", KindDone = "vEncode.Done", KindSummary = "vEncode.Summary", KindOther = "vEncode.Other";

        /// <summary>The last look (swapped on the UI thread, never changed).</summary>
        public static VeSnapshot Latest = new VeSnapshot();
        public static Poller Poll;
        public static event Action Changed;
        static BarSettings _settings;
        static Dispatcher _ui;
        static long? _seen;               // the last event shown (null = not asked yet: start from now, don't replay)
        static string _themeSent;
        static DateTime _themeTried = DateTime.MinValue;

        public static BarSettings Settings { get { return _settings; } }

        public void Load(PluginHost host)
        {
            _ui = Application.Current != null ? Application.Current.Dispatcher : Dispatcher.CurrentDispatcher;
            Latest = new VeSnapshot();
            host.AddModule(new PluginModule
            {
                Type = Type, Display = "vEncode", ShortName = "vEncode", Glyph = Glyph, Group = "Smart home & more",
                Blurb = "files encoding, the GPUs, space saved", OnBar = true, InWidget = true, HasPopup = true, WidgetSize = new Size(320, 0),
                Needs = delegate (BarSettings s) { return VeSettings.Of(s).Configured ? null : "Set up vEncode in Settings > Plugins > vEncode"; },
                Create = delegate (BarManager mgr, IModuleHost h, ModuleConfig cfg) { return new EncodeModule(mgr, h, cfg); },
                Settings = EncodeModule.BuildSettings,
                BarPicture = Pictures.Bar,
                WidgetPicture = Pictures.Widget
            });
            host.AddIntegration(Source, BuildConnection);
            host.SetUpWhen(delegate (BarSettings s) { return VeSettings.Of(s).Configured; });
            host.OnSettings(OnSettings);

            host.AddNotifyKind(KindFailed, NotifyLevel.Important);
            host.AddNotifyKind(KindGpu, NotifyLevel.Alert);
            host.AddNotifyKind(KindDone, NotifyLevel.Normal);
            host.AddNotifyKind(KindSummary, NotifyLevel.Normal);
            host.AddNotifyKind(KindOther, NotifyLevel.Normal);
            host.AddNotifySource(Source);
            host.AddNotifications(BuildNotifications);

            host.AddBang(Source, delegate (string key, string q, BarSettings s)
            {
                VeSettings c = VeSettings.Of(s);
                if (key != c.Bang || c.Url.Length == 0) return null;
                return new RunAction { Kind = Source, Query = q, Display = "vEncode: the files encoding now, pause or go on" };
            }, RunBox.Rows, delegate (BarSettings s) { return VeSettings.Of(s).Configured ? "!" + VeSettings.Of(s).Bang + " vEncode" : null; });
            host.AddCommands(Source, Commands);
            host.OnPaletteOpening(delegate (BarSettings s) { if (Poll != null && DateTime.UtcNow - Poll.LastPoll > TimeSpan.FromSeconds(20)) Poll.PollNow(); });

            // every 5 seconds while a module (or the run box) shows it, every 30 otherwise (the notifications)
            Poll = new Poller(Source, PollOnce, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
        }

        public void Unload()
        {
            if (Poll != null) { Poll.Stop(); Poll.Dispose(); Poll = null; }
            Latest = new VeSnapshot();
            _themeSent = null;
            _seen = null;
            Daily.Forget();
        }

        static string _configuredFor;

        static void OnSettings(BarSettings s)
        {
            _settings = s;
            if (Poll == null) return;
            VeSettings c = VeSettings.Of(s);
            if (!c.Configured) { Latest = new VeSnapshot(); _seen = null; _configuredFor = null; return; }
            string id = c.Url + "|" + c.Key;
            if (_configuredFor != null && _configuredFor != id) { Latest = new VeSnapshot(); _seen = null; _themeSent = null; Daily.Forget(); }    // another server: start over
            _configuredFor = id;
            if (!Poll.Running) Poll.Start();
            else Poll.PollNow();
            SendTheme(false);       // a theme change in vShell comes here too
        }

        // ---------- looking ----------

        static async Task PollOnce()
        {
            BarSettings s = _settings;
            if (s == null) return;
            VeSettings c = VeSettings.Of(s);
            if (!c.Configured) return;
            VeSnapshot snap;
            try { snap = await VeClient.OverviewAsync(c, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { snap = new VeSnapshot { Ok = false, Checked = true, Error = VeClient.Plain(ex), AtUtc = DateTime.UtcNow }; }
            List<VeEvent> events = null;
            if (snap.Ok && _seen != null && snap.LastEvent > _seen.Value)
            {
                try { events = await VeClient.EventsAsync(c, _seen.Value, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { Log.Write("vEncode: events: " + VeClient.Plain(ex)); }
            }
            Publish(snap, events);
            if (snap.Ok && _themeSent == null) SendTheme(false);
        }

        static void Publish(VeSnapshot snap, List<VeEvent> events)
        {
            if (_ui == null || _ui.CheckAccess()) Apply(snap, events);
            else _ui.BeginInvoke(new Action(delegate { Apply(snap, events); }));
        }

        static void Apply(VeSnapshot snap, List<VeEvent> events)
        {
            VeSnapshot old = Latest;
            // a failed look keeps what was last seen (shown with the error), as the Tdarr plugin does
            if (!snap.Ok && old.Ok)
            {
                if (old.Error != snap.Error) Log.Write("vEncode: " + snap.Error);
                snap = new VeSnapshot
                {
                    Ok = true, Checked = true, Error = snap.Error, Version = old.Version, GivingWayTo = old.GivingWayTo, Paused = old.Paused, UseCpu = old.UseCpu,
                    Running = old.Running, Waiting = old.Waiting, Saved24h = old.Saved24h, Saved7d = old.Saved7d, Gpus = old.Gpus, Libraries = old.Libraries,
                    Recent = old.Recent, HasRecent = old.HasRecent, LastEvent = old.LastEvent, AtUtc = old.AtUtc, Stale = true,
                };
            }
            Latest = snap;
            if (snap.Ok && !snap.Stale)
            {
                // the first look starts from now (older events aren't replayed); after that only as far as the events that came
                if (_seen == null || snap.LastEvent < _seen.Value) _seen = snap.LastEvent;
                else if (events != null)
                {
                    long upTo = _seen.Value;
                    foreach (VeEvent e in events.OrderBy(x => x.Id))
                    {
                        if (e.Id <= upTo) continue;
                        if (e.ToVShell) Tell(e);
                        upTo = e.Id;
                    }
                    if (events.Count == 0) upTo = Math.Max(upTo, snap.LastEvent);
                    _seen = upTo;
                }
                if (_settings != null) Daily.Look(old, snap, VeSettings.Of(_settings));
            }
            Action a = Changed;
            if (a != null) a();
        }

        static DateTime _lastManual = DateTime.MinValue;
        public static void RefreshNow()
        {
            if (Poll == null || DateTime.UtcNow - _lastManual < TimeSpan.FromSeconds(2)) return;
            _lastManual = DateTime.UtcNow;
            Poll.PollNow();
        }

        /// <summary>After an action: look again straight away.</summary>
        public static void LookAgain() { _lastManual = DateTime.MinValue; RefreshNow(); }

        public static string HomeUrl(string path = "/") { return _settings == null ? "" : VeClient.BaseUrl(VeSettings.Of(_settings)) + path; }
        public static void Open(string url) { try { if (url.Length > 0) RunPanel.Open(url); } catch { } }
        public static VeSettings Conn { get { return _settings == null ? null : VeSettings.Of(_settings); } }

        // ---------- actions (null = done, else why not) ----------

        public static async Task<string> PauseAsync(bool pause)
        {
            if (_settings == null) return "Set up vEncode first";
            string err = await VeClient.PauseAsync(VeSettings.Of(_settings), pause);
            LookAgain();
            return err;
        }

        public static async Task<string> StopAsync(VeJob j, bool skip)
        {
            if (_settings == null) return "Set up vEncode first";
            string err = await VeClient.StopAsync(VeSettings.Of(_settings), j, skip);
            LookAgain();
            return err;
        }

        public static async Task<string> RunAnywayAsync(VeJob j)
        {
            if (_settings == null) return "Set up vEncode first";
            string err = await VeClient.RunAnywayAsync(VeSettings.Of(_settings), j);
            LookAgain();
            return err;
        }

        public static async Task<string> AgainAsync(VeFinished f)
        {
            if (_settings == null) return "Set up vEncode first";
            string err = await VeClient.AgainAsync(VeSettings.Of(_settings), f);
            LookAgain();
            return err;
        }

        public static async Task<string> BackAsync(VeFinished f)
        {
            if (_settings == null) return "Set up vEncode first";
            string err = await VeClient.BackAsync(VeSettings.Of(_settings), f);
            LookAgain();
            return err;
        }

        // ---------- notifications: what vEncode says goes to vShell (its Options > Notifications) ----------

        static void Tell(VeEvent e)
        {
            if (_settings == null || !VeSettings.Of(_settings).Notifications) return;
            string kind = e.Group == "failed" ? KindFailed : e.Group == "gpu" ? KindGpu : e.Group == "done" ? KindDone : e.Look == "bad" ? KindFailed : KindOther;
            Post(kind, e.Title, e.Detail, e.Link.Length > 0 ? HomeUrl(e.Link) : HomeUrl("/activity"));
        }

        public static void Post(string kind, string title, string detail, string url)
        {
            try { Notify.Post(Source, title, detail, url, Notify.KindOf(kind), true, null); }
            catch (Exception ex) { Log.Write("vEncode: notify failed: " + ex.Message); }
        }

        public static string Summary(VeSnapshot s)
        {
            if (!s.Checked) return "Not looked at yet";
            if (!s.Ok) return s.Error;
            var bits = new List<string>();
            bits.Add(s.Running.Count == 0 ? "nothing encoding" : s.Running.Count + " encoding");
            bits.Add(s.Waiting.ToString("N0") + " waiting");
            if (s.Paused) bits.Add("paused");
            if (s.GivingWay) bits.Add("giving way to Jellyfin");
            if (s.Saved7d > 0) bits.Add(VeClient.Size(s.Saved7d) + " saved this week");
            if (s.Failed > 0) bits.Add(s.Failed + " couldn't be encoded");
            return string.Join(" · ", bits);
        }

        // ---------- vShell's colours on vEncode's pages ----------

        public static async void SendTheme(bool always)
        {
            BarSettings s = _settings;
            if (s == null) return;
            VeSettings c = VeSettings.Of(s);
            if (!c.Configured || !c.SendColours) return;
            string json;
            try { json = VeClient.ThemeJson(s); } catch (Exception ex) { Log.Write("vEncode: theme: " + ex.Message); return; }
            if (!always && (json == _themeSent || DateTime.UtcNow - _themeTried < TimeSpan.FromSeconds(3))) return;
            _themeTried = DateTime.UtcNow;
            string err = await VeClient.SendThemeAsync(c, json);
            if (err == null) _themeSent = json;
            else Log.Write("vEncode: couldn't send the colours: " + err);
        }

        // ---------- Settings > Plugins > vEncode ----------

        static void BuildConnection(SettingsWindow.SettingsPage p)
        {
            VeSettings c = VeSettings.Of(p.Settings);
            p.Header("vEncode");
            p.Note("vEncode makes your videos smaller with the GPU, from your homelab. vShell shows what it's encoding, what's waiting and the space saved, pauses it or lets it go on, and tells you when something goes wrong.");
            p.Text("Address", delegate { return c.Url; }, delegate (string v) { c.Url = v; }, "e.g. http://192.168.1.20:8440 - vEncode's own address, port 8440");
            p.Secret("App key", "app key", delegate { return c.Key; }, delegate (string v) { c.Key = v; },
                     "In vEncode: Options > Sign-in > Keys for apps > Make a key (it starts ve_). Kept encrypted for your Windows user.");
            p.Check("Send vShell's colours to vEncode", delegate { return c.SendColours; }, delegate (bool v) { c.SendColours = v; if (v) { _themeSent = null; SendTheme(true); } });
            p.Note("vEncode's pages then look like your vShell theme, and follow it when you change it (vEncode: Options > Look).");
            p.Text("Run box keyword (without the !)", delegate { return c.Bang; }, delegate (string v) { c.Bang = v; },
                   "!" + c.Bang + " in a run box shows what's encoding - Enter on the last row pauses or lets it go on.");
            p.Test(delegate { }, TestAsync);
        }

        static async Task<KeyValuePair<bool, string>> TestAsync()
        {
            if (_settings == null) return new KeyValuePair<bool, string>(false, "Fill in the address and key first.");
            VeSettings c = VeSettings.Of(_settings);
            if (!c.Configured) return new KeyValuePair<bool, string>(false, "Fill in the address and key first.");
            try
            {
                VeSnapshot s = await VeClient.OverviewAsync(c, CancellationToken.None);
                Publish(s, null);
                _themeSent = null;
                SendTheme(true);
                string gpu = s.Gpus.Count == 0 ? "no GPU" : string.Join(" and ", s.Gpus.Select(g => g.Name + (g.Works ? "" : " (not encoding)")));
                return new KeyValuePair<bool, string>(true, "Connected - vEncode " + s.Version + ", " + gpu + ". " + Summary(s) + ".");
            }
            catch (Exception ex) { return new KeyValuePair<bool, string>(false, VeClient.Plain(ex)); }
        }

        static void BuildNotifications(SettingsWindow.SettingsPage p)
        {
            VeSettings c = VeSettings.Of(p.Settings);
            p.NotifySection("vEncode notifications", c.Configured, "vEncode");
            p.Check("Show vEncode's notifications", delegate { return c.Notifications; }, delegate (bool v) { c.Notifications = v; p.Redraw(); });
            if (c.Notifications)
            {
                p.Note("Which ones come here is chosen in vEncode: Options > Notifications (vShell or Both) - a file that couldn't be encoded, the GPU stopping or working again, each file done, a new vEncode.");
                p.Kind("A file couldn't be encoded shows as", KindFailed);
                p.Kind("The GPU shows as", KindGpu);
                p.Kind("A file is done shows as", KindDone);
                p.Kind("The rest show as", KindOther);
            }
            p.Check("vEncode finished everything that was waiting", delegate { return c.NotifyDone; }, delegate (bool v) { c.NotifyDone = v; p.Redraw(); });
            if (c.NotifyDone) p.Kind("Finished shows as", KindDone);
            p.Check("Once a day, what vEncode did (the first look after 9 AM: files done, space saved, failures)", delegate { return c.NotifySummary; }, delegate (bool v) { c.NotifySummary = v; p.Redraw(); });
            if (c.NotifySummary) p.Kind("The daily summary shows as", KindSummary);
            p.Note("They arrive within 30 seconds (5 while a vEncode module is showing), without a module too.");
        }

        // ---------- the command palette ----------

        static void Commands(BarSettings s, List<PaletteCommand> into)
        {
            if (!VeSettings.Of(s).Configured) return;
            VeSnapshot snap = Latest;
            into.Add(new PaletteCommand
            {
                Title = "Open vEncode", Detail = snap.Ok ? Summary(snap) : snap.Error, Glyph = Glyph, Source = Source, Words = "encode transcode tdarr gpu queue smaller video", Opens = true,
                Run = delegate (double n) { Open(HomeUrl()); return Task.FromResult<string>(null); }
            });
            if (!snap.Ok) return;
            bool pause = !snap.Paused;
            into.Add(new PaletteCommand
            {
                Title = pause ? "Pause vEncode" : "Let vEncode go on", Detail = Source + " · " + (pause ? "what's encoding finishes, nothing new starts" : snap.Waiting.ToString("N0") + " waiting"),
                Glyph = pause ? "" : "", Source = Source, Words = "encode transcode queue " + (pause ? "stop hold" : "start continue resume unpause"),
                Run = async delegate (double n) { string err = await PauseAsync(pause); return err == null ? PaletteCommand.Worked(pause ? "vEncode is paused" : "vEncode goes on") : "vEncode: " + err; }
            });
            if (!snap.HasRecent) return;
            foreach (VeJob j0 in snap.Running)
            {
                VeJob j = j0;
                into.Add(new PaletteCommand
                {
                    Title = "Stop encoding " + j.Name, Detail = Source + " · " + Math.Floor(j.Percent) + "% · it goes back to waiting", Glyph = "", Source = Source,
                    Words = "encode transcode job cancel stop " + j.Library, Ask = true,
                    Run = async delegate (double n) { string err = await StopAsync(j, false); return err == null ? PaletteCommand.Worked("Stopped " + j.Name) : "vEncode: " + err; }
                });
            }
        }
    }

    /// <summary>vShell's own notifications from the counts: everything waiting is done, and the daily summary (as the Tdarr plugin's).</summary>
    static class Daily
    {
        static int _lastWaiting = -1;
        static DateTime _from = DateTime.MinValue;   // local time the counting started (MinValue = not yet)
        static int _done, _failed;
        static long _saved;

        public static void Forget() { _lastWaiting = -1; _from = DateTime.MinValue; }

        public static void Look(VeSnapshot old, VeSnapshot snap, VeSettings c)
        {
            string url = Plugin.HomeUrl("/history");
            // everything done: there was something waiting, now nothing waits and nothing runs
            if (_lastWaiting > 0 && snap.Waiting == 0 && snap.Running.Count == 0 && c.NotifyDone)
                Plugin.Post(Plugin.KindDone, "vEncode has finished everything that was waiting", snap.SavedAll > 0 ? VeClient.Size(snap.SavedAll) + " saved so far" : "Nothing left to do", url);
            if (snap.Waiting > 0 || snap.Running.Count == 0) _lastWaiting = snap.Waiting;

            DateTime now = DateTime.Now;
            if (_from == DateTime.MinValue) { Start(snap, now); return; }
            if (now < _from.Date.AddDays(1).AddHours(9)) return;
            int done = snap.Done - _done, failed = snap.Failed - _failed;
            long saved = snap.SavedAll - _saved;
            DateTime from = _from;
            Start(snap, now);
            if (!c.NotifySummary) return;
            var bits = new List<string>();
            bits.Add(done <= 0 ? "nothing finished" : done == 1 ? "1 file done" : done + " files done");
            if (saved > 0) bits.Add(VeClient.Size(saved) + " saved");
            if (failed > 0) bits.Add(failed == 1 ? "1 couldn't be encoded" : failed + " couldn't be encoded");
            string since = (now - from).TotalHours < 30 ? "the last day" : "since " + TimeText.Stamp(from);
            Plugin.Post(Plugin.KindSummary, "vEncode: " + string.Join(", ", bits), "In " + since + " · " + snap.Waiting.ToString("N0") + " waiting now", url);
        }

        static void Start(VeSnapshot s, DateTime now) { _from = now; _done = s.Done; _failed = s.Failed; _saved = s.SavedAll; }
    }
}
