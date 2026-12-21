using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using vShell.Core;
using vShell.Ui;

namespace VMediarr
{
    /// <summary>A vMediarr module's settings (its ModuleConfig bag).</summary>
    public sealed class VmView
    {
        /// <summary>The views (tabs), in their order. Downloads / Coming up / Recently added = Radarr's and Sonarr's, Requests / Trending /
        /// Upcoming = Seerr's.</summary>
        public static readonly string[] Tabs = { "Downloads", "Requests", "Coming up", "Recently added", "Trending", "Upcoming" };
        public static readonly string[] UpcomingKinds = { "Movies", "Series" };

        readonly SettingsBag _b;
        VmView(SettingsBag b) { _b = b; }
        public static VmView Of(ModuleConfig cfg) { return new VmView(cfg.Bag); }

        /// <summary>The tabs shown (in the usual order, at least one). One = just that view, with no tab strip.</summary>
        public List<string> TabsShown
        {
            get
            {
                List<string> l = _b.Get<List<string>>("TabsShown", null);
                if (l == null)
                {
                    // 1.1.0 had downloads, and "the week's episodes" to tick
                    l = new List<string>(Tabs);
                    if (!_b.Get("ShowComing", true)) l.Remove("Coming up");
                }
                var keep = Tabs.Where(l.Contains).ToList();
                if (keep.Count == 0) keep.AddRange(Tabs);
                return keep;
            }
            set { _b.Set("TabsShown", value ?? new List<string>(Tabs)); }
        }
        /// <summary>The view it opens on (one of the tabs shown).</summary>
        public string Tab
        {
            get { string v = _b.Get("Tab", "Downloads"); List<string> shown = TabsShown; return shown.Contains(v) ? v : shown[0]; }
            set { _b.Set("Tab", value); }
        }
        /// <summary>Upcoming: movies coming to cinemas or series on the air.</summary>
        public string Upcoming { get { string v = _b.Get("Upcoming", "Movies"); return Array.IndexOf(UpcomingKinds, v) < 0 ? "Movies" : v; } set { _b.Set("Upcoming", value); } }
        /// <summary>How many rows / posters each view shows.</summary>
        public int Count { get { return Math.Max(1, Math.Min(40, (int)Math.Round(_b.Get("Count", 8.0)))); } set { _b.Set("Count", (double)value); } }
        public bool Posters { get { return _b.Get("Posters", true); } set { _b.Set("Posters", value); } }
        /// <summary>Recently added / Trending / Upcoming as a grid of posters: how many rows (the posters per row follow from How many).</summary>
        public int PosterRows { get { return Math.Max(1, Math.Min(10, (int)Math.Round(_b.Get("PosterRows", 2.0)))); } set { _b.Set("PosterRows", (double)value); } }
        /// <summary>The "vMediarr" button (opens it) at the top.</summary>
        public bool ShowOpen { get { return _b.Get("ShowOpen", true); } set { _b.Set("ShowOpen", value); } }
    }

    // =====================================================================================
    // The module: on a bar a dot, ↓ downloading, requests waiting - click for the views; in a widget the views themselves
    // =====================================================================================
    public sealed class MediaModule : Border, IMultiRow
    {
        readonly BarManager _mgr;
        readonly IModuleHost _host;
        readonly ModuleConfig _cfg;
        readonly Theme _t;
        readonly DispatcherTimer _timer;
        PopupWindow _pop;
        string _shown = "";

        public int RowCount { get { return _host.IsWidget ? 0 : 1; } }

