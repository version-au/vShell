using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using vShell.Core;
using vShell.Ui;

namespace VShellVTrace
{
    // =====================================================================================
    // The run box (as vDeploy's): !trace -> outages still going, Uptime monitors not up, Look for changes now; !trace pve -> the week's
    // changes and the monitors like it. Enter opens it in vTrace.
    // =====================================================================================
    static class RunBox
    {
        public const string Kind = "vTrace";

        sealed class State
        {
            public string Done;
            public DispatcherTimer Timer;
        }

        public static RunAction Parse(string key, string q, BarSettings s)
        {
            VtSettings c = VtSettings.Of(s);
            if (!c.Configured || c.Bang.Length == 0 || key != c.Bang) return null;
            return new RunAction { Kind = Kind, Query = q, Display = q.Length == 0 ? "vTrace: outages and monitors that are down" : "vTrace: changes and monitors like " + q };
        }

        static bool Has(string text, string q) { return text != null && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0; }

        public static void Rows(RunPanel box, RunAction a)
        {
            State st = box.PluginState.TryGetValue("vtrace", out object o) ? (State)o : null;
            if (st == null) { st = new State(); box.PluginState["vtrace"] = st; }
            if (st.Timer == null)
            {
                if (TraceServer.Poll != null) TraceServer.Poll.PollNow();
                st.Timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                st.Timer.Tick += delegate
                {
                    if (TraceServer.Poll != null) TraceServer.Poll.Want();
                    RunAction now = RunParser.Parse(box.Text, box.Settings);
                    if (now.Kind != Kind || !box.IsVisible) { st.Timer.Stop(); st.Timer = null; return; }
                    int keep = box.Selected;
                    box.Redraw();
                    box.Select(keep);
                };
                st.Timer.Start();
            }
            if (TraceServer.Poll != null) TraceServer.Poll.Want();
            VtSnapshot snap = TraceServer.Latest;
            UpSnapshot up = TraceServer.Uptime;          // (asking for it keeps the monitors coming)
            if (!snap.Checked) { box.Status("Asking vTrace…"); return; }
            if (!snap.Ok) { box.Status("vTrace: " + snap.Error); return; }
            string q = a.Query;
            Theme t = box.Theme;
            int n = 0;

            if (q.Length == 0)
            {
                // outages still going (one row per group), then monitors that aren't up
                foreach (Change c0 in TraceDraw.DownShown(snap.Changes))
                {
                    if (n++ >= 5) break;
                    Change c = c0;
                    string tag = "down since " + TimeText.Clock(c.When) + (c.WithMore.Length > 0 ? " · " + c.WithMore : "") + (c.Cause.Length > 0 ? " · likely " + c.Cause : "");
                    Tint(box.AddRow("", c.Title, tag, delegate { box.Remember(box.Text); box.Close(); TraceServer.Open(c.Id); }, null), StatusColors.Bad);
                }
                foreach (UpMonitor m0 in up.Monitors.Where(UpDraw.NeedsYou))
                {
                    if (n++ >= 8) break;
                    UpMonitor m = m0;
                    Tint(box.AddRow("", m.Name, UpDraw.StateText(m.Status) + (m.Why.Length > 0 ? " - " + m.Why : ""), delegate { box.Remember(box.Text); box.Close(); TraceServer.OpenPath("/uptime/" + Uri.EscapeDataString(m.Id)); }, null),
                         m.Status == "down" ? StatusColors.Bad : StatusColors.Warn);
                }
                box.AddRow("", TraceServer.Looking ? "vTrace is looking…" : "Look for changes now", "every source, now", delegate { LookNow(box, st); }, null);
                box.AddRow("", "Open vTrace", null, delegate { box.Remember(box.Text); box.Close(); TraceServer.Open(null); }, null);
                string done = st.Done;
                st.Done = null;
                string bang = VtSettings.Of(box.Settings).Bang;
                int today = TraceDraw.Today(snap.Changes).Count;
                box.Status((done != null ? done + "  ·  " : "") + (n == 0 ? "Nothing is down" : "Enter: open it in vTrace") + "  ·  " + today + (today == 1 ? " change" : " changes") + " today" +
                           (up.Checked && up.Ok ? "  ·  " + UpDraw.Summary(up) : "") + "  ·  !" + bang + " name searches the week");
                box.Select(0);
                return;
            }

            // ---- text: monitors named like it, then the week's changes like it (newest first) ----
            foreach (UpMonitor m0 in up.Monitors.Where(m => Has(m.Name, q) || Has(m.Address, q) || Has(m.Group, q)).Take(3))
            {
                n++;
                UpMonitor m = m0;
                Tint(box.AddRow("", m.Name, "monitor · " + UpDraw.StateText(m.Status) + (double.IsNaN(m.Ms) ? "" : " · " + Math.Round(m.Ms) + " ms"),
                                delegate { box.Remember(box.Text); box.Close(); TraceServer.OpenPath("/uptime/" + Uri.EscapeDataString(m.Id)); }, null),
                     m.Up ? StatusColors.Good : UpDraw.NeedsYou(m) ? StatusColors.Bad : (Brush)t.FgDim);
            }
            var changes = snap.Changes.Where(c => !c.Folded && (Has(c.Title, q) || Has(c.Host, q) || Has(c.Detail, q) || Has(TraceData.SourceName(c.Source), q))).ToList();
            foreach (Change c0 in changes)
            {
                if (n++ >= 9) break;
                Change c = c0;
                bool bad = c.Down || c.Failed;
                string tag = TraceData.SourceName(c.Source) + " · " + When(c.When) + (c.Down ? " · still down" : c.Failed ? " · failed" : "");
                Tint(box.AddRow(bad ? "" : "", c.Title, tag, delegate { box.Remember(box.Text); box.Close(); TraceServer.Open(c.Id); }, null),
                     bad ? StatusColors.Bad : (Brush)t.MainAccent);
            }
            box.Status(n == 0 ? "Nothing in vTrace's week or monitors is like " + q + "." : "Enter: open it in vTrace" + (changes.Count > 9 ? "  ·  " + changes.Count + " changes like it this week" : ""));
            box.Select(0);
        }

        static string When(DateTime l)
        {
            return (l.Date == DateTime.Today ? "today " : l.Date == DateTime.Today.AddDays(-1) ? "yesterday " : l.ToString("ddd d MMM") + " ") + TimeText.Clock(l);
        }

        static void Tint(RunPanel.Row r, Brush b)
        {
            try { ((TextBlock)((Grid)r.View.Child).Children[0]).Foreground = b; } catch { }
        }

        static void LookNow(RunPanel box, State st)
        {
            TraceServer.LookNow();
            box.Remember(box.Text);
            st.Done = "vTrace is looking at every source ✓";
            box.Redraw();
        }
    }
}
