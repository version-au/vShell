using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using vShell.Core;
using vShell.Ui;

namespace VProxy
{
    // =====================================================================================
    // The run box (as vDeploy's): !proxy -> hosts not answering, certificates wanting a look, Check every app; !proxy cloud -> hosts named
    // like it (Enter opens the site straight away); → / Enter on "…" -> its actions
    // =====================================================================================
    static class RunBox
    {
        public const string Kind = "vProxy";

        sealed class State
        {
            public string Item;          // the host whose actions are shown (its id), null = the list
            public string ItemQuery;
            public string Done;
            public DispatcherTimer Timer;
        }

        public static RunAction Parse(string key, string q, BarSettings s)
        {
            VxSettings c = VxSettings.Of(s);
            if (!c.Configured || c.Bang.Length == 0 || key != c.Bang) return null;
            return new RunAction { Kind = Kind, Query = q, Display = q.Length == 0 ? "vProxy: hosts not answering and certificates" : "vProxy: hosts like " + q };
        }

        static bool Matches(VxHost h, string q)
        {
            return h.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || h.Upstream.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   h.Names.Any(n => n.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) || h.From.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void Rows(RunPanel box, RunAction a)
        {
            State st = box.PluginState.TryGetValue("vproxy", out object o) ? (State)o : null;
            if (st == null) { st = new State(); box.PluginState["vproxy"] = st; }
            if (st.Timer == null)
            {
                Plugin.RefreshNow();
                st.Timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                st.Timer.Tick += delegate
                {
                    if (Plugin.Poll != null) Plugin.Poll.Want();
                    RunAction now = RunParser.Parse(box.Text, box.Settings);
                    if (now.Kind != Kind || !box.IsVisible) { st.Timer.Stop(); st.Timer = null; st.Item = null; return; }
                    int keep = box.Selected;
                    box.Redraw();
                    box.Select(keep);
                };
                st.Timer.Start();
            }
            if (Plugin.Poll != null) Plugin.Poll.Want();
            VxSnapshot snap = Plugin.Latest;
            if (!snap.Checked) { box.Status("Asking vProxy…"); return; }
            if (!snap.Ok) { box.Status("vProxy: " + snap.Error); return; }
            string q = a.Query;
            if (st.Item != null && st.ItemQuery != q) st.Item = null;
            Theme t = box.Theme;

            // ---- a host's actions ----
            if (st.Item != null)
            {
                VxHost h = snap.Hosts.FirstOrDefault(x => x.Id == st.Item);
                if (h == null) { st.Item = null; box.Redraw(); return; }
                box.AddRow(Plugin.Glyph, "Open " + h.Name, null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.SiteUrl(h)); }, null);
                box.AddRow("", "Its page in vProxy", null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HostPage(h)); }, null);
                box.AddRow("", "Copy the address", "https://" + h.Name, delegate { try { Clipboard.SetText(Plugin.SiteUrl(h)); box.Status("Copied ✓"); } catch { } }, null);
                if (h.Upstream.Length > 0)
                    box.AddRow("", "Copy the app's own address", h.Upstream, delegate { try { Clipboard.SetText(h.Upstream); box.Status("Copied ✓"); } catch { } }, null);
                box.AddRow("", "Back to the list", null, delegate { st.Item = null; box.Redraw(); }, null);
                box.Status(h.Name + (h.Upstream.Length > 0 ? " → " + h.Upstream : "") + " - " + h.StateText + (h.Lost.Length > 0 ? " · lost its vDeploy service " + h.Lost : ""));
                box.Select(0);
                return;
            }

            // ---- the list ----
            var hits = (q.Length == 0 ? snap.Hosts.Where(h => h.Down || h.Lost.Length > 0) : snap.Hosts.Where(h => Matches(h, q)))
                .OrderBy(h => q.Length > 0 && h.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(h => h.Down ? 0 : 1).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
            int n = 0;
            foreach (VxHost h0 in hits)
            {
                if (n++ >= 8) break;
                VxHost h = h0;
                // with text: Enter opens the site (the quick way); with none (problems): its actions
                RunPanel.Row r = box.AddRow(h.Down ? "" : !h.On ? "" : Plugin.Glyph, h.Name, h.StateText + (h.Lost.Length > 0 ? " · lost " + h.Lost : ""), delegate
                {
                    if (q.Length > 0) { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.SiteUrl(h)); return; }
                    st.Item = h.Id; st.ItemQuery = q; box.Redraw();
                }, null);
                Tint(r, h.Down ? StatusColors.Bad : h.Lost.Length > 0 ? StatusColors.Warn : !h.On || h.Away ? (Brush)t.FgDim : StatusColors.Good);
            }
            if (q.Length > 0 && hits.Count > 0)
            {
                VxHost first = hits[0];
                box.AddRow("", "Actions for " + first.Name + "…", "its page, copy the address", delegate { st.Item = first.Id; st.ItemQuery = q; box.Redraw(); }, null);
            }
            if (q.Length == 0)
            {
                foreach (VxCert c in snap.Certs.Where(c => !c.Has || c.Staging || c.DaysLeft < 14).Take(3))
                {
                    RunPanel.Row r = box.AddRow("", "Certificate for " + c.Domain, !c.Has ? "not got yet" + (c.Problem.Length > 0 ? " - " + c.Problem : "") : c.Staging ? "a test certificate" : "ends in " + c.DaysLeft + " days",
                                                delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HomeUrl("/certificate")); }, null);
                    Tint(r, StatusColors.Warn);
                }
                box.AddRow("", "Check every app now", null, delegate { Check(box, st); }, null);
                box.AddRow("", "Open vProxy", null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HomeUrl()); }, null);
            }
            string done = st.Done;
            st.Done = null;
            string lead = done != null ? done + "  ·  " : "";
            string bang = VxSettings.Of(box.Settings).Bang;
            if (q.Length > 0) box.Status(lead + (hits.Count == 0 ? "No host in vProxy is called anything like " + q + "." : "Enter: open the site" + (hits.Count > 8 ? "  ·  " + (hits.Count - 8) + " more - type more of the name" : "")));
            else box.Status(lead + (hits.Count == 0 ? "Every app answers" : "Enter: its actions") + "  ·  !" + bang + " name opens a host  ·  " + Plugin.Summary(snap));
            box.Select(0);
        }

        static void Tint(RunPanel.Row r, Brush b)
        {
            try { ((TextBlock)((Grid)r.View.Child).Children[0]).Foreground = b; } catch { }
        }

        static async void Check(RunPanel box, State st)
        {
            box.Status("Asking vProxy to check every app…");
            string err = await Plugin.CheckAsync();
            if (err != null) { box.Status("vProxy: " + err); return; }
            box.Remember(box.Text);
            st.Done = "vProxy is checking every app ✓";
            box.Redraw();
        }
    }
}
