using System;
using System.Collections.Generic;
using vShell.Core;
using Xunit;

namespace vShell.Tests
{
    /// <summary>Notifications: repeats counted on one entry, and "the same thing, once" - several apps about one outage.</summary>
    public class NotifyTests
    {
        // public names, so nothing here is looked up in DNS
        const string Box = "box.example.com", BoxIp = "203.0.113.7";

        static BarSettings Start(Action<BarSettings> change = null)
        {
            TestData.Fresh();
            var s = new BarSettings();
            s.Normalize();
            s.NotifyFollowWindows = false; s.NotifyHoldFullScreen = false; s.NotifyQuiet = false;       // nothing holds a card back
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
        public void The_same_notification_again_is_counted_on_the_one_already_there()
        {
            Start();
            NotifyItem a = Notify.Post("Backups", "Backup failed", "first", "", NotifyLevel.Alert);
            NotifyItem b = Notify.Post("Backups", "Backup failed", "second", "", NotifyLevel.Alert);
            Assert.Same(a, b);
            Assert.Equal(2, a.Count);
            Assert.Equal("second", a.Detail);
            Assert.Equal("Backup failed  ×2", a.TitleShown);
            Assert.Single(Notify.History());
        }

        [Fact]
        public void A_different_title_or_kind_is_its_own_entry()
        {
            Start();
            Notify.Post("Backups", "Backup failed", "", "", NotifyLevel.Alert);
            Notify.Post("Backups", "Backup failed", "", "", NotifyLevel.Normal);
            Notify.Post("Backups", "Backup done", "", "", NotifyLevel.Normal);
            Assert.Equal(3, Notify.History().Count);
        }

        [Fact]
        public void Repeats_arent_counted_when_that_is_switched_off()
        {
            Start(delegate (BarSettings s) { s.NotifyCollapseMinutes = 0; });
            Notify.Post("Backups", "Backup failed", "", "", NotifyLevel.Alert);
            Notify.Post("Backups", "Backup failed", "", "", NotifyLevel.Alert);
            Assert.Equal(2, Notify.History().Count);
        }

        [Fact]
        public void One_shown_only_isnt_kept()
        {
            Start();
            List<NotifyItem> cards = Cards();
            Notify.Post("Downloads", "Added to the queue", "", "", NotifyLevel.Normal, false);
            Assert.Single(cards);
            Assert.Empty(Notify.History());
        }

        [Fact]
        public void The_history_is_kept_to_its_limit_newest_first()
        {
            Start(delegate (BarSettings s) { s.NotifyHistoryMax = 5; });
            for (int i = 0; i < 9; i++) Notify.Post("Test", "Number " + i, "", "", NotifyLevel.Normal);
            List<NotifyItem> h = Notify.History();
            Assert.Equal(5, h.Count);
            Assert.Equal("Number 8", h[0].Title);
            Assert.Equal("Number 4", h[4].Title);
        }

        [Fact]
        public void Reading_and_removing()
        {
            Start();
            NotifyItem a = Notify.Post("Test", "One", "", "", NotifyLevel.Normal);
            Notify.Post("Test", "Two", "", "", NotifyLevel.Normal);
            Assert.Equal(2, Notify.Unread());
            Notify.MarkRead(a.Id);
            Assert.Equal(1, Notify.Unread());
            Notify.MarkAllRead();
            Assert.Equal(0, Notify.Unread());
            Notify.Remove(a.Id);
            Assert.Single(Notify.History());
            Notify.Clear();
            Assert.Empty(Notify.History());
        }

        [Fact]
        public void Two_apps_saying_the_same_thing_is_down_are_one_entry_with_one_card()
        {
            Start();
            List<NotifyItem> cards = Cards();
            var updated = new List<NotifyItem>();
            Notify.Updated += delegate (NotifyItem i) { updated.Add(i); };

            NotifyItem first = Notify.Post("Uptime Kuma", "box is down", "no answer", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            NotifyItem second = Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box, BoxIp));

            Assert.Same(first, second);
            Assert.Single(Notify.History());
            Assert.Single(cards);                      // the second app joined quietly
            Assert.Single(updated);
            Assert.True(first.Open);
            Assert.True(first.Joined);
            Assert.Equal(Box + " is down", first.Title);
            Assert.StartsWith("Uptime Kuma and Proxmox", first.Detail);
            Assert.Contains(BoxIp, first.Names);
        }

