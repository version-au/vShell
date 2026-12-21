using System;
using System.Collections.Generic;
using System.Text.Json;
using vShell.Core;
using Xunit;

namespace vShell.Tests
{
    /// <summary>What runs on a machine goes under the machine's outage (Notify.RunsOn).</summary>
    public class NotifyUnderTests
    {
        // public names, so nothing here is looked up in DNS
        const string Box = "box.example.com", BoxIp = "203.0.113.7", Site = "radarr.example.com", Stack = "arrstack.example.com";

        static BarSettings Start(Action<BarSettings> change = null)
        {
            TestData.Fresh();
            var s = new BarSettings();
            s.Normalize();
            s.NotifyFollowWindows = false; s.NotifyHoldFullScreen = false; s.NotifyQuiet = false;
            if (change != null) change(s);
            Notify.Configure(s);
            return s;
        }

        static List<NotifyItem> Cards()
        {
            var shown = new List<NotifyItem>();
            Notify.Show += delegate (NotifyItem i) { shown.Add(i); };
            return shown;
        }

        [Fact]
        public void Machines_come_from_what_plugins_said_and_from_an_address_with_a_port()
        {
            Start();
            Notify.RunsOn("vDeploy", Box, Stack, Site);
            Assert.Equal(new[] { Box }, NotifyNames.MachinesOf(new[] { Site }));
            Assert.Equal(new[] { BoxIp }, NotifyNames.MachinesOf(new[] { "http://" + BoxIp + ":7878/" }));
            Assert.Empty(NotifyNames.MachinesOf(new[] { Box }));
            Assert.Empty(NotifyNames.MachinesOf(new[] { "other.example.com" }));
            // said again without it: no longer on it
            Notify.RunsOn("vDeploy", Box, Stack);
            Assert.Empty(NotifyNames.MachinesOf(new[] { Site }));
        }

        [Fact]
        public void A_site_on_a_guest_on_a_node_finds_both_nearest_first()
        {
            Start();
            Notify.RunsOn("Proxmox", "node.example.com", "guest.example.com");
            Notify.RunsOn("vProxy", "guest.example.com", Site);
            Assert.Equal(new[] { "guest.example.com", "node.example.com" }, NotifyNames.MachinesOf(new[] { Site }));
        }

