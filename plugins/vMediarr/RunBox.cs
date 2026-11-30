using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using vShell.Core;
using vShell.Ui;

namespace VMediarr
{
    // =====================================================================================
    // The run box (as the Seerr / Radarr / Sonarr plugins' and vDeploy's): !media -> requests to approve and what's downloading, Enter on
    // one -> its actions (Approve, Decline / Remove ask with a second Enter); !media title -> TMDB's search with posters, Add from there
    // =====================================================================================
    static class RunBox
    {
        public const string Kind = "vMediarr";

        sealed class State
        {
            public string Item;          // "r12" a request / "q34" a download whose actions are shown, null = the list
            public string Armed;         // an action that asks first: Enter once arms it, again does it
            public string Done;          // what the last action did (shown once, with the list)
            public readonly HashSet<string> Handled = new HashSet<string>();
            public DispatcherTimer Timer;
            public int SearchGen;
        }

        static string G(bool series) { return ((char)(series ? 0xE7F4 : 0xE8B2)).ToString(); }

        public static RunAction Parse(string key, string q, BarSettings s)
        {
            VmSettings c = VmSettings.Of(s);
            if (!c.Configured || c.Bang.Length == 0 || key != c.Bang) return null;
            return new RunAction { Kind = Kind, Query = q, Display = q.Length == 0 ? "vMediarr: requests to approve and what's downloading" : "Search for " + q + " to add to vMediarr" };
        }

        public static void Rows(RunPanel box, RunAction a)
        {
            State st = box.PluginState.TryGetValue("vmediarr", out object o) ? (State)o : null;
            if (st == null) { st = new State(); box.PluginState["vmediarr"] = st; }
            if (!VmSettings.Of(box.Settings).Configured) { box.Status("Set up vMediarr on the Plugins page in Settings first."); return; }

            if (a.Query.Length > 0)
            {
                // a title: Enter searches (the results, with posters, replace the list)
                st.Item = null; st.Armed = null;
                string query = a.Query;
                box.AddRow("", a.Display, null, delegate { box.Remember(box.Text); Search(box, st, query); }, null);
                box.Status("Enter: search TMDB through vMediarr  ·  Add puts it in vMediarr straight away");
                box.Select(0);
                return;
            }

            if (st.Timer == null)
            {
                Plugin.RefreshNow();
                st.Timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                st.Timer.Tick += delegate
                {
                    if (Plugin.Poll != null) Plugin.Poll.Want();
                    RunAction now = RunParser.Parse(box.Text, box.Settings);
                    if (now.Kind != Kind || now.Query.Length > 0 || !box.IsVisible || box.Held) { st.Timer.Stop(); st.Timer = null; st.Item = null; st.Armed = null; return; }
                    int keep = box.Selected;
                    box.Redraw();
                    box.Select(keep);
                };
                st.Timer.Start();
            }
            if (Plugin.Poll != null) Plugin.Poll.Want();
            VmSnapshot snap = Plugin.Latest;
            if (!snap.Checked) { box.Status("Asking vMediarr…"); return; }
            if (!snap.Ok) { box.Status("vMediarr: " + snap.Error); return; }
            Theme t = box.Theme;

            // ---- a request's actions ----
            if (st.Item != null && st.Item.StartsWith("r"))
            {
                VmRequest q = snap.Requests.FirstOrDefault(x => "r" + x.Id == st.Item);
                if (q == null || st.Handled.Contains(st.Item)) { st.Item = null; box.Redraw(); return; }
                box.AddRow("", "Approve", "into vMediarr, searched for", delegate { st.Armed = null; Decide(box, st, q, true); }, null);
                Armed(box, st, "decline|" + q.Id, "", "Decline", "decline " + q.Title, delegate { Decide(box, st, q, false); });
                box.AddRow("", "Open Requests in vMediarr", null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HomeUrl("/requests")); }, null);
                box.AddRow("", "Back to the list", null, delegate { st.Item = null; st.Armed = null; box.Redraw(); }, null);
                box.Status(q.Title + (q.Year > 0 ? " (" + q.Year + ")" : "") + " · " + (q.IsSeries ? (q.Seasons.Length > 0 ? q.Seasons : "series") : "movie") + (q.By.Length > 0 ? " · asked by " + q.By : "") + (q.Is4k ? " · 4K" : ""));
                box.Select(0);
                return;
            }