        [Fact]
        public void A_name_and_its_address_are_the_same_thing_once_an_app_said_so()
        {
            Start();
            Notify.SameThing("vDeploy", Box, BoxIp);
            NotifyItem first = Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            NotifyItem second = Notify.Post("UniFi", BoxIp + " is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(BoxIp));
            Assert.Same(first, second);
        }

        [Fact]
        public void Different_things_are_different_entries()
        {
            Start();
            NotifyItem a = Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            NotifyItem b = Notify.Post("Uptime Kuma", "other is down", "", "", NotifyLevel.Alert, NotifyAbout.Down("other.example.com"));
            Assert.NotSame(a, b);
            Assert.Equal(2, Notify.History().Count);
        }

        [Fact]
        public void A_service_on_its_own_port_is_not_the_machine()
        {
            Start();
            NotifyItem a = Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            NotifyItem b = Notify.Post("Uptime Kuma", "radarr is down", "", "", NotifyLevel.Alert, NotifyAbout.Down("radarr", "http://" + Box + ":7878"));
            Assert.NotSame(a, b);
        }

        [Fact]
        public void Back_up_closes_the_outage()
        {
            Start();
            List<NotifyItem> cards = Cards();
            NotifyItem down = Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            NotifyItem up = Notify.Post("Uptime Kuma", "box is back up", "", "", NotifyLevel.Normal, NotifyAbout.Up(Box));
            Assert.Same(down, up);
            Assert.False(down.Open);
            Assert.True(down.Read);
            Assert.StartsWith(Box + " is back · down ", down.Title);
            Assert.Equal("Normal", down.Level);
            Assert.Single(Notify.History());
            Assert.Equal(2, cards.Count);              // down, then the same entry again saying it's back
            Assert.True(down.Quietly);
        }

        [Fact]
        public void Going_down_again_after_it_closed_is_a_new_outage()
        {
            Start();
            NotifyItem one = Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Notify.Post("Uptime Kuma", "box is back up", "", "", NotifyLevel.Normal, NotifyAbout.Up(Box));
            NotifyItem two = Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Assert.NotSame(one, two);
            Assert.True(two.Open);
            Assert.Equal(2, Notify.History().Count);
        }

        [Fact]
        public void Back_up_with_no_outage_is_an_ordinary_notification()
        {
            Start();
            NotifyItem up = Notify.Post("Uptime Kuma", "box is back up", "", "", NotifyLevel.Normal, NotifyAbout.Up(Box));
            Assert.Null(up.Says);
            Assert.Equal(Box, up.Thing);
            Assert.False(up.Open);
        }

        [Fact]
        public void Nothing_is_joined_when_the_setting_is_off_or_the_app_is_kept_apart()
        {
            Start(delegate (BarSettings s) { s.NotifySameOnce = false; });
            Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Assert.Equal(2, Notify.History().Count);

            Start(delegate (BarSettings s) { s.NotifyApart.Add("Proxmox"); });
            Notify.Post("Uptime Kuma", "box is down", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Notify.Post("Proxmox", "Node box is offline", "", "", NotifyLevel.Alert, NotifyAbout.Down(Box));
            Assert.Equal(2, Notify.History().Count);
        }

        [Fact]
        public void Your_own_line_makes_two_names_the_same_thing()
        {
            Start(delegate (BarSettings s) { s.NotifySame.Add("printer.example.com, 203.0.113.40, Bambu X1C"); });
            Assert.True(NotifyNames.Same(new[] { "Bambu X1C" }, new[] { "203.0.113.40" }));
            Assert.False(NotifyNames.Same(new[] { "Bambu X1C" }, new[] { "203.0.113.41" }));
        }

        [Fact]
        public void Names_that_share_a_name_become_one_thing()
        {
            Start();
            NotifyNames.Learn("A", new[] { "one.example.com", "203.0.113.1" });
            NotifyNames.Learn("B", new[] { "203.0.113.1", "the-first.example.com" });
            Assert.True(NotifyNames.Same(new[] { "one.example.com" }, new[] { "the-first.example.com" }));
            NotifyNames.Forget();
            Assert.False(NotifyNames.Same(new[] { "one.example.com" }, new[] { "the-first.example.com" }));
        }

        [Theory]
        [InlineData("https://Radarr.Example.com/", "radarr.example.com")]
        [InlineData("http://203.0.113.3:7878/x/y", "203.0.113.3:7878")]
        [InlineData("https://box.example.com:443/", "box.example.com")]
        [InlineData("box.example.com:80", "box.example.com")]
        [InlineData("BOX01.", "box01")]
        [InlineData("  box01/status ", "box01")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void A_names_key(string name, string key)
        {
            Assert.Equal(key, NotifyNames.Key(name));
        }

        [Theory]
        [InlineData("23:00", "07:00", 23, 30, true)]
        [InlineData("23:00", "07:00", 3, 0, true)]
        [InlineData("23:00", "07:00", 7, 0, false)]
        [InlineData("23:00", "07:00", 12, 0, false)]
        [InlineData("9:00 AM", "5:00 PM", 12, 0, true)]
        [InlineData("9:00 AM", "5:00 PM", 18, 0, false)]
        [InlineData("10pm", "6am", 22, 0, true)]
        [InlineData("22", "6", 23, 0, true)]
        [InlineData("22", "6", 12, 0, false)]
        [InlineData("8:00", "8:00", 8, 0, false)]
        [InlineData("soon", "later", 8, 0, false)]
        public void Quiet_hours(string from, string to, int hour, int minute, bool quiet)
        {
            Assert.Equal(quiet, Notify.InQuietHours(from, to, new DateTime(2026, 12, 21, hour, minute, 0)));
        }

        [Theory]
        [InlineData(40, "40 s")]
        [InlineData(0.2, "1 s")]
        [InlineData(240, "4 min")]
        [InlineData(4320, "1 h 12 min")]
        [InlineData(7200, "2 h")]
        public void How_long_in_words(double seconds, string text)
        {
            Assert.Equal(text, Notify.Span(TimeSpan.FromSeconds(seconds)));
        }

        [Fact]
        public void Who_said_it()
        {
            var item = new NotifyItem { Source = "vShell", Says = new List<NotifySay>() };
            Assert.Equal("vShell", Notify.Who(item));
            item.Says.Add(new NotifySay { Source = "Uptime Kuma" });
            Assert.Equal("Uptime Kuma", Notify.Who(item));
            item.Says.Add(new NotifySay { Source = "vDeploy" });
            item.Says.Add(new NotifySay { Source = "Proxmox" });
            Assert.Equal("Uptime Kuma, vDeploy and Proxmox", Notify.Who(item));
        }

        [Fact]
        public void A_notifications_kind_reads_old_histories_too()
        {
            Assert.Equal(NotifyLevel.Alert, new NotifyItem { Bad = true }.Kind);
            Assert.Equal(NotifyLevel.Normal, new NotifyItem().Kind);
            Assert.Equal(NotifyLevel.Important, new NotifyItem { Level = "Important", Bad = true }.Kind);
        }

        [Fact]
        public void A_down_notice_waits_and_is_dropped_when_it_comes_back_first()
        {
            int said = 0;
            string key = "test|" + Guid.NewGuid();
            DownDelay.Down(key, 600, delegate { said++; });
            DownDelay.Down(key, 600, delegate { said++; });         // already waiting
            Assert.True(DownDelay.IsDown(key));
            DownDelay.Tick();
            Assert.Equal(0, said);
            Assert.Equal(UpResult.Cancelled, DownDelay.Up(key));
            Assert.Equal(UpResult.None, DownDelay.Up(key));

            DownDelay.Down(key, 0, delegate { said++; });           // no wait: said at once
            Assert.Equal(1, said);
            Assert.Equal(UpResult.WasNotified, DownDelay.Up(key));
        }
    }
}
