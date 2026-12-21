using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using vShell.Core;
using Xunit;

namespace vShell.Tests
{
    /// <summary>settings.json: read, cleaned up, written - and what happens to settings from older versions.</summary>
    public class SettingsTests
    {
        static BarSettings Parse(string json)
        {
            BarSettings s = JsonSerializer.Deserialize<BarSettings>(json, BarSettings.JsonOpts);
            s.Normalize();
            return s;
        }

        static string Text(BarSettings s) { return JsonSerializer.Serialize(s, BarSettings.JsonOpts); }

        [Fact]
        public void New_settings_clean_up_without_trouble_and_stay_the_same_when_read_back()
        {
            TestData.Fresh();
            var s = new BarSettings { WidgetBoxVersion = 2 };
            s.Normalize();
            string once = Text(s);
            BarSettings again = Parse(once);
            Assert.Equal(once, Text(again));        // reading what was written changes nothing
            again.Normalize();
            Assert.Equal(once, Text(again));        // nor does cleaning up twice
        }

        [Fact]
        public void An_empty_file_gives_usable_settings()
        {
            TestData.Fresh();
            BarSettings s = Parse("{}");
            Assert.NotNull(s.RunBangs);
            Assert.NotEmpty(s.RunBangs);
            Assert.NotNull(s.RunHistory);
            Assert.NotNull(s.SharedPins);
            Assert.Equal("Segoe UI", s.FontFamily);
        }

        [Fact]
        public void Values_out_of_range_are_put_right()
        {
            TestData.Fresh();
            BarSettings s = Parse("{\"LhmPort\":0,\"SensorSource\":\"nonsense\",\"BlurMode\":\"nonsense\",\"BgStyle\":\"x\",\"GradientAngle\":-90," +
                                  "\"RunEngine\":\"AltaVista\",\"NotifySvcDelay\":99999,\"NotifyCorner\":\"Middle\",\"RunHistory\":null}");
            Assert.Equal(8085, s.LhmPort);
            Assert.Equal("HWiNFO", s.SensorSource);
            Assert.Equal("Off", s.BlurMode);
            Assert.Equal("Solid", s.BgStyle);
            Assert.Equal(270, s.GradientAngle);
            Assert.Equal("Google", s.RunEngine);
            Assert.Equal(1800, s.NotifySvcDelay);
            Assert.Equal("Bottom right", s.NotifyCorner);
            Assert.NotNull(s.RunHistory);
        }

        [Theory]
        [InlineData("{\"Bars\":[null]}")]
        [InlineData("{\"Bars\":null,\"Widgets\":null,\"Themes\":null}")]
        [InlineData("{\"Widgets\":[null]}")]
        [InlineData("{\"Bars\":[{\"Modules\":[null]}]}")]
        [InlineData("{\"Bars\":[{\"Modules\":null}]}")]
        [InlineData("{\"Widgets\":[{\"Modules\":[null,{\"Type\":\"Clock\"}]}]}")]
        [InlineData("{\"Bars\":[{\"Modules\":[{\"Type\":null},{\"Type\":\"NoSuchModule\"}]}]}")]
        [InlineData("{\"Integrations\":{\"komodo\":null},\"RunBangs\":[null],\"SharedPins\":[null],\"NotifySame\":null,\"NotifyApart\":null,\"NotifyKinds\":null}")]
        public void Empty_places_left_by_a_hand_edit_dont_stop_vShell_starting(string json)
        {
            TestData.Fresh();
            BarSettings s = Parse(json);
            Assert.NotNull(s.Bars);
            Assert.DoesNotContain(s.Bars, delegate (BarPlacement b) { return b == null; });
            Text(s);
        }

        [Fact]
        public void The_run_history_is_kept_to_50()
        {
            TestData.Fresh();
            var s = new BarSettings();
            s.RunHistory = new List<string>();
            for (int i = 0; i < 80; i++) s.RunHistory.Add("line " + i);
            s.Normalize();
            Assert.Equal(50, s.RunHistory.Count);
            Assert.Equal("line 0", s.RunHistory[0]);
        }

        [Fact]
        public void A_plugins_old_settings_move_into_its_own_and_its_secret_is_encrypted()
        {
            TestData.Fresh();
            // Komodo's settings from before it was a plugin
            BarSettings s = Parse("{\"KoUrl\":\"https://komodo.example.com\",\"KoSecret\":\"plain-text-secret\",\"KoNotifyDelay\":45}");
            Assert.Equal("https://komodo.example.com", s.IntegrationValue("komodo", "Url", ""));
            Assert.Equal(45, s.IntegrationValue("komodo", "NotifyDelay", 0));
            string stored = s.IntegrationValue("komodo", "Secret", "");
            Assert.NotEqual("plain-text-secret", stored);
            Assert.True(Secret.IsProtected(stored));
            Assert.Equal("plain-text-secret", s.Integration("komodo").GetSecret("Secret"));
            // and the old names are gone from the file
            string json = Text(s);
            Assert.DoesNotContain("KoUrl", json);
            Assert.DoesNotContain("plain-text-secret", json);
        }

