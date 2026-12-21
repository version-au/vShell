using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using vShell.Core;
using Xunit;

namespace vShell.Tests
{
    /// <summary>A plugin's own settings (SettingsBag).</summary>
    public class SettingsBagTests
    {
        public sealed class Printer { public string Name { get; set; } = ""; public int Port { get; set; } = 80; }

        static SettingsBag ReadBack(SettingsBag b)
        {
            return JsonSerializer.Deserialize<SettingsBag>(JsonSerializer.Serialize(b));
        }

        [Fact]
        public void A_missing_value_gives_the_plugins_default()
        {
            var b = new SettingsBag();
            Assert.Equal("fallback", b.Get("Url", "fallback"));
            Assert.Equal(30, b.Get("Seconds", 30));
            Assert.False(b.Has("Url"));
            Assert.Equal(0, b.Count);
        }

        [Fact]
        public void A_value_of_another_type_gives_the_default_instead_of_failing()
        {
            var b = new SettingsBag();
            b.Set("Count", "a lot");
            Assert.Equal(5, b.Get("Count", 5));
            b.Set("Count", 12);
            Assert.Equal(12, b.Get("Count", 5));
        }

        [Fact]
        public void Values_come_back_after_a_save()
        {
            var b = new SettingsBag();
            b.Set("Url", "https://x.example.com");
            b.Set("On", true);
            b.Set("Names", new List<string> { "a", "b" });
            SettingsBag again = ReadBack(b);
            Assert.Equal("https://x.example.com", again.Get("Url", ""));
            Assert.True(again.Get("On", false));
            Assert.Equal(new List<string> { "a", "b" }, again.Get("Names", new List<string>()));
            Assert.Equal(3, again.Count);
            again.Remove("On");
            Assert.False(again.Has("On"));
        }

        [Fact]
        public void A_live_value_is_the_same_object_every_time_and_is_saved_as_it_is()
        {
            var b = new SettingsBag();
            List<Printer> printers = b.Live("Printers", delegate { return new List<Printer>(); });
            Assert.Same(printers, b.Live("Printers", delegate { return new List<Printer>(); }));
            printers.Add(new Printer { Name = "Voron", Port = 7125 });          // edited in place: no Set
            Assert.True(b.Has("Printers"));
            Assert.Single(b.Get("Printers", new List<Printer>()));
            SettingsBag again = ReadBack(b);
            List<Printer> read = again.Live("Printers", delegate { return new List<Printer>(); });
            Assert.Single(read);
            Assert.Equal("Voron", read[0].Name);
            Assert.Equal(7125, read[0].Port);
        }

        [Fact]
        public void A_secret_is_stored_encrypted()
        {
            var b = new SettingsBag();
            b.SetSecret("Key", "hunter2");
            Assert.NotEqual("hunter2", b.Get("Key", ""));
            Assert.True(Secret.IsProtected(b.Get("Key", "")));
            Assert.Equal("hunter2", ReadBack(b).GetSecret("Key"));
            b.SetSecret("Key", "");
            Assert.Equal("", b.Get("Key", "x"));
        }

        [Fact]
        public void Something_that_isnt_a_bag_in_the_file_reads_as_an_empty_one()
        {
            Assert.Equal(0, JsonSerializer.Deserialize<SettingsBag>("\"text\"").Count);
            Assert.Equal(0, JsonSerializer.Deserialize<SettingsBag>("[1,2]").Count);
        }
    }

    /// <summary>The settings backups folder.</summary>
    public class SettingsBackupTests
    {
        static void MakeBackup(string kind, DateTime when)
        {
            Directory.CreateDirectory(SettingsBackup.Dir);
            File.WriteAllText(Path.Combine(SettingsBackup.Dir, "settings-" + when.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + kind + ".json"), "{}");
        }

        [Fact]
        public void Backups_are_listed_newest_first_and_other_files_are_left_out()
        {
            TestData.Fresh();
            MakeBackup("daily", new DateTime(2026, 12, 1, 9, 0, 0));
            MakeBackup("manual", new DateTime(2026, 12, 3, 9, 0, 0));
            MakeBackup("before-restore", new DateTime(2026, 12, 2, 9, 0, 0));
            File.WriteAllText(Path.Combine(SettingsBackup.Dir, "settings-notadate-daily.json"), "{}");
            File.WriteAllText(Path.Combine(SettingsBackup.Dir, "something-else.json"), "{}");
            List<BackupInfo> l = SettingsBackup.List();
            Assert.Equal(3, l.Count);
            Assert.Equal("manual", l[0].Kind);
            Assert.Equal("before-restore", l[1].Kind);
            Assert.Equal("daily", l[2].Kind);
            Assert.Equal("Made by you", l[0].KindText);
        }

