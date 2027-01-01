using System;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using vShell.Core;
using vShell.Ui;
using Xunit;

namespace vShell.Tests
{
    /// <summary>A paired phone asking for the theme (GET /theme), and the pairing code.</summary>
    public class PhoneThemeTests : IDisposable
    {
        const string Key = "a-key-only-the-phone-and-this-pc-have", Nonce = "0123456789abcdef";

        public void Dispose() { PhoneTheme.Configure("", ""); NotifyListener.Configure(null); }

        static string Ask(string key, string nonce) { return "/theme?nonce=" + nonce + "&sign=" + PhoneTheme.Sign(key, "vshell-theme-ask\n" + nonce); }

        static int Get(string target, out string body, string method = "GET")
        {
            int code;
            NotifyListener.Handle(method + " " + target + " HTTP/1.1\r\nHost: x", "", out code, out body);
            return code;
        }

        [Fact]
        public void A_paired_phone_gets_the_theme_signed_for_its_own_question()
        {
            PhoneTheme.Configure(Key, "{\"MainAccent\":\"#FFFA0548\"}");
            string body;
            Assert.Equal(200, Get(Ask(Key, Nonce), out body));
            using (JsonDocument d = JsonDocument.Parse(body))
            {
                string theme = d.RootElement.GetProperty("theme").GetString(), sign = d.RootElement.GetProperty("sign").GetString();
                Assert.Equal("{\"MainAccent\":\"#FFFA0548\"}", theme);
                Assert.Equal(PhoneTheme.Sign(Key, "vshell-theme-answer\n" + Nonce + "\n" + theme), sign);
                Assert.NotEqual(PhoneTheme.Sign(Key, "vshell-theme-answer\n" + "another-question-" + "\n" + theme), sign);
            }
            Assert.DoesNotContain(Key, body);
        }

        [Fact]
        public void Nobody_else_gets_it()
        {
            string body;
            Assert.Equal(404, Get(Ask(Key, Nonce), out body));                         // off
            PhoneTheme.Configure(Key, "{\"secret\":1}");
            Assert.Equal(401, Get(Ask("another key", Nonce), out body));
            Assert.Equal(401, Get("/theme?nonce=" + Nonce, out body));
            Assert.Equal(401, Get(Ask(Key, Nonce).Replace(Nonce, "fedcba9876543210"), out body));
            Assert.Equal(400, Get(Ask(Key, "short"), out body));
            Assert.Equal(400, Get(Ask(Key, Nonce), out body, "POST"));
            Assert.DoesNotContain("secret", body);
        }

        [Fact]
        public async Task With_only_the_phone_on_the_listener_answers_it_and_takes_no_notifications()
        {
            TestData.Fresh();
            var probe = new TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var s = new BarSettings { PhoneTheme = true, NotifyListen = false, NotifyListenPort = port, NotifyListenToken = "tok" };
            PhoneTheme.Configure(Key, SettingsWindow.PhoneThemeJson(s));
            NotifyListener.Configure(s);
            Assert.True(NotifyListener.Listening, NotifyListener.Problem);
            using (var http = new HttpClient())
            {
                string root = "http://127.0.0.1:" + port;
                Assert.Contains("MainAccent", await http.GetStringAsync(root + Ask(Key, Nonce)));
                Assert.Equal(401, (int)(await http.GetAsync(root + "/notify?title=x&token=tok")).StatusCode);
            }
            s.PhoneTheme = false;
            NotifyListener.Configure(s);
            Assert.False(NotifyListener.Listening);
        }

        [Fact]
        public void The_theme_has_the_colours_and_the_widget_style()
        {
            var s = new BarSettings { Background = "#E61E1E2E", MainAccent = "#FFFA0548", BgStyle = "Gradient", WallpaperTheme = false };
            s.WidgetStyle = new WidgetStyle { CornerRadius = 24, ShowBorder = false, BorderThickness = 2, BorderColor = "@secondary" };
            using (JsonDocument d = JsonDocument.Parse(SettingsWindow.PhoneThemeJson(s)))
            {
                JsonElement r = d.RootElement;
                Assert.Equal("#E61E1E2E", r.GetProperty("Background").GetString());
                Assert.Equal("#FFFA0548", r.GetProperty("MainAccent").GetString());
                Assert.True(r.GetProperty("Gradient").GetBoolean());
                Assert.Equal(24, r.GetProperty("CornerRadius").GetDouble());
                Assert.Equal(0, r.GetProperty("BorderThickness").GetDouble());
                Assert.Equal(r.GetProperty("SecondaryAccent").GetString(), r.GetProperty("BorderColor").GetString());
            }
        }

        [Fact]
        public void The_key_is_long_random_and_stored_encrypted()
        {
            string k = PhoneTheme.NewKey();
            Assert.Equal(43, k.Length);
            Assert.NotEqual(k, PhoneTheme.NewKey());
            var s = new BarSettings { PhoneThemeKey = k };
            s.Normalize();
            Assert.NotEqual(k, s.PhoneThemeKey);
            Assert.Equal(k, Secret.Unprotect(s.PhoneThemeKey));
        }

        [Theory]
        [InlineData(1, 21)]
        [InlineData(14, 21)]
        [InlineData(15, 25)]
        [InlineData(122, 45)]
        [InlineData(123, 49)]
        [InlineData(213, 57)]
        public void A_qr_code_grows_with_its_text(int length, int size)
        {
            bool[,] q = QrCode.Make(new string('a', length));
            Assert.Equal(size, q.GetLength(0));
            Assert.Throws<ArgumentException>(delegate { QrCode.Make(new string('a', 214)); });
            // for reading with a real QR reader: set VSHELL_TEST_QR to a folder
            string dir = Environment.GetEnvironmentVariable("VSHELL_TEST_QR");
            if (!string.IsNullOrEmpty(dir)) Write(dir, "a" + length, new string('a', length));
        }

        [Fact]
        public void The_pairing_code_fits_with_a_long_pc_name()
        {
            string text = PhoneTheme.PairText("192.168.100.200", 65535, PhoneTheme.NewKey(), "DESKTOP-ABCDEFG");
            Assert.True(QrCode.Make(text).GetLength(0) <= 49, text.Length + " characters");
            string dir = Environment.GetEnvironmentVariable("VSHELL_TEST_QR");
            if (!string.IsNullOrEmpty(dir)) Write(dir, "pair", text);
        }

        static void Write(string dir, string name, string text)
        {
            bool[,] q = QrCode.Make(text);
            var sb = new StringBuilder(text + "\n");
            for (int y = 0; y < q.GetLength(0); y++) { for (int x = 0; x < q.GetLength(1); x++) sb.Append(q[y, x] ? '1' : '0'); sb.Append('\n'); }
            File.WriteAllText(Path.Combine(dir, name + ".txt"), sb.ToString());
        }
    }
}