        [Fact]
        public void A_plugins_own_setting_wins_over_an_old_one()
        {
            TestData.Fresh();
            BarSettings s = Parse("{\"KoUrl\":\"https://old.example.com\",\"Integrations\":{\"komodo\":{\"Url\":\"https://new.example.com\"}}}");
            Assert.Equal("https://new.example.com", s.IntegrationValue("komodo", "Url", ""));
        }

        [Fact]
        public void A_secret_typed_into_the_file_by_hand_is_encrypted_on_load()
        {
            TestData.Fresh();
            BarSettings s = Parse("{\"Integrations\":{\"seerr\":{\"Url\":\"https://seerr.example.com\",\"ApiKey\":\"typed-by-hand\"}}}");
            Assert.True(Secret.IsProtected(s.IntegrationValue("seerr", "ApiKey", "")));
            Assert.Equal("typed-by-hand", s.Integration("seerr").GetSecret("ApiKey"));
        }

        [Fact]
        public void A_modules_old_settings_move_into_its_own()
        {
            TestData.Fresh();
            BarSettings s = Parse("{\"Bars\":[{\"Modules\":[{\"Type\":\"Komodo\",\"KoCount\":7,\"KoFilter\":\"media\",\"SomethingElse\":1}]}]}");
            ModuleConfig m = s.Bars[0].Modules.Find(delegate (ModuleConfig x) { return x.Type == "Komodo"; });
            Assert.NotNull(m);
            Assert.Equal(7, m.Bag.Get("Count", 0));
            Assert.Equal("media", m.Bag.Get("Filter", ""));
            Assert.False(m.Bag.Has("SomethingElse"));
            Assert.DoesNotContain("KoCount", Text(s));
        }

        [Fact]
        public void A_plugins_module_stays_in_the_settings_when_the_plugin_isnt_added()
        {
            TestData.Fresh();
            BarSettings s = Parse("{\"Bars\":[{\"Modules\":[{\"Type\":\"Proxmox\",\"Extra\":{\"Show\":\"Guests\"}}]}]}");
            ModuleConfig m = s.Bars[0].Modules.Find(delegate (ModuleConfig x) { return x.Type == "Proxmox"; });
            Assert.NotNull(m);
            Assert.Equal("Guests", m.Bag.Get("Show", ""));
            Assert.True(s.UsesModule("Proxmox"));
        }

        [Fact]
        public void Settings_nobody_knows_are_dropped()
        {
            TestData.Fresh();
            BarSettings s = Parse("{\"NoSuchSetting\":123,\"AnotherOne\":{\"a\":1}}");
            string json = Text(s);
            Assert.DoesNotContain("NoSuchSetting", json);
            Assert.DoesNotContain("AnotherOne", json);
        }

        const string OldTerminal = "\"TermFont\":\"Cascadia Code\",\"TermFontSize\":15,\"TermColors\":\"Dracula\",\"TermSeeThrough\":false,\"TermPanelOpen\":false," +
                                   "\"TermProfiles\":[{\"Name\":\"Git Bash\",\"Command\":\"bash.exe\",\"Folder\":\"\"}]," +
                                   "\"TermConnections\":[{\"Id\":\"abc\",\"Name\":\"box\",\"Host\":\"box.example.com\",\"Port\":2222,\"User\":\"me\",\"Auth\":\"Password\",\"Secret\":\"dpapi:AAAA\"}]";

        [Fact]
        public void The_old_terminals_settings_stay_in_the_file_until_vTerm_has_taken_them()
        {
            TestData.Fresh();
            BarSettings s = Parse("{" + OldTerminal + ",\"TermPopRect\":\"1,2,3,4\"}");
            // written back as they were (vTerm reads them from the file the first time it starts) - through any number of saves
            for (int i = 0; i < 3; i++) s = Parse(Text(s));
            using (JsonDocument d = JsonDocument.Parse(Text(s)))
            {
                JsonElement r = d.RootElement;
                Assert.Equal("Cascadia Code", r.GetProperty("TermFont").GetString());
                Assert.Equal(15, r.GetProperty("TermFontSize").GetInt32());
                Assert.Equal("Dracula", r.GetProperty("TermColors").GetString());
                Assert.False(r.GetProperty("TermSeeThrough").GetBoolean());
                Assert.False(r.GetProperty("TermPanelOpen").GetBoolean());
                Assert.Equal("bash.exe", r.GetProperty("TermProfiles")[0].GetProperty("Command").GetString());
                JsonElement c = r.GetProperty("TermConnections")[0];
                Assert.Equal("box.example.com", c.GetProperty("Host").GetString());
                Assert.Equal(2222, c.GetProperty("Port").GetInt32());
                Assert.Equal("dpapi:AAAA", c.GetProperty("Secret").GetString());
                JsonElement gone;
                Assert.False(r.TryGetProperty("TermPopRect", out gone));       // vTerm never read that one
            }
        }