        [Fact]
        public void Only_the_last_7_daily_ones_are_kept_and_yours_are_never_removed()
        {
            TestData.Fresh();
            for (int d = 1; d <= 12; d++) MakeBackup("daily", new DateTime(2026, 11, d, 9, 0, 0));
            for (int d = 1; d <= 14; d++) MakeBackup("manual", new DateTime(2026, 10, d, 9, 0, 0));
            var s = new BarSettings();
            s.Normalize();
            Assert.NotNull(SettingsBackup.Now(s));          // making one tidies the folder
            List<BackupInfo> l = SettingsBackup.List();
            Assert.Equal(7, l.FindAll(delegate (BackupInfo b) { return b.Kind == "daily"; }).Count);
            Assert.Equal(15, l.FindAll(delegate (BackupInfo b) { return b.Kind == "manual"; }).Count);
            Assert.DoesNotContain(l, delegate (BackupInfo b) { return b.Kind == "daily" && b.When.Day <= 5; });       // the oldest went
        }

        [Fact]
        public void A_restore_keeps_the_current_settings_first_and_refuses_other_files()
        {
            TestData.Fresh();
            var now = new BarSettings { RunEngine = "Bing" };
            now.Normalize();
            now.Save();
            string other = Path.Combine(TestData.Root, "export.json");
            File.WriteAllText(other, "{\"RunEngine\":\"DuckDuckGo\"}");
            string notSettings = Path.Combine(TestData.Root, "notes.txt");
            File.WriteAllText(notSettings, "milk, eggs");

            Assert.NotNull(SettingsBackup.Restore(notSettings));            // says why not
            Assert.False(SettingsBackup.SaveBlocked);
            Assert.Equal("Bing", BarSettings.Load().RunEngine);

            Assert.Null(SettingsBackup.Restore(other));
            Assert.True(SettingsBackup.SaveBlocked);                        // the running vShell mustn't write its old settings over it
            Assert.Contains(SettingsBackup.List(), delegate (BackupInfo b) { return b.Kind == "before-restore"; });
            SettingsBackup.SaveBlocked = false;
            Assert.Equal("DuckDuckGo", BarSettings.Load().RunEngine);
        }
    }

    /// <summary>What a line typed in the run box does, and the calculator.</summary>
    public class RunBoxTests
    {
        static BarSettings Settings()
        {
            var s = new BarSettings();
            s.RunBangs = RunBang.Defaults();
            s.RunHistory = new List<string>();
            return s;
        }

        [Theory]
        [InlineData("", "None", "")]
        [InlineData("/dark", "Palette", "")]
        [InlineData("!yt cats and dogs", "Url", "https://www.youtube.com/results?search_query=cats%20and%20dogs")]
        [InlineData("!yt", "Url", "https://www.youtube.com/")]
        [InlineData("> ipconfig /all", "Command", "ipconfig /all")]
        [InlineData("https://example.com/a b", "Url", "https://example.com/a b")]
        [InlineData("example.com", "Url", "https://example.com")]
        [InlineData("192.168.1.1:8080", "Run", "192.168.1.1:8080")]
        [InlineData("notes.txt", "Run", "notes.txt")]
        [InlineData("ms-settings:display", "Open", "ms-settings:display")]
        [InlineData(@"C:\Windows", "Open", @"C:\Windows")]
        [InlineData(@"\\nas\share", "Open", @"\\nas\share")]
        [InlineData("notepad", "Run", "notepad")]
        [InlineData("how tall is a giraffe", "Url", "https://www.google.com/search?q=how%20tall%20is%20a%20giraffe")]
        public void What_a_line_does(string typed, string kind, string target)
        {
            RunAction a = RunParser.Parse(typed, Settings());
            Assert.Equal(kind, a.Kind);
            Assert.Equal(target, a.Target);
        }

        [Fact]
        public void An_unknown_bang_goes_to_DuckDuckGo_only_when_thats_on()
        {
            BarSettings s = Settings();
            s.RunUnknownToDdg = true;
            Assert.Equal("https://duckduckgo.com/?q=" + Uri.EscapeDataString("!imdb alien"), RunParser.Parse("!imdb alien", s).Target);
            s.RunUnknownToDdg = false;
            Assert.DoesNotContain("duckduckgo", RunParser.Parse("!imdb alien", s).Target);
        }

        [Fact]
        public void The_search_engine_setting_is_used()
        {
            BarSettings s = Settings();
            s.RunEngine = "Custom"; s.RunCustomEngine = "searx.example.com/search?q={q}";
            RunAction a = RunParser.Parse("two words", s);
            Assert.Equal("https://searx.example.com/search?q=two%20words", a.Target);
            Assert.Equal("Search searx.example.com for two words", a.Display);
            s.RunEngine = "None";
            Assert.Equal("Open", RunParser.Parse("two words", s).Kind);
        }