        [Fact]
        public void Down_while_its_machine_is_down_is_a_line_under_it_with_no_card()
        {
            Start();
            List<NotifyItem> cards = Cards();
            Notify.RunsOn("vDeploy", Box, Stack);
            Notify.RunsOn("vProxy", Box, Site);
            NotifyItem box = Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box, BoxIp));
            NotifyItem a = Notify.Post("vDeploy", "arrstack stopped", "", "http://x/1", NotifyLevel.Alert, NotifyAbout.Down(Stack));
            NotifyItem b = Notify.Post("vProxy", "radarr isn't answering", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            NotifyItem c = Notify.Post("Uptime Kuma", "radarr is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            Assert.Same(box, a); Assert.Same(box, b); Assert.Same(box, c);
            Assert.Single(cards);
            Assert.Single(Notify.History());
            Assert.Equal(2, box.Under.Count);
            Assert.Equal(Box + " is down · 2 things with it", box.Title);
            Assert.StartsWith("Proxmox, vDeploy, vProxy and Uptime Kuma · since ", box.Detail);
            Assert.Equal(new[] { "vProxy", "Uptime Kuma" }, box.Under[1].Sources);
            Assert.True(box.Open);
        }

        [Fact]
        public void A_service_on_the_machines_address_goes_under_it_without_a_plugin_saying_so()
        {
            Start();
            NotifyItem box = Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box, BoxIp));
            NotifyItem svc = Notify.Post("Uptime Kuma", "Radarr is down", "", "", NotifyLevel.Alert, NotifyAbout.Down("Radarr", "http://" + BoxIp + ":7878"));
            Assert.Same(box, svc);
            Assert.Equal("Radarr", box.Under[0].Name);
        }

        [Fact]
        public void Noticed_before_its_machine_it_is_taken_under_when_the_machine_goes_down()
        {
            Start();
            List<NotifyItem> gone = new List<NotifyItem>();
            Notify.Gone += delegate (NotifyItem i) { gone.Add(i); };
            Notify.RunsOn("vProxy", Box, Site);
            NotifyItem site = Notify.Post("vProxy", "radarr isn't answering", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            Notify.Post("Other", "Something else is down", "", "", NotifyLevel.Alert, NotifyAbout.Down("else.example.com"));
            NotifyItem box = Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Assert.NotSame(site, box);
            Assert.Equal(new[] { site }, gone);
            Assert.Equal(2, Notify.History().Count);                // the machine and the unrelated one
            Assert.DoesNotContain(site, Notify.History());
            Assert.Single(box.Under);
            Assert.Equal(Site, box.Under[0].Name);
            Assert.Equal(Box + " is down · 1 thing with it", box.Title);
        }

        [Fact]
        public void Back_up_under_a_machine_is_quiet_and_marks_its_line()
        {
            Start();
            List<NotifyItem> cards = Cards();
            Notify.RunsOn("vProxy", Box, Site);
            NotifyItem box = Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Notify.Post("vProxy", "radarr isn't answering", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            NotifyItem up = Notify.Post("vProxy", "radarr is answering again", "", "", NotifyLevel.Normal, NotifyAbout.Up(Site));
            Assert.Same(box, up);
            Assert.False(box.Under[0].Open);
            Assert.True(box.Open);
            Assert.Single(cards);
            Assert.Single(Notify.History());
        }

        [Fact]
        public void Still_down_after_the_machine_is_back_becomes_its_own_outage()
        {
            Start();
            Notify.RunsOn("vDeploy", Box, Stack);
            Notify.RunsOn("vProxy", Box, Site);
            NotifyItem box = Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Notify.Post("vDeploy", "arrstack stopped", "", "", NotifyLevel.Alert, NotifyAbout.Down(Stack));
            Notify.Post("vProxy", "radarr isn't answering", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            Notify.Post("Proxmox", "Node box is back online", "", "", NotifyLevel.Normal, NotifyAbout.Up(Box));
            Assert.False(box.Open);
            // the site comes back with it; the stack doesn't
            Notify.Post("vProxy", "radarr is answering again", "", "", NotifyLevel.Normal, NotifyAbout.Up(Site));
            Assert.Single(Notify.History());
            List<NotifyItem> cards = Cards();
            Notify.ReleaseUnder(box);
            Assert.Single(cards);
            Assert.Equal("arrstack stopped", cards[0].Title);
            Assert.Contains("Still down after " + Box + " came back", cards[0].Detail);
            Assert.True(cards[0].Open);
            Assert.Equal(2, Notify.History().Count);
            Assert.Single(box.Under);                               // the site's line stays on the closed outage
            // nothing left to release
            Notify.ReleaseUnder(box);
            Assert.Single(cards);
        }

        [Fact]
        public void Switched_off_everything_notifies_by_itself()
        {
            Start(delegate (BarSettings s) { s.NotifyFoldUnder = false; });
            List<NotifyItem> cards = Cards();
            Notify.RunsOn("vProxy", Box, Site);
            Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Notify.Post("vProxy", "radarr isn't answering", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            Assert.Equal(2, cards.Count);
            Assert.Equal(2, Notify.History().Count);
        }

        [Fact]
        public void A_machine_that_is_up_changes_nothing()
        {
            Start();
            List<NotifyItem> cards = Cards();
            Notify.RunsOn("vProxy", Box, Site);
            NotifyItem site = Notify.Post("vProxy", "radarr isn't answering", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            Assert.Null(site.Under);
            Assert.Equal("radarr isn't answering", site.Title);
            Assert.Single(cards);
        }

        [Fact]
        public void Closing_writes_what_the_delayed_save_still_held()
        {
            Start();
            string file = System.IO.Path.Combine(BarSettings.ConfigDir, "notifications.json");
            string names = System.IO.Path.Combine(BarSettings.ConfigDir, "notify-names.json");
            Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box, BoxIp));
            Assert.False(System.IO.File.Exists(file));              // the save waits two seconds
            Notify.Flush();
            Assert.Contains("Node box is offline", System.IO.File.ReadAllText(file));
            Assert.Contains(BoxIp, System.IO.File.ReadAllText(names));
            Assert.False(System.IO.File.Exists(names + ".tmp"));
            // nothing new: nothing written again
            System.IO.File.Delete(file);
            Notify.Flush();
            Assert.False(System.IO.File.Exists(file));
        }

        [Fact]
        public void What_is_under_an_outage_is_kept_in_the_history_file()
        {
            Start();
            Notify.RunsOn("vProxy", Box, Site);
            NotifyItem box = Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Notify.Post("vProxy", "radarr isn't answering", "", "", NotifyLevel.Alert, NotifyAbout.Down(Site));
            List<NotifyItem> back = JsonSerializer.Deserialize<List<NotifyItem>>(JsonSerializer.Serialize(Notify.History()));
            Assert.Single(back[0].Under);
            Assert.Equal(Site, back[0].Under[0].Name);
            Assert.True(back[0].Under[0].Open);
        }
    }
}