        [Fact]
        public void The_old_terminals_settings_go_once_vTerm_has_its_own()
        {
            TestData.Fresh();
            File.WriteAllText(Path.Combine(TestData.VTerm, "settings.json"), "{\"Connections\":[]}");
            BarSettings s = Parse("{" + OldTerminal + "}");
            Assert.DoesNotContain("TermConnections", Text(s));
            Assert.DoesNotContain("TermFont", Text(s));
        }

        [Fact]
        public void New_settings_have_nothing_of_the_old_terminal()
        {
            TestData.Fresh();
            var s = new BarSettings();
            s.Normalize();
            Assert.DoesNotContain("TermConnections", Text(s));
            Assert.Null(s.Old);
        }

        [Fact]
        public void A_terminal_module_in_a_widget_is_removed_and_one_on_a_bar_stays()
        {
            TestData.Fresh();
            BarSettings s = Parse("{\"Bars\":[{\"Modules\":[{\"Type\":\"Terminal\",\"TermHotkey\":\"Ctrl+`\",\"TermProfile\":\"WSL\"}]}]," +
                                  "\"Widgets\":[{\"Modules\":[{\"Type\":\"Terminal\"},{\"Type\":\"Clock\"}]}]}");
            Assert.DoesNotContain(s.Widgets[0].Modules, delegate (ModuleConfig m) { return m.Type == "Terminal"; });
            ModuleConfig t = s.Bars[0].Modules.Find(delegate (ModuleConfig m) { return m.Type == "Terminal"; });
            Assert.NotNull(t);
            Assert.Equal("Ctrl+`", t.TermHotkey);
            Assert.Equal("WSL", t.TermProfile);
        }

        // ---- the file itself ----

        [Fact]
        public void Saved_settings_are_read_back()
        {
            TestData.Fresh();
            BarSettings s = BarSettings.Load();                     // no file yet: new settings
            Assert.False(File.Exists(TestData.SettingsFile));
            s.RunEngine = "DuckDuckGo";
            s.Integration("komodo").Set("Url", "https://komodo.example.com");
            s.Save();
            Assert.True(File.Exists(TestData.SettingsFile));
            Assert.False(File.Exists(TestData.SettingsFile + ".tmp"));
            BarSettings again = BarSettings.Load();
            Assert.Equal("DuckDuckGo", again.RunEngine);
            Assert.Equal("https://komodo.example.com", again.IntegrationValue("komodo", "Url", ""));
        }

        [Fact]
        public void A_file_that_cant_be_read_is_kept_aside_and_the_newest_good_backup_is_used()
        {
            TestData.Fresh();
            var good = new BarSettings { WidgetBoxVersion = 2, RunEngine = "Bing" };
            good.Normalize();
            good.Save();
            Assert.NotNull(SettingsBackup.Now(good));
            File.WriteAllText(TestData.SettingsFile, "{ \"RunEngine\": \"Goo");        // cut off half-way through a write

            BarSettings s = BarSettings.Load();
            Assert.Equal("Bing", s.RunEngine);                      // the backup's, not new settings
            Assert.NotNull(SettingsBackup.RestoredFrom);
            Assert.NotNull(SettingsBackup.BrokenCopy);
            Assert.Equal("{ \"RunEngine\": \"Goo", File.ReadAllText(SettingsBackup.BrokenCopy));      // the bad file is still there to look at
            Assert.False(SettingsBackup.SaveBlocked);
            Assert.Equal("Bing", BarSettings.Load().RunEngine);     // and the next start reads a good settings.json
        }

        [Fact]
        public void A_file_that_cant_be_read_with_no_backup_gives_new_settings_and_is_still_kept()
        {
            TestData.Fresh();
            File.WriteAllText(TestData.SettingsFile, "not settings at all");
            BarSettings s = BarSettings.Load();
            Assert.NotNull(s);
            Assert.Null(SettingsBackup.RestoredFrom);
            Assert.NotNull(SettingsBackup.BrokenCopy);
            Assert.Equal("not settings at all", File.ReadAllText(SettingsBackup.BrokenCopy));
        }

        [Fact]
        public void Nothing_is_saved_while_a_restore_waits_for_the_restart()
        {
            TestData.Fresh();
            var s = new BarSettings { RunEngine = "Bing" };
            s.Normalize();
            s.Save();
            string before = File.ReadAllText(TestData.SettingsFile);
            SettingsBackup.SaveBlocked = true;
            s.RunEngine = "DuckDuckGo";
            s.Save();
            Assert.Equal(before, File.ReadAllText(TestData.SettingsFile));
        }
    }
}