            // ---- a download's actions ----
            if (st.Item != null && st.Item.StartsWith("q"))
            {
                VmDownload d = snap.Queue.FirstOrDefault(x => "q" + x.Id == st.Item);
                if (d == null || st.Handled.Contains(st.Item)) { st.Item = null; box.Redraw(); return; }
                box.AddRow("", "Open in vMediarr", null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HomeUrl(d.Link)); }, null);
                Armed(box, st, "remove|" + d.Id, "", "Remove from the queue", "remove " + d.Title, delegate { Remove(box, st, d, false); });
                Armed(box, st, "block|" + d.Id, "", "Remove, blocklist it and look for another", "blocklist " + d.Title, delegate { Remove(box, st, d, true); });
                if (d.Release.Length > 0) box.AddRow("", "Copy the release name", null, delegate { try { Clipboard.SetText(d.Release); box.Status("Copied ✓"); } catch { } }, null);
                box.AddRow("", "Back to the list", null, delegate { st.Item = null; st.Armed = null; box.Redraw(); }, null);
                box.Status(d.Title + (d.Episodes.Length > 0 ? " " + d.Episodes : "") + " · " + d.State + (d.State == "downloading" ? " " + Math.Round(d.Progress) + "%" : "") + (d.Message.Length > 0 ? " · " + d.Message : ""));
                box.Select(0);
                return;
            }

            // ---- the list: requests waiting, then what's downloading (problems first) ----
            int n = 0;
            foreach (VmRequest q0 in snap.Requests.Where(x => !st.Handled.Contains("r" + x.Id)))
            {
                if (n++ >= 6) break;
                VmRequest q = q0;
                RunPanel.Row r = box.AddRow(G(q.IsSeries), q.Title + (q.Year > 0 ? "  (" + q.Year + ")" : "") + (q.By.Length > 0 ? "   " + q.By : ""),
                                            "waiting for approval" + (q.Seasons.Length > 0 ? " · " + q.Seasons : ""), delegate { st.Item = "r" + q.Id; st.Armed = null; box.Redraw(); }, null);
                Tint(r, StatusColors.Warn);
            }
            foreach (VmDownload d0 in snap.Queue.Where(x => !st.Handled.Contains("q" + x.Id)).OrderBy(x => x.Problem ? 0 : 1))
            {
                if (n++ >= 9) break;
                VmDownload d = d0;
                string tag = d.Problem ? (d.State == "importFailed" ? "couldn't import" : "failed") : d.State == "downloading" ? Math.Round(d.Progress) + "%" + (d.TimeLeft.Length > 0 ? " · " + d.TimeLeft : "") : d.State;
                RunPanel.Row r = box.AddRow(d.Problem ? "" : "", d.Title + (d.Episodes.Length > 0 ? "  " + d.Episodes : ""), tag, delegate { st.Item = "q" + d.Id; st.Armed = null; box.Redraw(); }, null);
                Tint(r, d.Problem ? StatusColors.Bad : t.MainAccent);
            }
            if (!snap.Full && snap.RequestsWaiting > 0)
                box.AddRow("", "Open Requests in vMediarr", snap.RequestsWaiting + " waiting", delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HomeUrl("/requests")); }, null);
            box.AddRow(Plugin.Glyph, "Open vMediarr", null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HomeUrl("/")); }, null);
            string done = st.Done;
            st.Done = null;
            string bang = VmSettings.Of(box.Settings).Bang;
            box.Status((done != null ? done + "  ·  " : "") + (n == 0 ? "Nothing waiting or downloading" : "Enter: its actions") + "  ·  !" + bang + " title to search and add  ·  " + Plugin.Summary(snap));
            box.Select(0);
        }

        /// <summary>A row that asks first: Enter arms it ("Press Enter again: …"), Enter again runs it.</summary>
        static void Armed(RunPanel box, State st, string key, string glyph, string text, string what, Action run)
        {
            bool armed = st.Armed == key;
            RunPanel.Row r = box.AddRow(glyph, armed ? "Press Enter again: " + what : text, armed ? "confirm" : null, delegate
            {
                if (st.Armed != key) { st.Armed = key; int keep = box.Selected; box.Redraw(); box.Select(keep); return; }
                st.Armed = null;
                run();
            }, null);
            if (armed) r.View.Background = Theme.Faded(box.Theme.MainAccent, 25);
        }

        static void Tint(RunPanel.Row r, Brush b)
        {
            try { ((TextBlock)((Grid)r.View.Child).Children[0]).Foreground = b; } catch { }
        }

        static async void Decide(RunPanel box, State st, VmRequest q, bool approve)
        {
            box.Status((approve ? "Approving " : "Declining ") + q.Title + "…");
            string err = await Plugin.DecideAsync(q, approve);
            if (err != null) { box.Status("vMediarr: " + err); return; }
            box.Remember(box.Text);
            st.Handled.Add("r" + q.Id);
            st.Item = null;
            st.Done = (approve ? "Approved " : "Declined ") + q.Title + " ✓";
            box.Redraw();
        }

        static async void Remove(RunPanel box, State st, VmDownload d, bool blocklist)
        {
            box.Status("Removing " + d.Title + "…");
            string err = await Plugin.RemoveAsync(d, blocklist);
            if (err != null) { box.Status("vMediarr: " + err); return; }
            box.Remember(box.Text);
            st.Handled.Add("q" + d.Id);
            st.Item = null;
            st.Done = "Removed " + d.Title + (blocklist ? ", looking for another" : "") + " ✓";
            box.Redraw();
        }

        // ---- the search results: poster, title, where it stands, Add / Add… (seasons) / Open ----

        static async void Search(RunPanel box, State st, string query)
        {
            int gen = ++st.SearchGen;
            box.Hold();
            box.Status("Searching for " + query + "…");
            List<VmTitle> items;
            try { items = await Plugin.SearchAsync(query); }
            catch (Exception ex) { if (gen == st.SearchGen) box.Status("vMediarr: " + ex.Message); return; }
            if (gen != st.SearchGen || !box.Held) return;
            box.Status(items.Count == 0 ? "Nothing found for " + query + "." : null);
            foreach (VmTitle it in items.Take(8)) box.AddElement(ResultRow(box, it));
        }

        static string StatusText(VmTitle it)
        {
            switch (it.Status)
            {
                case "here": return "Here";
                case "library": return "In vMediarr";
                case "asked": return "Waiting for approval";
                default: return "Not in vMediarr";
            }
        }

        static FrameworkElement ResultRow(RunPanel box, VmTitle it)
        {
            Theme t = box.Theme;
            var g = new Grid { Margin = new Thickness(2, 3, 2, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var poster = new Border { Width = 36, Height = 54, CornerRadius = new CornerRadius(4), Background = Theme.Faded(t.Fg, 10), VerticalAlignment = VerticalAlignment.Top };
            if (it.Poster.Length > 0)
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(it.Poster);
                    bmp.DecodePixelWidth = 72;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    poster.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                }
                catch { }
            g.Children.Add(poster);

            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = it.Title + (it.Year > 0 ? "  (" + it.Year + ")" : ""), Foreground = t.Fg, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            Brush stc = it.Status == "here" ? StatusColors.Good : it.Status == "library" ? (Brush)t.MainAccent : it.Status == "asked" ? StatusColors.Warn : t.FgDim;
            var meta = new TextBlock { FontSize = Math.Max(8, t.FontSize * 0.85), Foreground = t.FgDim, Margin = new Thickness(0, 1, 0, 4) };
            meta.Inlines.Add(new System.Windows.Documents.Run((it.IsSeries ? "Series" : "Movie") + "  ·  "));
            meta.Inlines.Add(new System.Windows.Documents.Run(StatusText(it)) { Foreground = stc });
            info.Children.Add(meta);
            var buttons = new WrapPanel();
            var msg = new TextBlock { Foreground = t.FgDim, FontSize = Math.Max(8, t.FontSize * 0.85), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var seasonsHost = new StackPanel();
            if (it.Status == "" || (it.IsSeries && it.Status == "library"))
                buttons.Children.Add(Pill(t, it.IsSeries ? (it.Status == "library" ? "Add seasons…" : "Add…") : "Add", true, delegate
                {
                    if (it.IsSeries) ShowSeasons(box, it, seasonsHost, msg);
                    else DoAdd(it, null, msg, buttons);
                }));
            buttons.Children.Add(Pill(t, it.Status == "here" || it.Status == "library" ? "Open in vMediarr" : "Open its page", false, delegate { box.Close(); Plugin.Open(Plugin.HomeUrl(it.Link)); }));
            info.Children.Add(buttons);
            info.Children.Add(seasonsHost);
            info.Children.Add(msg);
            Grid.SetColumn(info, 1);
            g.Children.Add(info);
            if (it.Overview.Length > 0) g.ToolTip = new TextBlock { Text = it.Overview, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            return new Border { Child = g, Padding = new Thickness(4), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent };
        }

        static Border Pill(Theme t, string text, bool primary, Action act)
        {
            Border b = Pills.Make(t, "", text, null, primary, act);
            b.Margin = new Thickness(0, 0, 6, 2);
            return b;
        }

        static async void ShowSeasons(RunPanel box, VmTitle it, StackPanel host, TextBlock msg)
        {
            Theme t = box.Theme;
            host.Children.Clear();
            msg.Visibility = Visibility.Visible;
            msg.Text = "Getting the seasons…";
            List<VmSeason> seasons;
            try { seasons = await Plugin.SeasonsAsync(it.TmdbId); }
            catch (Exception ex) { msg.Text = ex.Message; return; }
            var open = seasons.Where(x => x.Status == "").ToList();
            if (open.Count == 0) { msg.Text = "Every season is in vMediarr or asked for already."; return; }
            msg.Visibility = Visibility.Collapsed;
            var all = new CheckBox { Content = open.Count == seasons.Count ? "All seasons" : "All the missing seasons", IsChecked = true, Focusable = false, Foreground = t.Fg, Margin = new Thickness(0, 4, 0, 2) };
            host.Children.Add(all);
            var boxes = new List<KeyValuePair<CheckBox, int>>();
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (VmSeason ss in seasons)
            {
                bool have = ss.Status != "";
                var cb = new CheckBox
                {
                    Content = "S" + ss.Number + (have ? " (" + (ss.Status == "asked" ? "asked" : "have") + ")" : ""), IsEnabled = !have,
                    IsChecked = false, Focusable = false, Foreground = have ? t.FgDim : t.Fg, Margin = new Thickness(0, 2, 10, 2)
                };
                cb.Checked += delegate { all.IsChecked = false; };
                if (!have) boxes.Add(new KeyValuePair<CheckBox, int>(cb, ss.Number));
                wrap.Children.Add(cb);
            }
            all.Checked += delegate { foreach (var kv in boxes) kv.Key.IsChecked = false; };
            host.Children.Add(wrap);
            var buttons = new WrapPanel();
            buttons.Children.Add(Pill(t, "Add", true, delegate
            {
                List<int> pick;
                if (all.IsChecked == true) pick = open.Count == seasons.Count ? null : open.Select(x => x.Number).ToList();
                else
                {
                    pick = boxes.Where(kv => kv.Key.IsChecked == true).Select(kv => kv.Value).ToList();
                    if (pick.Count == 0) { msg.Visibility = Visibility.Visible; msg.Text = "Tick the seasons you want (or All)."; return; }
                }
                DoAdd(it, pick, msg, buttons);
            }));
            host.Children.Add(buttons);
        }

        static async void DoAdd(VmTitle it, List<int> seasons, TextBlock msg, Panel buttons)
        {
            msg.Visibility = Visibility.Visible;
            msg.Text = "Adding…";
            buttons.IsEnabled = false;
            string err = await Plugin.AddAsync(it, seasons);
            if (err == null) { msg.Foreground = StatusColors.Good; msg.Text = "Added ✓ - vMediarr is looking for it"; }
            else { msg.Foreground = StatusColors.Bad; msg.Text = err; buttons.IsEnabled = true; }
        }
    }
}
