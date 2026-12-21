using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using vShell.Core;
using vShell.Ui;

namespace VPatch
{
    // =====================================================================================
    // The run box (as vDeploy's): !patch -> hosts that need you (security first), Check every host, Upgrade every host; !patch web ->
    // hosts named like it; Enter on one -> its actions (Upgrade asks with a second Enter)
    // =====================================================================================
    static class RunBox
    {
        public const string Kind = "vPatch";

        sealed class State
        {
            public string Item;          // the host whose actions are shown (its id), null = the list
            public string ItemQuery;
            public string Done;
        }

        public static RunAction Parse(string key, string q, BarSettings s)
        {
            VpSettings c = VpSettings.Of(s);
            if (!c.Configured || c.Bang.Length == 0 || key != c.Bang) return null;
            return new RunAction { Kind = Kind, Query = q, Display = q.Length == 0 ? "vPatch: hosts with updates, check or upgrade them" : "vPatch: hosts like " + q };
        }

        static bool NeedsYou(VpHost h) { return h.Updates > 0 || h.Down || h.Restart || h.Upgrading || h.WaitingForOk || h.UpgradeFailed; }

        public static void Rows(RunPanel box, RunAction a)
        {
            State st = box.State<State>("vpatch");
            if (box.KeepFresh(Kind, tick: delegate { if (Plugin.Poll != null) Plugin.Poll.Want(); }, stopped: delegate { st.Item = null; })) Plugin.RefreshNow();
            if (Plugin.Poll != null) Plugin.Poll.Want();
            VpSnapshot snap = Plugin.Latest;
            if (!snap.Checked) { box.Status("Asking vPatch…"); return; }
            if (!snap.Ok) { box.Status("vPatch: " + snap.Error); return; }
            string q = a.Query;
            if (st.Item != null && st.ItemQuery != q) st.Item = null;
            Theme t = box.Theme;

            // ---- a host's actions ----
            if (st.Item != null)
            {
                VpHost h = snap.Hosts.FirstOrDefault(x => x.Id == st.Item);
                if (h == null) { st.Item = null; box.Redraw(); return; }
                if (h.Updates > 0 && !h.Upgrading)
                    box.AddConfirmRow("up|" + h.Id, Plugin.Glyph, "Upgrade " + h.Name, "upgrade " + h.Name + " (its dry run first)", delegate { Upgrade(box, st, h); });
                if (h.WaitingForOk) box.AddRow("", "Give your OK in vPatch", "it would remove packages", delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HostUrl(h)); }, null);
                box.AddRow("", "Check " + h.Name + " for updates", null, delegate { Check(box, st, h); }, null);
                box.AddRow("", "Open in vPatch", null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HostUrl(h)); }, null);
                if (h.Address.Length > 0 && Plugin.Manager != null)
                    box.AddRow("", "Open a shell on " + h.Name, "vTerm", delegate { box.Remember(box.Text); box.Close(); Plugin.ShellOn(Plugin.Manager, h); }, null);
                box.AddRow("", "Back to the list", null, delegate { st.Item = null; box.Redraw(); }, null);
                box.Status(h.Name + (h.Group.Length > 0 ? " · " + h.Group : "") + (h.Os.Length > 0 ? " · " + h.Os : "") + " - " + h.StateText);
                box.Select(0);
                return;
            }

            // ---- the list ----
            var hits = (q.Length == 0
                    ? snap.Hosts.Where(NeedsYou)
                    : snap.Hosts.Where(h => h.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || h.Group.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || h.Os.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(h => q.Length > 0 && h.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenByDescending(h => h.Down || h.UpgradeFailed ? 2 : h.Security > 0 ? 1 : 0).ThenByDescending(h => h.Updates).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
            int n = 0;
            foreach (VpHost h0 in hits)
            {
                if (n++ >= 8) break;
                VpHost h = h0;
                RunPanel.Row r = box.AddRow(h.Down || h.UpgradeFailed ? "" : h.Updates > 0 ? "" : "", h.Name + (h.Group.Length > 0 ? "   " + h.Group : ""), h.StateText, delegate
                {
                    st.Item = h.Id; st.ItemQuery = q;
                    box.Redraw();
                }, null);
                r.Tint(h.Down || h.UpgradeFailed ? StatusColors.Bad : h.Security > 0 ? StatusColors.Warn : h.Updates > 0 ? (Brush)t.MainAccent : StatusColors.Good);
            }
            if (q.Length == 0)
            {
                box.AddRow("", "Check every host for updates", null, delegate { Check(box, st, null); }, null);
                if (snap.Waiting > 0 && !snap.BatchRunning)
                    box.AddConfirmRow("up|all", Plugin.Glyph, "Upgrade every host with updates (" + snap.Waiting + ")", "upgrade " + snap.Waiting + (snap.Waiting == 1 ? " host" : " hosts") + ", group by group", delegate { Upgrade(box, st, null); });
                box.AddRow("", "Open vPatch", null, delegate { box.Remember(box.Text); box.Close(); Plugin.Open(Plugin.HomeUrl()); }, null);
            }
            string done = st.Done;
            st.Done = null;
            string lead = done != null ? done + "  ·  " : "";
            if (hits.Count == 0 && q.Length > 0) box.Status(lead + "No host in vPatch is called anything like " + q + ".");
            else box.Status(lead + (hits.Count == 0 ? "Every host is up to date" : "Enter: its actions") + (hits.Count > 8 ? "  ·  " + (hits.Count - 8) + " more - type part of the name" : "") + "  ·  " + Plugin.Summary(snap));
            box.Select(0);
        }

        static async void Check(RunPanel box, State st, VpHost h)
        {
            box.Status("Asking vPatch to check " + (h != null ? h.Name : "every host") + "…");
            string err = await Plugin.CheckAsync(h != null ? h.Id : null);
            if (err != null) { box.Status("vPatch: " + err); return; }
            box.Remember(box.Text);
            st.Done = "vPatch is checking " + (h != null ? h.Name : "every host") + " ✓";
            box.Redraw();
        }

        static async void Upgrade(RunPanel box, State st, VpHost h)
        {
            box.Status("Asking vPatch to upgrade " + (h != null ? h.Name : "every host with updates") + "…");
            string err = await Plugin.UpgradeAsync(h != null ? h.Id : null);
            if (err != null) { box.Status("vPatch: " + err); return; }
            box.Remember(box.Text);
            st.Item = null;
            st.Done = "vPatch is upgrading " + (h != null ? h.Name : "group by group") + " - the dry run first ✓";
            box.Redraw();
        }
    }
}