        public MediaModule(BarManager mgr, IModuleHost host, ModuleConfig cfg)
        {
            _mgr = mgr; _host = host; _cfg = cfg;
            _t = host.Theme.ForModule(cfg);
            Background = Brushes.Transparent;
            VerticalAlignment = host.IsWidget ? VerticalAlignment.Top : VerticalAlignment.Center;
            Padding = host.IsWidget ? new Thickness(4, 2, 4, 2) : new Thickness(6, 0, 6, 0);
            if (!host.IsWidget)
            {
                Cursor = Cursors.Hand;
                MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; };
                MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; TogglePopup(); };
            }
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += delegate { Refresh(false); };
            Loaded += delegate { Refresh(true); _timer.Start(); };
            Unloaded += delegate { _timer.Stop(); };
            Refresh(true);
        }

        void Refresh(bool force)
        {
            if (Plugin.Poll != null && IsVisible) Plugin.Poll.Want();
            if (MediaList.MenuOpen) return;
            VmSnapshot s = Plugin.Latest;
            VmView v = VmView.Of(_cfg);
            // rebuilt when vMediarr's answer, a view-only change (tab, a button pressed, a list or poster arriving), the settings or the minute change
            string key = MediaList.Version + "|" + VmPosters.Version + "|" + v.Tab + "|" + v.Upcoming + "|" + string.Join(",", v.TabsShown) + "|" + v.Count + "|" + v.Posters + "|" +
                         v.PosterRows + "|" + v.ShowOpen + "|" + _cfg.Title + "|" + (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute);
            key += "|" + Sig(s);
            if (!force && key == _shown) return;
            _shown = key;
            if (_host.IsWidget) Child = MediaList.Build(_mgr, _t, _cfg, s, true);
            else
            {
                Child = BarView(s);
                if (_pop != null && _pop.IsOpen) _pop.SetContent(MediaList.Build(_mgr, _t, _cfg, s, false));
            }
            _host.ContentChanged();
        }

        /// <summary>What the views show of vMediarr's answer (a new answer saying the same doesn't rebuild them).</summary>
        static string Sig(VmSnapshot s)
        {
            var b = new System.Text.StringBuilder(s.Ok + "|" + s.Checked + "|" + s.Error + "|" + s.Version + "|" + s.Downloading + "|" + s.Problems + "|" + s.RequestsWaiting);
            foreach (var q in s.Queue) b.Append('|').Append(q.Id).Append(q.State).Append(Math.Round(q.Progress)).Append(q.TimeLeft).Append(q.Message);
            foreach (var r in s.Requests) b.Append("|r").Append(r.Id);
            foreach (var c in s.ComingUp) b.Append('|').Append(c.Title).Append(c.Episode).Append(c.HasFile);
            foreach (var r in s.Recent) b.Append('|').Append(r.Title).Append(r.Sub).Append(r.AtUtc.Ticks);
            return b.ToString();
        }

        TextBlock T(string text, Brush fg) { return new TextBlock { Text = text ?? "", Foreground = fg, FontFamily = _t.Font, FontSize = _t.FontSize, VerticalAlignment = VerticalAlignment.Center }; }

        // ---------- on a bar ----------
        FrameworkElement BarView(VmSnapshot s)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Brush dot = !s.Checked ? _t.FgDim : !s.Ok || s.Problems > 0 ? StatusColors.Bad : s.RequestsWaiting > 0 ? StatusColors.Warn : s.Downloading > 0 ? _t.MainAccent : (Brush)StatusColors.Good;
            row.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = dot, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            string title = (_cfg.Title ?? "").Trim();
            if (title.Length > 0) row.Children.Add(T(title + " ", _t.FgDim));
            if (!s.Checked) row.Children.Add(T("vMediarr …", _t.Fg));
            else if (!s.Ok) row.Children.Add(T("vMediarr: can't reach it", StatusColors.Bad));
            else
            {
                row.Children.Add(T("↓ " + s.Downloading, s.Downloading > 0 ? _t.Fg : _t.FgDim));
                if (s.RequestsWaiting > 0) row.Children.Add(T("  · " + s.RequestsWaiting + " asked", StatusColors.Warn));
                if (s.Problems > 0) row.Children.Add(T("  ⚠ " + s.Problems, StatusColors.Bad));
            }
            ToolTip = !s.Ok ? "vMediarr: " + (s.Checked ? s.Error : "looking…") : "vMediarr: " + Plugin.Summary(s) + "\nClick for the downloads, requests, what's coming and what's trending";
            return row;
        }

        void TogglePopup()
        {
            if (_pop != null && _pop.IsOpen) { _pop.CloseSafe(); _pop = null; return; }
            Plugin.RefreshNow();
            MediaList.ResetView(_cfg);
            _pop = new PopupWindow(_mgr, _host, this, _t, MediaList.Build(_mgr, _t, _cfg, Plugin.Latest, false));
            if (_mgr.Settings.WidgetStyle != null) _pop.UseWidgetStyle(_t, _mgr.Settings.WidgetStyle);
            _mgr.ShowPopup(_pop);
        }

        // ---------- the module's settings ----------
        public static void BuildSettings(SettingsWindow.SettingsPage p, ModuleConfig cfg)
        {
            VmView v = VmView.Of(cfg);
            if (!VmSettings.Of(p.Settings).Configured) p.Note("Set up the vMediarr connection first (Plugins page in this window).");
            p.Note("Tabs to show - with only one ticked, just that view shows, without tabs" + (p.IsWidget ? " (and the widget sizes to it)." : "."));
            List<string> shown = v.TabsShown;
            foreach (string tabName in VmView.Tabs)
            {
                string tn = tabName;
                p.Check(tn, delegate { return v.TabsShown.Contains(tn); }, delegate (bool on)
                {
                    List<string> l = v.TabsShown;
                    if (on) { if (!l.Contains(tn)) l.Add(tn); }
                    else if (l.Count > 1) l.Remove(tn);     // at least one stays ticked
                    v.TabsShown = l;
                    p.Redraw();
                });
            }
            if (shown.Count > 1)
                p.Combo(p.IsWidget ? "Opens on" : "Popup opens on", shown.ToArray(), delegate { return v.Tab; }, delegate (string s) { v.Tab = s; });
            if (shown.Contains("Upcoming"))
                p.Combo("Upcoming starts with", VmView.UpcomingKinds, delegate { return v.Upcoming; }, delegate (string s) { v.Upcoming = s; });
            p.Slider("How many", 1, 40, delegate { return v.Count; }, delegate (double d) { v.Count = (int)Math.Round(d); });
            p.Check("Posters", delegate { return v.Posters; }, delegate (bool on) { v.Posters = on; p.Redraw(); });
            if (v.Posters)
                p.Slider("Rows of posters (Recently added, Trending, Upcoming - the posters per row follow from How many)", 1, 10, delegate { return v.PosterRows; }, delegate (double d) { v.PosterRows = (int)Math.Round(d); });
            p.Check("Show the \"vMediarr\" button", delegate { return v.ShowOpen; }, delegate (bool on) { v.ShowOpen = on; });
            if (!p.IsWidget)
            {
                p.Header("On the bar");
                p.Title(cfg, "");
                p.Note("↓ what's downloading, then the requests waiting for you (amber) and ⚠ downloads that failed. The dot: the accent while something downloads, amber with requests waiting, red when something failed or vMediarr can't be reached, green otherwise. Click it for the views.");
            }
            p.Note("Click a row or poster to open it in vMediarr; right-click for more (remove a download, open on TMDB). Requests have Approve / Decline. Trending and Upcoming have Add: a movie goes straight in, a series lets you pick the seasons - with Options › Requests' folders and profiles in vMediarr. Posters and these need vMediarr 0.0.39 or newer.");
        }
    }

    /// <summary>The views (popup and widget) and their buttons.</summary>
    public static class MediaList
    {
        static readonly Brush Good = StatusColors.Good, Busy = StatusColors.Warn, Bad = StatusColors.Bad;
        static readonly Brush Blue = Frozen(0x89, 0xB4, 0xFA);
        static Brush Frozen(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }
        const int MovieGlyph = 0xE8B2, SeriesGlyph = 0xE7F4;

        /// <summary>Bumped when something only the views know changes (tab, a button pressed, a list arriving).</summary>
        public static int Version;
        /// <summary>A menu or question is open: the module doesn't rebuild under it.</summary>
        public static bool MenuOpen;

        sealed class ViewState
        {
            public string Tab, FromTab, Upcoming, FromUpcoming;
            /// <summary>Widget: the biggest it has been with these settings (so switching tabs never shrinks it).</summary>
            public double MaxW, MaxH, AtW;
            public string SizeSig;
            /// <summary>Poster views: the first poster shown (the arrows page through), per view.</summary>
            public readonly Dictionary<string, int> Page = new Dictionary<string, int>();
        }
        static readonly ConditionalWeakTable<ModuleConfig, ViewState> States = new ConditionalWeakTable<ModuleConfig, ViewState>();
        /// <summary>"q12" (a download), "r4" (a request), "movie:551" (a title) -> "adding…" / "Added ✓" until vMediarr shows the change.</summary>
        sealed class Pending { public string Text; public DateTime Until; public bool Done; }
        static readonly Dictionary<string, Pending> Waiting = new Dictionary<string, Pending>();

        static string G(int code) { return ((char)code).ToString(); }
        static void Bump() { Interlocked.Increment(ref Version); }

        static ViewState StateOf(ModuleConfig cfg)
        {
            VmView v = VmView.Of(cfg);
            string tab = v.Tab, up = v.Upcoming;
            ViewState vs = States.GetValue(cfg, delegate (ModuleConfig c) { return new ViewState { Tab = tab, FromTab = tab, Upcoming = up, FromUpcoming = up }; });
            if (vs.FromTab != tab) vs.Tab = vs.FromTab = tab;
            if (vs.FromUpcoming != up) vs.Upcoming = vs.FromUpcoming = up;
            return vs;
        }

        /// <summary>Back to the tab chosen in Settings (the bar's popup opens on it every time).</summary>
        public static void ResetView(ModuleConfig cfg)
        {
            ViewState vs = StateOf(cfg);
            vs.Tab = VmView.Of(cfg).Tab;
            vs.Upcoming = VmView.Of(cfg).Upcoming;
        }

        static void ExpireWaiting()
        {
            if (Waiting.Count == 0) return;
            foreach (string k in Waiting.Where(kv => DateTime.UtcNow > kv.Value.Until).Select(kv => kv.Key).ToList()) Waiting.Remove(k);
        }

        static TextBlock T(Theme t, string text, Brush b, double scale = 1, bool bold = false)
        {
            return new TextBlock
            {
                Text = text ?? "", Foreground = b, FontFamily = t.Font, FontSize = Math.Max(7, t.FontSize * scale), VerticalAlignment = VerticalAlignment.Center,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        static string Ago(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "";
            TimeSpan d = DateTime.UtcNow - utc;
            if (d.TotalMinutes < 1) return "just now";
            if (d.TotalHours < 1) return (int)d.TotalMinutes + " min ago";
            if (d.TotalDays < 1) return (int)d.TotalHours + " h ago";
            if (d.TotalDays < 2) return "yesterday";
            if (d.TotalDays < 14) return (int)d.TotalDays + " days ago";
            return utc.ToLocalTime().ToString("d MMM");
        }

        static string When(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "";
            var local = utc.ToLocalTime();
            string day = local.Date == DateTime.Today ? "today" : local.Date == DateTime.Today.AddDays(1) ? "tomorrow" : local.Date < DateTime.Today.AddDays(7) ? local.ToString("ddd") : local.ToString("d MMM");
            return day + " " + TimeText.Clock(local);
        }

        static FrameworkElement Poster(Theme t, string url, bool series, double w)
        {
            var b = new Border { Width = w, Height = Math.Round(w * 1.5), CornerRadius = new CornerRadius(Math.Max(3, w / 14)), Background = Theme.Faded(t.Fg, 10), VerticalAlignment = VerticalAlignment.Center };
            ImageSource img = VmPosters.Get(url);
            if (img != null) b.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            else b.Child = new TextBlock
            {
                Text = G(series ? SeriesGlyph : MovieGlyph), FontFamily = IconUtil.GlyphFont, FontSize = Math.Max(8, w * 0.35), Foreground = t.FgDim, Opacity = 0.6,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            return b;
        }

        // =================================================================
        // The views
        // =================================================================
        public static FrameworkElement Build(BarManager mgr, Theme t, ModuleConfig cfg, VmSnapshot s, bool widget)
        {
            ExpireWaiting();
            ViewState vs = StateOf(cfg);
            VmView v = VmView.Of(cfg);
            var root = new StackPanel();
            if (!widget) { root.Width = 440; root.Margin = new Thickness(4); }
            if (!VmSettings.Of(mgr.Settings).Configured)
            {
                var none = T(t, "Set up vMediarr on the Plugins page of Settings (address and app key).", t.FgDim);
                none.TextWrapping = TextWrapping.Wrap;
                root.Children.Add(none);
                return root;
            }

            // ---- heading: the counts, open vMediarr ----
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (v.ShowOpen)
            {
                var open = Pills.Make(t, G(0xE8A7), "vMediarr", "Open vMediarr", false, delegate { Plugin.Open(Plugin.HomeUrl("/")); });
                DockPanel.SetDock(open, Dock.Right);
                head.Children.Add(open);
            }
            var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(T(t, (cfg.Title ?? "").Trim().Length > 0 ? cfg.Title.Trim() : "vMediarr", t.Fg, 1, true));
            if (s.Ok)
            {
                title.Children.Add(T(t, "   " + (s.Downloading == 0 ? "nothing downloading" : s.Downloading + " downloading"), t.FgDim, 0.88));
                if (s.RequestsWaiting > 0) title.Children.Add(T(t, " · " + s.RequestsWaiting + " asked", Busy, 0.88));
                if (s.Problems > 0) title.Children.Add(T(t, " · " + s.Problems + " failed", Bad, 0.88));
            }
            head.Children.Add(title);
            root.Children.Add(head);

            if (!s.Ok)
            {
                var w = T(t, s.Checked ? "Can't reach vMediarr: " + s.Error : "Asking vMediarr…", s.Checked ? Bad : t.FgDim);
                w.TextWrapping = TextWrapping.Wrap;
                root.Children.Add(w);
                return root;
            }

            // ---- tabs (one ticked = just that view, no tab strip) ----
            List<string> shownTabs = v.TabsShown;
            string tab = shownTabs.Contains(vs.Tab) ? vs.Tab : v.Tab;
            if (shownTabs.Count > 1)
            {
                var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
                foreach (string name in shownTabs)
                {
                    string n = name;
                    string count = n == "Downloads" && s.Queue.Count > 0 ? s.Queue.Count.ToString() : n == "Requests" && s.RequestsWaiting > 0 ? s.RequestsWaiting.ToString() : null;
                    tabs.Children.Add(Chip(t, n, count, n == tab, delegate { vs.Tab = n; Bump(); }));
                }
                root.Children.Add(tabs);
            }

            if (!widget)
            {
                BuildTab(mgr, t, cfg, s, root, vs, tab, vs.Upcoming);
                return root;
            }

            // A widget keeps one size: every view it can switch to is built, stacked on top of each other, all but the chosen one hidden
            // (hidden still takes its room) - so changing tab doesn't resize the widget and push the widgets snapped to it around.
            var stack = new Grid();
            foreach (string tb in shownTabs)
                foreach (string kind in tb == "Upcoming" ? VmView.UpcomingKinds : new[] { "" })
                {
                    var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
                    BuildTab(mgr, t, cfg, s, panel, vs, tb, kind);
                    panel.Visibility = tb == tab && (tb != "Upcoming" || kind == vs.Upcoming) ? Visibility.Visible : Visibility.Hidden;
                    stack.Children.Add(panel);
                }
            root.Children.Add(stack);

            string sig = v.Count + "|" + v.Posters + "|" + string.Join(",", shownTabs) + "|" + v.Tab + "|" + t.FontSize + "|" + v.ShowOpen + "|" + v.PosterRows + "|" + cfg.TextSize;
            if (vs.SizeSig != sig) { vs.SizeSig = sig; vs.MaxW = 0; vs.MaxH = 0; }
            // keep the widest / tallest it has been - but not the width when posters are on: the poster grid fills whatever width it gets
            bool holdW = !v.Posters;
            root.MinWidth = holdW ? vs.MaxW : 0;
            root.MinHeight = vs.MaxH;
            root.SizeChanged += delegate
            {
                if (!holdW && Math.Abs(root.ActualWidth - vs.AtW) > 2)
                {
                    vs.AtW = root.ActualWidth; vs.MaxH = 0;
                    if (root.MinHeight > 0) { root.MinHeight = 0; return; }     // measures again at its real height
                }
                if (holdW && root.ActualWidth > vs.MaxW) vs.MaxW = root.ActualWidth;
                if (root.ActualHeight > vs.MaxH) vs.MaxH = root.ActualHeight;
            };
            return root;
        }

        static void BuildTab(BarManager mgr, Theme t, ModuleConfig cfg, VmSnapshot s, StackPanel into, ViewState vs, string tab, string upcoming)
        {
            switch (tab)
            {
                case "Requests": BuildRequests(mgr, t, cfg, s, into); break;
                case "Coming up": BuildComing(t, cfg, s, into); break;
                case "Recently added": BuildRecent(t, cfg, s, into); break;
                case "Trending": BuildDiscover(mgr, t, cfg, into, "Trending", "trending"); break;
                case "Upcoming":
                    var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
                    foreach (string k in VmView.UpcomingKinds)
                    {
                        string kk = k;
                        chips.Children.Add(Chip(t, k, null, k == upcoming, delegate { vs.Upcoming = kk; Bump(); }));
                    }
                    into.Children.Add(chips);
                    BuildDiscover(mgr, t, cfg, into, "Upcoming " + upcoming, upcoming == "Series" ? "series" : "movies");
                    break;
                default: BuildDownloads(mgr, t, cfg, s, into); break;
            }
        }

        static Border Chip(Theme t, string text, string count, bool on, Action click)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(T(t, text, on ? t.Fg : t.FgDim, 0.85, on));
            if (!string.IsNullOrEmpty(count)) row.Children.Add(T(t, " " + count, on ? t.Fg : t.FgDim, 0.78));
            Brush bg = on ? t.ActiveBg : Brushes.Transparent;
            var b = new Border
            {
                Child = row, Padding = new Thickness(8, 2, 8, 3), CornerRadius = new CornerRadius(Pills.Radius), Background = bg, Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 4, 2), BorderBrush = on ? Theme.Faded(t.MainAccent, 60) : Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 1.5)
            };
            b.MouseEnter += delegate { if (!on) b.Background = t.Hover; };
            b.MouseLeave += delegate { b.Background = bg; };
            b.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; };
            b.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; if (!on) click(); };
            return b;
        }

        static void Empty(Theme t, StackPanel root, string text, Brush b = null)
        {
            var nb = T(t, text, b ?? t.FgDim, 0.9);
            nb.Margin = new Thickness(2, 4, 0, 4);
            nb.TextWrapping = TextWrapping.Wrap;
            root.Children.Add(nb);
        }

        static void More(Theme t, StackPanel root, int more, string path)
        {
            var m = T(t, "+ " + more + " more in vMediarr", t.FgDim, 0.85);
            m.Margin = new Thickness(4, 3, 0, 0);
            Link(m, path);
            root.Children.Add(m);
        }

        /// <summary>vMediarr older than 0.0.39 sends no posters, requests or recent files.</summary>
        static bool Older(Theme t, VmSnapshot s, StackPanel root)
        {
            if (s.Full) return false;
            Empty(t, root, "This shows here with vMediarr 0.0.39 or newer (yours is " + (s.Version.Length > 0 ? s.Version : "older") + ").", Busy);
            return true;
        }

        static void Link(FrameworkElement el, string path)
        {
            el.Cursor = Cursors.Hand;
            el.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; };
            el.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; Plugin.Open(Plugin.HomeUrl(path)); };
        }

        /// <summary>A row: the poster (or a dot), a title and a line under it, something on the right; click opens it in vMediarr.</summary>
        static Border Row(Theme t, ModuleConfig cfg, string poster, bool series, Brush dot, string title, string dim, FrameworkElement sub, FrameworkElement right, object tip, string path, Action<Border> menu)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (VmView.Of(cfg).Posters)
            {
                var p = Poster(t, poster, series, Math.Round(t.FontSize * 3.1 / 1.5));
                p.Margin = new Thickness(0, 0, 8, 0);
                g.Children.Add(p);
            }
            else g.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = dot, Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(T(t, title, t.Fg, 0.95, true));
            if (!string.IsNullOrEmpty(dim)) top.Children.Add(T(t, "  " + dim, t.FgDim, 0.85));
            info.Children.Add(top);
            if (sub != null) info.Children.Add(sub);
            Grid.SetColumn(info, 1);
            g.Children.Add(info);
            if (right != null)
            {
                right.VerticalAlignment = VerticalAlignment.Center;
                right.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(right, 2);
                g.Children.Add(right);
            }
            var row = new Border { Child = g, Padding = new Thickness(3, 3, 4, 3), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
            row.MouseEnter += delegate { row.Background = t.Hover; };
            row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
            row.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; };
            row.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; Plugin.Open(Plugin.HomeUrl(path)); };
            if (menu != null) row.MouseRightButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; menu(row); };
            return row;
        }

        // ---- Downloads ----
        static void BuildDownloads(BarManager mgr, Theme t, ModuleConfig cfg, VmSnapshot s, StackPanel root)
        {
            if (s.Queue.Count == 0)
            {
                VmComing next = s.ComingUp.FirstOrDefault(c => !c.HasFile && c.AtUtc > DateTime.UtcNow);
                Empty(t, root, "Nothing downloading." + (next != null ? " Next: " + next.Title + " " + next.Episode + " · " + When(next.AtUtc) : ""));
                return;
            }
            int max = VmView.Of(cfg).Count, n = 0;
            foreach (VmDownload q in s.Queue)
            {
                if (n++ >= max) { More(t, root, s.Queue.Count - max, "/activity"); break; }
                root.Children.Add(DownloadRow(t, cfg, q));
            }
        }

        static string StateText(VmDownload q)
        {
            switch (q.State)
            {
                case "failed": return "Failed";
                case "importFailed": return "Couldn't import";
                case "completed": case "importing": return "Importing";
                case "paused": return "Paused";
                case "queued": return "Queued";
                case "warning": return "Stalled";
                default: return Math.Round(q.Progress) + "%" + (q.TimeLeft.Length > 0 ? " · " + q.TimeLeft : "");
            }
        }

        static FrameworkElement DownloadRow(Theme t, ModuleConfig cfg, VmDownload q)
        {
            Pending p;
            bool waiting = Waiting.TryGetValue("q" + q.Id, out p);
            Brush stateBrush = q.Problem ? Bad : q.State == "downloading" ? (Brush)t.MainAccent : q.State == "completed" || q.State == "importing" ? Good : q.State == "warning" ? Busy : t.FgDim;
            var sub = new StackPanel();
            var line = new List<string>();
            if (q.Episodes.Length > 0) line.Add(q.Episodes);
            if (q.Quality.Length > 0) line.Add(q.Quality);
            if (q.Size > 0) line.Add(InfoModule.Bytes(q.Size));
            if (line.Count > 0) sub.Children.Add(T(t, string.Join(" · ", line), t.FgDim, 0.8));
            if (q.State == "downloading" || q.State == "paused" || q.State == "queued" || q.State == "warning")
            {
                var bar = new Grid { Height = 3, Margin = new Thickness(0, 3, 0, 1) };
                double pct = Math.Max(0, Math.Min(100, q.Progress));
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, pct), GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100 - pct), GridUnitType.Star) });
                var track = new Border { Background = t.Track, CornerRadius = new CornerRadius(1.5) };
                Grid.SetColumnSpan(track, 2);
                bar.Children.Add(track);
                bar.Children.Add(new Border { Background = q.State == "paused" ? t.FgDim : q.State == "warning" ? Busy : (Brush)t.MainAccent, CornerRadius = new CornerRadius(1.5) });
                sub.Children.Add(bar);
            }
            if (q.Message.Length > 0 && (q.Problem || q.State == "warning")) sub.Children.Add(T(t, q.Message, q.Problem ? Bad : Busy, 0.78));
            var state = T(t, waiting ? p.Text : StateText(q), waiting ? (p.Done ? Good : Busy) : stateBrush, 0.8);
            var tip = new List<string> { q.Title + (q.Episodes.Length > 0 ? " " + q.Episodes : "") + " - " + StateText(q) };
            if (q.Release.Length > 0) tip.Add(q.Release);
            if (q.Message.Length > 0) tip.Add(q.Message);
            tip.Add("Click: open in vMediarr · right-click: more");
            return Row(t, cfg, q.Poster, q.IsSeries, stateBrush, q.Title, null, sub, state, string.Join("\n", tip), q.Link, delegate (Border row) { DownloadMenu(row, q); });
        }

        static void DownloadMenu(FrameworkElement target, VmDownload q)
        {
            var m = new ContextMenu();
            m.Items.Add(new MenuItem { Header = q.Title + " - " + StateText(q), IsEnabled = false });
            m.Items.Add(new Separator());
            Add(m, "Open in vMediarr", delegate { Plugin.Open(Plugin.HomeUrl(q.Link)); });
            Add(m, "Open Activity in vMediarr", delegate { Plugin.Open(Plugin.HomeUrl("/activity")); });
            if (q.Release.Length > 0) Add(m, "Copy the release name", delegate { try { Clipboard.SetText(q.Release); } catch { } });
            m.Items.Add(new Separator());
            Add(m, "Remove from the queue…", delegate { RemoveDownload(target, q, false); });
            Add(m, "Remove, blocklist the release and look for another…", delegate { RemoveDownload(target, q, true); });
            ShowMenu(m, target);
        }

        static async void RemoveDownload(FrameworkElement target, VmDownload q, bool blocklist)
        {
            if (!Ask(target, "Remove " + q.Title + (q.Episodes.Length > 0 ? " " + q.Episodes : "") + " from the queue (and the download client)?" +
                             (blocklist ? "\n\nThe release goes on the blocklist and vMediarr looks for another." : ""))) return;
            string key = "q" + q.Id;
            Waiting[key] = new Pending { Text = "removing…", Until = DateTime.UtcNow.AddSeconds(30) };
            Bump();
            string err = await Plugin.RemoveAsync(q, blocklist);
            Waiting.Remove(key);
            Bump();
            if (err != null) Tell(target, err);
        }

        // ---- Requests ----
        static void BuildRequests(BarManager mgr, Theme t, ModuleConfig cfg, VmSnapshot s, StackPanel root)
        {
            if (Older(t, s, root)) return;
            if (s.Requests.Count == 0) { Empty(t, root, "Nothing is waiting for approval."); return; }
            int max = VmView.Of(cfg).Count, n = 0;
            foreach (VmRequest q in s.Requests)
            {
                if (n++ >= max) { More(t, root, s.RequestsWaiting - max, "/requests"); break; }
                root.Children.Add(RequestRow(t, cfg, q));
            }
        }

        static FrameworkElement RequestRow(Theme t, ModuleConfig cfg, VmRequest q)
        {
            Pending p;
            bool waiting = Waiting.TryGetValue("r" + q.Id, out p);
            var who = new List<string> { q.IsSeries ? (q.Seasons.Length > 0 ? q.Seasons : "Series") : "Movie" };
            if (q.Is4k) who.Add("4K");
            if (q.By.Length > 0) who.Add(q.By);
            string ago = Ago(q.AtUtc);
            if (ago.Length > 0) who.Add(ago);
            FrameworkElement right;
            if (waiting) right = T(t, p.Text, p.Done ? Good : Busy, 0.8);
            else
            {
                var pills = new StackPanel { Orientation = Orientation.Horizontal };
                Border rowRef = null;
                pills.Children.Add(Pills.Make(t, G(0xE73E), "", "Approve - into vMediarr and searched for", true, delegate { Decide(rowRef, q, true); }));
                pills.Children.Add(Pills.Make(t, G(0xE711), "", "Decline", false, delegate { Decide(rowRef, q, false); }));
                right = pills;
                string tip0 = q.Title + (q.Year > 0 ? " (" + q.Year + ")" : "") + "\n" + string.Join(" · ", who) + "\n\nClick: Requests in vMediarr · right-click: more";
                var r = Row(t, cfg, q.Poster, q.IsSeries, Busy, q.Title, q.Year > 0 ? q.Year.ToString() : null, T(t, string.Join(" · ", who), t.FgDim, 0.8), right, tip0, q.Link, delegate (Border row) { RequestMenu(row, q); });
                rowRef = r;
                return r;
            }
            string tip = q.Title + (q.Year > 0 ? " (" + q.Year + ")" : "") + "\n" + string.Join(" · ", who);
            return Row(t, cfg, q.Poster, q.IsSeries, Busy, q.Title, q.Year > 0 ? q.Year.ToString() : null, T(t, string.Join(" · ", who), t.FgDim, 0.8), right, tip, q.Link, null);
        }

        static void RequestMenu(FrameworkElement target, VmRequest q)
        {
            var m = new ContextMenu();
            m.Items.Add(new MenuItem { Header = q.Title + (q.Year > 0 ? " (" + q.Year + ")" : "") + " - waiting for approval", IsEnabled = false });
            m.Items.Add(new Separator());
            Add(m, "Approve", delegate { Decide(target, q, true); });
            Add(m, "Decline…", delegate { Decide(target, q, false); });
            m.Items.Add(new Separator());
            Add(m, "Open Requests in vMediarr", delegate { Plugin.Open(Plugin.HomeUrl("/requests")); });
            Add(m, "Open on TMDB", delegate { Plugin.Open(TmdbUrl(q.IsSeries, q.TmdbId)); });
            ShowMenu(m, target);
        }

        static async void Decide(FrameworkElement target, VmRequest q, bool approve)
        {
            if (!approve && !Ask(target, "Decline the request for " + q.Title + (q.Year > 0 ? " (" + q.Year + ")" : "") + (q.By.Length > 0 ? " by " + q.By : "") + "?")) return;
            MenuOpen = false;
            string key = "r" + q.Id;
            Waiting[key] = new Pending { Text = approve ? "approving…" : "declining…", Until = DateTime.UtcNow.AddSeconds(60) };
            Bump();
            string err = await Plugin.DecideAsync(q, approve);
            if (err != null) { Waiting.Remove(key); Bump(); Tell(target, err); return; }
            Waiting[key] = new Pending { Text = approve ? "Approved ✓" : "Declined", Until = DateTime.UtcNow.AddSeconds(45), Done = true };
            Bump();
        }

        // ---- Coming up ----
        static void BuildComing(Theme t, ModuleConfig cfg, VmSnapshot s, StackPanel root)
        {
            if (s.ComingUp.Count == 0) { Empty(t, root, "No monitored episodes air in the next week."); return; }
            int max = VmView.Of(cfg).Count, n = 0;
            foreach (VmComing c in s.ComingUp)
            {
                if (n++ >= max) { More(t, root, s.ComingUp.Count - max, "/calendar"); break; }
                string sub = c.Episode + (c.Name.Length > 0 ? " · " + c.Name : "");
                FrameworkElement right = c.HasFile ? T(t, "Here", Good, 0.8) : T(t, When(c.AtUtc), t.FgDim, 0.8);
                string tip = c.Title + " " + c.Episode + (c.Name.Length > 0 ? " - " + c.Name : "") + "\n" + When(c.AtUtc) + (c.HasFile ? " · downloaded" : "") + "\n\nClick: open in vMediarr";
                root.Children.Add(Row(t, cfg, c.Poster, true, c.HasFile ? Good : t.MainAccent, c.Title, null, T(t, sub, t.FgDim, 0.8), right, tip, c.Link, null));
            }
        }

        // ---- Recently added ----
        static void BuildRecent(Theme t, ModuleConfig cfg, VmSnapshot s, StackPanel root)
        {
            if (Older(t, s, root)) return;
            if (s.Recent.Count == 0) { Empty(t, root, "Nothing added yet."); return; }
            var tiles = new List<Func<double, FrameworkElement>>();
            foreach (VmRecent r in s.Recent)
            {
                VmRecent rr = r;
                string sub = rr.Sub + (rr.Sub.Length > 0 ? " · " : "") + Ago(rr.AtUtc);
                string tip = rr.Title + (rr.Sub.Length > 0 ? " " + rr.Sub : "") + "\nAdded " + (rr.AtUtc != DateTime.MinValue ? TimeText.Stamp(rr.AtUtc.ToLocalTime()) : "") + "\n\nClick: open in vMediarr";
                if (VmView.Of(cfg).Posters)
                    tiles.Add(delegate (double pw) { return Tile(t, rr.Poster, rr.IsSeries, rr.Title, sub, null, Good, tip, rr.Link, null, pw); });
                else
                    tiles.Add(delegate (double pw) { return Row(t, cfg, rr.Poster, rr.IsSeries, Good, rr.Title, rr.IsSeries ? "Series" : "Movie", T(t, sub, t.FgDim, 0.8), null, tip, rr.Link, null); });
            }
            Titles(t, cfg, root, "Recently added", tiles);
        }

        // ---- Trending / Upcoming ----
        static void BuildDiscover(BarManager mgr, Theme t, ModuleConfig cfg, StackPanel root, string view, string list)
        {
            string err;
            List<VmTitle> items = Plugin.DiscoverList(list, out err, Bump);
            if (items == null)
            {
                Empty(t, root, err != null ? err : "Asking vMediarr…", err != null ? Bad : null);
                return;
            }
            if (items.Count == 0) { Empty(t, root, "Nothing to show."); return; }
            var tiles = new List<Func<double, FrameworkElement>>();
            foreach (VmTitle it in items)
            {
                VmTitle x = it;
                string sub = list == "movies" && x.Date.Length >= 10 && DateTime.TryParse(x.Date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime d)
                    ? d.ToString("d MMM") : x.Year > 0 ? x.Year.ToString() : "";
                if (VmView.Of(cfg).Posters)
                    tiles.Add(delegate (double pw)
                    {
                        StackPanel col = null;
                        FrameworkElement act = TitleAction(t, x, delegate { return col; });
                        col = (StackPanel)Tile(t, x.Poster, x.IsSeries, x.Title, sub, act, MarkOf(x), TipFor(x), x.Link, delegate (FrameworkElement target) { TitleMenu(target, x); }, pw);
                        return col;
                    });
                else
                    tiles.Add(delegate (double pw)
                    {
                        Border row = null;
                        FrameworkElement act = TitleAction(t, x, delegate { return row; });
                        row = Row(t, cfg, x.Poster, x.IsSeries, MarkOf(x) ?? t.FgDim, x.Title, (x.IsSeries ? "Series" : "Movie") + (sub.Length > 0 ? " · " + sub : ""), null, act, TipFor(x), x.Link, delegate (Border b) { TitleMenu(b, x); });
                        return row;
                    });
            }
            Titles(t, cfg, root, view, tiles);
        }

        static Brush MarkOf(VmTitle x) { return x.Status == "here" ? Good : x.Status == "library" ? Blue : x.Status == "asked" ? Busy : null; }

        static string Key(VmTitle x) { return x.Kind + ":" + x.TmdbId; }

        static string TmdbUrl(bool series, int id) { return "https://www.themoviedb.org/" + (series ? "tv/" : "movie/") + id; }

        static object TipFor(VmTitle x)
        {
            string status = x.Status == "here" ? "Here" : x.Status == "library" ? "In vMediarr (not all downloaded yet)" : x.Status == "asked" ? "Waiting for approval" : "Not in vMediarr";
            string head = x.Title + (x.Year > 0 ? " (" + x.Year + ")" : "") + "\n" + (x.IsSeries ? "Series" : "Movie") + (x.Date.Length > 0 ? " · " + x.Date : "") + " · " + status;
            string ov = x.Overview.Length > 300 ? x.Overview.Substring(0, 297) + "…" : x.Overview;
            return new TextBlock { Text = head + (ov.Length > 0 ? "\n\n" + ov : "") + "\n\nClick the poster to open it in vMediarr · right-click: more", TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
        }

        /// <summary>Where a title stands, or the Add button.</summary>
        static FrameworkElement TitleAction(Theme t, VmTitle x, Func<FrameworkElement> target)
        {
            Pending p;
            if (Waiting.TryGetValue(Key(x), out p)) return T(t, p.Text, p.Done ? Good : Busy, 0.78);
            switch (x.Status)
            {
                case "here": return T(t, "Here", Good, 0.78);
                case "library": return T(t, "In vMediarr", Blue, 0.78);
                case "asked": return T(t, "Waiting for approval", Busy, 0.78);
            }
            return Pills.Make(t, G(0xE710), "Add", x.IsSeries ? "Add it to vMediarr - pick the seasons" : "Add it to vMediarr (searched for straight away)", true, delegate { AddTitle(target(), x); });
        }

        static void TitleMenu(FrameworkElement target, VmTitle x)
        {
            var m = new ContextMenu();
            m.Items.Add(new MenuItem { Header = x.Title + (x.Year > 0 ? " (" + x.Year + ")" : ""), IsEnabled = false });
            m.Items.Add(new Separator());
            if (x.Status == "" ) Add(m, x.IsSeries ? "Add to vMediarr…" : "Add to vMediarr", delegate { AddTitle(target, x); });
            else if (x.IsSeries && x.Status != "asked") Add(m, "Add more seasons…", delegate { AddTitle(target, x); });
            Add(m, x.Status == "here" || x.Status == "library" ? "Open in vMediarr" : "Open vMediarr's page for it", delegate { Plugin.Open(Plugin.HomeUrl(x.Link)); });
            Add(m, "Open on TMDB", delegate { Plugin.Open(TmdbUrl(x.IsSeries, x.TmdbId)); });
            Add(m, "Copy the title", delegate { try { Clipboard.SetText(x.Title + (x.Year > 0 ? " (" + x.Year + ")" : "")); } catch { } });
            ShowMenu(m, target);
        }

        /// <summary>Add a movie straight away; for a series pick the seasons from a menu first.</summary>
        static async void AddTitle(FrameworkElement target, VmTitle x)
        {
            MenuOpen = false;
            if (!x.IsSeries) { DoAdd(target, x, null); return; }
            string key = Key(x);
            Waiting[key] = new Pending { Text = "getting seasons…", Until = DateTime.UtcNow.AddSeconds(20) };
            Bump();
            List<VmSeason> seasons;
            try { seasons = await Plugin.SeasonsAsync(x.TmdbId); }
            catch (Exception ex) { Waiting.Remove(key); Bump(); Tell(target, ex.Message); return; }
            Waiting.Remove(key);
            Bump();
            var open = seasons.Where(z => z.Status == "").ToList();
            if (open.Count == 0) { Tell(target, "Every season of " + x.Title + " is in vMediarr or asked for already."); return; }
            var m = new ContextMenu();
            m.Items.Add(new MenuItem { Header = "Add " + x.Title, IsEnabled = false });
            m.Items.Add(new Separator());
            List<int> openNums = open.Select(z => z.Number).ToList();
            Add(m, open.Count == seasons.Count ? "All seasons (" + seasons.Count + ")" : "All the missing seasons (" + open.Count + ")",
                delegate { DoAdd(target, x, open.Count == seasons.Count ? null : openNums); });
            if (open.Count > 1)
            {
                VmSeason last = open[open.Count - 1];
                Add(m, "Only the latest (season " + last.Number + ")", delegate { DoAdd(target, x, new List<int> { last.Number }); });
                m.Items.Add(new Separator());
                foreach (VmSeason z in open)
                {
                    VmSeason zz = z;
                    Add(m, "Season " + zz.Number + (zz.Episodes > 0 ? "  (" + zz.Episodes + " episodes)" : ""), delegate { DoAdd(target, x, new List<int> { zz.Number }); });
                }
            }
            var have = seasons.Where(z => z.Status != "").ToList();
            if (have.Count > 0)
            {
                m.Items.Add(new Separator());
                m.Items.Add(new MenuItem { Header = "Already in: " + string.Join(", ", have.Select(z => z.Number + (z.Status == "asked" ? " (asked)" : ""))), IsEnabled = false });
            }
            ShowMenu(m, target);
        }

        static async void DoAdd(FrameworkElement target, VmTitle x, List<int> seasons)
        {
            MenuOpen = false;
            string key = Key(x);
            Waiting[key] = new Pending { Text = "adding…", Until = DateTime.UtcNow.AddSeconds(60) };
            Bump();
            string err = await Plugin.AddAsync(x, seasons);
            if (err != null) { Waiting.Remove(key); Bump(); Tell(target, err); return; }
            Waiting[key] = new Pending { Text = "Added ✓", Until = DateTime.UtcNow.AddSeconds(90), Done = true };
            Bump();
        }

        // ---- the poster grid (Recently added / Trending / Upcoming), or rows with posters off ----

        /// <summary>The tiles as a poster grid with ‹ › paging (posters on), or rows.</summary>
        static void Titles(Theme t, ModuleConfig cfg, StackPanel root, string view, List<Func<double, FrameworkElement>> tiles)
        {
            VmView v = VmView.Of(cfg);
            int count = Math.Min(tiles.Count, v.Count);
            if (!v.Posters)
            {
                for (int i = 0; i < count; i++) root.Children.Add(tiles[i](0));
                return;
            }
            double pw = Math.Max(48, Math.Round(t.FontSize * 5.2));
            var wrap = new PosterWrap { BaseW = pw, Count = count, Rows = v.PosterRows };
            int made = Math.Min(tiles.Count, Math.Max(count, 60));
            for (int i = 0; i < made; i++)
            {
                var tile = tiles[i](pw);
                tile.Margin = new Thickness(0);
                wrap.Children.Add(tile);
            }
            if (made <= count) { root.Children.Add(wrap); return; }

            // more than fit: an arrow either side pages through them, a page ("How many") at a time
            ViewState vs = StateOf(cfg);
            int last = made - count, off;
            if (!vs.Page.TryGetValue(view, out off)) off = 0;
            off = Math.Max(0, Math.Min(last, off));
            wrap.Offset = off;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Border left = null, right = null;
            Action sync = delegate
            {
                left.Opacity = wrap.Offset > 0 ? 1 : 0.25; left.IsHitTestVisible = wrap.Offset > 0;
                right.Opacity = wrap.Offset < last ? 1 : 0.25; right.IsHitTestVisible = wrap.Offset < last;
            };
            Action<int> go = delegate (int dir)
            {
                int to = Math.Max(0, Math.Min(last, wrap.Offset + dir * count));
                if (to == wrap.Offset) return;
                wrap.Offset = to; vs.Page[view] = to;
                wrap.InvalidateMeasure();
                sync();
            };
            left = PageArrow(t, 0xE76B, delegate { go(-1); });
            right = PageArrow(t, 0xE76C, delegate { go(1); });
            left.Margin = new Thickness(0, 0, 6, 0); right.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(wrap, 1); Grid.SetColumn(right, 2);
            g.Children.Add(left); g.Children.Add(wrap); g.Children.Add(right);
            sync();
            root.Children.Add(g);
        }

        static Border PageArrow(Theme t, int glyph, Action click)
        {
            double d = Math.Round(Math.Max(22, t.FontSize * 1.9));
            var b = new Border
            {
                Width = d, Height = d, CornerRadius = new CornerRadius(d / 2), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromArgb(0x26, t.Fg.Color.R, t.Fg.Color.G, t.Fg.Color.B)),
                Child = new TextBlock
                {
                    Text = G(glyph), FontFamily = IconUtil.GlyphFont, FontSize = Math.Round(d * 0.45), Foreground = t.Fg,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            Brush idle = b.Background, hot = new SolidColorBrush(Color.FromArgb(0x55, t.MainAccent.Color.R, t.MainAccent.Color.G, t.MainAccent.Color.B));
            b.MouseEnter += delegate { b.Background = hot; };
            b.MouseLeave += delegate { b.Background = idle; };
            b.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; };     // not a widget drag
            b.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; click(); };
            return b;
        }

        /// <summary>A poster with its title, a line under it and the Add button / status; a small corner dot for what's in vMediarr.</summary>
        static FrameworkElement Tile(Theme t, string poster, bool series, string title, string sub, FrameworkElement act, Brush mark, object tip, string path, Action<FrameworkElement> menu, double pw)
        {
            var col = new StackPanel { Width = pw, Margin = new Thickness(0, 0, 10, 8), Background = Brushes.Transparent };
            var p = (Border)Poster(t, poster, series, pw);
            p.VerticalAlignment = VerticalAlignment.Top;
            col.Tag = p;         // PosterWrap resizes it
            if (mark != null)
            {
                var holder = new Grid();
                holder.Children.Add(p);
                holder.Children.Add(new Border
                {
                    Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = mark, HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0), BorderBrush = Brushes.Black, BorderThickness = new Thickness(0.5)
                });
                col.Children.Add(holder);
            }
            else col.Children.Add(p);
            Link(p, path);
            var name = T(t, title, t.Fg, 0.78);
            name.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(name);
            if (!string.IsNullOrEmpty(sub)) col.Children.Add(T(t, sub, t.FgDim, 0.72));
            if (act != null)
            {
                act.HorizontalAlignment = HorizontalAlignment.Left;
                act.Margin = new Thickness(0, 2, 0, 0);
                col.Children.Add(act);
            }
            col.ToolTip = tip;
            if (menu != null) col.MouseRightButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; menu(col); };
            return col;
        }

        // ---- menus and questions (a popup stays open under them; the module doesn't rebuild meanwhile) ----

        static void Add(ContextMenu m, string header, Action click)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += delegate { click(); };
            m.Items.Add(mi);
        }

        static bool _asking;

        static void ShowMenu(ContextMenu m, FrameworkElement target)
        {
            if (target == null || PresentationSource.FromVisual(target) == null) { m.Placement = PlacementMode.MousePoint; m.IsOpen = true; return; }
            PopupWindow host = Window.GetWindow(target) as PopupWindow;
            if (host != null) host.Pinned = true;
            MenuOpen = true;
            m.Closed += delegate
            {
                if (host != null) host.Pinned = false;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { if (!_asking) MenuOpen = false; }));
            };
            m.PlacementTarget = target;
            m.Placement = PlacementMode.MousePoint;
            m.IsOpen = true;
        }

        static bool Ask(FrameworkElement target, string question)
        {
            Window owner = target != null ? Window.GetWindow(target) : null;
            PopupWindow host = owner as PopupWindow;
            if (host != null) host.Pinned = true;
            _asking = MenuOpen = true;
            try { return Questions.YesNo(owner is PopupWindow ? owner : null, question, "vMediarr") == MessageBoxResult.Yes; }
            finally { if (host != null) host.Pinned = false; _asking = MenuOpen = false; }
        }

        static void Tell(FrameworkElement target, string text)
        {
            Window owner = target != null && PresentationSource.FromVisual(target) != null ? Window.GetWindow(target) : null;
            PopupWindow host = owner as PopupWindow;
            if (host != null) host.Pinned = true;
            _asking = MenuOpen = true;
            try { Questions.Tell(host, text, "vMediarr", MessageBoxImage.Warning); }
            finally { if (host != null) host.Pinned = false; _asking = MenuOpen = false; }
        }
    }

    /// <summary>Posters (TMDB's small ones), downloaded once and kept for the session.</summary>
    public static class VmPosters
    {
        static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();
        static readonly HashSet<string> Loading = new HashSet<string>();
        static readonly Dictionary<string, DateTime> Failed = new Dictionary<string, DateTime>();     // when each failed: asked for again after a few minutes
        // from the internet (TMDB): vShell's shared client for posters, with its User-Agent
        static HttpClient Http { get { return PluginHttp.Client("posters"); } }
        /// <summary>Bumped when a poster arrives (the views rebuild).</summary>
        public static int Version;

        /// <summary>The poster, or null for now (it's fetched and Version bumps when it's here).</summary>
        public static ImageSource Get(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            lock (Cache)
            {
                ImageSource img;
                if (Cache.TryGetValue(url, out img)) return img;
                DateTime failed;
                if (Failed.TryGetValue(url, out failed) && DateTime.UtcNow - failed < TimeSpan.FromMinutes(5)) return null;
                if (!Loading.Add(url)) return null;
                if (Cache.Count > 400) Cache.Clear();
            }
            Task.Run(async delegate
            {
                try
                {
                    byte[] data = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(data))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.DecodePixelWidth = 140;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    bmp.Freeze();
                    lock (Cache) { Cache[url] = bmp; Loading.Remove(url); Failed.Remove(url); }
                }
                catch
                {
                    lock (Cache) { Failed[url] = DateTime.UtcNow; Loading.Remove(url); }
                }
                Interlocked.Increment(ref Version);
            });
            return null;
        }
    }

    /// <summary>
    /// The poster grid (as the Seerr plugin's): "How many" posters spread over the set rows; with a set width (a widget you've sized) each
    /// is sized so the columns fill it (within reason), else at the usual size. Offset = the first one shown (the arrows page through).
    /// </summary>
    sealed class PosterWrap : Panel
    {
        public double BaseW = 64;
        public int Count = 8, Rows = 2, Offset;
        const double Gap = 10, RowGap = 8;
        int _cols = 1, _shown;
        double _cell;

        static void SizeTile(UIElement child, double w)
        {
            var col = child as StackPanel;
            if (col == null || Math.Abs(col.Width - w) < 0.5) return;
            col.Width = w;
            var poster = col.Tag as Border;
            if (poster == null) return;
            poster.Width = w;
            poster.Height = Math.Round(w * 1.5);
            poster.CornerRadius = new CornerRadius(Math.Max(3, w / 14));
        }

        protected override Size MeasureOverride(Size avail)
        {
            int n = InternalChildren.Count;
            double W = avail.Width;
            int off = Math.Max(0, Math.Min(Offset, n - 1));
            _shown = Math.Max(0, Math.Min(n - off, Count));
            _cols = Math.Max(1, (int)Math.Ceiling(Math.Max(1, _shown) / (double)Math.Max(1, Rows)));
            if (double.IsInfinity(W) || W <= 0) _cell = BaseW;
            else _cell = Math.Max(BaseW * 0.6, Math.Min(BaseW * 1.7, (W - Gap * (_cols - 1)) / _cols));
            double total = 0, rowH = 0;
            for (int k = 0; k < n; k++)
            {
                UIElement c = InternalChildren[k];
                int i = k - off;
                bool on = i >= 0 && i < _shown;
                Visibility vis = on ? Visibility.Visible : Visibility.Collapsed;
                if (c.Visibility != vis) c.Visibility = vis;
                if (!on) { c.Measure(new Size(0, 0)); continue; }
                SizeTile(c, _cell);
                c.Measure(new Size(_cell, double.PositiveInfinity));
                rowH = Math.Max(rowH, c.DesiredSize.Height);
                if (i % _cols == _cols - 1 || i == _shown - 1) { total += rowH + (i == _shown - 1 ? 0 : RowGap); rowH = 0; }
            }
            double gridW = _cols * _cell + Gap * (_cols - 1);
            return new Size(double.IsInfinity(W) ? gridW : Math.Min(W, gridW), total);
        }

        protected override Size ArrangeOverride(Size final)
        {
            int off = Math.Max(0, Math.Min(Offset, InternalChildren.Count - 1)), n = _shown;
            for (int i = 0; i < InternalChildren.Count; i++)
                if (i < off || i >= off + n) InternalChildren[i].Arrange(new Rect(0, 0, 0, 0));
            double gridW = _cols * _cell + Gap * (_cols - 1);
            double x0 = Math.Max(0, (final.Width - gridW) / 2), y = 0;
            for (int r = 0; r * _cols < n; r++)
            {
                double rowH = 0;
                for (int k = 0; k < _cols && r * _cols + k < n; k++) rowH = Math.Max(rowH, InternalChildren[off + r * _cols + k].DesiredSize.Height);
                for (int k = 0; k < _cols && r * _cols + k < n; k++)
                    InternalChildren[off + r * _cols + k].Arrange(new Rect(x0 + k * (_cell + Gap), y, _cell, rowH));
                y += rowH + RowGap;
            }
            return final;
        }
    }

    /// <summary>The gallery pictures.</summary>
    public static class Pictures
    {
        public static FrameworkElement Bar(Theme t)
        {
            return ModulePics.Row(6, new UIElement[] { ModulePics.Dot(t.MainAccent, 8), ModulePics.T(t, "↓ 2", t.Fg, 12.5), ModulePics.T(t, "· 1 asked", StatusColors.Warn, 12.5) });
        }

        public static FrameworkElement Widget(Theme t)
        {
            var posters = ModulePics.Row(6, new UIElement[] { ModulePics.Square(ModulePics.Shade(t, 55), 38, 3), ModulePics.Square(ModulePics.Shade(t, 75), 38, 3),
                                                              ModulePics.Square(ModulePics.Shade(t, 55), 38, 3), ModulePics.Square(ModulePics.Shade(t, 75), 38, 3) });
            return ModulePics.Col(4, new UIElement[]
            {
                ModulePics.Row(6, new UIElement[] { ModulePics.T(t, "Downloads 2", t.Fg, 11, true), ModulePics.T(t, "Requests", t.FgDim, 11), ModulePics.T(t, "Trending", t.FgDim, 11) }),
                ModulePics.Row(6, new UIElement[] { ModulePics.Square(ModulePics.Shade(t, 65), 16, 2), ModulePics.T(t, "Glass Coast (2026)", t.Fg, 12), ModulePics.T(t, "64%", t.FgDim, 11) }),
                posters
            });
        }
    }
}
