using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using vShell.Core;
using vShell.Ui;

namespace VEncode
{
    /// <summary>A vEncode module's settings (its ModuleConfig bag) - the Tdarr module's, with GPUs for nodes and Finished for Failed.</summary>
    public sealed class VeView
    {
        readonly SettingsBag _b;
        public VeView(ModuleConfig cfg) { _b = cfg.Bag; }
        public static VeView Of(ModuleConfig cfg) { return new VeView(cfg); }

        public bool ShowRunning { get { return _b.Get("ShowRunning", true); } set { _b.Set("ShowRunning", value); } }
        public bool ShowGpus { get { return _b.Get("ShowGpus", true); } set { _b.Set("ShowGpus", value); } }
        /// <summary>The files that finished lately (Try again / Put the original back).</summary>
        public bool ShowRecent { get { return _b.Get("ShowRecent", true); } set { _b.Set("ShowRecent", value); } }
        public bool ShowStats { get { return _b.Get("ShowStats", true); } set { _b.Set("ShowStats", value); } }
        /// <summary>How many running / finished files the list shows.</summary>
        public int Count { get { return Math.Max(1, Math.Min(12, _b.Get("Count", 5))); } set { _b.Set("Count", value); } }
        /// <summary>Bar: the number of files encoding as a badge on the icon.</summary>
        public bool Badge { get { return _b.Get("Badge", true); } set { _b.Set("Badge", value); } }
        /// <summary>Bar: how many files are waiting.</summary>
        public bool BarWaiting { get { return _b.Get("BarWaiting", true); } set { _b.Set("BarWaiting", value); } }
        /// <summary>Bar: hidden while nothing is encoding (and vEncode is fine).</summary>
        public bool HideIdle { get { return _b.Get("HideIdle", false); } set { _b.Set("HideIdle", value); } }
        /// <summary>The "vEncode" button (opens vEncode) at the top.</summary>
        public bool ShowOpen { get { return _b.Get("ShowOpen", true); } set { _b.Set("ShowOpen", value); } }
    }

    // =====================================================================================
    // The module: on a bar vEncode's icon with the files encoding as a badge (and the files waiting) - click it for the popup.
    // In a widget the view itself: the files encoding, the GPUs, what finished lately and the totals.
    // =====================================================================================
    public sealed class EncodeModule : Border, IMultiRow
    {
        readonly BarManager _mgr;
        readonly IModuleHost _host;
        readonly ModuleConfig _cfg;
        readonly Theme _t;
        readonly DispatcherTimer _timer;
        PopupWindow _popup;
        string _shownKey;

        public int RowCount { get { return _host.IsWidget ? 0 : 1; } }