        [Theory]
        [InlineData("1+2*3", 7)]
        [InlineData("(1+2)*3", 9)]
        [InlineData("2^10", 1024)]
        [InlineData("10 % 4", 2)]
        [InlineData("1,000 * 2", 2000)]
        [InlineData("sqrt(16) + abs(-2)", 6)]
        [InlineData("12 × 7.5", 90)]
        [InlineData("-3 + 5", 2)]
        public void Sums(string sum, double answer)
        {
            double v; string err;
            Assert.True(Calc.TryEval(sum, out v, out err), err);
            Assert.Equal(answer, v, 9);
        }

        [Theory]
        [InlineData("")]
        [InlineData("2 +")]
        [InlineData("2 + banana")]
        [InlineData("(1 + 2")]
        public void Not_a_sum(string text)
        {
            double v; string err;
            Assert.False(Calc.TryEval(text, out v, out err));
            Assert.False(string.IsNullOrEmpty(err));
        }

        [Fact]
        public void Bangs_as_text_and_back()
        {
            List<RunBang> l = RunBang.FromText("# my own\r\n!IMDB | Films | https://www.imdb.com/find?q={q}\nmaps|https://maps.example.com/{q}\nbad line\nno url |  | \ntwo words | x | https://x");
            Assert.Equal(2, l.Count);
            Assert.Equal("imdb", l[0].Key);
            Assert.Equal("Films", l[0].Name);
            Assert.Equal("maps", l[1].Name);
            Assert.Equal(l.Count, RunBang.FromText(RunBang.ToText(l)).Count);
        }
    }

    /// <summary>Times as vShell writes them.</summary>
    public class TimeTextTests
    {
        [Fact]
        public void Times_are_12_hour_unless_24_hour_is_on()
        {
            TimeText.Use24 = false;
            var t = new DateTime(2026, 3, 12, 14, 5, 9);
            Assert.Equal("2:05 PM", TimeText.Clock(t));
            Assert.Equal("2:05:09 PM", TimeText.Clock(t, true));
            Assert.Equal("12:00 AM", TimeText.Clock(new DateTime(2026, 3, 12, 0, 0, 0)));
            TimeText.Use24 = true;
            try { Assert.Equal("14:05", TimeText.Clock(t)); }
            finally { TimeText.Use24 = false; }
        }

        [Fact]
        public void Days_and_how_long_ago()
        {
            TimeText.Use24 = false;
            Assert.Equal("Today", TimeText.Day(DateTime.Now));
            Assert.Equal("Yesterday", TimeText.Day(DateTime.Today.AddDays(-1).AddHours(12)));
            Assert.Equal("never", TimeText.Ago(DateTime.MinValue));
            Assert.Equal("just now", TimeText.Ago(DateTime.UtcNow.AddSeconds(-20)));
            Assert.Equal("5 min ago", TimeText.Ago(DateTime.UtcNow.AddMinutes(-5).AddSeconds(-5)));
        }
    }

    /// <summary>The plugin list built into vShell.</summary>
    public class PluginCatalogTests
    {
        [Fact]
        public void Every_plugin_has_an_id_a_file_and_a_name_and_no_two_share_one()
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var types = new HashSet<string>();
            foreach (PluginInfo p in PluginStore.Catalog.ToArray())
            {
                Assert.False(string.IsNullOrWhiteSpace(p.Id));
                Assert.False(string.IsNullOrWhiteSpace(p.Name), p.Id);
                Assert.StartsWith("vShell.", p.File);
                Assert.True(ids.Add(p.Id), "two plugins with the id " + p.Id);
                Assert.True(files.Add(p.File), "two plugins with the file " + p.File);
                foreach (string t in p.Types) Assert.True(types.Add(t), "two plugins with the module type " + t);
            }
        }

        [Fact]
        public void A_module_types_plugin_is_found()
        {
            Assert.Equal("unifi", PluginStore.OwnerOf("UnifiProtect").Id);
            Assert.Null(PluginStore.OwnerOf("Clock"));
            Assert.Equal("komodo", PluginStore.Find("KOMODO").Id);
        }

        [Fact]
        public void An_old_setting_never_moves_onto_two_keys_of_one_plugin()
        {
            foreach (PluginInfo p in PluginStore.Catalog.ToArray())
            {
                var seen = new HashSet<string>();
                foreach (KeyValuePair<string, string> k in p.OldSettings) Assert.True(seen.Add(k.Value), p.Id + ": two old settings go to " + k.Value);
                foreach (string secret in p.Secrets) Assert.False(string.IsNullOrWhiteSpace(secret));
            }
        }
    }
}