        public EncodeModule(BarManager mgr, IModuleHost host, ModuleConfig cfg)
        {
            _mgr = mgr; _host = host; _cfg = cfg;
            _t = host.Theme.ForModule(cfg);
            Background = Brushes.Transparent;
            Padding = host.IsWidget ? new Thickness(4, 2, 4, 2) : new Thickness(6, 0, 6, 0);
            VerticalAlignment = host.IsWidget ? VerticalAlignment.Top : VerticalAlignment.Center;
            if (!host.IsWidget)
            {
                Cursor = Cursors.Hand;
                MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; };
                MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; TogglePopup(); };
            }
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += delegate { Refresh(false); };
            Loaded += delegate { Refresh(true); _timer.Start(); };
            Unloaded += delegate { _timer.Stop(); };
            Refresh(true);
        }

        void Refresh(bool force)
        {
            if (Plugin.Poll != null && (IsVisible || (_popup != null && _popup.IsOpen))) Plugin.Poll.Want();
            if (EncodeList.MenuOpen) return;
            bool configured = VeSettings.Of(_mgr.Settings).Configured;
            VeSnapshot s = configured ? Plugin.Latest : new VeSnapshot();
            string key = (configured ? "c" : "n") + "|" + s.AtUtc.Ticks + "|" + s.Checked + s.Error + "|" + EncodeList.Version;
            if (!force && key == _shownKey) return;
            _shownKey = key;
            if (_host.IsWidget) Child = EncodeList.Build(_mgr, _t, _cfg, s, null);
            else
            {
                Child = BuildBar(s, configured);
                if (_popup != null && _popup.IsOpen) _popup.SetContent(EncodeList.Build(_mgr, _t, _cfg, s, _popup));
            }
            _host.ContentChanged();
        }

        FrameworkElement BuildBar(VeSnapshot s, bool configured)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Func<string, Brush, TextBlock> T = delegate (string text, Brush b)
            {
                return new TextBlock { Text = text, Foreground = b, FontFamily = _t.Font, FontSize = _t.FontSize, VerticalAlignment = VerticalAlignment.Center };
            };
            Visibility = Visibility.Visible;
            if (!configured) { row.Children.Add(T("Set up vEncode in Settings > Plugins", _t.FgDim)); ToolTip = null; return row; }

            VeView v = VeView.Of(_cfg);
            int running = s.Running.Count;
            if (v.HideIdle && s.Ok && running == 0 && s.Error.Length == 0) { Visibility = Visibility.Collapsed; return row; }

            // vEncode's icon, with the number of files encoding as a badge
            var icon = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
            double size = Math.Round(_t.FontSize * 1.35);
            var logo = EncodeList.Logo(_t, size, running > 0 && !s.Paused, s.Paused);
            logo.Margin = new Thickness(0, 0, v.Badge && running > 0 ? 6 : 0, 0);
            icon.Children.Add(logo);
            if (v.Badge && running > 0)
            {
                double fs = Math.Max(7, _t.FontSize * 0.62);
                icon.Children.Add(new Border
                {
                    Background = _t.MainAccent, CornerRadius = new CornerRadius(fs), MinWidth = fs * 1.6, Height = fs * 1.6, Padding = new Thickness(fs * 0.3, 0, fs * 0.3, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -fs * 0.5, -fs * 0.2, 0),
                    Child = new TextBlock
                    {
                        Text = running > 99 ? "99+" : running.ToString(), FontSize = fs, FontWeight = FontWeights.Bold, Foreground = NoteRender.Contrast(_t.MainAccent),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }
            row.Children.Add(icon);
            if (_cfg.Title != null && _cfg.Title.Length > 0) row.Children.Add(T(" " + _cfg.Title, _t.FgDim));
            if (!s.Ok)
            {
                row.Children.Add(T(s.Checked ? " vEncode n/a" : " vEncode…", _t.FgDim));
                ToolTip = s.Checked ? "Can't reach vEncode: " + s.Error : null;
                return row;
            }
            if (!v.Badge && running > 0) row.Children.Add(T(" " + running + " encoding", _t.Fg));
            if (v.BarWaiting && s.Waiting > 0) row.Children.Add(T(" " + s.Waiting.ToString("N0") + " waiting", _t.FgDim));
            if (s.Paused) row.Children.Add(T(" paused", StatusColors.Warn));

            var tip = new List<string>();
            tip.Add("vEncode: " + (running == 0 ? "nothing encoding" : running + " encoding") + " · " + s.Waiting.ToString("N0") + " waiting" +
                    (s.Failed > 0 ? " · " + s.Failed + " couldn't be encoded" : ""));
            int k = 0;
            foreach (VeJob j in s.Running)
            {
                if (k++ >= 6) break;
                tip.Add("  " + j.Name + " - " + (j.Paused ? "paused for Jellyfin" : Math.Floor(j.Percent) + "%" + (j.Left >= 0 ? " · " + VeClient.Left(j.Left) + " left" : "")));
            }
            if (s.Paused) tip.Add("The queue is paused - nothing new starts");
            if (s.GivingWay) tip.Add("Giving way to Jellyfin (" + s.GivingWayTo + "): one file at a time");
            if (s.Saved7d > 0) tip.Add(VeClient.Size(s.Saved7d) + " saved this week");
            if (s.Error.Length > 0) tip.Add("Last update failed: " + s.Error);
            tip.Add("Click for the files and GPUs");
            ToolTip = string.Join("\n", tip);
            return row;
        }

        void TogglePopup()
        {
            if (_popup != null && _popup.IsOpen) { _popup.CloseSafe(); _popup = null; return; }
            Plugin.RefreshNow();
            _popup = new PopupWindow(_mgr, _host, this, _t, new Border());
            if (_mgr.Settings.WidgetStyle != null) _popup.UseWidgetStyle(_t, _mgr.Settings.WidgetStyle);
            _popup.SetContent(EncodeList.Build(_mgr, _t, _cfg, Plugin.Latest, _popup));
            _mgr.ShowPopup(_popup);
        }

        // ---------- the module's settings ----------
        public static void BuildSettings(SettingsWindow.SettingsPage p, ModuleConfig cfg)
        {
            VeView v = new VeView(cfg);
            if (!VeSettings.Of(p.Settings).Configured) p.Note("Set up the vEncode connection first (Plugins page in this window).");
            p.Check("Files encoding now", delegate { return v.ShowRunning; }, delegate (bool on) { v.ShowRunning = on; p.Redraw(); });
            p.Check("GPUs (which is busy, what each can encode)", delegate { return v.ShowGpus; }, delegate (bool on) { v.ShowGpus = on; });
            p.Check("Finished lately (try a file again, or put its original back)", delegate { return v.ShowRecent; }, delegate (bool on) { v.ShowRecent = on; p.Redraw(); });
            if (v.ShowRunning || v.ShowRecent) p.Slider("How many files", 1, 12, delegate { return v.Count; }, delegate (double d) { v.Count = (int)d; });
            p.Check("Totals (waiting, done, couldn't be encoded, space saved)", delegate { return v.ShowStats; }, delegate (bool on) { v.ShowStats = on; });
            p.Check("Show the \"vEncode\" button", delegate { return v.ShowOpen; }, delegate (bool on) { v.ShowOpen = on; });
            if (!p.IsWidget)
            {
                p.Check("Badge with the number of files encoding", delegate { return v.Badge; }, delegate (bool on) { v.Badge = on; });
                p.Check("Show how many files are waiting", delegate { return v.BarWaiting; }, delegate (bool on) { v.BarWaiting = on; });
                p.Check("Hide while nothing is encoding", delegate { return v.HideIdle; }, delegate (bool on) { v.HideIdle = on; });
                p.Note("It still shows when vEncode can't be reached.");
                p.Title(cfg, "");
            }
            p.Note((p.IsWidget ? "" : "On a bar: vEncode's icon with a badge for the files encoding (hover for the list) - click it for the popup. ") +
                   "The pause button stops new files starting (what's encoding finishes). Right-click a file encoding to stop or skip it; right-click a finished one to try it again or put its original back.");
        }
    }

    /// <summary>The vEncode view (popup and widget) and its actions - laid out as the Tdarr plugin's.</summary>
    public static class EncodeList
    {
        static readonly Brush Good = StatusColors.Good, Busy = StatusColors.Warn, Bad = StatusColors.Bad;
        const string NeedsNew = "Needs vEncode 0.1.8 or newer";

        /// <summary>Bumped when something only the view knows changes (an action on its way).</summary>
        public static int Version;
        public static bool MenuOpen;

        /// <summary>"j:<job>" / "h:<history id>" / "pause" -> "stopping…" until it's old (or vEncode shows the change).</summary>
        sealed class Pending { public string Text; public DateTime Until; }
        static readonly Dictionary<string, Pending> Waiting = new Dictionary<string, Pending>();

        static string G(int code) { return ((char)code).ToString(); }
        static void Bump() { Interlocked.Increment(ref Version); }

        static TextBlock T(Theme t, string text, Brush b, double scale = 1, bool bold = false)
        {
            return new TextBlock
            {
                Text = text ?? "", Foreground = b, FontFamily = t.Font, FontSize = Math.Max(7, t.FontSize * scale), VerticalAlignment = VerticalAlignment.Center,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        static void ExpireWaiting()
        {
            if (Waiting.Count == 0) return;
            var gone = Waiting.Where(kv => DateTime.UtcNow > kv.Value.Until).Select(kv => kv.Key).ToList();
            foreach (string k in gone) Waiting.Remove(k);
        }

        static TextBlock Heading(Theme t, string text)
        {
            var h = T(t, text, t.FgDim, 0.78, true);
            h.Margin = new Thickness(2, 6, 0, 2);
            return h;
        }

        /// <summary>
        /// vEncode's "Squeeze" icon (its AppLogo.razor on the suite's 64 grid): a screen with two chevrons pressing in on the suite's three
        /// dots, in the theme's colours - dimmed while nothing is encoding, amber while paused.
        /// </summary>
        public static FrameworkElement Logo(Theme t, double size, bool active, bool paused)
        {
            Brush accent = paused ? Busy : active ? (Brush)t.MainAccent : t.FgDim;
            bool small = size < 24;
            double w = small ? 5.5 : 4.2, r = small ? 3.3 : 3;
            var c = new Canvas { Width = 64, Height = 64 };
            var screen = new Rectangle { Width = 52, Height = 38, RadiusX = 8, RadiusY = 8, Stroke = accent, StrokeThickness = w, Fill = Brushes.Transparent };
            Canvas.SetLeft(screen, 6); Canvas.SetTop(screen, 13);
            c.Children.Add(screen);
            c.Children.Add(new Path
            {
                Data = Geometry.Parse("M12 25 17 32 12 39M52 25 47 32 52 39"), Stroke = accent, StrokeThickness = w,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            Brush[] dots = active ? new Brush[] { t.MainAccent, t.SecondaryAccent, t.Fg } : new Brush[] { accent, accent, accent };
            for (int i = 0; i < 3; i++)
            {
                var d = new Ellipse { Width = r * 2, Height = r * 2, Fill = dots[i], Opacity = active || i == 0 ? 1 : 0.7 };
                Canvas.SetLeft(d, 24 + i * 8 - r); Canvas.SetTop(d, 32 - r);
                c.Children.Add(d);
            }
            return new Viewbox { Width = size, Height = size, Child = c, VerticalAlignment = VerticalAlignment.Center };
        }

        // =================================================================
        // The view
        // =================================================================
        public static FrameworkElement Build(BarManager mgr, Theme t, ModuleConfig cfg, VeSnapshot s, PopupWindow popup)
        {
            ExpireWaiting();
            VeView v = VeView.Of(cfg);
            var root = new StackPanel();
            if (popup != null) { root.Width = 420; root.Margin = new Thickness(4); }
            if (!VeSettings.Of(mgr.Settings).Configured)
            {
                var none = T(t, "Set up vEncode on the Plugins page of Settings (its address and an app key).", t.FgDim);
                none.TextWrapping = TextWrapping.Wrap;
                root.Children.Add(none);
                return root;
            }

            // ---- header: counts, pause / go on, open vEncode ----
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            if (v.ShowOpen)
            {
                var open = Pills.Make(t, G(0xE8A7), "vEncode", "Open vEncode", false, delegate { Close(popup); Plugin.Open(Plugin.HomeUrl()); });
                DockPanel.SetDock(open, Dock.Right);
                head.Children.Add(open);
            }
            if (s.Ok)
            {
                Pending p;
                FrameworkElement pause = Waiting.TryGetValue("pause", out p) ? (FrameworkElement)T(t, p.Text, Busy, 0.8)
                    : Pills.Make(t, G(s.Paused ? 0xE768 : 0xE769), "", s.Paused ? "Go on (start encoding again)" : "Pause (what's encoding finishes, nothing new starts)", s.Paused, delegate { Pause(!s.Paused); });
                pause.Margin = new Thickness(0, 0, 6, 0);
                pause.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(pause, Dock.Right);
                head.Children.Add(pause);
            }
            var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(T(t, cfg.Title != null && cfg.Title.Length > 0 ? cfg.Title : "vEncode", t.Fg, 1, true));
            if (s.Ok)
            {
                title.Children.Add(T(t, "   " + (s.Running.Count == 0 ? "nothing encoding" : s.Running.Count + " encoding"), t.FgDim, 0.88));
                title.Children.Add(T(t, " · " + s.Waiting.ToString("N0") + " waiting", t.FgDim, 0.88));
            }
            head.Children.Add(title);
            root.Children.Add(head);

            if (!s.Ok)
            {
                var w = T(t, s.Checked ? "Can't reach vEncode: " + s.Error : "Asking vEncode…", s.Checked ? Bad : t.FgDim);
                w.TextWrapping = TextWrapping.Wrap;
                root.Children.Add(w);
                return Wrap(root, popup);
            }
            if (s.Error.Length > 0) root.Children.Add(Line(t, "Last update failed: " + s.Error, Busy));
            if (s.Paused) root.Children.Add(Line(t, "The queue is paused - nothing new starts until you let it go on.", Busy));
            if (s.GivingWay) root.Children.Add(Line(t, "Jellyfin is transcoding for " + s.GivingWayTo + ": vEncode does one file at a time until they stop watching.", t.FgDim));

            if (v.ShowRunning) BuildRunning(t, v, s, root, popup);
            if (v.ShowGpus) BuildGpus(t, s, root, popup);
            if (v.ShowRecent && s.Recent.Count > 0) BuildRecent(t, v, s, root, popup);
            if (v.ShowStats) BuildStats(t, s, root);
            return Wrap(root, popup);
        }

        static TextBlock Line(Theme t, string text, Brush b)
        {
            var e = T(t, text, b, 0.85);
            e.TextWrapping = TextWrapping.Wrap;
            e.Margin = new Thickness(2, 0, 0, 2);
            return e;
        }

        /// <summary>In a popup: scrolls when it's taller than the room on that side of the bar.</summary>
        static FrameworkElement Wrap(StackPanel root, PopupWindow popup)
        {
            if (popup == null) return root;
            var scroll = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            scroll.MaxHeight = popup.ContentRoom();
            WidgetWindow.StyleScrollbars(scroll);
            return scroll;
        }

        static void Close(PopupWindow popup) { if (popup != null) try { popup.CloseSafe(); } catch { } }

        static FrameworkElement Hoverable(Theme t, UIElement child, string tip)
        {
            var row = new Border { Child = child, Padding = new Thickness(3, 3, 4, 3), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, ToolTip = tip };
            row.MouseEnter += delegate { row.Background = t.Hover; };
            row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
            row.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; };
            return row;
        }

        // ---- the files encoding now ----
        static void BuildRunning(Theme t, VeView v, VeSnapshot s, StackPanel root, PopupWindow popup)
        {
            root.Children.Add(Heading(t, "ENCODING"));
            if (s.Running.Count == 0)
            {
                bool stuck = s.Gpus.Count > 0 && !s.GpuWorks && !s.UseCpu && s.Waiting > 0 || s.Gpus.Count == 0 && !s.UseCpu && s.Waiting > 0 && s.HasRecent;
                var nb = T(t, s.Paused ? "Nothing encoding - the queue is paused." :
                              stuck ? "Nothing can start: no GPU is encoding, and the CPU isn't allowed to (vEncode: Options > Encoder)." :
                              s.Waiting > 0 ? "Nothing encoding right now (" + s.Waiting.ToString("N0") + " waiting)." : "Nothing encoding - nothing is waiting.", stuck ? Bad : t.FgDim, 0.88);
                nb.TextWrapping = TextWrapping.Wrap;
                nb.Margin = new Thickness(2, 2, 0, 4);
                root.Children.Add(nb);
                return;
            }
            int n = 0;
            foreach (VeJob j in s.Running)
            {
                if (n++ >= v.Count)
                {
                    var more = T(t, "+ " + (s.Running.Count - v.Count) + " more encoding", t.FgDim, 0.85);
                    more.Margin = new Thickness(4, 2, 0, 0);
                    root.Children.Add(more);
                    break;
                }
                root.Children.Add(JobRow(t, s, j, popup));
            }
        }

        static FrameworkElement JobRow(Theme t, VeSnapshot s, VeJob j, PopupWindow popup)
        {
            Pending p;
            bool waiting = Waiting.TryGetValue("j:" + j.Id, out p);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(T(t, j.Name, t.Fg, 0.92, true));
            var line = new List<string>();
            if (j.Step.Length > 0 && j.StepText != "Encoding") line.Add(j.StepText);
            if (s.Gpus.Count > 1 || j.OnCpu) { if (j.Where.Length > 0) line.Add("on " + j.Where); }
            if (j.Fps > 0) line.Add(Math.Round(j.Fps) + " fps");
            if (j.Speed > 0) line.Add(j.Speed.ToString("0.0") + "x");
            if (j.Size > 0) line.Add(VeClient.Size(j.Size) + (j.Heading > 0 ? " → ~" + VeClient.Size(j.Heading) : ""));
            if (line.Count == 0) line.Add(j.Library);
            info.Children.Add(T(t, string.Join(" · ", line), t.FgDim, 0.8));
            // a thin bar under it
            double pct = Math.Max(0, Math.Min(100, j.Percent));
            var bar = new Grid { Height = 3, Margin = new Thickness(0, 3, 0, 1) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, pct), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100 - pct), GridUnitType.Star) });
            var track = new Border { Background = t.Track, CornerRadius = new CornerRadius(1.5) };
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            bar.Children.Add(new Border { Background = j.Paused ? Busy : j.Copy ? (Brush)t.SecondaryAccent : t.MainAccent, CornerRadius = new CornerRadius(1.5) });
            info.Children.Add(bar);
            g.Children.Add(info);
            string rightText = waiting ? p.Text : j.Paused ? "paused for Jellyfin" : Math.Floor(pct) + "%" + (j.Left >= 0 ? " · " + VeClient.Left(j.Left) : "");
            var right = T(t, rightText, waiting || j.Paused ? Busy : t.Fg, 0.8);
            right.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);

            var tip = new List<string> { j.Library + " · " + j.File, j.StepText + " - " + Math.Floor(pct) + "%" + (j.Where.Length > 0 ? " on " + j.Where : "") };
            if (j.Left >= 0) tip.Add(VeClient.Left(j.Left) + " left");
            if (j.Now.Length > 0) tip.Add("Now " + (j.Size > 0 ? VeClient.Size(j.Size) + " · " : "") + j.Now);
            if (j.Heading > 0) tip.Add("New file so far " + VeClient.Size(j.Bytes) + ", heading for about " + VeClient.Size(j.Heading));
            if (j.StartedUtc > DateTime.MinValue) tip.Add("Started " + TimeText.Clock(j.StartedUtc.ToLocalTime()));
            if (j.From.Length > 0) tip.Add("Sent by " + j.From);
            if (j.Paused) tip.Add("Paused while Jellyfin transcodes for someone");
            tip.Add(s.HasRecent ? "Right-click: stop it, skip it, copy the file's path" : "Right-click: copy the file's path");
            var row = Hoverable(t, g, string.Join("\n", tip));
            row.MouseRightButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; JobMenu(row, s, j, popup); };
            return row;
        }

        static void JobMenu(FrameworkElement target, VeSnapshot s, VeJob j, PopupWindow popup)
        {
            var m = new ContextMenu();
            m.Items.Add(new MenuItem { Header = j.Name + " - " + Math.Floor(j.Percent) + "%", IsEnabled = false });
            m.Items.Add(new Separator());
            if (j.Paused) Add(m, "Run it anyway", delegate { RunAnyway(j); }, s.HasRecent, NeedsNew);
            Add(m, "Stop (back to waiting, it runs again later)…", delegate { Stop(target, j, false); }, s.HasRecent, NeedsNew);
            Add(m, "Skip it (stop, and leave this file alone)…", delegate { Stop(target, j, true); }, s.HasRecent, NeedsNew);
            Add(m, "Copy the file's path", delegate { try { Clipboard.SetText(j.File); } catch { } });
            Add(m, "Open vEncode", delegate { Close(popup); Plugin.Open(Plugin.HomeUrl("/queue")); });
            ShowMenu(m, target);
        }

        static async void Stop(FrameworkElement target, VeJob j, bool skip)
        {
            if (!Ask(target, (skip ? "Skip " : "Stop ") + j.Name + " (" + Math.Floor(j.Percent) + "% done)?\n\n" +
                             (skip ? "vEncode stops it and leaves the file alone until you put it back in the queue." : "vEncode stops it; the file goes back to waiting and runs again later.") +
                             " The original isn't touched.")) return;
            string key = "j:" + j.Id;
            Waiting[key] = new Pending { Text = "stopping…", Until = DateTime.UtcNow.AddSeconds(20) };
            Bump();
            string err = await Plugin.StopAsync(j, skip);
            if (err != null) { Waiting.Remove(key); Bump(); Questions.Tell(null, "vEncode: " + err, Plugin.Source); }
        }

        static async void RunAnyway(VeJob j)
        {
            MenuOpen = false;
            string key = "j:" + j.Id;
            Waiting[key] = new Pending { Text = "going on…", Until = DateTime.UtcNow.AddSeconds(10) };
            Bump();
            string err = await Plugin.RunAnywayAsync(j);
            if (err != null) { Waiting.Remove(key); Bump(); Questions.Tell(null, "vEncode: " + err, Plugin.Source); }
        }

        static async void Pause(bool pause)
        {
            MenuOpen = false;
            Waiting["pause"] = new Pending { Text = pause ? "pausing…" : "going on…", Until = DateTime.UtcNow.AddSeconds(8) };
            Bump();
            string err = await Plugin.PauseAsync(pause);
            if (err != null) { Waiting.Remove("pause"); Bump(); Questions.Tell(null, "vEncode: " + err, Plugin.Source); }
        }

        // ---- the GPUs ----
        static void BuildGpus(Theme t, VeSnapshot s, StackPanel root, PopupWindow popup)
        {
            root.Children.Add(Heading(t, s.Gpus.Count == 1 ? "GPU" : "GPUS"));
            if (s.Gpus.Count == 0)
            {
                var nb = T(t, s.UseCpu ? "No GPU in vEncode's container - the CPU does the encoding." : "No GPU in vEncode's container.", s.UseCpu ? t.FgDim : Busy, 0.88);
                nb.Margin = new Thickness(2, 2, 0, 4);
                root.Children.Add(nb);
                return;
            }
            foreach (VeGpu g in s.Gpus) root.Children.Add(GpuRow(t, s, g, popup));
        }

        static FrameworkElement GpuRow(Theme t, VeSnapshot s, VeGpu gpu, PopupWindow popup)
        {
            int busy = gpu.Running >= 0 ? gpu.Running : s.Running.Count(j => !j.OnCpu && j.Device == gpu.Device);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            double d = 8;
            g.Children.Add(new Border
            {
                Width = d, Height = d, CornerRadius = new CornerRadius(d / 2), Background = !gpu.Works ? Bad : busy > 0 ? (Brush)t.MainAccent : Good,
                Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
            });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(T(t, gpu.Name.Length > 0 ? gpu.Name : gpu.Device, t.Fg, 0.92, true));
            string state = !gpu.Works ? "not encoding" : busy > 0 ? (gpu.Places > 0 ? busy + " of " + gpu.Places + " encoding" : busy + " encoding") : "idle";
            top.Children.Add(T(t, "  " + state, !gpu.Works ? Bad : t.FgDim, 0.8));
            info.Children.Add(top);
            var sub = new List<string>();
            if (gpu.Api.Length > 0) sub.Add(gpu.Api);
            if (gpu.Codecs.Count > 0) sub.Add(gpu.CodecText);
            else if (!gpu.Works) sub.Add("its test encode failed - see Options > Encoder");
            if (gpu.Places > 0 && gpu.Works) sub.Add(gpu.Places == 1 ? "1 file at once" : gpu.Places + " files at once");
            if (sub.Count > 0) info.Children.Add(T(t, string.Join(" · ", sub), t.FgDim, 0.78));
            Grid.SetColumn(info, 1);
            g.Children.Add(info);
            var row = Hoverable(t, g, (gpu.Name.Length > 0 ? gpu.Name + "\n" : "") + gpu.Device + (gpu.Codecs.Count > 0 ? "\nEncodes " + gpu.CodecText : "") + "\n\nClick: vEncode's Options > Encoder");
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; Close(popup); Plugin.Open(Plugin.HomeUrl("/options/encoder")); };
            return row;
        }

        // ---- finished lately ----
        static void BuildRecent(Theme t, VeView v, VeSnapshot s, StackPanel root, PopupWindow popup)
        {
            var head = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
            var all = Pills.Make(t, G(0xE81C), "History", "Open vEncode's History", false, delegate { Close(popup); Plugin.Open(Plugin.HomeUrl("/history")); });
            DockPanel.SetDock(all, Dock.Right);
            all.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(all);
            var h = Heading(t, "FINISHED");
            h.Margin = new Thickness(2, 0, 0, 0);
            head.Children.Add(h);
            root.Children.Add(head);
            foreach (VeFinished f in s.Recent.Take(v.Count)) root.Children.Add(FinishedRow(t, f, popup));
        }

        static FrameworkElement FinishedRow(Theme t, VeFinished f, PopupWindow popup)
        {
            Pending p;
            bool waiting = Waiting.TryGetValue("h:" + f.Id, out p);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(T(t, f.Title.Length > 0 ? f.Title : f.File, t.Fg, 0.88));
            var sub = new List<string>();
            if (f.AtUtc > DateTime.MinValue) sub.Add(TimeText.Stamp(f.AtUtc.ToLocalTime()));
            if (f.Result == "done" && f.Before > 0) sub.Add(VeClient.Size(f.Before) + " → " + VeClient.Size(f.After));
            else if (f.Why.Length > 0) sub.Add(f.Why);
            info.Children.Add(T(t, string.Join(" · ", sub), t.FgDim, 0.76));
            g.Children.Add(info);
            Brush rb = f.Result == "done" ? Good : f.Result == "failed" ? Bad : f.Result == "kept" ? Busy : t.FgDim;
            var res = T(t, waiting ? p.Text : f.ResultText, waiting ? Busy : rb, 0.8);
            res.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(res, 1);
            g.Children.Add(res);
            if (f.Failed && !waiting)
            {
                var again = Pills.Make(t, G(0xE72C), "", "Try it again (first in the queue)", false, delegate { Again(f); });
                again.Margin = new Thickness(6, 0, 0, 0);
                again.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(again, 2);
                g.Children.Add(again);
            }
            var tip = new List<string> { f.Library + " · " + f.File };
            if (f.From.Length > 0 || f.To.Length > 0) tip.Add(f.From + " → " + f.To);
            if (f.Before > 0) tip.Add(VeClient.Size(f.Before) + (f.After > 0 ? " → " + VeClient.Size(f.After) : "") + (f.Minutes > 0 ? " in " + Math.Round(f.Minutes) + " min" : ""));
            if (f.Why.Length > 0) tip.Add(f.Why);
            if (f.Result == "done") tip.Add(f.Kept ? "The original is kept for now" : "The original isn't kept");
            tip.Add("\nRight-click: " + (f.CanAgain ? "try it again, " : "") + (f.CanBack ? "put the original back, " : "") + "copy the file's path");
            var row = Hoverable(t, g, string.Join("\n", tip));
            row.MouseRightButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; FinishedMenu(row, f, popup); };
            return row;
        }

        static void FinishedMenu(FrameworkElement target, VeFinished f, PopupWindow popup)
        {
            var m = new ContextMenu();
            m.Items.Add(new MenuItem { Header = (f.Title.Length > 0 ? f.Title : f.File) + " - " + f.ResultText, IsEnabled = false });
            m.Items.Add(new Separator());
            if (f.CanAgain) Add(m, "Try it again (first in the queue)", delegate { Again(f); });
            if (f.CanBack) Add(m, "Put the original back…", delegate { Back(target, f); });
            Add(m, "Copy the file's path", delegate { try { Clipboard.SetText(f.File); } catch { } });
            Add(m, "Open vEncode's History", delegate { Close(popup); Plugin.Open(Plugin.HomeUrl("/history")); });
            ShowMenu(m, target);
        }

        static async void Again(VeFinished f)
        {
            MenuOpen = false;
            string key = "h:" + f.Id;
            Waiting[key] = new Pending { Text = "queuing…", Until = DateTime.UtcNow.AddSeconds(10) };
            Bump();
            string err = await Plugin.AgainAsync(f);
            if (err != null) { Waiting.Remove(key); Bump(); Questions.Tell(null, "vEncode: " + err, Plugin.Source); }
        }

        static async void Back(FrameworkElement target, VeFinished f)
        {
            if (!Ask(target, "Put the original of " + (f.Title.Length > 0 ? f.Title : f.File) + " back?\n\nvEncode deletes the new file (" + VeClient.Size(f.After) + ") and puts the original (" +
                             VeClient.Size(f.Before) + ") back in its place.")) return;
            string key = "h:" + f.Id;
            Waiting[key] = new Pending { Text = "putting it back…", Until = DateTime.UtcNow.AddSeconds(20) };
            Bump();
            string err = await Plugin.BackAsync(f);
            if (err != null) { Waiting.Remove(key); Bump(); Questions.Tell(null, "vEncode: " + err, Plugin.Source); }
        }

        // ---- the totals ----
        static void BuildStats(Theme t, VeSnapshot s, StackPanel root)
        {
            root.Children.Add(Heading(t, "TOTALS"));
            var wrap = new WrapPanel { Margin = new Thickness(2, 0, 0, 2) };
            Action<string, string, Brush, string> cell = delegate (string number, string what, Brush b, string tip)
            {
                var c = new StackPanel { Margin = new Thickness(0, 0, 16, 2), ToolTip = tip };
                c.Children.Add(T(t, number, b, 1.05, true));
                c.Children.Add(T(t, what, t.FgDim, 0.75));
                wrap.Children.Add(c);
            };
            Func<Func<VeLibrary, string>, string> per = delegate (Func<VeLibrary, string> one)
            {
                return string.Join("\n", s.Libraries.Select(l => l.Name + (l.On ? "" : " (off)") + ": " + one(l)));
            };
            cell(s.Waiting.ToString("N0"), "waiting", s.Waiting > 0 ? (Brush)t.Fg : t.FgDim, per(l => l.Todo.ToString("N0")));
            cell(s.Done.ToString("N0"), "done", Good, per(l => l.Done.ToString("N0")));
            cell(s.Failed.ToString("N0"), "couldn't", s.Failed > 0 ? Bad : t.FgDim, per(l => l.Failed.ToString("N0")) + "\n\nEach library's page in vEncode has them, with Try again");
            if (s.SavedAll > 0) cell(VeClient.Size(s.SavedAll), "saved", Good, per(l => VeClient.Size(l.Saved)));
            if (s.Saved7d > 0) cell(VeClient.Size(s.Saved7d), "this week", t.FgDim, "Saved in the last 7 days\nLast 24 hours: " + VeClient.Size(s.Saved24h));
            root.Children.Add(wrap);
        }

        // ---- menus and questions (the popup stays open while they're up) ----
        static void Add(ContextMenu m, string header, Action click, bool enabled = true, string tip = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (!enabled && tip != null) { mi.ToolTip = tip; ToolTipService.SetShowOnDisabled(mi, true); }
            mi.Click += delegate { click(); };
            m.Items.Add(mi);
        }

        static void ShowMenu(ContextMenu m, FrameworkElement target)
        {
            PopupWindow host = Window.GetWindow(target) as PopupWindow;
            if (host != null) host.Pinned = true;       // the menu must not close the popup
            MenuOpen = true;
            m.Closed += delegate
            {
                if (host != null) host.Pinned = false;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { if (!_asking) MenuOpen = false; }));
            };
            m.PlacementTarget = target;
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            m.IsOpen = true;
        }

        static bool _asking;

        static bool Ask(FrameworkElement target, string question)
        {
            Window owner = target != null ? Window.GetWindow(target) : null;
            PopupWindow host = owner as PopupWindow;
            if (host != null) host.Pinned = true;
            _asking = MenuOpen = true;
            try { return Questions.YesNo(owner, question, "vEncode") == MessageBoxResult.Yes; }
            finally { if (host != null) host.Pinned = false; _asking = MenuOpen = false; }
        }
    }

    /// <summary>The run box: !ve -> the files encoding (Enter opens vEncode), then pause / go on.</summary>
    static class RunBox
    {
        sealed class BoxState
        {
            public DispatcherTimer Timer;
            public string Done;
        }

        public static void Rows(RunPanel box, RunAction a)
        {
            object o;
            BoxState st;
            if (box.PluginState.TryGetValue("vencode", out o)) st = (BoxState)o;
            else { st = new BoxState(); box.PluginState["vencode"] = st; }
            if (Plugin.Poll != null) Plugin.Poll.Want();
            if (st.Timer == null)
            {
                Plugin.RefreshNow();
                st.Timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                st.Timer.Tick += delegate
                {
                    RunAction now = RunParser.Parse(box.Text, box.Settings);
                    if (now.Kind != Plugin.Source || !box.IsVisible) { st.Timer.Stop(); st.Timer = null; return; }
                    int keep = box.Selected;
                    box.Redraw();
                    box.Select(keep);
                };
                st.Timer.Start();
            }
            if (!VeSettings.Of(box.Settings).Configured) { box.Status("Set up vEncode on the Plugins page in Settings first."); return; }
            VeSnapshot snap = Plugin.Latest;
            if (!snap.Ok) { box.Status(snap.Checked ? "vEncode: " + snap.Error : "Asking vEncode…"); return; }
            string url = Plugin.HomeUrl("/queue");
            int k = 0;
            foreach (VeJob j in snap.Running)
            {
                if (k++ >= 6) break;
                box.AddRow(Plugin.Glyph, j.Name, (j.Paused ? "paused for Jellyfin" : Math.Floor(j.Percent) + "%" + (j.Left >= 0 ? " · " + VeClient.Left(j.Left) + " left" : "")) +
                           (j.Where.Length > 0 ? " · " + j.Where : ""), delegate { box.Remember(box.Text); box.Close(); RunPanel.Open(url); }, null);
            }
            bool pause = !snap.Paused;
            box.AddRow(((char)(pause ? 0xE769 : 0xE768)).ToString(), pause ? "Pause vEncode" : "Let vEncode go on",
                       pause ? "what's encoding finishes, nothing new starts" : snap.Waiting.ToString("N0") + " waiting", delegate { Pause(box, st, pause); }, null);
            string done = st.Done;
            st.Done = null;
            box.Status((done != null ? done + "  ·  " : "") + (snap.Running.Count == 0 ? "Nothing encoding" : snap.Running.Count + " encoding") + " · " + snap.Waiting.ToString("N0") + " waiting" +
                       (snap.Paused ? " · paused" : "") + (snap.Failed > 0 ? " · " + snap.Failed + " couldn't be encoded" : "") + "  ·  Enter on a file opens vEncode");
            box.Select(0);
        }

        static async void Pause(RunPanel box, BoxState st, bool pause)
        {
            box.Status(pause ? "Pausing vEncode…" : "Letting vEncode go on…");
            string err = await Plugin.PauseAsync(pause);
            if (err != null) { box.Status("vEncode: " + err); return; }
            box.Remember(box.Text);
            st.Done = (pause ? "Paused" : "Going on") + " ✓";
            box.Redraw();
        }
    }

    /// <summary>The gallery pictures.</summary>
    public static class Pictures
    {
        public static FrameworkElement Bar(Theme t)
        {
            return ModulePics.Row(4, new UIElement[] { ModulePics.Badge(EncodeList.Logo(t, 17, true, false), "2", t.MainAccent, 8), ModulePics.T(t, "21 waiting", t.FgDim, 12.5) });
        }

        public static FrameworkElement Widget(Theme t)
        {
            Brush fg = t.Fg, dim = t.FgDim, acc = t.MainAccent;
            return ModulePics.Col(6, new UIElement[]
            {
                ModulePics.Pair(t, "Interstellar (2014)", "64% · 12 min"),
                ModulePics.Meter(t, 176, 4, 0.64, acc),
                ModulePics.Pair(t, "Severance S01E04", "21% · 4 min"),
                ModulePics.Meter(t, 176, 4, 0.21, acc),
                ModulePics.Row(10, new UIElement[] { ModulePics.T(t, "21", fg, 11, true), ModulePics.T(t, "184", StatusColors.Good, 11, true), ModulePics.T(t, "1.2 TB", StatusColors.Good, 11, true) }),
                ModulePics.Row(10, new UIElement[] { ModulePics.T(t, "waiting", dim, 9.5), ModulePics.T(t, "done", dim, 9.5), ModulePics.T(t, "saved", dim, 9.5) })
            });
        }
    }
}
